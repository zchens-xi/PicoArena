using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
#if UNITY_ANDROID && !UNITY_EDITOR
using Unity.XR.PICO.TOBSupport;
using UnityEngine.Android;
#endif

namespace PicoArena
{
    internal sealed class ArenaFpvCapture : MonoBehaviour
    {
        // Compact 640x360 16:9 (~2.25x fewer pixels & ~60% less Wi-Fi bandwidth than 960x540),
        // strictly gated on-demand by server viewer presence so idle gameplay has 0 FPV traffic!
        internal const int Width = 640;
        internal const int Height = 360;
        private const int JpegQuality = 72;
        private const int FallbackJpegQuality = 54;
        private const int MaxJpegBytes = 128 * 1024;
        private const int Stride = Width * 4;
        private const int ByteCount = Width * Height * 4;

        internal Action<bool> BeforeVirtualRender;
        private Camera sourceCam;
        private Camera fpvCam;
        private RenderTexture fpvRt;
        private Texture2D fallbackTex;
        private byte[] rgbaBuf;

        private HttpClient httpClient;
        private CancellationTokenSource cts;
        private string uploadUrl;
        private string castRegisterUrl;
        private float intervalSec = 0.20f;
        private float nextCaptureAt;
        private bool readbackInFlight;
        private volatile bool uploadInFlight;
        private volatile bool castRegisterInFlight;
        private volatile bool serverCastBridgeActive;
        private bool destroyed;
        private bool captureEnabled;
        private int uploadFailCount;
        private int captureAttempts;
        private int readbackErrors;
        private volatile int uploadSuccessCount;

        internal bool SelfTestCaptureEnabled => captureEnabled;
        internal int SelfTestCaptureAttempts => captureAttempts;
        internal int SelfTestReadbackErrors => readbackErrors;
        internal int SelfTestUploadSuccessCount => uploadSuccessCount;

#if UNITY_ANDROID && !UNITY_EDITOR
        private enum PicoCastState
        {
            Idle,
            BindingService,
            RequestingAudioPermission,
            InitializingCast,
            Ready,
            Failed
        }

        private PicoCastState castState = PicoCastState.Idle;
        private volatile bool enterpriseBound;
        private bool enterpriseAcquired;
        private Action<bool> enterpriseBoundHandler;
        private bool audioPermRequested;
        private float audioPermWaitDeadline;
        private float nextCastRetryAt;
        private int castRetryCount;
        private string castNoConfirmUrl = "";
        private string castRtmpUrl = "";
        private string lastRegisteredCastKey = "";
        private float nextCastHeartbeatAt;
        private int currentDemandLevel;
        private int appliedCastQualityTier = -1; // 1 = multi-wall 1800kbps, 2 = single HD 3000kbps
        private float nextCastBitrateAdjustAt;
        private const int EnterpriseSingleBitrateKbps = 3000;
        private const int EnterpriseWallBitrateKbps = 1800;
#endif

        internal bool HasLiveRealCamera
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return castState == PicoCastState.Ready &&
                       (!string.IsNullOrEmpty(castNoConfirmUrl) || !string.IsNullOrEmpty(castRtmpUrl));
#else
                return false;
#endif
            }
        }

        internal void Configure(Camera srcCamera, string serverIp, int httpPort, string clientId,
            bool active, int demandLevel, int targetFps = 0)
        {
            sourceCam = srcCamera;
            if (targetFps > 0)
                intervalSec = Mathf.Clamp(1f / targetFps, 0.08f, 0.50f);
            else
                intervalSec = demandLevel >= 2 ? 0.10f : 0.22f;
            bool hasTarget = !string.IsNullOrEmpty(serverIp) && httpPort > 0 && !string.IsNullOrEmpty(clientId);
            uploadUrl = hasTarget ? $"http://{serverIp}:{httpPort}/api/fpv/{clientId}" : null;
            castRegisterUrl = hasTarget ? $"http://{serverIp}:{httpPort}/api/fpv/{clientId}/cast" : null;
            captureEnabled = active && demandLevel > 0 && hasTarget && sourceCam != null;
            if (!captureEnabled)
                nextCaptureAt = Time.unscaledTime + 0.05f;
#if UNITY_ANDROID && !UNITY_EDITOR
            currentDemandLevel = active ? demandLevel : 0;
#endif
        }

        internal void SelfTestCaptureFrame() => CaptureAndUpload(forceSync: true);

        private void Awake()
        {
            PicoAndroidWifiLock.EnsureNetDefaults();
#if UNITY_ANDROID && !UNITY_EDITOR
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
#endif
            cts = new CancellationTokenSource();
            httpClient = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1800) };
            rgbaBuf = new byte[ByteCount];

            fpvRt = new RenderTexture(Width, Height, 16, RenderTextureFormat.ARGB32)
            {
                name = "ArenaFpvRT",
                antiAliasing = 1,
                useMipMap = false,
                autoGenerateMips = false,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            fpvRt.Create();

            var camObj = new GameObject("ArenaFpvCamera");
            camObj.transform.SetParent(transform, false);
            fpvCam = camObj.AddComponent<Camera>();
            fpvCam.enabled = false;
            fpvCam.stereoTargetEye = StereoTargetEyeMask.None;
            fpvCam.clearFlags = CameraClearFlags.SolidColor;
            fpvCam.backgroundColor = new Color32(9, 17, 31, 255);
            fpvCam.allowHDR = false;
            fpvCam.allowMSAA = false;
            fpvCam.fieldOfView = 70f;
            fpvCam.aspect = (float)Width / Height;
            fpvCam.nearClipPlane = 0.05f;
            fpvCam.farClipPlane = 120f;
            fpvCam.targetTexture = fpvRt;

#if UNITY_ANDROID && !UNITY_EDITOR
            BeginBindEnterpriseForCast();
#endif
        }

        private void Update()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            TickPicoCast();
#endif
        }

        private void LateUpdate()
        {
            if (destroyed || !captureEnabled || !sourceCam || !fpvCam || !fpvRt)
                return;
            if (string.IsNullOrEmpty(uploadUrl))
                return;

            // When the server is actively decoding real hardware-composited MR video via PICOCast,
            // pause redundant Unity offscreen software capture to save headset GPU/CPU.
            if (serverCastBridgeActive)
                return;

            float now = Time.unscaledTime;
            if (now < nextCaptureAt)
                return;
            if (readbackInFlight || uploadInFlight)
                return;

            nextCaptureAt = now + intervalSec;
            CaptureAndUpload();
        }

        private void RenderVirtualFrame()
        {
            BeforeVirtualRender?.Invoke(true);
            try { fpvCam.Render(); }
            finally { BeforeVirtualRender?.Invoke(false); }
        }

        private void CaptureAndUpload(bool forceSync = false)
        {
            captureAttempts++;
            fpvCam.transform.SetPositionAndRotation(sourceCam.transform.position, sourceCam.transform.rotation);
            fpvCam.cullingMask = sourceCam.cullingMask;
            fpvCam.nearClipPlane = sourceCam.nearClipPlane;
            fpvCam.farClipPlane = Mathf.Max(sourceCam.farClipPlane, 120f);
            fpvCam.clearFlags = CameraClearFlags.SolidColor;
            fpvCam.backgroundColor = new Color32(9, 17, 31, 255);
            fpvCam.fieldOfView = 70f;

            if (!forceSync && SystemInfo.supportsAsyncGPUReadback)
            {
                readbackInFlight = true;
                RenderVirtualFrame();
                AsyncGPUReadback.Request(fpvRt, 0, TextureFormat.RGBA32, OnReadbackComplete);
            }
            else
            {
                RenderVirtualFrame();
                if (!fallbackTex)
                    fallbackTex = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = fpvRt;
                fallbackTex.ReadPixels(new Rect(0f, 0f, Width, Height), 0, 0, false);
                fallbackTex.Apply(false, false);
                RenderTexture.active = prev;

                byte[] jpg = fallbackTex.EncodeToJPG(JpegQuality);
                EnqueueUpload(jpg);
            }
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void BeginBindEnterpriseForCast()
        {
            if (destroyed)
                return;
            try
            {
                castState = PicoCastState.BindingService;
                if (enterpriseBoundHandler == null)
                {
                    enterpriseBoundHandler = bound =>
                    {
                        if (destroyed)
                            return;
                        enterpriseBound = bound;
                        Debug.Log($"[PicoArena][Cast] Enterprise service bound={bound}");
                        if (!bound && castState == PicoCastState.BindingService)
                            ScheduleCastRetry("BindEnterpriseService returned false");
                    };
                }
                if (!enterpriseAcquired)
                {
                    enterpriseAcquired = true;
                    PicoEnterpriseBridge.Acquire(enterpriseBoundHandler);
                }
                else
                {
                    PicoEnterpriseBridge.RetryBind();
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PicoArena][Cast] Enterprise service unavailable: {ex.Message}");
                castState = PicoCastState.Failed;
            }
        }

        private void TickPicoCast()
        {
            if (destroyed)
                return;

            if (castState == PicoCastState.BindingService)
            {
                if (enterpriseBound)
                    EnsureRecordAudioAndInitCast();
                return;
            }

            if (castState == PicoCastState.RequestingAudioPermission)
            {
                if (Permission.HasUserAuthorizedPermission(Permission.Microphone))
                {
                    InitializePicoCastService();
                }
                else if (Time.unscaledTime >= audioPermWaitDeadline)
                {
                    Debug.LogWarning("[PicoArena][Cast] RECORD_AUDIO permission not granted yet; attempting PICOCastInit anyway.");
                    InitializePicoCastService();
                }
                return;
            }

            if (castState == PicoCastState.Ready)
            {
                MaybeRegisterCastWithServer();
                MaybeApplyEnterpriseBitrateTier();
                return;
            }

            if (castState == PicoCastState.Idle && nextCastRetryAt > 0f && Time.unscaledTime >= nextCastRetryAt)
            {
                nextCastRetryAt = 0f;
                if (enterpriseBound)
                    EnsureRecordAudioAndInitCast();
                else
                    BeginBindEnterpriseForCast();
            }
        }

        private void EnsureRecordAudioAndInitCast()
        {
            if (Permission.HasUserAuthorizedPermission(Permission.Microphone))
            {
                InitializePicoCastService();
                return;
            }

            if (!audioPermRequested)
            {
                audioPermRequested = true;
                castState = PicoCastState.RequestingAudioPermission;
                audioPermWaitDeadline = Time.unscaledTime + 8f;
                Debug.Log("[PicoArena][Cast] Requesting RECORD_AUDIO permission required by PICOCastInit...");
                Permission.RequestUserPermission(Permission.Microphone);
                return;
            }

            InitializePicoCastService();
        }

        private void InitializePicoCastService()
        {
            if (destroyed)
                return;
            castState = PicoCastState.InitializingCast;
            try
            {
                // Request clean monocular (single-eye) MR screencast so director sees full real camera + virtual MR view
                try
                {
                    PXR_Enterprise.SwitchSystemFunction(
                        SystemFunctionSwitchEnum.SFS_MONOCULAR_SCREENCAST, SwitchEnum.S_ON);
                }
                catch (Exception swEx)
                {
                    Debug.LogWarning($"[PicoArena][Cast] SFS_MONOCULAR_SCREENCAST toggle skipped: {swEx.Message}");
                }

                int initRet = PXR_Enterprise.PICOCastInit(status =>
                {
                    Debug.Log($"[PicoArena][Cast] PICOCast status callback: {status}");
                });

                int authRet = PXR_Enterprise.PICOCastSetShowAuthorization(1); // 1 = always allow without headset popup
                int resRet = PXR_Enterprise.PICOCastSetOption(
                    PICOCastOptionOrStatusEnum.OPTION_RESOLUTION_LEVEL,
                    PICOCastOptionValueEnum.OPTION_VALUE_RESOLUTION_MIDDLE);
                int bitRet = PXR_Enterprise.PICOCastSetOption(
                    PICOCastOptionOrStatusEnum.OPTION_BITRATE_LEVEL,
                    PICOCastOptionValueEnum.OPTION_VALUE_BITRATE_MIDDLE);
                int audRet = PXR_Enterprise.PICOCastSetOption(
                    PICOCastOptionOrStatusEnum.OPTION_AUDIO_ENABLE,
                    PICOCastOptionValueEnum.OPTION_VALUE_AUDIO_OFF);
                int fmtRet = ApplyEnterpriseBitrateKbps(EnterpriseWallBitrateKbps, highRes: false);
                appliedCastQualityTier = 1;

                string noConfirm = SafeGetCastUrl(PICOCastUrlTypeEnum.NO_CONFIRM_URL);
                string rtmp = SafeGetCastUrl(PICOCastUrlTypeEnum.RTMP_URL);
                string normal = SafeGetCastUrl(PICOCastUrlTypeEnum.NORMAL_URL);

                Debug.Log($"[PicoArena][Cast] PICOCastInit={initRet} auth={authRet} res={resRet} bit={bitRet} aud={audRet} fmt={fmtRet} | NoConfirmURL='{noConfirm}' | RtmpURL='{rtmp}' | NormalURL='{normal}'");

                castNoConfirmUrl = !string.IsNullOrEmpty(noConfirm) ? noConfirm : normal;
                castRtmpUrl = rtmp ?? "";

                if (!string.IsNullOrEmpty(castNoConfirmUrl) || !string.IsNullOrEmpty(castRtmpUrl))
                {
                    castState = PicoCastState.Ready;
                    castRetryCount = 0;
                    lastRegisteredCastKey = "";
                    nextCastHeartbeatAt = 0f;
                }
                else
                {
                    ScheduleCastRetry($"PICOCastGetUrl returned empty (initRet={initRet})");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PicoArena][Cast] InitializePicoCastService exception: {ex.Message}");
                ScheduleCastRetry(ex.Message);
            }
        }

        private static string SafeGetCastUrl(PICOCastUrlTypeEnum urlType)
        {
            try
            {
                string url = PXR_Enterprise.PICOCastGetUrl(urlType);
                return string.IsNullOrWhiteSpace(url) ? "" : url.Trim();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PicoArena][Cast] PICOCastGetUrl({urlType}) error: {ex.Message}");
                return "";
            }
        }

        private void MaybeRegisterCastWithServer()
        {
            if (destroyed || castRegisterInFlight || string.IsNullOrEmpty(castRegisterUrl))
                return;
            if (string.IsNullOrEmpty(castNoConfirmUrl) && string.IsNullOrEmpty(castRtmpUrl))
                return;

            string key = $"{castRegisterUrl}|{castNoConfirmUrl}|{castRtmpUrl}";
            float now = Time.unscaledTime;
            if (key == lastRegisteredCastKey && now < nextCastHeartbeatAt)
                return;

            lastRegisteredCastKey = key;
            nextCastHeartbeatAt = now + 4.0f;

            string targetUrl = castRegisterUrl;
            string json = $"{{\"castUrl\":\"{EscapeJson(castNoConfirmUrl)}\",\"rtmpUrl\":\"{EscapeJson(castRtmpUrl)}\"}}";
            CancellationToken token = cts != null ? cts.Token : CancellationToken.None;
            HttpClient client = httpClient;
            if (client == null || token.IsCancellationRequested)
                return;

            castRegisterInFlight = true;
            Task.Run(async () =>
            {
                try
                {
                    using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                    using (HttpResponseMessage resp = await client.PostAsync(targetUrl, content, token).ConfigureAwait(false))
                    {
                        if (resp.IsSuccessStatusCode)
                        {
                            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            bool activeBridge = body != null && (
                                body.IndexOf("\"mediaMtxReady\":true", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                body.IndexOf("\"castBridgeActive\":true", StringComparison.OrdinalIgnoreCase) >= 0);
                            serverCastBridgeActive = activeBridge;
                        }
                        else
                        {
                            serverCastBridgeActive = false;
                        }
                    }
                }
                catch
                {
                    serverCastBridgeActive = false;
                }
                finally
                {
                    castRegisterInFlight = false;
                }
            }, token);
        }

        private int ApplyEnterpriseBitrateKbps(int bitrateKbps, bool highRes)
        {
            try
            {
                PXR_Enterprise.PICOCastSetOption(
                    PICOCastOptionOrStatusEnum.OPTION_RESOLUTION_LEVEL,
                    highRes
                        ? PICOCastOptionValueEnum.OPTION_VALUE_RESOLUTION_HIGH
                        : PICOCastOptionValueEnum.OPTION_VALUE_RESOLUTION_MIDDLE);
                var fmt = new PicoCastMediaFormat { bitrate = bitrateKbps };
                return PXR_Enterprise.SetPicoCastMediaFormat(fmt);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PicoArena][Cast] SetPicoCastMediaFormat({bitrateKbps}kbps) skipped: {ex.Message}");
                return -1;
            }
        }

        private void MaybeApplyEnterpriseBitrateTier()
        {
            if (currentDemandLevel <= 0)
                return;
            int desiredTier = currentDemandLevel >= 2 ? 2 : 1;
            if (desiredTier == appliedCastQualityTier)
                return;
            float now = Time.unscaledTime;
            if (now < nextCastBitrateAdjustAt)
                return;
            nextCastBitrateAdjustAt = now + 2.0f;
            appliedCastQualityTier = desiredTier;
            int kbps = desiredTier >= 2 ? EnterpriseSingleBitrateKbps : EnterpriseWallBitrateKbps;
            int ret = ApplyEnterpriseBitrateKbps(kbps, highRes: desiredTier >= 2);
            Debug.Log($"[PicoArena][Cast] Adjusted PICO Enterprise H.264 tier={desiredTier} ({kbps} kbps) ret={ret}");
        }

        private void ScheduleCastRetry(string reason)
        {
            castRetryCount++;
            if (castRetryCount > 5)
            {
                Debug.LogWarning($"[PicoArena][Cast] PICOCast unavailable after retries ({reason}); keeping software FPV fallback.");
                castState = PicoCastState.Failed;
                return;
            }
            float delay = 2.0f * castRetryCount;
            Debug.LogWarning($"[PicoArena][Cast] Retry {castRetryCount}/5 in {delay:0.0}s ({reason})");
            castState = PicoCastState.Idle;
            nextCastRetryAt = Time.unscaledTime + delay;
        }

        private void OnApplicationPause(bool paused)
        {
            if (destroyed)
                return;
            if (!paused && enterpriseBound && castState == PicoCastState.Ready)
            {
                // Re-query URLs on resume in case Wi-Fi IP or PICOCast session refreshed
                string noConfirm = SafeGetCastUrl(PICOCastUrlTypeEnum.NO_CONFIRM_URL);
                string rtmp = SafeGetCastUrl(PICOCastUrlTypeEnum.RTMP_URL);
                if (!string.IsNullOrEmpty(noConfirm))
                    castNoConfirmUrl = noConfirm;
                if (!string.IsNullOrEmpty(rtmp))
                    castRtmpUrl = rtmp;
                lastRegisteredCastKey = "";
                nextCastHeartbeatAt = 0f;
            }
        }
#endif

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s))
                return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private void OnReadbackComplete(AsyncGPUReadbackRequest req)
        {
            readbackInFlight = false;
            if (destroyed || req.hasError || !req.done)
            {
                if (req.hasError || !req.done)
                    readbackErrors++;
                return;
            }

            NativeArray<byte> src = req.GetData<byte>();
            if (!src.IsCreated || src.Length < ByteCount)
                return;

            // Unity's Camera.Render() to an offscreen RenderTexture + AsyncGPUReadback already
            // returns bottom-up rows matching ImageConversion.EncodeArrayToJPG on Vulkan & OpenGL.
            NativeArray<byte>.Copy(src, 0, rgbaBuf, 0, ByteCount);

            byte[] jpg = ImageConversion.EncodeArrayToJPG(
                rgbaBuf, GraphicsFormat.R8G8B8A8_UNorm, Width, Height, Stride, JpegQuality);
            if (jpg != null && jpg.Length > MaxJpegBytes)
            {
                jpg = ImageConversion.EncodeArrayToJPG(
                    rgbaBuf, GraphicsFormat.R8G8B8A8_UNorm, Width, Height, Stride, FallbackJpegQuality);
            }
            EnqueueUpload(jpg);
        }

        private void EnqueueUpload(byte[] jpg)
        {
            if (destroyed || uploadInFlight || string.IsNullOrEmpty(uploadUrl))
                return;
            if (jpg == null || jpg.Length < 4 || jpg[0] != 0xFF || jpg[1] != 0xD8)
                return;

            string targetUrl = uploadUrl;
            CancellationToken token = cts != null ? cts.Token : CancellationToken.None;
            HttpClient client = httpClient;
            if (client == null || token.IsCancellationRequested)
                return;

            uploadInFlight = true;
            Task.Run(async () =>
            {
                try
                {
                    using (var content = new ByteArrayContent(jpg))
                    {
                        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                        using (HttpResponseMessage resp = await client.PostAsync(targetUrl, content, token).ConfigureAwait(false))
                        {
                            if (!resp.IsSuccessStatusCode)
                                uploadFailCount++;
                            else
                            {
                                uploadFailCount = 0;
                                uploadSuccessCount++;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    uploadFailCount++;
                    if (uploadFailCount == 1 || uploadFailCount % 25 == 0)
                        Debug.LogWarning($"[PicoArena][FPV] Upload failed ({uploadFailCount}) to {targetUrl}: {ex.Message}");
                }
                finally
                {
                    uploadInFlight = false;
                }
            }, token);
        }

        private void OnDestroy()
        {
            destroyed = true;
            captureEnabled = false;

#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                if (enterpriseAcquired)
                {
                    enterpriseAcquired = false;
                    PicoEnterpriseBridge.Release(enterpriseBoundHandler);
                }
            }
            catch
            {
            }
#endif

            try { cts?.Cancel(); } catch { }
            try { cts?.Dispose(); } catch { }
            try { httpClient?.Dispose(); } catch { }
            cts = null;
            httpClient = null;

            if (fpvCam)
            {
                fpvCam.targetTexture = null;
                Destroy(fpvCam.gameObject);
                fpvCam = null;
            }
            if (fpvRt)
            {
                fpvRt.Release();
                Destroy(fpvRt);
                fpvRt = null;
            }
            if (fallbackTex)
            {
                Destroy(fallbackTex);
                fallbackTex = null;
            }
        }
    }
}
