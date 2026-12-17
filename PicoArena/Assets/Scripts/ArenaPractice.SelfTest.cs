using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.XR;

namespace PicoArena
{
    public sealed partial class ArenaPractice
    {
        private bool selfTestActive;
        private bool selfTestForceReady;
        private Vector3 selfTestHeadPosition;
        private Quaternion selfTestHeadRotation = Quaternion.identity;
        private int selfTestFailures;
        private bool selfTestSuppressLiveInput;
        private int selfTestRuntimeErrors;
        private string selfTestFirstRuntimeError = "";
        private bool selfTestLastShotHit;
        private int selfTestSavedDummyHp;
        private PracticeDifficulty selfTestSavedDifficulty;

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

        private void SelfTestOnRuntimeLog(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception)
                return;
            if (string.IsNullOrEmpty(condition))
                return;
            if (condition.StartsWith("[PicoArena][SelfTest]"))
                return;
            selfTestRuntimeErrors++;
            if (string.IsNullOrEmpty(selfTestFirstRuntimeError))
                selfTestFirstRuntimeError = condition + "\n" + stackTrace;
        }

        private static bool SelfTestButtonLabelContains(SpatialButton button, string text) =>
            button != null && button.Body && button.Body.gameObject.activeInHierarchy &&
            button.Label && !string.IsNullOrEmpty(button.Label.text) &&
            button.Label.text.Contains(text);

        private bool SelfTestFireAtButton(SpatialButton button)
        {
            if (button == null || !button.Body || !button.Body.gameObject.activeInHierarchy)
                return false;
            Vector3 from = view.transform.position;
            Vector3 to = button.Body.position;
            Vector3 dir = to - from;
            if (dir.sqrMagnitude < 1e-6f)
                return false;
            Fire(new Ray(from, dir.normalized), false);
            return true;
        }

        private IEnumerator SelfTestShootDummy(HadoOpponent target, bool charged, float timeout)
        {
            selfTestLastShotHit = false;
            float deadline = Time.realtimeSinceStartup + timeout;
            while (!selfTestLastShotHit && target != null && target.Body &&
                   target.PetalsLeft > 0 && flowState == FlowState.Playing &&
                   Time.realtimeSinceStartup < deadline)
            {
                if (stageTime - lastShot < CurrentShotInterval)
                {
                    yield return null;
                    continue;
                }

                Vector3 from = view.transform.position;
                Vector3 targetWorld = stage.Root.TransformPoint(
                    target.Body.localPosition + Vector3.up * DummyHitHeight);
                Vector3 dir = targetWorld - from;
                if (dir.sqrMagnitude < 1e-6f)
                {
                    yield return null;
                    continue;
                }
                int hpBefore = target.PetalsLeft;
                Fire(new Ray(from, dir.normalized), charged);
                float resolveUntil = Time.realtimeSinceStartup + 0.7f;
                while (Time.realtimeSinceStartup < resolveUntil &&
                       target != null && target.Body && target.PetalsLeft == hpBefore)
                    yield return null;
                selfTestLastShotHit = target == null || !target.Body || target.PetalsLeft < hpBefore;
            }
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
            selfTestSuppressLiveInput = true;
            selfTestFailures = 0;
            selfTestRuntimeErrors = 0;
            selfTestFirstRuntimeError = "";
            Application.logMessageReceived += SelfTestOnRuntimeLog;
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
                Application.logMessageReceived -= SelfTestOnRuntimeLog;
                Application.Quit(1);
                yield break;
            }
            yield return null;
            yield return null;

            InputDevice selfTestHeadDevice = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            InputDevice selfTestLeftDevice = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            InputDevice selfTestRightDevice = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            SelfTestCheck(IsTracked(selfTestHeadDevice), "xr-headset-tracked",
                $"valid={selfTestHeadDevice.isValid}");
            SelfTestCheck(selfTestLeftDevice.isValid && selfTestRightDevice.isValid,
                "xr-controllers-present",
                $"left={selfTestLeftDevice.isValid} right={selfTestRightDevice.isValid}");

            // 0) Title -> mode select -> practice setup through real shoot-to-select ray hits.
            SelfTestCheck(flowState == FlowState.Title && titleRoot && titleRoot.gameObject.activeSelf,
                "title-menu-active", $"flow={flowState}");
            SelfTestCheck(SelfTestMenuInFront(titleRoot, out string titleDetail),
                "title-menu-follows-view", titleDetail);
            yield return SelfTestCapture("pico-selftest-title.png");

            SpatialButton titleStart = spatialButtons.Find(b => SelfTestButtonLabelContains(b, "开始游戏"));
            SelfTestCheck(titleStart != null, "title-start-button-present");
            if (SelfTestFireAtButton(titleStart))
            {
                float menuStart = Time.realtimeSinceStartup;
                while (flowState != FlowState.ModeSelect && Time.realtimeSinceStartup - menuStart < 2f)
                    yield return null;
            }
            SelfTestCheck(flowState == FlowState.ModeSelect &&
                          modeSelectRoot && modeSelectRoot.gameObject.activeSelf,
                "title-shoot-start-opens-mode-select", $"flow={flowState}");
            yield return null;
            yield return null;
            SelfTestCheck(SelfTestMenuInFront(modeSelectRoot, out string modeDetail),
                "mode-select-follows-view", modeDetail);
            yield return SelfTestCapture("pico-selftest-mode-select.png");

            SpatialButton practiceCard = spatialButtons.Find(b => SelfTestButtonLabelContains(b, "单人训练"));
            SelfTestCheck(practiceCard != null, "mode-practice-button-present");
            if (SelfTestFireAtButton(practiceCard))
            {
                float practiceStart = Time.realtimeSinceStartup;
                while (flowState != FlowState.PracticeSetup && Time.realtimeSinceStartup - practiceStart < 2f)
                    yield return null;
            }
            SelfTestCheck(flowState == FlowState.PracticeSetup &&
                          practiceSetupRoot && practiceSetupRoot.gameObject.activeSelf,
                "mode-shoot-practice-opens-setup", $"flow={flowState}");
            yield return SelfTestCapture("pico-selftest-practice-setup.png");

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

            probe.SuspendManualTracking();
            yield return null;
            SelfTestCheck(probe.SharedAnchorStatus.Contains("1/4"), "manual-resume-floor", probe.SharedAnchorStatus);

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

            // A prior width of 4 m must not override a 3 m measurement.
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(1f, 0f, 0f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 2 &&
                          Mathf.Abs(probe.ManualCornerAt(1).x - 1f) < .05f,
                "manual-corner-blue-right-uses-hit",
                $"count={probe.ManualCornerCount} x={probe.ManualCornerAt(1).x:F2} status={probe.SharedAnchorStatus}");

            yield return SelfTestPressB();
            SelfTestCheck(probe.ManualCornerCount == 1 &&
                          (probe.SharedAnchorStatus ?? "").Contains("已撤回蓝右角"),
                "manual-b-undo-blue-right", $"count={probe.ManualCornerCount} status={probe.SharedAnchorStatus}");
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 0f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 2, "manual-blue-right-replaced", $"count={probe.ManualCornerCount}");
            probe.SuspendManualTracking();
            yield return null;
            SelfTestCheck(probe.ManualCornerCount == 2 && probe.SharedAnchorStatus.Contains("3/4"),
                "manual-resume-two-hits", probe.SharedAnchorStatus);

            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2.2f, 0f, 4f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 3 && !probe.ManualAwaitingConfirmation &&
                          Vector3.Distance(probe.ManualCornerAt(2), new Vector3(2.2f, 0f, 4f)) < .02f,
                "manual-red-right-uses-hit", probe.SharedAnchorStatus);
            yield return SelfTestPressB();
            SelfTestCheck(probe.ManualCornerCount == 2, "manual-b-undo-red-right");
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 6f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 3 && !probe.ManualAwaitingConfirmation,
                "manual-needs-red-left", probe.SharedAnchorStatus);
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(-2f, 0f, 6f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 4 && probe.ManualAwaitingConfirmation,
                "manual-fourth-hit", probe.SharedAnchorStatus);
            probe.SuspendManualTracking();
            yield return null;
            SelfTestCheck(probe.ManualAwaitingConfirmation && !probe.SharedAnchorLocated &&
                          probe.SharedAnchorStatus.Contains("A 确认"), "manual-resume-before-confirm", probe.SharedAnchorStatus);
            yield return SelfTestCapture("pico-selftest-manual-survey.png");
            yield return SelfTestPressB();
            SelfTestCheck(probe.ManualCornerCount == 3 && !probe.ManualAwaitingConfirmation,
                "manual-b-undo-red-left", probe.SharedAnchorStatus);
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 4 && probe.ManualAwaitingConfirmation,
                "manual-red-left-replace", probe.SharedAnchorStatus);

            // A horizontal drag moves just the selected sample and changes the fit.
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
                          (probe.SharedAnchorStatus ?? "").Contains("实测"),
                "manual-grip-drag-corner", $"moved={Vector3.Distance(cornerBeforeDrag, cornerAfterDrag):F2} status={probe.SharedAnchorStatus}");
            SelfTestCheck(Mathf.Abs(draggedSize.x - 3.825f) < .02f && Mathf.Abs(draggedSize.y - 6f) < .05f,
                "manual-grip-drag-changes-fit", $"size={draggedSize.x:F2}x{draggedSize.y:F2}");

            yield return SelfTestPressA();
            Vector2 measured = probe.MeasuredCourtSize;
            SelfTestCheck(probe.SharedAnchorLocated && Vector2.Distance(measured, draggedSize) < .01f,
                "manual-a-confirm-court", $"located={probe.SharedAnchorLocated} size={measured.x:F2}x{measured.y:F2}");

            string priorSample = probe.ManualCourtSampleId;
            probe.SuspendManualTracking();
            yield return null;
            SelfTestCheck(probe.RoomAlignmentSettled && !string.IsNullOrEmpty(priorSample) &&
                priorSample == probe.ManualCourtSampleId, "manual-resume-confirmed");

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

            // Reject duplicate and unreachable hits, then measure a 4 x 5 m court.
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
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 2 && probe.SharedAnchorStatus.Contains("重合"),
                "manual-rejects-duplicate", probe.SharedAnchorStatus);
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 25f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 2 && probe.SharedAnchorStatus.Contains("请向下指向红右角"),
                "manual-rejects-far-ray", probe.SharedAnchorStatus);
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 5f));
            yield return SelfTestPressA();
            SelfTestCheck(probe.ManualCornerCount == 3 && !probe.ManualAwaitingConfirmation,
                "manual-free-measure-awaits-last-point", probe.SharedAnchorStatus);
            SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(-2f, 0f, 5f));
            yield return SelfTestPressA();
            Vector2 freeSize = probe.MeasureManualRectangle();
            SelfTestCheck(probe.ManualCornerCount == 4 && probe.ManualAwaitingConfirmation &&
                          Mathf.Abs(freeSize.x - 4f) < .05f && Mathf.Abs(freeSize.y - 5f) < .05f,
                "manual-free-measure-four-points", $"count={probe.ManualCornerCount} size={freeSize.x:F2}x{freeSize.y:F2}");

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

            // 5) Offline practice gameplay, shield/parry/damage, shield recharge and summary flow.
            yield return RunPicoPracticeCombatSelfTest();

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

            Application.logMessageReceived -= SelfTestOnRuntimeLog;
            SelfTestCheck(selfTestRuntimeErrors == 0, "runtime-no-errors", selfTestFirstRuntimeError);

            Debug.Log(selfTestFailures == 0
                ? "[PicoArena][SelfTest] RESULT PASS"
                : $"[PicoArena][SelfTest] RESULT FAIL count={selfTestFailures}");
            yield return new WaitForSecondsRealtime(0.5f);
            Application.Quit(selfTestFailures == 0 ? 0 : 1);
        }

        // Real-server 3v3 integration path: join a room, publish a four-corner manual court,
        // let the server fill bots and start, then prove a fire -> authoritative hit round trip.
        private IEnumerator RunPicoOnlineSelfTest()
        {
            selfTestActive = true;
            selfTestForceReady = true;
            selfTestSuppressLiveInput = true;
            selfTestFailures = 0;
            selfTestRuntimeErrors = 0;
            selfTestFirstRuntimeError = "";
            Application.logMessageReceived += SelfTestOnRuntimeLog;
            Application.runInBackground = true;
            Debug.Log($"[PicoArena][SelfTest] START hash={ArenaBuildHash.Value} mode=online");
            DisableSelfTestTrackedPoseDrivers();
            SelfTestSetHeadPose(new Vector3(0f, 1.6f, 0f), 0f);
            probe.SelfTestActive = true;
            probe.SelfTestControllerLocalPosition = Vector3.zero;
            probe.SelfTestControllerLocalRotation = Quaternion.identity;
            picoHeadsetWorn = true;

            float readyWait = Time.realtimeSinceStartup;
            while (!isReady && Time.realtimeSinceStartup - readyWait < 5f)
                yield return null;
            SelfTestCheck(isReady, "online-stage-ready");
            yield return null;
            yield return null;

            SelfTestCheck(lanSync != null, "online-sync-created");
            if (lanSync != null)
            {
                string selfId = lanSync.LocalId;
                bool selfJoined = false;
                float joinDeadline = Time.realtimeSinceStartup + 12f;
                while (Time.realtimeSinceStartup < joinDeadline)
                {
                    RoomStateDto r = lanSync.CurrentRoom;
                    if (lanSync.InRoom && r != null && r.players != null &&
                        Array.Exists(r.players, p => p != null && p.id == selfId))
                    {
                        selfJoined = true;
                        break;
                    }
                    yield return null;
                }
                SelfTestCheck(selfJoined, "online-joined-room",
                    $"inRoom={lanSync.InRoom} connected={lanSync.IsConnected} room={(lanSync.CurrentRoom != null ? lanSync.CurrentRoom.code : "")}");

                float waitDeadline = Time.realtimeSinceStartup + 3f;
                while (flowState != FlowState.OnlineRoomWait && Time.realtimeSinceStartup < waitDeadline)
                    yield return null;
                SelfTestCheck(flowState == FlowState.OnlineRoomWait, "online-room-wait-flow",
                    $"flow={flowState}");
                yield return null;
                yield return null;
                string waitDetail = "";
                bool waitInFront = roomWaitRoot && roomWaitRoot.gameObject.activeSelf &&
                                   SelfTestMenuInFront(roomWaitRoot, out waitDetail);
                SelfTestCheck(waitInFront, "online-room-wait-ui", waitDetail);
                RoomStateDto joinedRoom = lanSync.CurrentRoom;
                SelfTestCheck(joinedRoom != null && roomWaitHeader &&
                              roomWaitHeader.text.Contains(joinedRoom.code),
                    "online-room-wait-header", roomWaitHeader ? roomWaitHeader.text : "null");
                bool selfNamed = false;
                string rosterText = "";
                for (int i = 0; i < crewNames.Length; i++)
                {
                    if (!crewNames[i]) continue;
                    rosterText += crewNames[i].text + "|";
                    if (crewNames[i].text == "SELF") selfNamed = true;
                }
                SelfTestCheck(selfNamed, "online-wait-roster-shows-self", rosterText);
                SelfTestCheck(roomWaitRules &&
                              roomWaitRules.text.Contains("30s") &&
                              roomWaitRules.text.Contains("目标 15"),
                    "online-wait-room-rules", roomWaitRules ? roomWaitRules.text : "null");
                yield return SelfTestCapture("pico-selftest-online-room-wait.png");

                // Bind server manual-anchor status into probe, then run the four-corner survey.
                float manualDeadline = Time.realtimeSinceStartup + 5f;
                while (!probe.IsManualRoomAlignment && Time.realtimeSinceStartup < manualDeadline)
                    yield return null;
                SelfTestCheck(probe.IsManualRoomAlignment, "online-manual-court-required",
                    $"anchor={(lanSync.CurrentRoom != null ? lanSync.CurrentRoom.anchorId : "")} status={probe.SharedAnchorStatus}");

                if (probe.IsManualRoomAlignment)
                {
                    probe.ExpectedManualCourtSize = new Vector2(4f, 6f);
                    probe.ResetManualSurveyStateForTests();
                    SelfTestSetControllerAim(new Vector3(0f, 0.04f, 0f), new Vector3(0f, 0f, 1f));
                    yield return null;
                    yield return null;
                    yield return SelfTestPressA();
                    SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(-2f, 0f, 0f));
                    yield return SelfTestPressA();
                    SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 0f));
                    yield return SelfTestPressA();
                    SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 6f));
                    yield return SelfTestPressA();
                    SelfTestSetControllerAim(new Vector3(0f, 1.2f, 0f), new Vector3(-2f, 0f, 6f));
                    yield return SelfTestPressA();
                    yield return SelfTestPressA();
                    SelfTestCheck(probe.SharedAnchorLocated && probe.ManualCornerCount == 4,
                        "online-manual-court-confirmed",
                        $"located={probe.SharedAnchorLocated} corners={probe.ManualCornerCount} status={probe.SharedAnchorStatus}");
                }
                // Step inside the court so online orb bounds and the blue-half firing gate accept our shots.
                SelfTestSetHeadPose(new Vector3(0f, 1.6f, 0.5f), 0f);
                yield return null;
                yield return null;
                SelfTestCheck(probe.MeasuredCourtSize.x > 0f &&
                              Mathf.Abs(probe.MeasuredCourtSize.x - 4f) < .1f &&
                              Mathf.Abs(probe.MeasuredCourtSize.y - 6f) < .1f,
                    "online-manual-court-size",
                    $"size={probe.MeasuredCourtSize.x:F2}x{probe.MeasuredCourtSize.y:F2} sample={probe.ManualCourtSampleId}");

                bool locatedOnServer = false;
                RoomStateDto syncedRoom = null;
                float syncDeadline = Time.realtimeSinceStartup + 6f;
                while (Time.realtimeSinceStartup < syncDeadline)
                {
                    syncedRoom = lanSync.CurrentRoom;
                    if (syncedRoom != null && syncedRoom.players != null)
                    {
                        RoomPlayerDto self = Array.Find(syncedRoom.players, p => p != null && p.id == selfId);
                        if (self != null && self.located && syncedRoom.courtWidth > 0f && syncedRoom.courtLength > 0f)
                        {
                            locatedOnServer = true;
                            break;
                        }
                    }
                    yield return null;
                }
                SelfTestCheck(locatedOnServer && syncedRoom != null &&
                              Mathf.Abs(syncedRoom.courtWidth - 4f) < .15f &&
                              Mathf.Abs(syncedRoom.courtLength - 6f) < .15f,
                    "online-court-synced-to-server",
                    syncedRoom != null
                        ? $"located={locatedOnServer} court={syncedRoom.courtWidth:F2}x{syncedRoom.courtLength:F2}"
                        : "no-room");

                // The host script adds five bots and starts the match once located=true is visible.
                bool sawCountdown = false;
                float matchDeadline = Time.realtimeSinceStartup + 20f;
                while (flowState != FlowState.Playing && Time.realtimeSinceStartup < matchDeadline)
                {
                    RoomStateDto cur = lanSync.CurrentRoom;
                    if (cur != null && string.Equals(cur.state, "COUNTDOWN", StringComparison.OrdinalIgnoreCase))
                        sawCountdown = true;
                    yield return null;
                }
                SelfTestCheck(sawCountdown, "online-server-countdown-seen");
                SelfTestCheck(flowState == FlowState.Playing && started, "online-match-playing",
                    $"flow={flowState} started={started}");
                SelfTestCheck(AuthoritativeCombat, "online-authoritative-combat");

                float avatarDeadline = Time.realtimeSinceStartup + 4f;
                while ((remoteAvatars.Count < 5 || lanSync.CurrentRoom == null ||
                        lanSync.CurrentRoom.players == null || lanSync.CurrentRoom.players.Length < 6) &&
                       Time.realtimeSinceStartup < avatarDeadline)
                    yield return null;
                RoomStateDto playingRoom = lanSync.CurrentRoom;
                SelfTestCheck(playingRoom != null && playingRoom.players != null &&
                              playingRoom.players.Length == 6,
                    "online-six-player-roster",
                    $"players={(playingRoom != null && playingRoom.players != null ? playingRoom.players.Length : 0)}");
                SelfTestCheck(remoteAvatars.Count == 5, "online-five-remote-avatars",
                    $"avatars={remoteAvatars.Count}");
                SelfTestCheck(lanSync.LocalTeam == 0, "online-local-team-blue",
                    $"team={lanSync.LocalTeam}");
                SelfTestCheck(onlineWinKo == 15 && Mathf.Abs(onlineDuration - 30f) < .1f &&
                              onlineMaxPetals == 4 && onlineShieldHp == 3,
                    "online-room-rules-applied",
                    $"winKo={onlineWinKo} duration={onlineDuration} petals={onlineMaxPetals} shield={onlineShieldHp}");
                yield return SelfTestCapture("pico-selftest-online-playing.png");

                rightHandTracked = true;
                rightHandWorldPosition = view.transform.position + view.transform.forward * 0.3f
                    + view.transform.right * 0.12f - view.transform.up * 0.18f;
                rightHandWorldRotation = view.transform.rotation;
                int hitsBeforeOnline = hits;
                int scoreBeforeOnline = score;
                int shotsBeforeOnline = shots;
                float fireDeadline = Time.realtimeSinceStartup + 10f;
                while (hits == hitsBeforeOnline && flowState == FlowState.Playing &&
                       Time.realtimeSinceStartup < fireDeadline)
                {
                    if (!IsOnlineDead && stageTime - lastShot >= CurrentShotInterval)
                    {
                        RemoteAvatarSlot target = null;
                        float bestDistSq = float.MaxValue;
                        RemoteAvatarSlot fallback = null;
                        float fallbackDistSq = float.MaxValue;
                        foreach (KeyValuePair<string, RemoteAvatarSlot> kv in remoteAvatars)
                        {
                            RemoteAvatarSlot avatar = kv.Value;
                            if (avatar == null || !avatar.Root || !avatar.Root.gameObject.activeInHierarchy ||
                                !avatar.HasInitialPose)
                                continue;
                            if (avatar.IsRedTeam == (lanSync.LocalTeam == 1))
                                continue;
                            float d = (avatar.Root.position - view.transform.position).sqrMagnitude;
                            if (d < fallbackDistSq)
                            {
                                fallbackDistSq = d;
                                fallback = avatar;
                            }
                            if (!avatar.ShieldActive && d < bestDistSq)
                            {
                                bestDistSq = d;
                                target = avatar;
                            }
                        }
                        if (target == null)
                            target = fallback;
                        if (target != null)
                        {
                            Vector3 from = view.transform.position;
                            Vector3 chestLocal = new Vector3(target.Head.x,
                                Mathf.Max(0.55f, target.Head.y - 0.36f), target.Head.z);
                            Vector3 targetWorld = stage.Root.TransformPoint(chestLocal);
                            Vector3 dir = targetWorld - from;
                            if (dir.sqrMagnitude > 1e-6f)
                                Fire(new Ray(from, dir.normalized), true);
                        }
                    }
                    yield return null;
                }
                SelfTestCheck(hits > hitsBeforeOnline && score > scoreBeforeOnline,
                    "online-authoritative-hit-roundtrip",
                    $"hits={hitsBeforeOnline}->{hits} score={scoreBeforeOnline}->{score} shots={shotsBeforeOnline}->{shots}");
                SelfTestCheck(shots > shotsBeforeOnline, "online-fire-commands-accepted",
                    $"shots={shotsBeforeOnline}->{shots}");
                yield return SelfTestCapture("pico-selftest-online-combat.png");
            }

            Application.logMessageReceived -= SelfTestOnRuntimeLog;
            SelfTestCheck(selfTestRuntimeErrors == 0, "runtime-no-errors", selfTestFirstRuntimeError);
            Debug.Log(selfTestFailures == 0
                ? "[PicoArena][SelfTest] RESULT PASS"
                : $"[PicoArena][SelfTest] RESULT FAIL count={selfTestFailures}");
            yield return new WaitForSecondsRealtime(0.5f);
            Application.Quit(selfTestFailures == 0 ? 0 : 1);
        }

        private IEnumerator RunPicoPracticeCombatSelfTest()
        {
            probe.SelfTestPrimaryDown = false;
            probe.SelfTestSecondaryDown = false;
            probe.SelfTestGripDown = false;
            probe.SetRoomAnchor("");
            probe.ExpectedManualCourtSize = Vector2.zero;
            probe.ResetManualSurveyStateForTests();
            shieldRequested = false;
            UpdateShieldPose(false, Vector3.zero, Quaternion.identity);

            selfTestSavedDummyHp = practiceDummyHp;
            selfTestSavedDifficulty = practiceDifficulty;
            practiceDummyHp = MaxDummyHp;
            practiceDifficulty = PracticeDifficulty.Easy;

            // 5) Practice setup: passthrough request, deterministic dummy placement, countdown.
            EnterPracticePlacement();
            yield return null;
            yield return null;
            SelfTestCheck(flowState == FlowState.PracticeSetup &&
                          practiceSetupRoot && practiceSetupRoot.gameObject.activeSelf,
                "practice-setup-active", $"flow={flowState}");
            SelfTestCheck(probe.PassthroughRequested, "practice-requests-vst-passthrough");
            yield return new WaitForSecondsRealtime(0.35f);
            int vstState = Unity.XR.PXR.PXR_Plugin.Boundary.seeThroughState;
            SelfTestCheck(probe.PassthroughRequested && vstState == 3, "vst-passthrough-active",
                $"requested={probe.PassthroughRequested} seeThroughState={vstState} eventActive={probe.PassthroughActive}");

            Vector3 playerLocal = stage.Root.InverseTransformPoint(view.transform.position);
            SpawnPracticeDummy(new Vector3(0f, 0f, 3.0f), playerLocal);
            SpawnPracticeDummy(new Vector3(1.4f, 0f, 3.2f), playerLocal);
            yield return null;
            yield return null;
            SelfTestCheck(pveOpponents.Count == 2, "practice-two-dummies-placed",
                $"count={pveOpponents.Count}");
            SelfTestCheck(pveOpponents.Count == 2 &&
                          pveOpponents[0].PetalsLeft == practiceDummyHp &&
                          pveOpponents[1].PetalsLeft == practiceDummyHp,
                "practice-dummy-hp-initialized",
                pveOpponents.Count == 2 ? $"{pveOpponents[0].PetalsLeft}/{pveOpponents[1].PetalsLeft}" : "missing");

            RequestStartPracticeCombat();
            yield return null;
            SelfTestCheck(flowState == FlowState.Countdown &&
                          countdownText && countdownText.gameObject.activeSelf,
                "practice-countdown-visible", $"flow={flowState}");
            float countdownWait = Time.realtimeSinceStartup;
            while (flowState == FlowState.Countdown && Time.realtimeSinceStartup - countdownWait < 5f)
                yield return null;
            SelfTestCheck(flowState == FlowState.Playing && started, "practice-combat-playing",
                $"flow={flowState} started={started}");
            SelfTestCheck(countdownText && !countdownText.gameObject.activeSelf,
                "practice-countdown-hidden");

            foreach (HadoOpponent op in pveOpponents)
            {
                op.SetTelegraph(false);
                op.NextAttackAt = stageTime + 999f;
            }

            // Frame pacing while the practice encounter is live.
            float perfStart = Time.realtimeSinceStartup;
            int perfFrames = 0;
            while (Time.realtimeSinceStartup - perfStart < 0.75f)
            {
                perfFrames++;
                yield return null;
            }
            float fps = perfFrames / Mathf.Max(0.001f, Time.realtimeSinceStartup - perfStart);
            SelfTestCheck(fps >= 40f, "practice-combat-fps",
                $"fps={fps:F1} frames={perfFrames}");

            HadoOpponent primary = pveOpponents.Count > 0 ? pveOpponents[0] : null;
            HadoOpponent secondary = pveOpponents.Count > 1 ? pveOpponents[1] : null;
            SelfTestCheck(primary != null && secondary != null, "practice-combat-dummies-available",
                $"count={pveOpponents.Count}");

            if (primary != null && secondary != null && flowState == FlowState.Playing)
            {
                // Normal shot and charged shot damage/score/combo.
                int hpBeforeNormal = primary.PetalsLeft;
                int scoreBeforeNormal = score;
                int hitsBeforeNormal = hits;
                yield return SelfTestShootDummy(primary, false, 2.5f);
                SelfTestCheck(selfTestLastShotHit, "practice-normal-shot-hits",
                    $"hp={hpBeforeNormal}->{(primary != null ? primary.PetalsLeft : -1)}");
                if (selfTestLastShotHit)
                {
                    SelfTestCheck(hpBeforeNormal - primary.PetalsLeft == CurrentHitDamage(false),
                        "practice-normal-shot-damage",
                        $"before={hpBeforeNormal} after={primary.PetalsLeft} expected={CurrentHitDamage(false)}");
                    SelfTestCheck(hits == hitsBeforeNormal + 1 && score >= scoreBeforeNormal + 75,
                        "practice-normal-hit-scores",
                        $"hits={hitsBeforeNormal}->{hits} score={scoreBeforeNormal}->{score}");
                }

                int hpBeforeCharged = primary.PetalsLeft;
                int scoreBeforeCharged = score;
                int hitsBeforeCharged = hits;
                yield return SelfTestShootDummy(primary, true, 2.5f);
                SelfTestCheck(selfTestLastShotHit, "practice-charged-shot-hits",
                    $"hp={hpBeforeCharged}->{(primary != null ? primary.PetalsLeft : -1)}");
                if (selfTestLastShotHit)
                {
                    SelfTestCheck(hpBeforeCharged - primary.PetalsLeft == CurrentHitDamage(true),
                        "practice-charged-shot-damage",
                        $"before={hpBeforeCharged} after={primary.PetalsLeft} expected={CurrentHitDamage(true)}");
                    SelfTestCheck(hits == hitsBeforeCharged + 1 &&
                                  score >= scoreBeforeCharged + 150 && chain >= 2,
                        "practice-charged-hit-combo",
                        $"hits={hitsBeforeCharged}->{hits} score={scoreBeforeCharged}->{score} chain={chain}");
                }

                // Charged shots pierce; let them expire so they cannot intercept the next test orb.
                float pulseWait = Time.realtimeSinceStartup + 2f;
                while (pulses.Count > 0 && Time.realtimeSinceStartup < pulseWait)
                    yield return null;

                // Ordinary shield block of a straight incoming orb.
                shieldRequested = false;
                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
                yield return null;
                int shieldBeforeBlock = shieldHp;
                int scoreBeforeBlock = score;
                int petalsBeforeBlock = localPetals;
                int timesDamagedBeforeBlock = timesDamaged;
                int parryBeforeBlock = parryCount;
                Vector3 shieldLocal = new Vector3(0f, 1.24f, 0.65f);
                shieldRequested = true;
                shieldRaisedAt = stageTime - 1f;
                UpdateShieldPose(true, stage.Root.TransformPoint(shieldLocal), stage.Root.rotation);
                SpawnEnemyOrbDir(new Vector3(0f, 1.24f, 2.8f), Vector3.back, 5f, lifetime: 1.5f);
                float blockWait = Time.realtimeSinceStartup;
                while (enemyShots.Count > 0 && Time.realtimeSinceStartup - blockWait < 2f)
                    yield return null;
                SelfTestCheck(enemyShots.Count == 0 && shieldHp == shieldBeforeBlock - 1,
                    "practice-shield-blocks-orb",
                    $"shots={enemyShots.Count} shield={shieldBeforeBlock}->{shieldHp}");
                SelfTestCheck(timesDamaged == timesDamagedBeforeBlock &&
                              localPetals == petalsBeforeBlock && parryCount == parryBeforeBlock,
                    "practice-shield-block-keeps-player-safe",
                    $"damaged={timesDamagedBeforeBlock}->{timesDamaged} petals={petalsBeforeBlock}->{localPetals} parry={parryCount}");
                SelfTestCheck(score >= scoreBeforeBlock + 75, "practice-shield-block-scores",
                    $"score={scoreBeforeBlock}->{score}");

                // Timed parry reflects the orb and scores a bonus without spending shield HP.
                shieldRequested = false;
                yield return null;
                int shieldBeforeParry = shieldHp;
                int scoreBeforeParry = score;
                int parryBeforeParry = parryCount;
                int shotsBeforeParry = shots;
                Vector3 parryShieldLocal = new Vector3(-1.5f, 1.24f, 0.65f);
                ReadShieldRequest(true);
                UpdateShieldPose(true, stage.Root.TransformPoint(parryShieldLocal), stage.Root.rotation);
                SpawnEnemyOrbDir(new Vector3(-1.5f, 1.24f, 1.55f), Vector3.back, 6f, lifetime: 1.2f);
                float parryWait = Time.realtimeSinceStartup;
                while (parryCount == parryBeforeParry && Time.realtimeSinceStartup - parryWait < 1.5f)
                    yield return null;
                SelfTestCheck(parryCount == parryBeforeParry + 1, "practice-timed-parry-reflects",
                    $"parry={parryBeforeParry}->{parryCount} shield={shieldBeforeParry}->{shieldHp}");
                SelfTestCheck(shieldHp == shieldBeforeParry, "practice-timed-parry-keeps-shield",
                    $"shield={shieldBeforeParry}->{shieldHp}");
                SelfTestCheck(shots > shotsBeforeParry && score >= scoreBeforeParry + 200,
                    "practice-parry-counter-and-score",
                    $"shots={shotsBeforeParry}->{shots} score={scoreBeforeParry}->{score}");

                // Unshielded body hit costs one petal and 50 points.
                shieldRequested = false;
                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
                yield return null;
                yield return null;
                int petalsBeforeHit = localPetals;
                int scoreBeforeHit = score;
                int timesDamagedBeforeHit = timesDamaged;
                SpawnEnemyOrbDir(new Vector3(0f, 1.24f, 2.2f), Vector3.back, 5f, lifetime: 1.5f);
                float hitWait = Time.realtimeSinceStartup;
                while (timesDamaged == timesDamagedBeforeHit && Time.realtimeSinceStartup - hitWait < 2f)
                    yield return null;
                SelfTestCheck(timesDamaged == timesDamagedBeforeHit + 1, "practice-body-hit-detected",
                    $"damaged={timesDamagedBeforeHit}->{timesDamaged}");
                SelfTestCheck(localPetals == petalsBeforeHit - 1, "practice-body-hit-loses-petal",
                    $"petals={petalsBeforeHit}->{localPetals}");
                SelfTestCheck(score == Mathf.Max(0, scoreBeforeHit - 50) && chain == 0,
                    "practice-body-hit-penalty",
                    $"score={scoreBeforeHit}->{score} expected={Mathf.Max(0, scoreBeforeHit - 50)} chain={chain}");

                // Empty shield recharges after ShieldRechargeTime.
                shieldHp = 0;
                shieldBrokenAt = stageTime - ShieldRechargeTime - 0.05f;
                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
                yield return null;
                yield return null;
                SelfTestCheck(shieldHp == EffectiveMaxShield, "practice-shield-recharges",
                    $"shield={shieldHp} expected={EffectiveMaxShield}");

                // Knock out both dummies with aimed charged shots; final KO enters win summary.
                int koBefore = pveKoCount;
                float killDeadline = Time.realtimeSinceStartup + 6f;
                while (primary.Body && primary.PetalsLeft > 0 && flowState == FlowState.Playing &&
                       Time.realtimeSinceStartup < killDeadline)
                    yield return SelfTestShootDummy(primary, true, 1.2f);
                SelfTestCheck(pveOpponents.Count == 1 && pveKoCount == koBefore + 1,
                    "practice-kill-first-dummy",
                    $"count={pveOpponents.Count} ko={pveKoCount} primaryHp={(primary.Body ? primary.PetalsLeft : 0)}");

                float clearDeadline = Time.realtimeSinceStartup + 6f;
                while (secondary.Body && secondary.PetalsLeft > 0 && flowState == FlowState.Playing &&
                       Time.realtimeSinceStartup < clearDeadline)
                    yield return SelfTestShootDummy(secondary, true, 1.2f);
                float summaryWait = Time.realtimeSinceStartup + 1f;
                while (flowState != FlowState.Summary && Time.realtimeSinceStartup < summaryWait)
                    yield return null;
                SelfTestCheck(flowState == FlowState.Summary && matchWon && pveKoCount == koBefore + 2,
                    "practice-clear-all-enters-win-summary",
                    $"flow={flowState} won={matchWon} ko={pveKoCount}");
                yield return null;
                yield return null;
                string summaryDetail = "";
                bool summaryInFront = summaryRoot && summaryRoot.gameObject.activeSelf &&
                                      SelfTestMenuInFront(summaryRoot, out summaryDetail);
                SelfTestCheck(summaryInFront, "practice-summary-panel-follows-view", summaryDetail);
                SelfTestCheck(summaryTitle && summaryTitle.text.Contains("胜利") &&
                              summaryButtons.Count >= 3,
                    "practice-summary-content-and-buttons",
                    $"title={(summaryTitle ? summaryTitle.text : "null")} buttons={summaryButtons.Count}");
                yield return SelfTestCapture("pico-selftest-summary.png");

                SpatialButton backButton = summaryButtons.Find(b => SelfTestButtonLabelContains(b, "返回主菜单"));
                SelfTestCheck(backButton != null, "summary-return-button-present");
                if (SelfTestFireAtButton(backButton))
                {
                    float backWait = Time.realtimeSinceStartup;
                    while (flowState != FlowState.ModeSelect && Time.realtimeSinceStartup - backWait < 2f)
                        yield return null;
                }
                SelfTestCheck(flowState == FlowState.ModeSelect &&
                              modeSelectRoot && modeSelectRoot.gameObject.activeSelf,
                    "summary-shoot-return-opens-mode-select", $"flow={flowState}");
            }

            practiceDummyHp = selfTestSavedDummyHp;
            practiceDifficulty = selfTestSavedDifficulty;
            shieldRequested = false;
            UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
            probe.ExpectedManualCourtSize = Vector2.zero;
        }
#endif
    }
}
