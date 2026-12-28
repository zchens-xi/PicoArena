#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Threading;
using Unity.XR.PXR;
using UnityEngine;
using UnityEngine.XR;
using Pose = UnityEngine.Pose;

namespace PicoArena
{
    public sealed partial class ArenaProbe
    {
        private const string SpatialPermission = "com.picovr.permission.SPATIAL_DATA";
        private readonly CourtPoseStability manualStability = new CourtPoseStability();
        private readonly Vector3[] recoveredPoints = new Vector3[4];
        private ManualRecord manualRecord;
        private ulong manualHandle;
        private int manualEpoch;
        private bool manualBusy, manualRecordRead, manualSaveNeeded, manualPermissionAsked;
        private bool manualPaused, manualRemoved, manualTracking, usingBoundary;
        private float manualRetryAt, manualStarted, manualCheckAt, manualBusySince, manualHandleSince;
        private const float HeadsetPresencePollInterval = .25f;
        private float nextHeadsetPresencePoll;
        private bool? headsetPresence;
        private bool psensorInitialized;
        private string CourtRecordKey => "PicoArena.Court.v1." + currentRoomAnchor;

        internal bool? HeadsetPresence => headsetPresence;

        private void ReleaseManualHandle()
        {
            if (manualHandle != 0) PXR_MixedReality.DestroyAnchor(manualHandle);
            manualHandle = 0;
        }

        private void ResetManualRuntime()
        {
            manualEpoch++;
            manualBusy = manualRecordRead = manualSaveNeeded = manualTracking = usingBoundary = false;
            manualRecord = null;
            manualRetryAt = manualCheckAt = 0;
            manualStability.Reset();
            ReleaseManualHandle();
            PauseManualInteraction();
        }

        private void BeginManualSurvey()
        {
            // Keep the previous complete survey on disk until all four new points fit.
            ResetManualRuntime();
            manualRecordRead = true;
            savedManualAnchor = null;
            ResetManualCapture();
            SharedAnchorLocated = false;
        }

        private void ManualPresenceChanged(bool worn)
        {
            if (manualRemoved == !worn) return;
            manualRemoved = !worn;
            if (!worn) SuspendManualTracking();
        }

        private void PollHeadsetPresence()
        {
            float now = Time.unscaledTime;
            if (now < nextHeadsetPresencePoll)
                return;
            nextHeadsetPresencePoll = now + HeadsetPresencePollInterval;

            // SDK 3.1.2 reports 1=wearing, 0=removed and -1=unavailable on the
            // current PICO path. Keep CommonUsages as the compatibility fallback.
            int state = PXR_Plugin.Sensor.UPxr_GetPSensorState();
            bool? worn = state == 1 ? true : state == 0 ? false : (bool?)null;
            if (!worn.HasValue)
            {
                var head = InputDevices.GetDeviceAtXRNode(XRNode.Head);
                if (head.TryGetFeatureValue(CommonUsages.userPresence, out bool fallback))
                    worn = fallback;
            }
            if (!worn.HasValue || headsetPresence == worn)
                return;
            headsetPresence = worn;
            ManualPresenceChanged(worn.Value);
        }

        private void ManualOriginChanged(XRInputSubsystem _) => SuspendManualTracking();

        private static Vector3[] CustomBoundary()
        {
            // Stationary circles follow the wearer and cannot identify a room.
            if (!PXR_Boundary.GetConfigured() || PXR_Boundary.GetGeometry(BoundaryType.PlayArea)?.Length != 4)
                return null;
            var points = PXR_Boundary.GetGeometry(BoundaryType.OuterBoundary);
            if (points == null || points.Length < 3 || points.Length > 512) return null;
            if ((points[0] - points[points.Length - 1]).sqrMagnitude < .000001f)
                Array.Resize(ref points, points.Length - 1);
            return points;
        }

        private void WriteManualRecord()
        {
            PlayerPrefs.SetString(CourtRecordKey, JsonUtility.ToJson(manualRecord));
            PlayerPrefs.Save();
        }

        private void StoreSurvey()
        {
            Transform space = mainCam.transform.parent;
            var boundary = CustomBoundary();
            var next = new ManualRecord { sample = savedManualSampleId, size = savedManualSize };
            if (CourtRecovery.TryMatchBoundary(boundary, boundary, out _))
            {
                next.boundary = boundary;
                next.boundaryCorners = Array.ConvertAll(savedManualPoints, space.InverseTransformPoint);
            }
            // Retain a live anchor for corner edits, but never copy a UUID from an unlocated record.
            if (manualHandle != 0 && manualRecord != null) next.uuid = manualRecord.uuid;
            manualRecord = next;
            manualRecordRead = manualSaveNeeded = true;
            manualRetryAt = manualCheckAt = 0;
            usingBoundary = false;
            // Commit the independent reference before any asynchronous SDK calls.
            if (next.HasBoundary) WriteManualRecord();
            else
            {
                PlayerPrefs.DeleteKey(CourtRecordKey);
                PlayerPrefs.Save();
            }
            SharedAnchorStatus = next.HasBoundary ? "四角已随边界保存 · 正在保存空间锚点" : "四角已采集 · 正在保存空间锚点";
            UpdateManualStorage();
        }

        private void ReadManualRecord()
        {
            manualRecordRead = true;
            if (!PlayerPrefs.HasKey(CourtRecordKey)) return;
            try { manualRecord = JsonUtility.FromJson<ManualRecord>(PlayerPrefs.GetString(CourtRecordKey)); }
            catch (ArgumentException) { manualRecord = null; }
            if (manualRecord?.Valid != true) manualRecord = null;
            else SharedAnchorStatus = "正在找回场地 · 看向四周，短按 A 可重测";
        }

        private bool ManualHeadTracked()
        {
            if (manualPaused || manualRemoved || !Application.isFocused || !mainCam || !mainCam.transform.parent)
                return false;
            var head = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            return head.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && tracked &&
                (headsetPresence ?? (!head.TryGetFeatureValue(CommonUsages.userPresence, out bool worn) || worn));
        }

        private void UpdateManualStorage()
        {
            float now = Time.unscaledTime;
            if (lifetime == null || !ManualHeadTracked())
            {
                if (manualTracking) SuspendManualTracking();
                return;
            }
            if (!manualTracking)
            {
                manualTracking = true;
                manualStarted = now;
                Debug.Log($"[PicoArena] Court tracking started: {PXR_Plugin.System.ProductName}, legacy={PXR_Plugin.MixedReality.UPxr_UseMRLegacyApi()}");
            }
            // Once confirmed, even an unavailable or moved SDK anchor must not
            // replace the live court. Pending saves still run for future launches.
            if (HasSessionCourt && !manualSaveNeeded) return;
            if (HasManualDraft) return;
            if (!manualRecordRead) ReadManualRecord();
            // Avoid a JNI permission call on every render frame.
            if (now < manualCheckAt) return;
            manualCheckAt = now + (manualSaveNeeded ? .5f : .2f);
            // Match PXR_MixedReality.StartSenseDataProvider. PICO 4 uses AnchorEntity,
            // and its OS may not even define the newer provider's Android permission.
            bool authorized = PXR_Plugin.MixedReality.UPxr_UseMRLegacyApi() ||
                UnityEngine.Android.Permission.HasUserAuthorizedPermission(SpatialPermission);
            if (!authorized && !manualPermissionAsked)
            {
                // Request before the first floor sample: the permission dialog may suspend the app.
                manualPermissionAsked = true;
                PXR_PermissionRequest.RequestUserPermissionMR();
                return;
            }
            if (manualBusy && now - manualBusySince > 10f)
            {
                manualEpoch++;
                manualBusy = false;
                Debug.LogWarning("[PicoArena] Court anchor request timed out, retrying.");
            }
            if (manualSaveNeeded)
            {
                if (!authorized)
                    SharedAnchorStatus = manualRecord.HasBoundary ? "已随边界保存 · 空间数据权限未开启" :
                        "仅本次可用 · 请开启空间数据权限或设置自定义边界";
                else if (!manualBusy && now >= manualRetryAt)
                    SyncManualAnchor(manualEpoch, false, lifetime.Token);
                return;
            }
            if (manualRecord == null || now - manualStarted < .6f) return;
            bool canQuery = manualRecord.HasAnchor && authorized;
            if (canQuery && manualHandle == 0 && !manualBusy && now >= manualRetryAt)
                SyncManualAnchor(manualEpoch, true, lifetime.Token);

            // A handle can be returned long before it has a valid pose. Let a verified
            // perimeter recover the court even if every query returns an unlocatable handle.
            Pose fitted = default;
            bool anchorLocated = canQuery && TryReadFrame(false, out Pose frame) &&
                manualRecord.TryProject(frame, false, recoveredPoints, out fitted);
            bool boundary = !anchorLocated && manualRecord.HasBoundary &&
                (!canQuery || now - manualStarted >= 4f);
            if (!anchorLocated && manualHandle != 0 && now - manualHandleSince > 2f)
                ReleaseManualHandle();
            if (!anchorLocated && !(boundary && TryReadFrame(true, out Pose change) &&
                manualRecord.TryProject(change, true, recoveredPoints, out fitted)))
            {
                manualStability.Reset();
                if (now - manualStarted > 5f)
                    SharedAnchorStatus = "未找回原场地 · 请环顾四周，确认空间权限和原边界，短按 A 可重测";
                return;
            }
            if (usingBoundary != boundary) manualStability.Reset();
            usingBoundary = boundary;
            if (!manualStability.Accept(fitted, now)) return;
            recoveredPoints.CopyTo(savedManualPoints, 0);
            savedManualAnchor = currentRoomAnchor;
            savedManualPose = fitted;
            savedManualSize = manualRecord.size;
            savedManualSampleId = manualRecord.sample;
            RestoreManualCourt();
            SharedAnchorStatus = boundary ? "已按原边界找回四角 · 请核对地贴" : "已按空间锚点找回四角 · 请核对地贴";
            Debug.Log("[PicoArena] " + SharedAnchorStatus);
            NotifyDomainAligned();
        }

        private bool TryReadFrame(bool boundary, out Pose frame)
        {
            frame = default;
            Pose local;
            if (boundary)
            {
                if (!manualRecord.HasBoundary ||
                    !CourtRecovery.TryMatchBoundary(manualRecord.boundary, CustomBoundary(), out local)) return false;
            }
            else
            {
                if (manualHandle == 0 ||
                    PXR_MixedReality.LocateAnchor(manualHandle, out var pos, out var rot) != PxrResult.SUCCESS)
                    return false;
                local = new Pose(pos, rot);
            }
            Transform space = mainCam.transform.parent;
            frame = new Pose(space.TransformPoint(local.position), space.rotation * local.rotation);
            return true;
        }

        private async void SyncManualAnchor(int epoch, bool restore, CancellationToken token)
        {
            manualBusy = true;
            manualBusySince = Time.unscaledTime;
            manualRetryAt = manualBusySince + 2f;
            ulong acquired = 0;
            bool persisted = false;
            bool Current() => this && isActiveAndEnabled && epoch == manualEpoch && !token.IsCancellationRequested;
            try
            {
                if (!await StartAnchorProvider(token) || !Current()) return;
                Guid.TryParse(manualRecord.uuid, out Guid uuid);
                if (restore)
                {
                    var query = await PXR_MixedReality.QuerySpatialAnchorAsync(new[]{uuid}, token);
                    if (query.anchorHandleList != null)
                        foreach (ulong handle in query.anchorHandleList)
                        {
                            if (acquired == 0 && query.result == PxrResult.SUCCESS &&
                                PXR_MixedReality.GetAnchorUuid(handle, out var found) == PxrResult.SUCCESS && found == uuid)
                                acquired = handle;
                            else if (handle != manualHandle) PXR_MixedReality.DestroyAnchor(handle);
                        }
                    if (!Current() || acquired == 0) return;
                    Debug.Log("[PicoArena] Stored court UUID matched, waiting for a stable pose.");
                }
                else if (manualHandle == 0)
                {
                    Transform space = mainCam.transform.parent;
                    var anchor = await PXR_MixedReality.CreateSpatialAnchorAsync(
                        space.InverseTransformPoint(savedManualPose.position),
                        Quaternion.Inverse(space.rotation) * savedManualPose.rotation, token);
                    if (anchor.result != PxrResult.SUCCESS)
                    {
                        Debug.LogWarning("[PicoArena] Create court anchor: " + anchor.result);
                        return;
                    }
                    acquired = anchor.anchorHandle;
                    uuid = anchor.uuid;
                    if (!Current() || acquired == 0 || uuid == Guid.Empty) return;
                    var result = await PXR_MixedReality.PersistSpatialAnchorAsync(acquired, token);
                    persisted = result == PxrResult.SUCCESS;
                    if (!persisted) Debug.LogWarning("[PicoArena] Persist court anchor: " + result);
                    if (!Current() || !persisted) return;
                }
                if (acquired != 0)
                {
                    manualHandle = acquired;
                    manualHandleSince = Time.unscaledTime;
                    acquired = 0;
                }
                if (restore) return;
                manualRecord.uuid = uuid.ToString();
                if (!TryReadFrame(false, out Pose frame))
                {
                    if (Time.unscaledTime - manualHandleSince > 4f) ReleaseManualHandle();
                    return;
                }
                var inverse = Quaternion.Inverse(frame.rotation);
                manualRecord.corners = Array.ConvertAll(savedManualPoints, point => inverse * (point - frame.position));
                if (!manualRecord.TryProject(frame, false, recoveredPoints, out _)) return;
                WriteManualRecord();
                manualSaveNeeded = false;
                SharedAnchorStatus = "四角已保存到此空间 · 右手握键拖角，短按 A 重测";
                Debug.Log("[PicoArena] Court anchor persisted.");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Debug.LogWarning("[PicoArena] Local court anchor: " + ex.Message); }
            finally
            {
                if (acquired != 0 && acquired != manualHandle)
                {
                    try { if (persisted) await PXR_MixedReality.UnPersistSpatialAnchorAsync(acquired); }
                    finally { PXR_MixedReality.DestroyAnchor(acquired); }
                }
                if (Current())
                {
                    manualBusy = false;
                    if (!restore && manualSaveNeeded)
                        SharedAnchorStatus = manualRecord.HasBoundary ? "已随边界保存 · 正在重试空间锚点" :
                            "仅本次可用 · 空间锚点尚未保存，正在重试";
                }
            }
        }
    }
}
#endif
