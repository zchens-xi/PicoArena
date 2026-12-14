#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Threading;
using System.Threading.Tasks;
using Unity.XR.PXR;
using UnityEngine;
using UnityEngine.XR;

namespace PicoArena
{
    public sealed partial class ArenaProbe
    {
        [Serializable] private sealed class ManualRecord
        {
            public string uuid, sample;
            public Vector2 size;
            public Vector3[] corners;
        }

        private ManualRecord manualRecord;
        private ulong manualHandle;
        private int manualEpoch;
        private bool manualBusy, manualRecordRead, manualSaveNeeded, manualPermissionDenied;
        private float manualRetryAt;
        private string CourtRecordKey => "PicoArena.Court.v1." + currentRoomAnchor;

        private void ResetManualRuntime()
        {
            manualEpoch++;
            manualBusy = manualRecordRead = manualSaveNeeded = manualPermissionDenied = false;
            manualRecord = null;
            manualRetryAt = 0;
            if (manualHandle != 0) PXR_MixedReality.DestroyAnchor(manualHandle);
            manualHandle = 0;
            PauseManualInteraction();
        }

        private void ForgetManualRecord()
        {
            // A successful new survey can reuse the located physical anchor.
            manualEpoch++;
            manualBusy = manualSaveNeeded = false;
            manualRecordRead = true;
            if (PlayerPrefs.HasKey(CourtRecordKey))
            {
                PlayerPrefs.DeleteKey(CourtRecordKey);
                PlayerPrefs.Save();
            }
            if (manualHandle == 0) manualRecord = null;
        }

        private void RecheckManualAnchor()
        {
            if (savedManualAnchor != null && PlayerPrefs.HasKey("PicoArena.Court.v1." + savedManualAnchor))
            {
                if (IsManualRoomAlignment) InvalidateManualTrackingOrigin();
                else savedManualAnchor = null;
            }
        }

        private void UpdateManualStorage()
        {
            if (!Application.isFocused || lifetime == null || manualBusy || Time.unscaledTime < manualRetryAt)
                return;
            if (!manualRecordRead)
            {
                manualRecordRead = true;
                if (PlayerPrefs.HasKey(CourtRecordKey))
                {
                    try { manualRecord = JsonUtility.FromJson<ManualRecord>(PlayerPrefs.GetString(CourtRecordKey)); }
                    catch (ArgumentException) { manualRecord = null; }
                    if (manualRecord?.corners?.Length != 4 || !Guid.TryParse(manualRecord.uuid, out _) ||
                        !Guid.TryParseExact(manualRecord.sample, "N", out _) ||
                        !(manualRecord.size.x >= 2 && manualRecord.size.x <= 20 && manualRecord.size.y >= 3 && manualRecord.size.y <= 20))
                        manualRecord = null;
                }
            }
            bool restore = !SharedAnchorLocated && !manualFloorHeight.HasValue && manualRecord != null;
            if (SharedAnchorLocated && savedManualAnchor == currentRoomAnchor && manualRecord?.sample != savedManualSampleId)
                manualSaveNeeded = true;
            if (!manualSaveNeeded && !restore) return;
            if (!InputDevices.GetDeviceAtXRNode(XRNode.Head).TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked) return;
            if (manualPermissionDenied && !UnityEngine.Android.Permission.HasUserAuthorizedPermission("com.picovr.permission.SPATIAL_DATA"))
                return;
            int epoch = manualEpoch;
            manualBusy = true;
            manualRetryAt = Time.unscaledTime + 2f;
            if (restore) SharedAnchorStatus = "正在识别已保存的场地 · 看向四周，短按 A 可重新测量";
            Action<string> denied = _ => {
                if (!this || epoch != manualEpoch) return;
                manualBusy = false;
                manualPermissionDenied = true;
                SharedAnchorStatus = "空间数据权限未开启 · 本次可手动标定，跨启动恢复需授权";
            };
            PXR_PermissionRequest.RequestUserPermissionMR(denied, _ => {
                if (this && epoch == manualEpoch) SyncManualAnchor(epoch, restore, lifetime.Token);
            }, denied);
        }

        private async void SyncManualAnchor(int epoch, bool restore, CancellationToken token)
        {
            ulong acquired = 0;
            bool newAnchor = false, persisted = false;
            bool Current() => this && isActiveAndEnabled && epoch == manualEpoch && !token.IsCancellationRequested;
            try
            {
                if (!await StartAnchorProvider(token) || !Current()) return;
                Transform space = mainCam.transform.parent;
                Guid uuid = Guid.Empty;
                if (manualRecord != null) Guid.TryParse(manualRecord.uuid, out uuid);
                if (manualHandle == 0 && restore)
                {
                    var query = await PXR_MixedReality.QuerySpatialAnchorAsync(new[]{uuid}, token);
                    if (query.anchorHandleList != null)
                        foreach (ulong handle in query.anchorHandleList)
                        {
                            if (acquired == 0 && query.result == PxrResult.SUCCESS &&
                                PXR_MixedReality.GetAnchorUuid(handle, out var found) == PxrResult.SUCCESS && found == uuid)
                                acquired = handle;
                            else PXR_MixedReality.DestroyAnchor(handle);
                        }
                    if (!Current() || acquired == 0) return;
                }
                else if (manualHandle == 0)
                {
                    var anchor = await PXR_MixedReality.CreateSpatialAnchorAsync(
                        space.InverseTransformPoint(savedManualPose.position),
                        Quaternion.Inverse(space.rotation) * savedManualPose.rotation, token);
                    if (anchor.result != PxrResult.SUCCESS) return;
                    acquired = anchor.anchorHandle;
                    uuid = anchor.uuid;
                    newAnchor = true;
                    if (!Current() || acquired == 0 || uuid == Guid.Empty) return;
                    persisted = await PXR_MixedReality.PersistSpatialAnchorAsync(acquired, token) == PxrResult.SUCCESS;
                    if (!Current() || !persisted) return;
                }
                if (acquired != 0)
                {
                    manualHandle = acquired;
                    acquired = 0;
                    if (newAnchor) manualRecord = new ManualRecord { uuid = uuid.ToString() };
                }
                if (PXR_MixedReality.LocateAnchor(manualHandle, out Vector3 pos, out Quaternion rot) != PxrResult.SUCCESS) return;
                Vector3 origin = space.TransformPoint(pos);
                Quaternion basis = space.rotation * rot;
                if (restore)
                {
                    var points = new Vector3[4];
                    for (int i = 0; i < 4; i++) points[i] = origin + basis * manualRecord.corners[i];
                    if (!ArenaSpace.TryFitCourt(points, out var fitted, out _)) return;
                    points.CopyTo(savedManualPoints, 0);
                    savedManualAnchor = currentRoomAnchor;
                    savedManualPose = fitted;
                    savedManualSize = manualRecord.size;
                    savedManualSampleId = manualRecord.sample;
                    RestoreManualCourt();
                    SharedAnchorStatus = "已在当前空间找回四角 · 右手握键拖角，短按 A 重测";
                    NotifyDomainAligned();
                }
                else
                {
                    var record = new ManualRecord { uuid = uuid.ToString(), sample = savedManualSampleId,
                        size = savedManualSize, corners = new Vector3[4] };
                    for (int i = 0; i < 4; i++) record.corners[i] = Quaternion.Inverse(basis) * (savedManualPoints[i] - origin);
                    PlayerPrefs.SetString(CourtRecordKey, JsonUtility.ToJson(record));
                    PlayerPrefs.Save();
                    manualRecord = record;
                    manualSaveNeeded = false;
                    SharedAnchorStatus = "四角已保存到此空间 · 右手握键拖角，短按 A 重测";
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Debug.LogWarning("[PicoArena] Local court anchor: " + ex.Message); }
            finally
            {
                if (acquired != 0)
                {
                    try { if (newAnchor && persisted) await PXR_MixedReality.UnPersistSpatialAnchorAsync(acquired); }
                    finally { PXR_MixedReality.DestroyAnchor(acquired); }
                }
                if (Current())
                {
                    manualBusy = false;
                    if (!restore && manualSaveNeeded)
                        SharedAnchorStatus = "四角本次可用 · 本机锚点尚未保存，正在重试";
                }
            }
        }
    }
}
#endif
