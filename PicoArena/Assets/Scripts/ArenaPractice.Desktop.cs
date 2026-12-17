using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace PicoArena
{
    public sealed partial class ArenaPractice
    {
        private static readonly Color Ink = PracticeStage.WithAlpha(PracticeStage.Obsidian, 0.96f);
        private static readonly Color InkElevated = PracticeStage.WithAlpha(PracticeStage.Obsidian, 0.88f);
        private static readonly Color Line = Color.Lerp(PracticeStage.Obsidian, PracticeStage.Titanium, 0.24f);
        private static readonly Color Muted = Color.Lerp(PracticeStage.Obsidian, PracticeStage.Titanium, 0.76f);
        private GUIStyle heading;
        private GUIStyle number;
        private GUIStyle text;
        private GUIStyle small;
        private bool isCapturing;
        private string gridCaption;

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

            if (!string.IsNullOrEmpty(gridCaption))
            {
                Color saved = GUI.color;
                Fill(new Rect(16, 16, 465, 46), Ink);
                Fill(new Rect(16, 16, 4, 46), PracticeStage.Cyan);
                Label(new Rect(32, 25, 430, 32), gridCaption, text, PracticeStage.Titanium);
                GUI.color = saved;
                return;
            }

            Matrix4x4 originalMatrix = GUI.matrix;
            Color originalColor = GUI.color;
            const float LayoutWidth = 1440f;
            float scale = Mathf.Max(0.001f, Screen.width / LayoutWidth);
            float height = Screen.height / scale;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));

            if (!isCapturing && IsMenuHoverState)
            {
                // The menu itself shows the current setup, connection or final score.
                // Keep combat metrics and the match timer out of these screens.
                if (flowState == FlowState.PracticeSetup)
                {
                    Fill(new Rect(28, 26, 598, 46), Ink);
                    Fill(new Rect(28, 26, 4, 46), PracticeStage.Cyan);
                    Label(new Rect(46, 37, 570, 28), $"单人布阵   ·   假人 {PlacedDummyCount}/3    |    血量 {practiceDummyHp} 格    |    {PracticeDifficultyName}    |    加距 +{practiceExtraDistance} 米",
                        text, Color.white);
                    Fill(new Rect(28, height - 72, 598, 44), Ink);
                    Label(new Rect(46, height - 62, 570, 26), "左键 / X 放置   ·   - / = 血量   ·   F1–F3 难度   ·   G 加距   ·   Esc 返回", text, Muted);
                }
                if (desktopCalloutTimer > 0f && !string.IsNullOrEmpty(desktopCalloutText))
                {
                    bool setup = flowState == FlowState.PracticeSetup;
                    float left = setup ? 28f : (LayoutWidth - 598f) * .5f;
                    float top = setup ? 76f : 4f;
                    Fill(new Rect(left, top, 598, 40), Ink);
                    Fill(new Rect(left, top, 4, 40), desktopCalloutColor);
                    Label(new Rect(left + 18, top + 8, 574, 28), desktopCalloutText, text, Color.white);
                }
                DrawAimFeedback(LayoutWidth, height, scale);
                GUI.matrix = originalMatrix;
                GUI.color = originalColor;
                return;
            }

            if (!isCapturing && !fpsMouseLocked && (flowState == FlowState.Playing || flowState == FlowState.Countdown))
            {
                string controls = desktopLanMode ? "左键继续操作   ·   M 离开房间" : "左键继续操作   ·   再按 Esc 返回菜单";
                Fill(new Rect(546, height - 132, 348, 46), Ink);
                Label(new Rect(570, height - 121, 316, 26), controls, text, PracticeStage.Cyan);
            }

            // Red edge vignette when hit by enemy orb
            if (DamageFeedback > 0f)
            {
                Color flash = PracticeStage.WithAlpha(PracticeStage.Crimson, DamageFeedback * 0.34f);
                Fill(new Rect(0, 0, LayoutWidth, 24), flash);
                Fill(new Rect(0, height - 24, LayoutWidth, 24), flash);
                Fill(new Rect(0, 24, 24, height - 48), flash);
                Fill(new Rect(LayoutWidth - 24, 24, 24, height - 48), flash);
            }

            if (CrewScene)
            {
                // The score and radio live in world space; keep desktop interaction,
                // charge, contact and system feedback rather than drawing the old HUD twice.
                bool live = flowState == FlowState.Playing || flowState == FlowState.Countdown;
                if (live)
                    DrawAimFeedback(LayoutWidth, height, scale);
                if (!isCapturing && (desktopCalloutTimer > 0f || !string.IsNullOrEmpty(lanSync.RoomError)))
                {
                    string notice = !string.IsNullOrEmpty(lanSync.RoomError) ? lanSync.RoomError : desktopCalloutText;
                    if (!string.IsNullOrEmpty(notice))
                    {
                        Fill(new Rect(360, 22, 720, 40), Ink);
                        Label(new Rect(375, 30, 690, 26), notice, text, Color.white);
                    }
                }
                GUI.matrix = originalMatrix;
                GUI.color = originalColor;
                return;
            }

            Fill(new Rect(32, 26, 372, 80), Ink);
            Fill(new Rect(32, 26, 372, 1), Line);
            Fill(new Rect(32, 26, 4, 80), IsOverdrive ? PracticeStage.Gold : PracticeStage.Cyan);
            Label(new Rect(50, 34, 344, 36), "PICO ARENA", heading, Color.white);
            string rttTag = (lanSync != null && lanSync.RttMs > 0.1f) ? $" · {Mathf.RoundToInt(lanSync.RttMs)}ms" : "";
            string subTitle = (lanSync != null && lanSync.InRoom)
                ? $"3v3 {lanSync.RemoteLabel} · {(lanSync.LocalTeam == 0 ? "蓝队" : "红队")}{rttTag}"
                : parryLesson != ParryLesson.Off ? "第一次弹反 · 不限时练习"
                : (pveMode ? $"单人自由训练 · 剩余{PlacedDummyCount}假人 · {PracticeDifficultyName}" : (IsOverdrive ? "双倍积分时间 ×2" : "MR 混合现实竞技场 · 3v3与单人训练"));
            Color subColor = (lanSync != null && lanSync.InRoom) ? PracticeStage.Gold
                : (pveMode ? PracticeStage.Crimson : (IsOverdrive ? PracticeStage.Gold : Muted));
            Label(new Rect(51, 75, 296, 20), subTitle, small, subColor);

            if (selectedMode == ArenaMode.LanDuel)
                DrawOnlineDesktopHud(lanSync?.CurrentRoom);
            else if (parryLesson != ParryLesson.Off)
            {
                Fill(new Rect(518, 26, 404, 84), Ink);
                Fill(new Rect(518, 26, 404, 2), PracticeStage.ShieldBlue);
                Label(new Rect(538, 38, 360, 18), "教学进度", small, Muted);
                Label(new Rect(538, 58, 360, 40), LessonStep, heading, PracticeStage.Titanium);
            }
            else
            {
                var clock = OnlineOverdrive || onlineOvertime ? PracticeStage.Burst
                    : IsOverdrive ? PracticeStage.Gold : (Seconds <= 10 ? PracticeStage.Amber : PracticeStage.Cyan);
                Fill(new Rect(612, 26, 216, 84), Ink);
                Fill(new Rect(612, 26, 216, 2), clock);
                string clockLabel = onlineOvertime ? "GOLDEN POINT" : IsOverdrive ? "双倍积分 ×2" : "剩余时间";
                Label(new Rect(629, 36, 160, 19), clockLabel, small, onlineOvertime ? PracticeStage.Burst : Muted);
                Label(new Rect(628, 55, 183, 35), $"{Seconds / 60}:{Seconds % 60:00}", number, Color.white);
                Fill(new Rect(629, 96, 182, 4), InkElevated);
                float timeRatio = Mathf.Clamp01(1f - roundTime / Mathf.Max(1f, CurrentRoundLimit));
                Fill(new Rect(629, 96, 182 * timeRatio, 4), clock);

                Fill(new Rect(934, 26, 474, 84), Ink);
                Fill(new Rect(934, 26, 474, 2), Color.Lerp(Line, PracticeStage.Cyan, HitFeedback));
                Metric(950, "积分", Score.ToString("000"), Color.Lerp(PracticeStage.Cyan, Color.white, HitFeedback));
                Metric(1078, "命中 / 发射", $"{hits} / {shots}", Color.white);
                Metric(1210, "连击", ActiveChain > 1 ? $"×{ActiveChain}" : "–", PracticeStage.Amber);
                Metric(1312, "护盾", shieldHp > 0 ? new string('■', shieldHp) : "冷却", shieldHp > 0 ? PracticeStage.ShieldBlue : PracticeStage.Crimson);
                Fill(new Rect(1062, 40, 1, 46), Line);
                Fill(new Rect(1194, 40, 1, 46), Line);
                Fill(new Rect(1296, 40, 1, 46), Line);
                Fill(new Rect(950, 97, 442, 4), InkElevated);
                float ultFrac = Mathf.Clamp01(ultMeter / 100f);
                Fill(new Rect(950, 97, 442 * ultFrac, 4), ultMeter >= 100f ? PracticeStage.Gold : PracticeStage.NeonPurple);

            }

            Fill(new Rect(32, height - 71, 1080, 42), Ink);
            Fill(new Rect(32, height - 72, 1080, 1), Line);
            string hint = parryLesson != ParryLesson.Off ? LessonHint + "   ·   Esc 解锁鼠标"
                : $"WASD移动 · 空格跳 · Shift蹲 · 左键射击/蓄力 · 右键护盾弹反 · 1/2/3流派({BuildDisplayName}) · Q大招({Mathf.FloorToInt(ultMeter)}%) · Esc解锁";
            Label(new Rect(49, height - 66, 1055, 31), hint, text, Muted);

            string roomError = lanSync != null ? lanSync.RoomError : "";
            bool showRoomError = !isCapturing && !string.IsNullOrEmpty(roomError)
                && (flowState == FlowState.OnlineRoomBrowse || flowState == FlowState.OnlineRoomWait);

            if (!isCapturing && MatchPaused)
            {
                string pauseLine = lanSync != null && lanSync.HasRoomTraffic
                    ? "比赛已暂停 · 等待设备恢复定位"
                    : "连接已中断 · 正在重新连接";
                Fill(new Rect(430, 126, 580, 44), Ink);
                Fill(new Rect(430, 126, 4, 44), PracticeStage.Crimson);
                Label(new Rect(448, 136, 546, 26), pauseLine, text, PracticeStage.Crimson);
            }
            else if (showRoomError)
            {
                Fill(new Rect(430, 126, 580, 44), Ink);
                Fill(new Rect(430, 126, 4, 44), PracticeStage.Crimson);
                Label(new Rect(448, 136, 546, 26), $"联机提示：{roomError}", text, PracticeStage.Crimson);
            }
            else if (!isCapturing && desktopCalloutTimer > 0f && !string.IsNullOrEmpty(desktopCalloutText))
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

            string status = MatchPaused
                ? (lanSync != null && lanSync.HasRoomTraffic ? "比赛暂停 · 等待定位" : "连接中断 · 重连中")
                : showRoomError ? "加入房间失败"
                : flowState == FlowState.Title ? "开始界面 · 点击面板"
                : flowState == FlowState.ModeSelect ? "选择游戏模式"
                : flowState == FlowState.PracticeSetup ? $"布阵中 ({PlacedDummyCount}/3)"
                : flowState == FlowState.OnlineRoomBrowse ? "联机房间大厅"
                : flowState == FlowState.OnlineRoomWait ? "等待云控台开始"
                : flowState == FlowState.Countdown ? "准备开始..."
                : parryLesson != ParryLesson.Off ? "弹反练习"
                : Finished ? "对局结算"
                : IsOnlineDead ? "复活倒计时..."
                : OnlineOverdrive ? "OVERDRIVE"
                : OnlineOverload ? "破盾过载"
                : onlineOvertime ? "GOLDEN POINT"
                : IsOverdrive ? "双倍积分 ×2"
                : "战斗进行中";
            var statusColor = (MatchPaused || showRoomError) ? PracticeStage.Crimson
                : Finished ? PracticeStage.Amber
                : OnlineOverdrive || onlineOvertime ? PracticeStage.Burst
                : OnlineOverload ? PracticeStage.Crimson
                : IsOverdrive ? PracticeStage.Gold : PracticeStage.Cyan;
            Fill(new Rect(1176, height - 71, 232, 42), Ink);
            Fill(new Rect(1176, height - 72, 232, 1), Line);
            Fill(new Rect(1192, height - 53, 5, 5), statusColor);
            Label(new Rect(1207, height - 62, 185, 24), status, small, statusColor);

            DrawAimFeedback(LayoutWidth, height, scale);
            GUI.matrix = originalMatrix;
            GUI.color = originalColor;
        }

        private void DrawAimFeedback(float LayoutWidth, float height, float scale)
        {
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

            if (HitFeedback > 0f && !Finished && !IsMenuHoverState)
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

        }

        private void DrawOnlineDesktopHud(RoomStateDto room)
        {
            Fill(new Rect(423, 26, 493, 84), Ink);
            Fill(new Rect(423, 26, 4, 84), PracticeStage.Crimson);
            Fill(new Rect(912, 26, 4, 84), PracticeStage.Cyan);
            Metric(443, "红队 K.O.", room != null ? room.redScore.ToString() : "–", PracticeStage.Crimson);
            Metric(801, "蓝队 K.O.", room != null ? room.blueScore.ToString() : "–", PracticeStage.Cyan);
            Fill(new Rect(555, 43, 1, 47), Line);
            Fill(new Rect(782, 43, 1, 47), Line);
            string phase = onlineOvertime ? "GOLDEN POINT · 决胜加时" : "剩余时间";
            string clock = room == null ? "--:--" : $"{Seconds / 60:00}:{Seconds % 60:00}";
            Label(new Rect(620, 32, 158, 20), phase, small, onlineOvertime ? PracticeStage.Burst : Muted);
            Label(new Rect(625, 51, 145, 34), clock, number, PracticeStage.Titanium);
            if (room != null)
                Label(new Rect(626, 86, 123, 18), $"目标 {room.rules?.winKo ?? onlineWinKo} K.O.", small, Muted);

            Fill(new Rect(934, 26, 474, 84), Ink);
            Fill(new Rect(934, 26, 474, 2), OnlineOverdrive ? PracticeStage.Burst : Line);
            Color team = LocalPrismRed ? PracticeStage.Crimson : PracticeStage.Cyan;
            Metric(950, "护翼", $"{localPetals}/{CurrentMaxPetals}", team);
            Metric(1092, "护盾", $"{shieldHp}/{EffectiveMaxShield}", team);
            Metric(1236, OnlineOverdrive ? "OVERDRIVE · 激活" : "OVERDRIVE", $"{Mathf.FloorToInt(ultMeter)}%",
                OnlineOverdrive || ultMeter >= 100f ? PracticeStage.Burst : PracticeStage.Titanium);
            Fill(new Rect(1077, 40, 1, 50), Line);
            Fill(new Rect(1222, 40, 1, 50), Line);
            DrawDesktopSegments(950, localPetals, CurrentMaxPetals, team);
            DrawDesktopSegments(1092, shieldHp, EffectiveMaxShield, team);
            Fill(new Rect(1236, 98, 153, 4), Line);
            Fill(new Rect(1236, 98, 153 * Mathf.Clamp01(ultMeter / 100f), 4),
                OnlineOverdrive || ultMeter >= 100f ? PracticeStage.Burst : team);
        }

        private static void DrawDesktopSegments(float left, int active, int count, Color tint)
        {
            float step = 111f / Mathf.Max(1, count);
            for (int i = 0; i < count; i++)
                Fill(new Rect(left + i * step, 98, step - 3f, 4), i < active ? tint : Line);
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
            int grid = Array.IndexOf(args, "-arena-v21-grid");
            if (grid >= 0 && grid + 1 < args.Length)
            {
                isCapturing = true;
                StartCoroutine(CapturePrismGrid(Path.GetFullPath(args[grid + 1])));
                return;
            }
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

        private IEnumerator CapturePrismGrid(string path)
        {
            yield return new WaitForSecondsRealtime(0.45f);
            int width = Screen.width, height = Screen.height;
            var grid = new Texture2D(width * 2, height * 2, TextureFormat.RGB24, false);
            stage.SetPreviewVenue(false);
            foreach (var target in stage.Targets)
                target.Body.gameObject.SetActive(false);
            view.fieldOfView = 54f;

            gridCaption = "01  /  18° 斜切空间主菜单";
            EnterModeSelect();
            PlaceGridCamera(new Vector3(0f, 1.48f, -0.27f), new Vector3(0f, 1.40f, 2.46f));
            yield return CapturePrismTile(grid, 0, height, width, height);

            gridCaption = "02  /  腕表、裂纹护盾与满蓄旋刃棱梭";
            HideAllMenuRoots();
            selectedMode = ArenaMode.TargetDrill;
            flowState = FlowState.Playing;
            PlaceGridCamera(new Vector3(0f, 1.57f, 0f), new Vector3(0f, 1.32f, 1f));
            var shieldPos = stage.Root.TransformPoint(new Vector3(-0.31f, 1.35f, 1.15f));
            shieldHp = 1;
            UpdateShieldPose(true, shieldPos, stage.Root.rotation);
            stage.MarkShieldContact(shieldVisual, shieldPos + Vector3.up * 0.08f, stageTime);
            stage.UpdateShieldColor(shieldVisual, 1, 3, stageTime);
            charging = true;
            chargeElapsed = ChargeMaxTime;
            UpdateLeftWristHud(true, stage.Root.TransformPoint(new Vector3(-0.30f, 1.18f, 0.73f)), stage.Root.rotation);
            // Capture the steady full-charge pose after the brief lime pulse.
            wasFullyCharged = true;
            fullChargeFlashUntil = stageTime;
            UpdateRightGauntlet(true, stage.Root.TransformPoint(new Vector3(0.33f, 1.27f, 0.70f)),
                stage.Root.TransformDirection(new Vector3(0.15f, 0.13f, 1f)));
            yield return CapturePrismTile(grid, width, height, width, height);

            gridCaption = "03  /  炽焰朱橘靶机与受击护翼碎裂";
            UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
            UpdateLeftWristHud(false, default, Quaternion.identity);
            UpdateRightGauntlet(false, default, Vector3.forward);
            charging = false;
            chargeElapsed = 0f;
            selectedMode = ArenaMode.PveCampaign;
            pveMode = true;
            practiceDummyHp = 4;
            PlaceGridCamera(new Vector3(0f, 1.42f, -0.36f), new Vector3(0.05f, 1.20f, 2.68f));
            practiceDifficulty = PracticeDifficulty.Easy;
            SpawnPracticeDummy(new Vector3(-0.35f, 0f, 2.94f), new Vector3(0f, 1.42f, -0.36f));
            var dummy = pveOpponents[0];
            dummy.SetTelegraph(true);
            dummy.FireAt = stageTime + 8f;
            dummy.Core.sharedMaterial = stage.EnemyOrb;

            var drone = stage.Targets[0].Body;
            drone.localPosition = new Vector3(0.69f, 1.44f, 2.08f);
            drone.gameObject.SetActive(true);
            Vector3 aim = dummy.Body.localPosition + Vector3.up * DummyHitHeight;
            var hitRay = new Ray(aim + Vector3.back, Vector3.forward);
            bool didHit = TryHitPveDrone(hitRay, 2f, new Pulse(null, Vector3.forward, false, ShotRadius), out _);
            if (!didHit)
            {
                Destroy(grid);
                Debug.LogError("[PicoArena] Prism grid: target did not take damage.");
                Application.Quit(1);
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.12f);
            yield return CapturePrismTile(grid, 0, 0, width, height);

            gridCaption = "04  /  常驻安全边线 · 桌面模拟视角";
            ClearPveOpponents();
            ClearEffects();
            drone.gameObject.SetActive(false);
            selectedMode = ArenaMode.TargetDrill;
            pveMode = false;
            started = false;
            view.fieldOfView = 61f;
            PlaceGridCamera(new Vector3(-1.25f, 2.79f, -3.04f), new Vector3(0.14f, 0.13f, 1.62f));
            stage.SetCourtSafety(true, new Vector3(-0.86f, 0f, ArenaSpace.CourtMidline), Vector3.right,
                0.95f, false, view.transform, preview: true);
            yield return CapturePrismTile(grid, width, 0, width, height);

            grid.Apply(false);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, grid.EncodeToPNG());
            Destroy(grid);
            Debug.Log($"[PicoArena] Prism verification grid saved: {path}");
            Application.Quit(0);
        }

        private IEnumerator CapturePrismTile(Texture2D grid, int x, int y, int width, int height)
        {
            yield return new WaitForEndOfFrame();
            var tile = ScreenCapture.CaptureScreenshotAsTexture();
            if (tile.width != width || tile.height != height)
            {
                Destroy(tile);
                throw new InvalidOperationException("Preview resolution changed during the four-panel capture.");
            }
            grid.SetPixels32(x, y, width, height, tile.GetPixels32());
            Destroy(tile);
        }

        private void PlaceGridCamera(Vector3 position, Vector3 aim)
        {
            Vector3 localDirection = aim - position;
            view.transform.SetPositionAndRotation(stage.Root.TransformPoint(position),
                stage.Root.rotation * ArenaSpace.SafeLookRotation(localDirection, Vector3.up));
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
