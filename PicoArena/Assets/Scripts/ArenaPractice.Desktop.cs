using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace PicoArena
{
    public sealed partial class ArenaPractice
    {
        private static readonly Color Ink = new Color32(8, 18, 29, 242);
        private static readonly Color Line = new Color32(45, 78, 98, 255);
        private static readonly Color Muted = new Color32(151, 179, 193, 255);
        private GUIStyle heading;
        private GUIStyle number;
        private GUIStyle text;
        private GUIStyle small;
        private bool isCapturing;

        private void OnGUI()
        {
            if (!isDesktop || stage == null || flowState == FlowState.DirectorMonitor || Screen.width <= 0 || Screen.height <= 0)
                return;

            if (heading == null)
            {
                heading = MakeStyle(29, FontStyle.Bold);
                number = MakeStyle(29, FontStyle.Bold);
                text = MakeStyle(16, FontStyle.Normal);
                small = MakeStyle(12, FontStyle.Bold);
            }

            Matrix4x4 originalMatrix = GUI.matrix;
            Color originalColor = GUI.color;
            const float LayoutWidth = 1440f;
            float scale = Mathf.Max(0.001f, Screen.width / LayoutWidth);
            float height = Screen.height / scale;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));

            // Red edge vignette when hit by enemy orb
            if (DamageFeedback > 0f)
            {
                Color flash = new Color(1f, 0.16f, 0.24f, DamageFeedback * 0.34f);
                Fill(new Rect(0, 0, LayoutWidth, 24), flash);
                Fill(new Rect(0, height - 24, LayoutWidth, 24), flash);
                Fill(new Rect(0, 24, 24, height - 48), flash);
                Fill(new Rect(LayoutWidth - 24, 24, 24, height - 48), flash);
            }

            Fill(new Rect(32, 28, 308, 78), Ink);
            Fill(new Rect(32, 28, 4, 78), IsOverdrive ? PracticeStage.Gold : PracticeStage.Cyan);
            Label(new Rect(51, 36, 260, 36), "HADO 竞技场", heading, Color.white);
            string subTitle = (lanSync != null && lanSync.InRoom)
                ? $"3v3 {lanSync.RemoteLabel} · {(lanSync.LocalTeam == 0 ? "蓝队" : "红队")}"
                : flowState == FlowState.PracticeSetup
                    ? $"单人布阵 · 假人 {PlacedDummyCount}/3 · 血量{practiceDummyHp} · {PracticeDifficultyName}"
                    : (pveMode ? $"单人自由训练 · 剩余{PlacedDummyCount}假人 · {PracticeDifficultyName}" : (IsOverdrive ? "双倍积分时间 ×2" : "MR 混合现实竞技场 · 3v3与单人训练"));
            Color subColor = (lanSync != null && lanSync.InRoom) ? PracticeStage.Gold
                : (pveMode ? PracticeStage.Crimson : (IsOverdrive ? PracticeStage.Gold : Muted));
            Label(new Rect(52, 76, 285, 20), subTitle, small, subColor);

            var clock = IsOverdrive ? PracticeStage.Gold : (Seconds <= 10 ? PracticeStage.Amber : PracticeStage.Cyan);
            Fill(new Rect(612, 28, 216, 85), Ink);
            Label(new Rect(629, 38, 160, 19), IsOverdrive ? "双倍积分 ×2" : "剩余时间", small, IsOverdrive ? PracticeStage.Gold : Muted);
            Label(new Rect(628, 57, 183, 35), $"0:{Seconds:00}", number, Color.white);
            Fill(new Rect(629, 98, 182, 4), Line);
            float timeRatio = Mathf.Clamp01(1f - roundTime / Mathf.Max(1f, CurrentRoundLimit));
            Fill(new Rect(629, 98, 182 * timeRatio, 4), clock);

            Fill(new Rect(934, 28, 474, 78), Ink);
            Fill(new Rect(934, 28, 474, 2), Color.Lerp(Line, PracticeStage.Cyan, HitFeedback));
            Metric(950, "积分", Score.ToString("000"), Color.Lerp(PracticeStage.Cyan, Color.white, HitFeedback));
            Metric(1078, "命中 / 发射", $"{hits} / {shots}", Color.white);
            Metric(1210, "连击", ActiveChain > 1 ? $"×{ActiveChain}" : "–", PracticeStage.Amber);
            Metric(1312, "护盾", shieldHp > 0 ? new string('■', shieldHp) : "冷却", shieldHp > 0 ? PracticeStage.ShieldBlue : PracticeStage.Crimson);
            Fill(new Rect(1062, 42, 1, 49), Line);
            Fill(new Rect(1194, 42, 1, 49), Line);
            Fill(new Rect(1296, 42, 1, 49), Line);

            Fill(new Rect(32, height - 71, 1020, 42), Ink);
            Fill(new Rect(32, height - 72, 1020, 1), Line);
            string hint = flowState == FlowState.PracticeSetup
                ? $"WASD移动 · 空格跳 · Shift蹲 · 右键拖动视角 · X放假人({PlacedDummyCount}/3) · C清空 · -/=血量({practiceDummyHp}) · F1-F3难度 · B开战 · Esc返回"
                : (desktopLanMode || flowState == FlowState.Playing || flowState == FlowState.Countdown)
                    ? $"WASD移动 · 空格跳 · Shift蹲 · 左键射击/蓄力 · 右键护盾弹反 · 1/2/3流派({BuildDisplayName}) · Q大招({Mathf.FloorToInt(ultMeter)}%) · Esc解锁"
                    : $"点击选择模式/按钮 · 1/2/3流派({BuildDisplayName}) · P单人训练 · M联机房间 · V导播台";
            Label(new Rect(49, height - 66, 995, 31), hint, text, Muted);

            if (!isCapturing && desktopCalloutTimer > 0f && !string.IsNullOrEmpty(desktopCalloutText))
            {
                float alpha = Mathf.Clamp01(desktopCalloutTimer / 0.25f);
                Color bg = Ink;
                bg.a *= alpha;
                Color bar = desktopCalloutColor;
                bar.a *= alpha;
                Color fg = Color.Lerp(Color.white, desktopCalloutColor, 0.35f);
                fg.a *= alpha;
                Fill(new Rect(450, 126, 540, 40), bg);
                Fill(new Rect(450, 126, 4, 40), bar);
                Label(new Rect(468, 134, 506, 26), desktopCalloutText, text, fg);
            }

            string status = flowState == FlowState.Title ? "开始界面 · 点击面板"
                : flowState == FlowState.ModeSelect ? "选择游戏模式"
                : flowState == FlowState.PracticeSetup ? $"布阵中 ({PlacedDummyCount}/3)"
                : flowState == FlowState.OnlineRoomBrowse ? "联机房间大厅"
                : flowState == FlowState.OnlineRoomWait ? "等待云控台开始"
                : flowState == FlowState.Countdown ? "准备开始..."
                : Finished ? "对局结算"
                : IsOnlineDead ? "复活倒计时..."
                : IsOverdrive ? "双倍积分 ×2"
                : "战斗进行中";
            var statusColor = Finished ? PracticeStage.Amber : IsOverdrive ? PracticeStage.Gold : PracticeStage.Cyan;
            Fill(new Rect(1176, height - 71, 232, 42), Ink);
            Fill(new Rect(1176, height - 72, 232, 1), Line);
            Fill(new Rect(1192, height - 53, 5, 5), statusColor);
            Label(new Rect(1207, height - 62, 185, 24), status, small, statusColor);

            bool centerReticle = desktopLanMode || fpsMouseLocked;
            if (centerReticle || view.pixelRect.Contains(desktopAim))
            {
                float x = centerReticle ? LayoutWidth * 0.5f : desktopAim.x / scale;
                float y = centerReticle ? height * 0.5f : height - desktopAim.y / scale;
                Color reticle = charging && chargeElapsed >= ChargeMinTime ? PracticeStage.Gold
                    : stageTime - lastHit < 0.22f ? PracticeStage.Amber : PracticeStage.Cyan;
                float gap = 4f + HitFeedback * 8f + ChargeRatio * 6f;
                Fill(new Rect(x - gap - 8, y - 1, 8, 2), reticle);
                Fill(new Rect(x + gap, y - 1, 8, 2), reticle);
                Fill(new Rect(x - 1, y - gap - 8, 2, 8), reticle);
                Fill(new Rect(x - 1, y + gap, 2, 8), reticle);

                if (charging && chargeElapsed > 0.12f)
                {
                    Fill(new Rect(x - 24, y + 20, 48, 5), Ink);
                    Fill(new Rect(x - 24, y + 20, 48 * ChargeRatio, 5), chargeElapsed >= ChargeMinTime ? PracticeStage.Gold : PracticeStage.Cyan);
                }
            }

            if (HitFeedback > 0f && !Finished)
            {
                Vector3 atHit = view.WorldToScreenPoint(stage.Root.TransformPoint(lastImpact));
                if (atHit.z > 0f)
                {
                    float x = Mathf.Clamp(atHit.x / scale + 24, 16, LayoutWidth - 180);
                    float y = height - atHit.y / scale - 24 - (1f - HitFeedback) * 32;
                    Color points = lastPopupColor;
                    points.a = Mathf.SmoothStep(0f, 1f, HitFeedback * 2.6f);
                    Label(new Rect(x, y, 180, 38), lastPopupText, number, points);
                }
            }

            GUI.matrix = originalMatrix;
            GUI.color = originalColor;
        }

        private void Metric(float left, string caption, string value, Color accent)
        {
            Label(new Rect(left, 39, 108, 19), caption, small, Muted);
            Label(new Rect(left - 1, 58, 111, 37), value, number, accent);
        }

        private static GUIStyle MakeStyle(int size, FontStyle weight) =>
            new GUIStyle(GUI.skin.label) { font = PracticeStage.UiFont, fontSize = size, fontStyle = weight, padding = new RectOffset() };

        private static void Label(Rect rect, string value, GUIStyle style, Color color)
        {
            GUI.color = Color.white;
            style.normal.textColor = color;
            GUI.Label(rect, value, style);
        }

        private static void Fill(Rect rect, Color color)
        {
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
        }

        private void BeginPreviewCapture()
        {
            string[] args = Environment.GetCommandLineArgs();
            int flag = Array.IndexOf(args, "-arena-preview");
            if (flag < 0 || flag + 1 >= args.Length)
                return;

            isCapturing = true;
            Application.runInBackground = true;
            int frameFlag = Array.IndexOf(args, "-arena-frames");
            string frames = frameFlag >= 0 && frameFlag + 1 < args.Length
                ? Path.GetFullPath(args[frameFlag + 1])
                : null;
            StartCoroutine(CapturePractice(Path.GetFullPath(args[flag + 1]), frames));
        }

        private IEnumerator CapturePractice(string path, string frames)
        {
            yield return new WaitForSeconds(0.6f);
            Fire(view.ViewportPointToRay(new Vector3(0.45f, 0.88f)));
            yield return new WaitForSeconds(1.1f);
            if (shots != 1 || hits != 0 || pulses.Count != 0)
            {
                Debug.LogError("[PicoArena] Preview verification failed on the missed shot.");
                Application.Quit(1);
                yield break;
            }

            Coroutine recording = frames != null ? StartCoroutine(RecordHitFrames(frames)) : null;
            foreach (int index in new[] { 0, 1, 2, 3 })
            {
                var target = stage.Targets[index];
                desktopAim = view.WorldToScreenPoint(target.Body.position);
                Fire(view.ScreenPointToRay(desktopAim));
                yield return new WaitForSeconds(index == 3 ? 0.37f : 0.78f);
            }

            if (shots != 5 || hits != 4 || Score != 400 || ActiveChain != 4 || !stage.Targets[0].IsVisible)
            {
                Debug.LogError($"[PicoArena] Preview verification failed: {hits}/{shots}, {Score} points.");
                Application.Quit(1);
                yield break;
            }

            if (recording != null)
                yield return recording;
            yield return new WaitForSeconds(2.2f);
            desktopAim = view.WorldToScreenPoint(stage.Targets[4].Body.position);
            yield return new WaitForEndOfFrame();
            Texture2D frame = ScreenCapture.CaptureScreenshotAsTexture();
            if (frame.GetPixel(frame.width / 3, frame.height / 3).maxColorComponent < 0.02f)
            {
                Destroy(frame);
                Debug.LogError("[PicoArena] Preview captured an empty frame.");
                Application.Quit(1);
                yield break;
            }
            File.WriteAllBytes(path, frame.EncodeToPNG());
            Destroy(frame);

            roundTime = RoundDuration - 0.05f;
            yield return new WaitForSeconds(0.14f);
            Fire(view.ScreenPointToRay(desktopAim));
            bool ended = Finished && shots == 5;
            ResetRound();
            bool success = ended && shots == 0 && hits == 0 && ActiveChain == 0 && Seconds == 45
                && stage.Targets.TrueForAll(target => target.IsVisible);
            if (success)
                Debug.Log("[PicoArena] Verified miss, four hits, scoring, hit chain, target respawn, timeout and round reset.");
            else
                Debug.LogError("[PicoArena] Preview capture or round reset failed.");
            Application.Quit(success ? 0 : 1);
        }

        private IEnumerator RecordHitFrames(string folder)
        {
            Directory.CreateDirectory(folder);
            for (int frame = 0; frame < 38; frame++)
            {
                yield return new WaitForEndOfFrame();
                Texture2D image = ScreenCapture.CaptureScreenshotAsTexture();
                File.WriteAllBytes(Path.Combine(folder, $"frame-{frame:000}.jpg"), image.EncodeToJPG(82));
                Destroy(image);
                yield return new WaitForSecondsRealtime(0.0625f);
            }
        }
    }
}
