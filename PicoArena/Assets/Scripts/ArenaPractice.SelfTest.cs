using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace PicoArena
{
    public sealed partial class ArenaPractice
    {
        private bool selfTestActive;
        private bool selfTestForceReady;
        private Vector3 selfTestHeadPosition;
        private Quaternion selfTestHeadRotation = Quaternion.identity;
        private int selfTestFailures;

        private static bool HasCommandLineFlag(string flag) =>
            System.Array.IndexOf(System.Environment.GetCommandLineArgs(), flag) >= 0;

        private void ApplySelfTestPose()
        {
            if (selfTestActive && view)
                view.transform.SetPositionAndRotation(selfTestHeadPosition, selfTestHeadRotation);
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void DisableSelfTestTrackedPoseDrivers()
        {
            if (!view)
                return;
            foreach (var behaviour in view.GetComponentsInParent<MonoBehaviour>(true))
                if (behaviour && behaviour.GetType().Name.Contains("TrackedPoseDriver"))
                    behaviour.enabled = false;
            foreach (var behaviour in view.GetComponents<MonoBehaviour>())
                if (behaviour && behaviour.GetType().Name.Contains("TrackedPoseDriver"))
                    behaviour.enabled = false;
        }

        private void SelfTestSetHeadPose(Vector3 position, float yaw)
        {
            selfTestHeadPosition = position;
            selfTestHeadRotation = Quaternion.Euler(0f, yaw, 0f);
            selfTestActive = true;
        }

        private void SelfTestSetControllerAim(Vector3 controllerWorld, Vector3 targetWorld)
        {
            Vector3 dir = targetWorld - controllerWorld;
            if (dir.sqrMagnitude < 1e-8f)
                dir = Vector3.forward;
            Transform space = view.transform.parent;
            probe.SelfTestControllerLocalPosition = space.InverseTransformPoint(controllerWorld);
            probe.SelfTestControllerLocalRotation =
                Quaternion.Inverse(space.rotation) * Quaternion.LookRotation(dir.normalized, Vector3.up);
        }

        private void SelfTestCheck(bool condition, string name, string detail = null)
        {
            if (condition)
            {
                Debug.Log($"[PicoArena][SelfTest] PASS {name}");
                return;
            }
            selfTestFailures++;
            Debug.LogError($"[PicoArena][SelfTest] FAIL {name}" + (string.IsNullOrEmpty(detail) ? "" : " :: " + detail));
        }

        private IEnumerator SelfTestPressA()
        {
            probe.SelfTestPrimaryDown = true;
            yield return null;
            yield return null;
            probe.SelfTestPrimaryDown = false;
            yield return null;
            yield return null;
        }

        private IEnumerator SelfTestPressB()
        {
            probe.SelfTestSecondaryDown = true;
            yield return null;
            yield return null;
            probe.SelfTestSecondaryDown = false;
            yield return null;
            yield return null;
        }

        private bool SelfTestMenuInFront(Transform menu, out string detail)
        {
            if (!menu || !view)
            {
                detail = "menu or view missing";
                return false;
            }
            Vector3 flatView = Vector3.ProjectOnPlane(view.transform.forward, Vector3.up);
            if (flatView.sqrMagnitude < 1e-6f)
            {
                detail = "view forward vertical";
                return false;
            }
            flatView.Normalize();
            Vector3 boardPoint = menu.TransformPoint(new Vector3(0f, 1.5f, ArenaSpace.MenuBoardDepth));
            Vector3 toBoard = boardPoint - view.transform.position;
            Vector3 flatTo = Vector3.ProjectOnPlane(toBoard, Vector3.up);
            float distance = flatTo.magnitude;
            float forwardDot = distance > 1e-5f ? Vector3.Dot(flatTo / distance, flatView) : -1f;
            Quaternion expected = Quaternion.LookRotation(flatView, Vector3.up);
            float yawError = Quaternion.Angle(menu.rotation, expected);
            bool ok = forwardDot > 0.98f && distance > 1.55f && distance < 2.35f && yawError < 2.5f;
            detail = $"forwardDot={forwardDot:F3} dist={distance:F2} yawErr={yawError:F2}";
            return ok;
        }

        private IEnumerator SelfTestCapture(string fileName)
        {
            yield return new WaitForEndOfFrame();
            Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
            if (shot == null)
                yield break;
            try
            {
                string path = Path.Combine(Application.persistentDataPath, fileName);
                File.WriteAllBytes(path, shot.EncodeToPNG());
                Debug.Log($"[PicoArena][SelfTest] SCREENSHOT {path}");
            }
            finally
            {
                Destroy(shot);
            }
            yield return null;
        }

        private IEnumerator RunPicoSelfTest()
        {
            selfTestActive = true;
            selfTestForceReady = true;
            selfTestFailures = 0;
            Application.runInBackground = true;
            Debug.Log($"[PicoArena][SelfTest] START hash={ArenaBuildHash.Value}");
            DisableSelfTestTrackedPoseDrivers();
            SelfTestSetHeadPose(new Vector3(0f, 1.6f, 0f), 0f);
            probe.SelfTestActive = true;
            probe.SelfTestControllerLocalPosition = Vector3.zero;
            probe.SelfTestControllerLocalRotation = Quaternion.identity;

            float start = Time.realtimeSinceStartup;
            while (!isReady && Time.realtimeSinceStartup - start < 5f)
                yield return null;
            SelfTestCheck(isReady, "stage-ready");
            if (!isReady)
            {
                Debug.LogError("[PicoArena][SelfTest] RESULT FAIL");
                Application.Quit(1);
                yield break;
            }
            yield return null;
            yield return null;

            // 1) Online waiting-room operation UI stays framed in front of the viewer
            //    after the anchor/court locks the arena root.
            EnterOnlineRoomWait();
            yield return null;
            SelfTestCheck(roomWaitRoot && roomWaitRoot.gameObject.activeSelf, "room-wait-built");
            foreach (float yaw in new[] { 0f, 55f, -70f })
            {
                SelfTestSetHeadPose(new Vector3(yaw * 0.004f, 1.6f, yaw * 0.002f), yaw);
                yield return null;
                yield return null;
                bool ok = SelfTestMenuInFront(roomWaitRoot, out string detail);
                SelfTestCheck(ok, $"room-wait-follows-view-yaw-{yaw:0}", detail);
            }
            SelfTestSetHeadPose(new Vector3(0f, 1.6f, 0f), 0f);
            yield return null;
            yield return null;
            yield return SelfTestCapture("pico-selftest-room-wait.png");

            // 2) Manual anchor waiting room: no legacy long-press-A prompt.
            string manualAnchor = "manual:" + System.Guid.NewGuid().ToString("N");
            probe.ExpectedManualCourtSize = new Vector2(4f, 6f);
            probe.SetRoomAnchor(manualAnchor);
            yield return null;
            yield return null;
            SelfTestCheck(!probe.SelfTestChargeIndicatorVisible, "manual-wait-hides-long-press-indicator");
            SelfTestCheck(SelfTestMenuInFront(roomWaitRoot, out string manualDetail), "manual-wait-ui-follows-view", manualDetail);

            // 3) Four-corner survey state machine through synthetic A/B presses.
            SelfTestSetControllerAim(new Vector3(0f, 0.04f, 0f), new Vector3(0f, 0f, 1f));
            yield return null;
            yield return SelfTestPressA(); // record floor height
            SelfTestCheck(probe.SharedAnchorStatus != null && probe.SharedAnchorStatus.Contains("地面高度已记录"),
                "manual-floor-height-recorded", probe.SharedAnchorStatus);
            SelfTestCheck(!probe.SharedAnchorLocated && probe.ManualCornerCount == 0, "manual-survey-reset");

            // Horizontal ray must be rejected before a corner is placed.
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(0f, 1.2f, 5f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 0 &&
                          (probe.SharedAnchorStatus ?? "").Contains("请向下指向蓝左角"),
                "manual-horizontal-ray-rejected", probe.SharedAnchorStatus);

            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(-2f, 0f, 0f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 1, "manual-corner-blue-left", $"count={probe.ManualCornerCount}");

            yield return SelfTestPressB();
            SelfTestCheck(probe.ManualCornerCount == 0 &&
                          (probe.SharedAnchorStatus ?? "").Contains("已撤回蓝左角"),
                "manual-b-undo-blue-left", $"count={probe.ManualCornerCount} status={probe.SharedAnchorStatus}");
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(-2f, 0f, 0f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 1, "manual-blue-left-replaced", $"count={probe.ManualCornerCount}");

            // Room width is known (4 m): aiming at 3 m still locks the blue edge to 4 m.
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(1f, 0f, 0f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 2 &&
                          Mathf.Abs(probe.ManualCornerAt(1).x - 2f) < .05f,
                "manual-corner-blue-right-locks-room-width",
                $"count={probe.ManualCornerCount} x={probe.ManualCornerAt(1).x:F2} status={probe.SharedAnchorStatus}");

            yield return SelfTestPressB();
            SelfTestCheck(probe.ManualCornerCount == 1 &&
                          (probe.SharedAnchorStatus ?? "").Contains("已撤回蓝右角"),
                "manual-b-undo-blue-right", $"count={probe.ManualCornerCount} status={probe.SharedAnchorStatus}");
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 0f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 2, "manual-blue-right-replaced", $"count={probe.ManualCornerCount}");

            // Red-right must not snap when the ray is far from the guided target.
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 3f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 2 && !probe.ManualAwaitingConfirmation &&
                          (probe.SharedAnchorStatus ?? "").Contains("黄色红右目标点附近"),
                "manual-red-right-rejects-far-aim", probe.SharedAnchorStatus);

            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 6f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 4 && probe.ManualAwaitingConfirmation,
                "manual-red-right-snap-and-auto-red-left",
                $"count={probe.ManualCornerCount} awaiting={probe.ManualAwaitingConfirmation} status={probe.SharedAnchorStatus}");
            yield return SelfTestCapture("pico-selftest-manual-survey.png");

            yield return SelfTestPressB();
            SelfTestCheck(probe.ManualCornerCount == 2 && !probe.ManualAwaitingConfirmation,
                "manual-b-undo-red-right", $"count={probe.ManualCornerCount} awaiting={probe.ManualAwaitingConfirmation}");

            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 6f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 4 && probe.ManualAwaitingConfirmation,
                "manual-red-right-replace", $"count={probe.ManualCornerCount}");

            // Grip-drag corner 0 on the floor; expected 4x6 size must remain locked.
            Vector3 cornerBeforeDrag = probe.ManualCornerAt(0);
            Vector3 dragHand = cornerBeforeDrag + new Vector3(0f, 1.2f, -1f);
            SelfTestSetControllerAim(dragHand, cornerBeforeDrag);
            probe.SelfTestGripDown = true;
            yield return null;
            yield return null;
            SelfTestSetControllerAim(dragHand + new Vector3(0.35f, 0f, 0f),
                cornerBeforeDrag + new Vector3(0.35f, 0f, 0f));
            yield return null;
            yield return null;
            SelfTestCheck((probe.SharedAnchorStatus ?? "").Contains("拖动中"),
                "manual-grip-drag-started", probe.SharedAnchorStatus);
            probe.SelfTestGripDown = false;
            yield return null;
            yield return null;
            Vector3 cornerAfterDrag = probe.ManualCornerAt(0);
            Vector2 draggedSize = probe.MeasureManualRectangle();
            SelfTestCheck(probe.ManualAwaitingConfirmation &&
                          Vector3.Distance(cornerBeforeDrag, cornerAfterDrag) > 0.05f &&
                          (probe.SharedAnchorStatus ?? "").Contains("已调整矩形"),
                "manual-grip-drag-corner", $"moved={Vector3.Distance(cornerBeforeDrag, cornerAfterDrag):F2} status={probe.SharedAnchorStatus}");
            SelfTestCheck(Mathf.Abs(draggedSize.x - 4f) < .05f && Mathf.Abs(draggedSize.y - 6f) < .05f,
                "manual-grip-drag-keeps-expected-size", $"size={draggedSize.x:F2}x{draggedSize.y:F2}");

            yield return SelfTestPressA();
            Vector2 measured = probe.MeasuredCourtSize;
            SelfTestCheck(probe.SharedAnchorLocated && Mathf.Abs(measured.x - 4f) < .02f && Mathf.Abs(measured.y - 6f) < .02f,
                "manual-a-confirm-court", $"located={probe.SharedAnchorLocated} size={measured.x:F2}x{measured.y:F2}");

            // After confirmation the arena root locks to the physical court; UI must still follow view.
            foreach (float yaw in new[] { 0f, 45f, -60f })
            {
                SelfTestSetHeadPose(new Vector3(yaw * 0.002f, 1.6f, 0f), yaw);
                yield return null;
                yield return null;
                SelfTestCheck(SelfTestMenuInFront(roomWaitRoot, out string anchoredDetail),
                    $"manual-anchor-wait-ui-follows-view-yaw-{yaw:0}", anchoredDetail);
            }
            SelfTestSetHeadPose(new Vector3(0f, 1.6f, 0f), 0f);
            yield return null;
            yield return SelfTestCapture("pico-selftest-court-anchored.png");

            yield return SelfTestPressB();
            SelfTestCheck(probe.SharedAnchorLocated && probe.SharedAnchorStatus != null && probe.SharedAnchorStatus.Contains("场地已保存"),
                "manual-b-after-save-is-rejected", probe.SharedAnchorStatus);

            yield return SelfTestPressA();
            SelfTestCheck(!probe.SharedAnchorLocated && probe.ManualCornerCount == 0,
                "manual-a-after-save-restarts-survey", $"located={probe.SharedAnchorLocated} count={probe.ManualCornerCount}");

            // Free measurement without an expected room size: reject narrow/too-short/lateral
            // placements, then snap a 4 x 5 m rectangle.
            probe.ExpectedManualCourtSize = Vector2.zero;
            SelfTestSetControllerAim(new Vector3(0f, 0.04f, 0f), new Vector3(0f, 0f, 1f));
            yield return null;
            yield return SelfTestPressA();
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(-2f, 0f, 0f));
            yield return SelfTestPressA();
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(-1.5f, 0f, 0f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 1 &&
                          (probe.SharedAnchorStatus ?? "").Contains("蓝左到蓝右的距离需在 2~20 米"),
                "manual-rejects-too-narrow-blue-edge", probe.SharedAnchorStatus);
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 0f));
            yield return SelfTestPressA();
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 2f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 2 &&
                          (probe.SharedAnchorStatus ?? "").Contains("红方长度不足 3 米"),
                "manual-rejects-short-red-length", probe.SharedAnchorStatus);
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 25f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 2 &&
                          (probe.SharedAnchorStatus ?? "").Contains("请向下指向红右角"),
                "manual-rejects-far-ray", probe.SharedAnchorStatus);
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(3f, 0f, 6f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 2 &&
                          (probe.SharedAnchorStatus ?? "").Contains("靠近黄色直角引导线"),
                "manual-rejects-off-guide-lateral", probe.SharedAnchorStatus);
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 5f));
            yield return SelfTestPressA();
            Vector2 freeSize = probe.MeasureManualRectangle();
            SelfTestCheck(probe.ManualCornerCount == 4 && probe.ManualAwaitingConfirmation &&
                          Mathf.Abs(freeSize.x - 4f) < .05f && Mathf.Abs(freeSize.y - 5f) < .05f,
                "manual-free-measure-red-right-snaps", $"count={probe.ManualCornerCount} size={freeSize.x:F2}x{freeSize.y:F2}");

            // 4) Empty-anchor online waiting room: holding A must not surface the legacy prompt.
            probe.SetRoomAnchor("");
            yield return null;
            yield return null;
            SelfTestCheck(!probe.SelfTestChargeIndicatorVisible, "empty-anchor-wait-hides-long-press-indicator");
            probe.SelfTestPrimaryDown = true;
            float holdStart = Time.unscaledTime;
            while (Time.unscaledTime - holdStart < 1.0f)
                yield return null;
            probe.SelfTestPrimaryDown = false;
            yield return null;
            yield return null;
            SelfTestCheck(!probe.SelfTestChargeIndicatorVisible, "holding-a-in-wait-shows-no-legacy-indicator");
            SelfTestCheck(!(probe.SelfTestAnchorGuideText ?? "").Contains("长按"), "no-long-press-guide-text",
                probe.SelfTestAnchorGuideText);

            // Optional first-person FPV upload check. The host test script runs a local
            // server and `adb reverse tcp:18767 tcp:18767` before launching with this flag.
            if (HasCommandLineFlag("-pico-selftest-fpv"))
            {
                EnsureFpvCapture();
                fpvCapture.Configure(view, "127.0.0.1", 18767, "selftestfpv1", true, 2, 10);
                yield return null;
                SelfTestCheck(fpvCapture.SelfTestCaptureEnabled, "pico-fpv-capture-enabled");
                fpvCapture.SelfTestCaptureFrame();
                float fpvStart = Time.realtimeSinceStartup;
                while (fpvCapture.SelfTestUploadSuccessCount <= 0 &&
                       Time.realtimeSinceStartup - fpvStart < 2f)
                    yield return null;
                SelfTestCheck(fpvCapture.SelfTestUploadSuccessCount > 0, "pico-fpv-upload-completed",
                    $"attempts={fpvCapture.SelfTestCaptureAttempts} readbackErrors={fpvCapture.SelfTestReadbackErrors}");
                using (UnityWebRequest request = UnityWebRequest.Get("http://127.0.0.1:18767/api/fpv/selftestfpv1.jpg"))
                {
                    yield return request.SendWebRequest();
                    byte[] bytes = request.downloadHandler != null ? request.downloadHandler.data : null;
                    SelfTestCheck(request.result == UnityWebRequest.Result.Success &&
                                  bytes != null && bytes.Length > 2000 &&
                                  bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8,
                        "pico-fpv-first-person-upload",
                        $"result={request.result} code={request.responseCode} bytes={bytes?.Length ?? 0}");
                }
                fpvCapture.Configure(view, null, 0, null, false, 0, 0);
            }

            Debug.Log(selfTestFailures == 0
                ? "[PicoArena][SelfTest] RESULT PASS"
                : $"[PicoArena][SelfTest] RESULT FAIL count={selfTestFailures}");
            yield return new WaitForSecondsRealtime(0.5f);
            Application.Quit(selfTestFailures == 0 ? 0 : 1);
        }
#endif
    }
}
