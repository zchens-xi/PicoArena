using System.Collections.Generic;
using UnityEngine;

namespace PicoArena
{
    public sealed partial class ArenaPractice
    {
        private bool onlineOvertime;
        private float onlineOverdriveUntil;
        private float onlineOverloadUntil;
        private int onlineTacticalSerial;
        private float guardianPulseUntil;
        private float nextTeammateCue;
        private string lastTeamSave;
        private Transform onlineOverdriveRing;
        private MeshRenderer[] proximityGround;
        private MeshRenderer[] proximityView;
        private MeshRenderer[] guardianEdges;
        private MaterialPropertyBlock tacticalProps;

        private bool OnlineOverdrive => AuthoritativeCombat && stageTime < onlineOverdriveUntil;
        private bool OnlineOverload => AuthoritativeCombat && stageTime < onlineOverloadUntil;
        private float OnlineChargeMultiplier => OnlineOverdrive ? 1.5f : 1f;
        private bool UseMinimalVst => !isDesktop && probe && probe.PassthroughRequested;

        private void ResetOnlineTactics()
        {
            onlineOvertime = false;
            onlineOverdriveUntil = onlineOverloadUntil = guardianPulseUntil = 0f;
            onlineTacticalSerial = 0;
            lastTeamSave = null;
        }

        private void ReceiveOnlineTactics(RoomStateDto room)
        {
            if (room.tactics == null)
                return;
            foreach (TacticalEventDto ev in room.tactics)
            {
                if (ev == null || ev.serial <= onlineTacticalSerial)
                    continue;
                onlineTacticalSerial = ev.serial;
                if (flowState != FlowState.Playing && room.state != "SUMMARY")
                    continue;
                if (ev.pos == null || ev.pos.Length != 3)
                    continue;
                var point = new Vector3(ev.pos[0], ev.pos[1], ev.pos[2]);
                Vector3 world = stage.Root.TransformPoint(point);
                bool actor = ev.actor == lanSync.LocalId;
                bool target = ev.target == lanSync.LocalId;
                switch (ev.kind)
                {
                    case "crossfire":
                        stage.PlayOnlineContact(world, view.transform.position, PracticeStage.Burst, diagonal: true);
                        audioFx?.PlayCrossfire(world);
                        if (actor || target || ev.team == lanSync.LocalTeam)
                            ShowCallout("交叉破击 · CROSSFIRE", PracticeStage.Burst, 1.2f);
                        break;
                    case "guardian":
                        if (ev.team == lanSync.LocalTeam)
                        {
                            string Name(string id) => CrewName(System.Array.Find(room.players ?? System.Array.Empty<RoomPlayerDto>(), p => p != null && p.id == id)?.name ?? "队友");
                            lastTeamSave = $"{Name(ev.actor)} 护住了 {Name(ev.target)}";
                        }
                        if (!actor && !target)
                            break;
                        guardianPulseUntil = stageTime + 0.62f;
                        audioFx?.PlayGuardianSave();
                        ShowCallout(lastTeamSave ?? "掩护格挡",
                            BuildAccentColor(), 1.3f);
                        break;
                    case "overdrive":
                        if (!actor)
                            break;
                        ultUsedCount++;
                        audioFx?.PlayDomainExpand(world);
                        ShowCallout("OVERDRIVE · 超载 6 秒", PracticeStage.Burst, 1.5f);
                        break;
                }
            }
        }

        private bool ShowOnlineSummaryStats()
        {
            var room = lanSync?.CurrentRoom;
            if (room?.players == null)
                return false;
            RoomPlayerDto me = null, mvp = null;
            foreach (RoomPlayerDto p in room.players)
            {
                if (p == null)
                    continue;
                if (p.id == lanSync.LocalId) me = p;
                if (p.id == room.mvpId) mvp = p;
            }
            if (me == null)
                return false;
            summaryGrade.text = mvp != null ? $"MVP · {mvp.name}" : "团队战术统计";
            summaryGrade.color = PracticeStage.Titanium;
            summaryBody.text = $"击倒 {me.ko}    ·    有效命中 {me.hits}    ·    破盾 {me.breaks}\n"
                + $"完美弹反 {me.parries}    ·    掩护 {me.saves}";
            if (mvp != null)
                summaryOnlineNote.text = $"MVP   {mvp.ko} K.O.  /  {mvp.hits} 命中  /  {mvp.breaks} 破盾  /  {mvp.parries + mvp.saves} 防守";
            return true;
        }

        private void InitializeTacticalAvatar(RemoteAvatarSlot avatar)
        {
            if (avatar.Core)
                avatar.Core.transform.localScale *= .58f;
            var renderers = new List<Renderer>();
            var shoulderPlates = new List<Transform>();
            foreach (Renderer renderer in avatar.Root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == avatar.NameTag.GetComponent<Renderer>() ||
                    (avatar.PetalRing && renderer.transform.IsChildOf(avatar.PetalRing)))
                    continue;
                renderers.Add(renderer);
                if (renderer.name == "Split ceramic shoulder plate" || renderer.name == "Shoulder Pauldron")
                    shoulderPlates.Add(renderer.transform);
            }
            avatar.BodyRenderers = renderers.ToArray();
            avatar.ShoulderPlates = shoulderPlates.ToArray();
            avatar.ShoulderScales = shoulderPlates.ConvertAll(part => part.localScale).ToArray();
            avatar.DepthCapsule = stage.CreatePrismDepthCapsule(avatar.Root);
            avatar.FootRing = stage.CreateTacticalRing(avatar.Root, "VST team marker", avatar.IsRedTeam, false);
            avatar.OverdriveRing = stage.CreateTacticalRing(avatar.Root, "Overdrive arcs", avatar.IsRedTeam, true);
            avatar.OverloadTag = CreateWorldLabel(avatar.Root, "破盾过载", Vector3.up * 2.12f, .060f, PracticeStage.Titanium);
            avatar.NameWidth = RemoteTagWidth(avatar.NameTag);
            avatar.OverloadWidth = RemoteTagWidth(avatar.OverloadTag);
            avatar.NameBacking = stage.CreateRemoteTagBacking(avatar.NameTag.transform, avatar.NameWidth, .094f);
            avatar.OverloadBacking = stage.CreateRemoteTagBacking(avatar.OverloadTag.transform, avatar.OverloadWidth, .088f);
            SetAvatarMinimal(avatar, false);
        }

        private void SetAvatarMinimal(RemoteAvatarSlot avatar, bool minimal)
        {
            if (avatar.Minimal != minimal)
            {
                avatar.Minimal = minimal;
                foreach (Renderer renderer in avatar.BodyRenderers)
                    if (renderer) renderer.forceRenderingOff = minimal;
            }
            bool tracked = avatar.HasInitialPose;
            if (avatar.DepthCapsule) avatar.DepthCapsule.SetActive(minimal && tracked);
            if (avatar.FootRing) avatar.FootRing.gameObject.SetActive(minimal && tracked);
        }

        private void SetFullFpvAvatars(bool full)
        {
            if (!UseMinimalVst)
                return;
            foreach (RemoteAvatarSlot avatar in remoteAvatars.Values)
                SetAvatarMinimal(avatar, !full && avatar.IsPhysicalPlayer);
        }

        private void UpdateAvatarTacticalVisuals(RemoteAvatarSlot avatar, RoomPlayerDto p, bool show)
        {
            avatar.IsPhysicalPlayer = !p.isBot && string.Equals(p.device, "PICO", System.StringComparison.OrdinalIgnoreCase);
            bool minimal = UseMinimalVst && avatar.IsPhysicalPlayer;
            SetAvatarMinimal(avatar, minimal);
            float height = Mathf.Max(.74f, avatar.Head.y + .08f);
            if (avatar.DepthCapsule && minimal)
            {
                avatar.DepthCapsule.transform.SetPositionAndRotation(
                    stage.Root.TransformPoint(new Vector3(avatar.Head.x, height * .5f, avatar.Head.z)), stage.Root.rotation);
                avatar.DepthCapsule.transform.localScale = new Vector3(.50f, height * .5f, .46f);
            }
            if (avatar.FootRing)
                avatar.FootRing.localPosition = Vector3.down * (avatar.Root.localPosition.y - .012f);
            PoseOverdriveRing(avatar.OverdriveRing, show && p.overdriveIn > 0f, new Vector3(0f, height * .51f, 0f));
        }

        private static float RemoteTagWidth(TextMesh tag) =>
            Mathf.Max(.25f, tag.GetComponent<Renderer>().localBounds.size.x + .060f);

        private void UpdateTeammateClearance(RemoteAvatarSlot avatar, bool teammate, Vector3 localView, float dt)
        {
            bool sameHalf = (avatar.Head.z >= ArenaSpace.CourtMidline) == (localView.z >= ArenaSpace.CourtMidline);
            float distance = Vector3.Distance(avatar.Head, localView);
            float name = teammate && sameHalf ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.68f, 1.60f, distance)) : 1f;
            float armor = 1f;
            if (teammate && sameHalf)
            {
                float shoulderY = avatar.HeadY - avatar.Root.localPosition.y - .24f;
                Vector3 left = avatar.Root.localPosition + avatar.Root.localRotation * new Vector3(-.34f, shoulderY, 0f);
                Vector3 right = avatar.Root.localPosition + avatar.Root.localRotation * new Vector3(.34f, shoulderY, 0f);
                float shoulderDistance = Mathf.Min(distance, Mathf.Min(Vector3.Distance(localView, left), Vector3.Distance(localView, right)));
                armor = Mathf.SmoothStep(.07f, 1f, Mathf.InverseLerp(.63f, .90f, shoulderDistance));
            }
            float blend = 1f - Mathf.Exp(-22f * dt);
            avatar.NameClearance = Mathf.Lerp(avatar.NameClearance, name, blend);
            avatar.NearArmorScale = Mathf.Lerp(avatar.NearArmorScale, armor, blend);
            if (avatar.PetalRing)
                avatar.PetalRing.localScale = Vector3.one * avatar.NearArmorScale;
            for (int i = 0; i < avatar.ShoulderPlates.Length; i++)
                avatar.ShoulderPlates[i].localScale = avatar.ShoulderScales[i] * avatar.NearArmorScale;
            // AnimateHumanoid restores the model's nominal scale before this visual-only adjustment.
            if (avatar.Root.TryGetComponent(out HumanoidRig rig) && rig.AvatarRoot)
                rig.AvatarRoot.localScale *= avatar.NearArmorScale;
        }

        private void UpdateAvatarTags(RemoteAvatarSlot avatar, bool overloaded)
        {
            float height = avatar.HasInitialPose ? avatar.HeadY - avatar.Root.localPosition.y + .21f : 1.88f;
            Color team = avatar.IsRedTeam ? PracticeStage.Crimson : PracticeStage.Cyan;
            PositionAvatarTag(avatar.NameTag, avatar.NameBacking, avatar.NameWidth, height, team, avatar.NameClearance);
            if (!overloaded)
                avatar.OverloadTag.gameObject.SetActive(false);
            else
            {
                Color tint = Color.Lerp(PracticeStage.Titanium, PracticeStage.Crimson, .30f + .23f * Mathf.Sin(stageTime * 22f));
                PositionAvatarTag(avatar.OverloadTag, avatar.OverloadBacking, avatar.OverloadWidth, height + .15f,
                    tint, avatar.NameClearance);
            }
        }

        private void PositionAvatarTag(TextMesh tag, MeshRenderer backing, float width, float height, Color tint, float opacity)
        {
            Transform label = tag.transform;
            label.localPosition = Vector3.up * height;
            Vector3 projected = view.WorldToViewportPoint(label.position);
            float edge = Mathf.Min(Mathf.Min(projected.x, 1f - projected.x), Mathf.Min(projected.y, 1f - projected.y));
            float alpha = opacity * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.025f, .085f, edge));
            bool visible = projected.z > view.nearClipPlane && alpha > .02f;
            if (tag.gameObject.activeSelf != visible)
                tag.gameObject.SetActive(visible);
            if (!visible)
                return;

            float scale = Mathf.Min(1f, (2f * projected.z * Mathf.Tan(3f * Mathf.Deg2Rad)) / width);
            label.localScale = Vector3.one * (scale * Mathf.Lerp(.62f, 1f, opacity));
            label.rotation = ArenaSpace.SafeLookRotation(label.position - view.transform.position, Vector3.up, label.rotation);
            tag.color = PracticeStage.WithAlpha(tint, alpha);
            tacticalProps ??= new MaterialPropertyBlock();
            tacticalProps.SetColor(JuiceColorId, PracticeStage.WithAlpha(PracticeStage.Obsidian, alpha * .84f));
            backing.SetPropertyBlock(tacticalProps);
        }

        private void PoseOverdriveRing(Transform ring, bool show, Vector3 position)
        {
            if (!ring)
                return;
            ring.gameObject.SetActive(show);
            if (!show)
                return;
            ring.localPosition = position;
            ring.localRotation = Quaternion.Euler(16f, stageTime * 118f, 12f);
            ring.localScale = Vector3.one * (1f + .08f * Mathf.Sin(stageTime * 17f));
        }

        private void UpdateTeammateSafety()
        {
            bool active = AuthoritativeCombat && flowState == FlowState.Playing && !MatchPaused && isReady && view;
            if (active && OnlineOverdrive && !onlineOverdriveRing)
                onlineOverdriveRing = stage.CreateTacticalRing(stage.Root, "Local overdrive arcs", LocalPrismRed, true);
            if (view)
                PoseOverdriveRing(onlineOverdriveRing, active && OnlineOverdrive,
                    stage.Root.InverseTransformPoint(view.transform.position) + Vector3.down * .56f);

            bool guardian = active && stageTime < guardianPulseUntil;
            if (guardian && guardianEdges == null)
                guardianEdges = CreateWarningPair(view.transform, "Guardian edge");
            SetWarningPair(guardianEdges, guardian, Vector3.zero, false, BuildAccentColor(),
                guardian ? .82f * Mathf.Clamp01((guardianPulseUntil - stageTime) / .32f) : 0f);

            bool liveMr = active && !isDesktop && !IsOnlineDead && lanSync.CurrentRoom?.players != null;
            float nearest = .85f;
            Vector3 head = Vector3.zero, near = Vector3.zero;
            if (liveMr)
            {
                head = stage.Root.InverseTransformPoint(view.transform.position);
                if (!ArenaSpace.InOpposingHalf(head.z, LocalPrismRed))
                {
                    foreach (RoomPlayerDto p in lanSync.CurrentRoom.players)
                    {
                        if (p == null || !p.online || !p.located || !p.alive || p.team != lanSync.LocalTeam ||
                            (!p.isBot && p.device != "PICO") || p.id == lanSync.LocalId || !lanSync.RemotePoses.TryGetValue(p.id, out RemotePoseState pose) ||
                            !pose.Valid || ArenaLanSync.GetMonoSec() - pose.ArrivedMonoSec > .25f ||
                            ArenaSpace.InOpposingHalf(pose.HeadPos.z, LocalPrismRed))
                            continue;
                        Vector3 delta = pose.HeadPos - head;
                        delta.y = 0f;
                        if (delta.magnitude < nearest)
                        {
                            nearest = delta.magnitude;
                            near = delta;
                        }
                    }
                }
            }

            bool warning = nearest < .85f;
            if (warning && proximityGround == null)
            {
                proximityGround = CreateWarningPair(stage.Root, "Teammate floor warning");
                proximityView = CreateWarningPair(view.transform, "Teammate peripheral warning");
            }
            if (warning)
            {
                Vector3 aim = near.sqrMagnitude > .001f ? near.normalized : Vector3.forward;
                Vector3 foot = new Vector3(head.x, .018f, head.z) + aim * Mathf.Max(.21f, nearest * .5f);
                Vector3 relative = view.transform.InverseTransformDirection(stage.Root.TransformDirection(aim));
                float intensity = Mathf.SmoothStep(0f, 1f, (.85f - nearest) / .35f);
                Quaternion facing = ArenaSpace.SafeLookRotation(aim, Vector3.up);
                SetWarningPair(proximityGround, true, foot, true, BuildAccentColor(), intensity * .65f, facing);
                SetWarningPair(proximityView, true, Vector3.right * (relative.x < 0f ? -.16f : .16f),
                    false, BuildAccentColor(), intensity * .72f);
                if (nearest < .60f && stageTime >= nextTeammateCue)
                {
                    nextTeammateCue = stageTime + .72f;
                    audioFx?.PlayTeammateProximity(stage.Root.TransformPoint(head + near));
                }
            }
            else
            {
                SetWarningPair(proximityGround, false, default, true, default, 0f);
                SetWarningPair(proximityView, false, default, false, default, 0f);
            }
        }

        private MeshRenderer[] CreateWarningPair(Transform parent, string label) => new[]
        {
            stage.WristSegment(parent, label, stage.ShieldEdge),
            stage.WristSegment(parent, label, stage.ShieldEdge)
        };

        private void SetWarningPair(MeshRenderer[] pair, bool show, Vector3 origin, bool floor,
            Color tint, float alpha, Quaternion heading = default)
        {
            if (pair == null)
                return;
            tacticalProps ??= new MaterialPropertyBlock();
            tacticalProps.SetColor(JuiceColorId, PracticeStage.WithAlpha(tint, alpha));
            for (int i = 0; i < pair.Length; i++)
            {
                MeshRenderer mark = pair[i];
                mark.gameObject.SetActive(show);
                if (!show)
                    continue;
                float side = i == 0 ? -1f : 1f;
                mark.transform.localPosition = origin + (floor
                    ? heading * (Vector3.right * side * .11f)
                    : new Vector3(Mathf.Approximately(origin.x, 0f) ? side * .28f : side * .035f, -.115f, .40f));
                mark.transform.localRotation = floor
                    ? heading * Quaternion.Euler(90f, side * -22f, 0f)
                    : Quaternion.Euler(0f, 0f, side * 18f);
                mark.transform.localScale = floor ? new Vector3(.22f, .026f, .006f) : new Vector3(.072f, .007f, .003f);
                mark.SetPropertyBlock(tacticalProps);
            }
        }
    }
}
