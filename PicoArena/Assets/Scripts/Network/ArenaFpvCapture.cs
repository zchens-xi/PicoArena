using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace PicoArena
{
    internal sealed class ArenaFpvCapture : MonoBehaviour
    {
        internal const int Width = 384;
        internal const int Height = 216;
        private const int JpegQuality = 68;
        private const int Stride = Width * 4;
        private const int ByteCount = Width * Height * 4;

        private Camera sourceCam;
        private Camera fpvCam;
        private RenderTexture fpvRt;
        private Texture2D fallbackTex;
        private byte[] rgbaBuf;

        private HttpClient httpClient;
        private CancellationTokenSource cts;
        private string uploadUrl;
        private float intervalSec = 0.20f;
        private float nextCaptureAt;
        private bool readbackInFlight;
        private volatile bool uploadInFlight;
        private bool destroyed;
        private bool captureEnabled;

        internal void Configure(Camera srcCamera, string serverIp, int httpPort, string clientId, bool active, bool highRate)
        {
            sourceCam = srcCamera;
            intervalSec = highRate ? 0.085f : 0.20f;
            bool hasTarget = !string.IsNullOrEmpty(serverIp) && httpPort > 0 && !string.IsNullOrEmpty(clientId);
            uploadUrl = hasTarget ? $"http://{serverIp}:{httpPort}/api/fpv/{clientId}" : null;
            captureEnabled = active && hasTarget && sourceCam != null;
            if (!captureEnabled)
                nextCaptureAt = Time.unscaledTime + 0.05f;
        }

        private void Awake()
        {
            cts = new CancellationTokenSource();
            httpClient = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1500) };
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
        }

        private void LateUpdate()
        {
            if (destroyed || !captureEnabled || !sourceCam || !fpvCam || !fpvRt)
                return;
            if (string.IsNullOrEmpty(uploadUrl))
                return;

            float now = Time.unscaledTime;
            if (now < nextCaptureAt)
                return;
            if (readbackInFlight || uploadInFlight)
                return;

            nextCaptureAt = now + intervalSec;
            CaptureAndUpload();
        }

        private void CaptureAndUpload()
        {
            fpvCam.transform.SetPositionAndRotation(sourceCam.transform.position, sourceCam.transform.rotation);
            fpvCam.cullingMask = sourceCam.cullingMask;
            fpvCam.nearClipPlane = sourceCam.nearClipPlane;
            fpvCam.farClipPlane = Mathf.Max(sourceCam.farClipPlane, 120f);

            if (SystemInfo.supportsAsyncGPUReadback)
            {
                readbackInFlight = true;
                fpvCam.Render();
                AsyncGPUReadback.Request(fpvRt, 0, TextureFormat.RGBA32, OnReadbackComplete);
            }
            else
            {
                fpvCam.Render();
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

        private void OnReadbackComplete(AsyncGPUReadbackRequest req)
        {
            readbackInFlight = false;
            if (destroyed || req.hasError || !req.done)
                return;

            NativeArray<byte> src = req.GetData<byte>();
            if (!src.IsCreated || src.Length < ByteCount)
                return;

            if (SystemInfo.graphicsUVStartsAtTop)
            {
                // Flip top-down Vulkan/D3D GPU buffer into bottom-up order expected by EncodeArrayToJPG
                for (int y = 0; y < Height; y++)
                {
                    int srcOffset = y * Stride;
                    int dstOffset = (Height - 1 - y) * Stride;
                    NativeArray<byte>.Copy(src, srcOffset, rgbaBuf, dstOffset, Stride);
                }
            }
            else
            {
                NativeArray<byte>.Copy(src, 0, rgbaBuf, 0, ByteCount);
            }

            byte[] jpg = ImageConversion.EncodeArrayToJPG(
                rgbaBuf, GraphicsFormat.R8G8B8A8_UNorm, Width, Height, Stride, JpegQuality);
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
                        using (await client.PostAsync(targetUrl, content, token).ConfigureAwait(false))
                        {
                        }
                    }
                }
                catch
                {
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
