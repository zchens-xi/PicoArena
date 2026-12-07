#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Unity.XR.PXR;
using Unity.XR.PICO.TOBSupport;
using UnityEngine;
using UnityEngine.XR;
using Pose = UnityEngine.Pose;

namespace PicoArena
{
    internal sealed class ArenaRoomScan : MonoBehaviour
    {
        // Use the native 4:3 frame size in the SDK camera sample, then decimate for LAN upload.
        private const int NativeWidth = 2048;
        private const int NativeHeight = 1536;
        private const int Width = NativeWidth / 2;
        private const int Height = NativeHeight / 2;
        private const int FrameLimit = 36;

        [Serializable]
        private sealed class Request
        {
            public string clientId;
            public string token;
            public string image;
            public float[] position;
            public float[] rotation;
            public float[] intrinsics;
            public float[] meshPoints;
            public float[] meshViews;
        }

        [Serializable]
        private sealed class Response
        {
            public bool ok;
            public string token;
            public string error;
            public int frames;
            public int points;
            public bool building;
        }

        private readonly object frameLock = new object();
        private readonly HttpClient httpClient = new HttpClient {Timeout = TimeSpan.FromSeconds(8)};
        private byte[] raw;
        private byte[] pixels;
        private GCHandle pinned;
        private Texture2D texture;
        private Pose capturePose;
        private ulong capturedAt;
        private ulong nextFrameAt;
        private bool running;
        private bool finishRequested;
        private bool captureFrames;
        private bool cameraRequested;
        private int opened;
        private int frames;
        private Response response;
        private string activeToken;
        private string endpoint;
        private string clientId;

        internal void Toggle(string baseUrl, string localId, Transform head, Transform arena,
            Func<bool> valid, Action<string> report)
        {
            if (running)
            {
                finishRequested = true;
                return;
            }

            running = true;
            StartCoroutine(Scan(baseUrl, localId, head, arena, valid, report));
        }

        private IEnumerator Scan(string baseUrl, string localId, Transform head, Transform arena,
            Func<bool> valid, Action<string> report)
        {
            endpoint = baseUrl;
            clientId = localId;
            finishRequested = false;
            frames = 0;
            try
            {
                yield return Post("start", new Request {clientId = clientId});
                if (!response.ok)
                {
                    report(response.error);
                    yield break;
                }
                activeToken = response.token;
                if (!SupportsRgbCapture())
                {
                    yield return ScanSpatialMesh(head, arena, valid, report);
                    yield break;
                }
                report("正在请求 PICO 扫场相机…");
                if (!OpenCamera(report))
                    yield break;

                float timeout = Time.realtimeSinceStartup + 25f;
                while (Volatile.Read(ref opened) == 0 && Time.realtimeSinceStartup < timeout && valid())
                    yield return null;
                if (Volatile.Read(ref opened) != 1 || !valid())
                {
                    report("扫场相机未打开，请确认 PICO 4 Ultra 企业版支持并允许相机权限。");
                    yield break;
                }
                if (!StartFrames(out RGBCameraParamsNew parameters, report))
                    yield break;

                Transform trackingSpace = head.parent;
                Pose scanOrigin = new Pose(arena.position, arena.rotation);
                Pose cameraInHead = ToUnityPose(new Pose(parameters.l_pos, parameters.l_rot));
                var intrinsics = new[]
                {
                    (float)(parameters.fx / 2), (float)(parameters.fy / 2),
                    (float)((parameters.cx - .5) / 2), (float)((parameters.cy - .5) / 2),
                };
                Vector3 lastCenter = Vector3.zero;
                Quaternion lastRotation = Quaternion.identity;
                ulong consumed = 0;
                float end = Time.realtimeSinceStartup + 105f;
                report("请平稳走动，扫到场边摄像机也能看见的墙角和门框。完成后再按扫场按钮。");

                while (valid() && Time.realtimeSinceStartup < end)
                {
                    if (Vector3.Distance(arena.position, scanOrigin.position) > .05f ||
                        Quaternion.Angle(arena.rotation, scanOrigin.rotation) > 3f)
                    {
                        report("扫场中场地原点改变，请稳定定位后重新扫场。");
                        yield break;
                    }
                    if (finishRequested || frames >= FrameLimit)
                    {
                        finishRequested = false;
                        var finish = new Request {clientId = clientId, token = activeToken};
                        yield return Post("finish", finish);
                        if (response.building)
                        {
                            report("正在生成场地 3D 点云…");
                            float mapDeadline = Time.realtimeSinceStartup + 45f;
                            while (response.building && valid() && Time.realtimeSinceStartup < mapDeadline)
                            {
                                yield return new WaitForSecondsRealtime(1f);
                                yield return Post("finish", finish);
                            }
                        }
                        if (response.ok && response.points > 0)
                        {
                            activeToken = null;
                            report($"建图完成 · {response.points} 个 3D 特征点。可在导播台查看扫场地图。");
                            yield break;
                        }
                        if (response.building)
                        {
                            report("场地仍在建图，请在导播台查看进度。");
                            yield break;
                        }
                        report(response.error ?? "未生成扫场地图，请重试。");
                    }

                    if (ReadPose(head, trackingSpace, arena, cameraInHead, ref consumed, out Pose camera) &&
                        (frames == 0 || Vector3.Distance(lastCenter, camera.position) >= .16f ||
                         Quaternion.Angle(lastRotation, camera.rotation) >= 13f))
                    {
                        byte[] jpeg;
                        lock (frameLock)
                        {
                            if (capturedAt != consumed)
                            {
                                // A newer image arrived after the pose was read. Retry as a matched pair.
                                continue;
                            }
                            texture.LoadRawTextureData(pixels);
                            jpeg = texture.EncodeToJPG(77);
                        }

                        var q = camera.rotation;
                        var p = camera.position;
                        yield return Post("frame", new Request
                        {
                            clientId = clientId, token = activeToken, intrinsics = intrinsics,
                            position = new[] {p.x, p.y, p.z}, rotation = new[] {q.x, q.y, q.z, q.w},
                            image = Convert.ToBase64String(jpeg),
                        });
                        if (response.ok)
                        {
                            frames = response.frames;
                            lastCenter = p;
                            lastRotation = q;
                            report($"扫场已采集 {frames} 帧 · 多走几个站位，再按扫场按钮结束。");
                        }
                        else
                        {
                            report(response.error);
                        }
                    }
                    yield return null;
                }
                report(frames == 0
                    ? "没有收到与场地坐标一致的相机帧，请确认头显追踪和相机权限。"
                    : "扫场已中止，请在房间等待时重新开始并在完成后按结束。");
            }
            finally
            {
                CloseCamera();
                running = false;
            }
        }

        private static bool SupportsRgbCapture()
        {
            using (var build = new AndroidJavaClass("android.os.Build"))
            {
                // The capture service can crash inside the old firmware even after Android grants CAMERA.
                return Version.TryParse(build.GetStatic<string>("DISPLAY"), out Version version)
                    && version >= new Version(5, 15, 0);
            }
        }

        private IEnumerator ScanSpatialMesh(Transform head, Transform arena, Func<bool> valid, Action<string> report)
        {
            int permission = 0;
            PXR_PermissionRequest.RequestUserPermissionMR(
                _ => Volatile.Write(ref permission, -1), _ => Volatile.Write(ref permission, 1),
                _ => Volatile.Write(ref permission, -1));
            float permissionDeadline = Time.realtimeSinceStartup + 25f;
            while (Volatile.Read(ref permission) == 0 && valid() && Time.realtimeSinceStartup < permissionDeadline)
                yield return null;
            if (Volatile.Read(ref permission) != 1 || !valid())
            {
                report("请允许 PICO 读取空间数据后重新开始扫场。");
                yield break;
            }

            var subsystems = new List<XRMeshSubsystem>();
            SubsystemManager.GetSubsystems(subsystems);
            if (subsystems.Count == 0)
            {
                report("头显当前未提供 PICO 空间网格，请检查系统版本和空间感知设置。");
                yield break;
            }
            XRMeshSubsystem subsystem = subsystems[0];
            bool wasRunning = subsystem.running;
            var chunks = new Dictionary<Guid, PxrSpatialMeshInfo>();
            var views = new List<float>();
            Transform tracking = head.parent;
            Pose origin = new Pose(arena.position, arena.rotation);
            void MeshUpdated(List<PxrSpatialMeshInfo> updates)
            {
                foreach (var update in updates)
                {
                    if (update.state == MeshChangeState.Removed)
                        chunks.Remove(update.uuid);
                    else if (update.vertices != null && update.vertices.Length > 0)
                        chunks[update.uuid] = update;
                }
            }
            PXR_Manager.SpatialMeshDataUpdated += MeshUpdated;
            try
            {
                if (!wasRunning)
                    subsystem.Start();
                report("空间网格扫场已启动。请缓慢看向房间四周，再按扫场按钮结束。");
                float deadline = Time.realtimeSinceStartup + 105f;
                Vector3 lastPosition = Vector3.zero;
                while (valid() && Time.realtimeSinceStartup < deadline)
                {
                    if (Vector3.Distance(origin.position, arena.position) > .05f ||
                        Quaternion.Angle(origin.rotation, arena.rotation) > 3f)
                    {
                        report("场地原点改变，请稳定定位后重新扫场。");
                        yield break;
                    }
                    Vector3 position = arena.InverseTransformPoint(head.position);
                    if (views.Count == 0 || (views.Count < 240 && Vector3.Distance(lastPosition, position) > .20f))
                    {
                        AppendCoordinates(views, position);
                        lastPosition = position;
                    }
                    if (finishRequested)
                    {
                        finishRequested = false;
                        var points = MeshPoints(chunks.Values, tracking, arena);
                        if (points.Count >= 96)
                        {
                            yield return Post("mesh", new Request
                            {
                                clientId = clientId, token = activeToken,
                                meshPoints = points.ToArray(), meshViews = views.ToArray(),
                            });
                            if (response.ok)
                            {
                                activeToken = null;
                                report($"建图完成 · {response.points} 个空间网格点。可在导播台查看扫场地图。");
                                yield break;
                            }
                            report(response.error);
                        }
                        else
                            report("还没有足够的空间网格点，请缓慢扫过房间四周再结束。");
                    }
                    yield return null;
                }
                report("扫场已结束，请在等待室重新开始。");
            }
            finally
            {
                PXR_Manager.SpatialMeshDataUpdated -= MeshUpdated;
                if (!wasRunning && subsystem.running)
                    subsystem.Stop();
            }
        }

        private static List<float> MeshPoints(IEnumerable<PxrSpatialMeshInfo> chunks, Transform tracking, Transform arena)
        {
            const int maxPoints = 6000;
            var cells = new HashSet<Vector3Int>();
            var points = new List<float>();
            foreach (var chunk in chunks)
            {
                int step = Mathf.Max(1, chunk.vertices.Length / 1400);
                for (int i = 0; i < chunk.vertices.Length; i += step)
                {
                    Vector3 local = chunk.position + chunk.rotation * chunk.vertices[i];
                    Vector3 point = arena.InverseTransformPoint(tracking.TransformPoint(local));
                    if (cells.Add(Vector3Int.RoundToInt(point / .08f)))
                        AppendCoordinates(points, point);
                    if (cells.Count == maxPoints)
                        return points;
                }
            }
            return points;
        }

        private static void AppendCoordinates(List<float> points, Vector3 p)
        {
            points.Add(p.x);
            points.Add(p.y);
            points.Add(p.z);
        }

        private bool OpenCamera(Action<string> report)
        {
            try
            {
                Volatile.Write(ref opened, 0);
                // The SDK defaults to tracking-local poses. Its global-pose setter also changes passthrough state.
                PXR_Enterprise.Configurefor4U(new Dictionary<string, string>
                {
                    {PXRCapture.KEY_OUTPUT_CAMERA_RAW_DATA, PXRCapture.VALUE_FALSE},
                });
                cameraRequested = true;
                PXR_Enterprise.OpenCameraAsyncfor4U(ok => Volatile.Write(ref opened, ok ? 1 : -1),
                    new Dictionary<string, string>
                    {
                        {PXRCapture.KEY_EIS, PXRCapture.VALUE_FALSE},
                        {PXRCapture.KEY_MCTF, PXRCapture.VALUE_FALSE},
                        {PXRCapture.KEY_MFNR, PXRCapture.VALUE_FALSE},
                    });
                return true;
            }
            catch (Exception ex)
            {
                report("PICO 扫场相机不可用：" + ex.Message);
                return false;
            }
        }

        private bool StartFrames(out RGBCameraParamsNew parameters, Action<string> report)
        {
            parameters = default;
            try
            {
                parameters = PXR_Enterprise.GetCameraParametersNewfor4U(NativeWidth, NativeHeight);
                if (!(parameters.fx > 0 && parameters.fy > 0))
                {
                    report("无法读取 PICO 相机标定参数。");
                    return false;
                }

                raw = new byte[NativeWidth * NativeHeight * 4];
                pixels = new byte[Width * Height * 4];
                texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
                pinned = GCHandle.Alloc(raw, GCHandleType.Pinned);
                IntPtr address = pinned.AddrOfPinnedObject();
                lock (frameLock)
                {
                    capturedAt = nextFrameAt = 0;
                    captureFrames = true;
                }
                PXR_Enterprise.SetCameraFrameBufferfor4U(NativeWidth, NativeHeight, ref address, OnFrame);
                if (PXR_Enterprise.StartGetImageDatafor4U(PXRCaptureRenderMode.PXRCapture_RenderMode_LEFT, NativeWidth, NativeHeight))
                    return true;

                report("PICO 左目 RGB 采集未启动。");
                return false;
            }
            catch (Exception ex)
            {
                report("PICO RGB 数据不可用：" + ex.Message);
                return false;
            }
        }

        private void OnFrame(Frame frame)
        {
            lock (frameLock)
            {
                if (!captureFrames || frame.status != 1 || frame.timestamp < nextFrameAt || frame.timestamp == 0
                    || frame.width != NativeWidth || frame.height != NativeHeight || frame.datasize != raw.Length)
                    return;

                for (int y = 0; y < Height; y++)
                {
                    int input = (2 * y) * NativeWidth * 4;
                    int output = (Height - 1 - y) * Width * 4;
                    for (int x = 0; x < Width; x++)
                    {
                        int source = input + x * 8;
                        int target = output + x * 4;
                        pixels[target] = raw[source];
                        pixels[target + 1] = raw[source + 1];
                        pixels[target + 2] = raw[source + 2];
                        pixels[target + 3] = 255;
                    }
                }
                capturePose = frame.pose;
                capturedAt = frame.timestamp;
                nextFrameAt = frame.timestamp + 650_000_000UL;
            }
        }

        private bool ReadPose(Transform head, Transform trackingSpace, Transform arena, Pose cameraInHead,
            ref ulong consumed, out Pose pose)
        {
            Pose rawHead;
            lock (frameLock)
            {
                pose = default;
                if (capturedAt == 0 || capturedAt == consumed)
                    return false;
                consumed = capturedAt;
                rawHead = capturePose;
            }

            var tracked = ToUnityPose(rawHead);
            Vector3 worldHead = trackingSpace.TransformPoint(tracked.position);
            Quaternion worldRotation = trackingSpace.rotation * tracked.rotation;
            // Reject stale frames and tracking coordinates that do not agree with the game camera.
            if (Vector3.Distance(worldHead, head.position) > .28f || Quaternion.Angle(worldRotation, head.rotation) > 24f)
                return false;
            pose = new Pose(arena.InverseTransformPoint(worldHead + worldRotation * cameraInHead.position),
                Quaternion.Inverse(arena.rotation) * worldRotation * cameraInHead.rotation);
            return true;
        }

        private static Pose ToUnityPose(Pose pose)
        {
            Vector3 p = pose.position;
            Quaternion q = pose.rotation;
            return new Pose(new Vector3(p.x, p.y, -p.z), new Quaternion(-q.x, -q.y, q.z, q.w));
        }

        private IEnumerator Post(string action, Request body)
        {
            Task<string> download = Send(endpoint + "/" + action, JsonUtility.ToJson(body));
            while (!download.IsCompleted)
                yield return null;
            response = null;
            if (download.Status == TaskStatus.RanToCompletion)
            {
                try { response = JsonUtility.FromJson<Response>(download.Result); }
                catch (ArgumentException) { }
            }
            else if (download.IsFaulted)
                Debug.LogWarning($"[PicoArena][RoomScan] {download.Exception.GetBaseException().Message}");
            if (response == null || (!response.ok && string.IsNullOrEmpty(response.error)))
                response = new Response {error = "扫场服务未响应，请检查导播台服务和局域网。"};
        }

        private async Task<string> Send(string url, string json)
        {
            using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
            using (var result = await httpClient.PostAsync(url, content).ConfigureAwait(false))
                return await result.Content.ReadAsStringAsync().ConfigureAwait(false);
        }

        private void CloseCamera()
        {
            lock (frameLock)
                captureFrames = false;
            if (cameraRequested)
            {
                cameraRequested = false;
                try { PXR_Enterprise.CloseCamerafor4U(); }
                catch (Exception ex) { Debug.LogWarning($"[PicoArena][RoomScan] {ex.Message}"); }
            }
            if (pinned.IsAllocated)
                pinned.Free();
            if (texture)
                Destroy(texture);
            texture = null;
            raw = pixels = null;
            activeToken = null;
        }

        private void OnDestroy()
        {
            CloseCamera();
            httpClient.Dispose();
        }
    }
}
#endif
