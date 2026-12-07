using System;
using System.Collections.Generic;
using UnityEngine;

namespace PicoArena
{
    public sealed class ArenaAudio
    {
        internal const int SampleRate = 48000;
        private const int PoolSize = 14;
        private const float MinSpatialDistance = 0.85f;
        private const float MaxSpatialDistance = 16.0f;
        private const float ClampedDopplerLevel = 0.15f;

        private enum VoicePriority
        {
            AmbientWhoosh = 0,
            Combat = 1,
            Critical = 2
        }

        private sealed class SpatialVoice
        {
            internal GameObject Go;
            internal AudioSource Source;
            internal VoicePriority Priority;
            internal float BusyUntil;
        }

        internal static ArenaAudio Active { get; private set; }

        public bool BattlePulseEnabled { get; set; } = true;
        public int SampleRateHz => SampleRate;
        public int PoolCapacity => poolVoices.Length;
        public int ActiveSpatialVoiceCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < poolVoices.Length; i++)
                {
                    if (poolVoices[i] != null && poolVoices[i].Source && poolVoices[i].Source.isPlaying)
                        count++;
                }
                if (shieldHumSource && shieldHumSource.isPlaying) count++;
                if (chargeHumSource && chargeHumSource.isPlaying) count++;
                return count;
            }
        }
        public bool IsPicoSpatializerActive { get; private set; }

        private readonly Transform host;
        private readonly GameObject poolRoot;
        private readonly SpatialVoice[] poolVoices = new SpatialVoice[PoolSize];
        private readonly AudioSource shieldHumSource;
        private readonly AudioSource chargeHumSource;
        private readonly AudioSource pulseKickSource;
        private readonly AudioSource pulseBassSource;
        private readonly AudioSource uiSource;
        private readonly AudioSource voiceSource;
        private readonly AudioSource stingerSource;
        internal readonly List<AudioClip> ownedClips = new List<AudioClip>(40);

        internal AudioSource GetPoolSource(int index) =>
            (index >= 0 && index < poolVoices.Length && poolVoices[index] != null) ? poolVoices[index].Source : null;

        private readonly AudioClip rapidShot;
        private readonly AudioClip chargedShot;
        private readonly AudioClip chargeStartClip;
        private readonly AudioClip chargeHumLoop;
        private readonly AudioClip shieldHumLoop;
        private readonly AudioClip shieldDeployChime;
        private readonly AudioClip hitTone;
        private readonly AudioClip blastHit;
        private readonly AudioClip bonusHit;
        private readonly AudioClip enemyFire;
        private readonly AudioClip shieldBlock;
        private readonly AudioClip shieldBreak;
        private readonly AudioClip bulwarkHit;
        private readonly AudioClip bulwarkBreak;
        private readonly AudioClip playerDamaged;
        private readonly AudioClip petalDropClip;
        private readonly AudioClip dodgeWhoosh;
        private readonly AudioClip dashBurstClip;
        private readonly AudioClip orbWhooshClip;
        private readonly AudioClip koFinisherClip;
        private readonly AudioClip domainExpand;
        private readonly AudioClip domainCollapse;
        private readonly AudioClip holdTickClip;
        private readonly AudioClip holdCompleteClip;
        private readonly AudioClip holdCancelClip;
        private readonly AudioClip pvePlaceClip;
        private readonly AudioClip pveSpawnClip;
        private readonly AudioClip pveTelegraphClip;
        private readonly AudioClip uiHoverClip;
        private readonly AudioClip uiSliderClip;
        private readonly AudioClip menuClickClip;
        private readonly AudioClip countdownTick;
        private readonly AudioClip countdownGo;
        private readonly AudioClip victoryFanfare;
        private readonly AudioClip defeatTone;
        private readonly AudioClip bossAlarm;
        private readonly AudioClip bossPhase2;
        private readonly AudioClip pulseKick;
        private readonly AudioClip pulseBass;
        private readonly AudioClip pulseTick;

        private readonly Dictionary<string, AudioClip> voiceCues = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);

        private ArenaProbe boundProbe;
        private Vector3 cachedHeadPos = new Vector3(0f, 1.6f, 0f);
        private Vector3 cachedRightHandPos = new Vector3(0.22f, 1.25f, 0.35f);
        private Vector3 cachedLeftHandPos = new Vector3(-0.22f, 1.25f, 0.35f);
        private Vector3 cachedShieldPos = new Vector3(0f, 1.3f, 0.65f);
        private bool prevShieldActive;
        private bool pulseActive;
        private float pulseTimer;
        private float pulseFade;
        private int pulseStep;
        private float lastHoldTickTime = -10f;
        private float lastHoldProgress = -1f;
        private float lastWhooshTime = -10f;
        private bool disposed;

#if UNITY_ANDROID && !UNITY_EDITOR
        internal delegate bool AndroidSpatializerInitDelegate(
            AudioListener listener,
            GameObject[] spatialObjects,
            GameObject poolRoot,
            float minDistance,
            float maxDistance,
            out Component ownedContext);

        internal static AndroidSpatializerInitDelegate androidSpatializerInitHook;
        private Component ownedSpatializerContext;
#endif

        private readonly AudioClip drawCue;
        private readonly AudioClip parryCue;
        private readonly AudioClip boundaryCue;
        private readonly AudioClip crossfireCue, guardianCue, teammateCue;

        public ArenaAudio(Transform host)
        {
            this.host = host;
            if (Active == null)
                Active = this;

            AnimationCurve rolloff = new AnimationCurve(
                new Keyframe(0f, 1f),
                new Keyframe(0.055f, 1f),
                new Keyframe(0.25f, 0.45f),
                new Keyframe(0.55f, 0.16f),
                new Keyframe(1f, 0.015f));

            // World-anchored 3D pool root so head rotation never drags world-space sound sources
            poolRoot = new GameObject("HADO 3D Audio Pool");

            for (int i = 0; i < PoolSize; i++)
            {
                var go = new GameObject($"Voice3D_{i:00}");
                go.transform.SetParent(poolRoot.transform, false);
                var src = go.AddComponent<AudioSource>();
                Configure3DSource(src, rolloff, ClampedDopplerLevel, false);
                poolVoices[i] = new SpatialVoice
                {
                    Go = go,
                    Source = src,
                    Priority = VoicePriority.AmbientWhoosh,
                    BusyUntil = 0f
                };
            }

            var shieldLoopGo = new GameObject("ShieldHum3D");
            shieldLoopGo.transform.SetParent(poolRoot.transform, false);
            shieldHumSource = shieldLoopGo.AddComponent<AudioSource>();
            Configure3DSource(shieldHumSource, rolloff, 0.10f, true);

            var chargeLoopGo = new GameObject("ChargeHum3D");
            chargeLoopGo.transform.SetParent(poolRoot.transform, false);
            chargeHumSource = chargeLoopGo.AddComponent<AudioSource>();
            Configure3DSource(chargeHumSource, rolloff, 0.10f, true);

            // Dedicated 2D audio bus GameObject (kept separate from Main Camera's AudioListener
            // so PICO's PXR_Audio_Spatializer_AudioListener OnAudioFilterRead does not conflict)
            var bus2dGo = new GameObject("HADO 2D Audio Bus");
            bus2dGo.transform.SetParent(poolRoot.transform, false);
            pulseKickSource = Create2DSource(bus2dGo, 0.34f);
            pulseBassSource = Create2DSource(bus2dGo, 0.28f);
            uiSource = Create2DSource(bus2dGo, 0.56f);
            voiceSource = Create2DSource(bus2dGo, 0.78f);
            stingerSource = Create2DSource(bus2dGo, 0.88f);

            // 48 kHz acoustic-hygiene procedural clip library
            drawCue = Track(MakeArpeggio("MatchDraw", 0.52f, new[] { 294f, 392f, 294f }, 0.34f));
            parryCue = Track(MakeChord("PerfectParry", 0.20f, 620f, 1240f, 0.63f));
            crossfireCue = Track(MakeChord("Crossfire", 0.18f, 440f, 1046f, 0.58f));
            guardianCue = Track(MakeChord("GuardianSave", 0.23f, 330f, 660f, 0.52f));
            teammateCue = Track(MakeSweep("TeammateProximity", 0.19f, 182f, 108f, 0.20f, true));
            boundaryCue = Track(MakeSweep("BoundaryPulse", 0.24f, 108f, 68f, 0.24f, true));
            rapidShot = Track(MakeSweep("ShotRapid", 0.12f, 880f, 310f, 0.36f, false));
            chargedShot = Track(MakeSweep("ShotCharged", 0.26f, 430f, 96f, 0.54f, true));
            chargeStartClip = Track(MakeSweep("ChargeStart", 0.18f, 210f, 520f, 0.36f, false));
            chargeHumLoop = Track(MakeSeamlessHum("ChargeHum", 0.50f, 110f, 220f, 330f, 0.24f));
            shieldHumLoop = Track(MakeSeamlessHum("ShieldHum", 0.50f, 90f, 180f, 270f, 0.22f));
            shieldDeployChime = Track(MakeChord("ShieldDeploy", 0.15f, 340f, 680f, 0.34f));

            hitTone = Track(MakeChord("HitTone", 0.16f, 640f, 960f, 0.44f));
            blastHit = Track(MakeExplosion("BlastHit", 0.38f, 0.58f));
            bonusHit = Track(MakeArpeggio("BonusHit", 0.32f, new[] { 784f, 988f, 1318.5f }, 0.44f));
            enemyFire = Track(MakeSweep("EnemyFire", 0.19f, 240f, 540f, 0.34f, true));
            shieldBlock = Track(MakeChord("ShieldBlock", 0.19f, 410f, 820f, 0.48f));
            shieldBreak = Track(MakeBulwarkShatter("ShieldBreak", 0.36f, 0.54f));
            bulwarkHit = Track(MakeBulwarkPing("BulwarkHit", 0.16f, 0.48f));
            bulwarkBreak = Track(MakeBulwarkShatter("BulwarkBreak", 0.40f, 0.58f));

            playerDamaged = Track(MakeSweep("PlayerDamaged", 0.26f, 215f, 72f, 0.54f, true));
            petalDropClip = Track(MakeArpeggio("PetalDrop", 0.24f, new[] { 660f, 494f, 330f }, 0.38f));
            dodgeWhoosh = Track(MakeSweep("DodgeWhoosh", 0.15f, 420f, 740f, 0.26f, false));
            dashBurstClip = Track(MakeAirWhoosh("DashBurst", 0.20f, 190f, 620f, 0.42f));
            orbWhooshClip = Track(MakeAirWhoosh("OrbWhoosh", 0.19f, 280f, 560f, 0.30f));
            koFinisherClip = Track(MakeKoFinisher("KOFinisher", 0.52f, 0.62f));

            domainExpand = Track(MakeDomainSweep("DomainExpand", 0.92f, true));
            domainCollapse = Track(MakeDomainSweep("DomainCollapse", 0.52f, false));
            holdTickClip = Track(MakeChord("HoldTick", 0.085f, 440f, 660f, 0.24f));
            holdCompleteClip = Track(MakeArpeggio("HoldComplete", 0.42f, new[] { 440f, 659.25f, 880f, 1318.5f }, 0.48f));
            holdCancelClip = Track(MakeSweep("HoldCancel", 0.14f, 420f, 180f, 0.28f, false));

            pvePlaceClip = Track(MakeChord("PvePlace", 0.16f, 523.25f, 783.99f, 0.40f));
            pveSpawnClip = Track(MakeSweep("PveSpawn", 0.28f, 180f, 660f, 0.40f, true));
            pveTelegraphClip = Track(MakeSweep("PveTelegraph", 0.26f, 310f, 930f, 0.42f, false));

            uiHoverClip = Track(MakeChord("UiHover", 0.065f, 880f, 1320f, 0.18f));
            uiSliderClip = Track(MakeChord("UiSlider", 0.085f, 587.33f, 880f, 0.26f));
            menuClickClip = Track(MakeChord("MenuClick", 0.095f, 659.25f, 987.77f, 0.32f));

            countdownTick = Track(MakeChord("CountdownTick", 0.14f, 523.25f, 783.99f, 0.44f));
            countdownGo = Track(MakeArpeggio("CountdownGo", 0.36f, new[] { 523.25f, 659.25f, 1046.5f }, 0.50f));
            victoryFanfare = Track(MakeArpeggio("VictoryFanfare", 0.65f, new[] { 523.25f, 659.25f, 783.99f, 1046.5f }, 0.54f));
            defeatTone = Track(MakeArpeggio("DefeatTone", 0.55f, new[] { 392f, 349.23f, 293.66f, 220f }, 0.48f));
            bossAlarm = Track(MakeArpeggio("BossAlarm", 0.48f, new[] { 311f, 233f, 311f, 233f }, 0.48f));
            bossPhase2 = Track(MakeBossPhase2("BossPhase2", 0.72f, 0.58f));

            pulseKick = Track(MakePulseKick("PulseKick", 0.16f, 0.64f));
            pulseBass = Track(MakePulseBass("PulseBass", 0.13f, 73.42f, 0.42f));
            pulseTick = Track(MakePulseTick("PulseTick", 0.05f, 0.24f));

            BuildVoiceCueLibrary();

            shieldHumSource.clip = shieldHumLoop;
            shieldHumSource.volume = 0f;
            chargeHumSource.clip = chargeHumLoop;
            chargeHumSource.volume = 0f;

            if (host)
            {
                cachedHeadPos = host.position;
                cachedRightHandPos = host.position + host.forward * 0.35f + host.right * 0.2f;
                cachedLeftHandPos = host.position + host.forward * 0.35f - host.right * 0.2f;
                cachedShieldPos = host.position + host.forward * 0.65f;
            }

            InitPicoSpatializer();
            SubscribeProbeEvents();
        }

        private void BuildVoiceCueLibrary()
        {
            voiceCues["countdown_3"] = Track(MakeFormantCue("Voice_C3", 0.20f, 330f, 520f, 0.34f));
            voiceCues["countdown_2"] = Track(MakeFormantCue("Voice_C2", 0.20f, 370f, 587f, 0.36f));
            voiceCues["countdown_1"] = Track(MakeFormantCue("Voice_C1", 0.22f, 440f, 660f, 0.38f));
            voiceCues["start"] = Track(MakeArpeggio("Voice_Start", 0.34f, new[] { 523.25f, 783.99f, 1046.5f }, 0.42f));
            voiceCues["overdrive"] = Track(MakeArpeggio("Voice_Overdrive", 0.38f, new[] { 440f, 554.37f, 659.25f, 880f }, 0.44f));
            voiceCues["ult_ready"] = Track(MakeArpeggio("Voice_UltReady", 0.36f, new[] { 587.33f, 880f, 1174.66f }, 0.44f));
            voiceCues["ko"] = Track(MakeArpeggio("Voice_KO", 0.32f, new[] { 784f, 1046.5f }, 0.44f));
            voiceCues["victory"] = victoryFanfare;
            voiceCues["defeat"] = defeatTone;
            voiceCues["recalibrate"] = Track(MakeFormantCue("Voice_Recalibrate", 0.28f, 440f, 880f, 0.36f));
        }

        private void InitPicoSpatializer()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                AudioListener listener = host ? host.GetComponent<AudioListener>() : null;
                if (!listener)
                    listener = UnityEngine.Object.FindObjectOfType<AudioListener>();

                var spatialObjects = new GameObject[poolVoices.Length + 2];
                for (int i = 0; i < poolVoices.Length; i++)
                    spatialObjects[i] = poolVoices[i] != null ? poolVoices[i].Go : null;
                spatialObjects[poolVoices.Length] = shieldHumSource ? shieldHumSource.gameObject : null;
                spatialObjects[poolVoices.Length + 1] = chargeHumSource ? chargeHumSource.gameObject : null;

                bool spatialized = androidSpatializerInitHook != null &&
                    androidSpatializerInitHook(listener, spatialObjects, poolRoot, MinSpatialDistance, MaxSpatialDistance, out ownedSpatializerContext);
                IsPicoSpatializerActive = spatialized;
            }
            catch (Exception ex)
            {
                IsPicoSpatializerActive = false;
                Debug.LogWarning($"[ArenaAudio] PICO Spatializer init skipped: {ex.Message}");
            }
#else
            IsPicoSpatializerActive = false;
#endif
        }

        private void SubscribeProbeEvents()
        {
            boundProbe = host ? host.GetComponentInParent<ArenaProbe>() : null;
            if (!boundProbe)
                boundProbe = UnityEngine.Object.FindObjectOfType<ArenaProbe>();
            if (!boundProbe)
                return;

            boundProbe.OnHoldChargeProgress += HandleHoldChargeProgress;
            boundProbe.OnDomainDeployed += HandleDomainDeployed;
            boundProbe.OnDomainAligned += HandleDomainAligned;
            boundProbe.OnHoldCanceled += HandleHoldCanceled;
        }

        private void UnsubscribeProbeEvents()
        {
            if (!boundProbe)
                return;
            boundProbe.OnHoldChargeProgress -= HandleHoldChargeProgress;
            boundProbe.OnDomainDeployed -= HandleDomainDeployed;
            boundProbe.OnDomainAligned -= HandleDomainAligned;
            boundProbe.OnHoldCanceled -= HandleHoldCanceled;
            boundProbe = null;
        }

        private void HandleHoldChargeProgress(float progress)
        {
            if (disposed)
                return;
            float now = Time.unscaledTime;
            if (progress > lastHoldProgress + 0.005f && (now - lastHoldTickTime >= 0.11f || progress >= 0.99f))
            {
                lastHoldTickTime = now;
                lastHoldProgress = progress;
                PlayHoldDeployTick(progress);
            }
            else if (progress <= 0.001f)
            {
                lastHoldProgress = -1f;
            }
        }

        private void HandleDomainDeployed(Vector3 anchorPos)
        {
            if (disposed)
                return;
            lastHoldProgress = -1f;
            PlayHoldDeployComplete(anchorPos);
            PlayDomainExpand(anchorPos);
        }

        private void HandleDomainAligned()
        {
            if (disposed)
                return;
            PlayVoiceCue("recalibrate");
        }

        private void HandleHoldCanceled()
        {
            if (disposed)
                return;
            lastHoldProgress = -1f;
            PlayHoldDeployCancel();
        }

        public void UpdateSpatialContext(float deltaTime, Vector3 headPos, Vector3 rightHandPos, Vector3 leftHandPos,
            bool shieldActive, Vector3 shieldPos, bool chargingOrb, float chargeRatio, int shieldHp = 3, int maxShieldHp = 3)
        {
            if (disposed)
                return;

            cachedHeadPos = headPos;
            cachedRightHandPos = rightHandPos;
            cachedLeftHandPos = leftHandPos;
            cachedShieldPos = shieldPos;

            float dt = Mathf.Max(0f, deltaTime);

            if (shieldHumSource)
            {
                if (shieldActive && !prevShieldActive)
                    Play3D(shieldDeployChime, shieldPos, 0.56f, 1.0f, VoicePriority.Combat);

                shieldHumSource.transform.position = shieldPos;
                float hpRatio = maxShieldHp > 0 ? Mathf.Clamp01((float)shieldHp / maxShieldHp) : 1f;
                shieldHumSource.pitch = Mathf.Lerp(0.84f, 1.06f, hpRatio);
                float targetVol = shieldActive && shieldHp > 0 ? 0.24f : 0f;
                shieldHumSource.volume = Mathf.MoveTowards(shieldHumSource.volume, targetVol, dt * 3.2f);
                if (shieldHumSource.volume > 0.002f)
                {
                    if (!shieldHumSource.isPlaying)
                        shieldHumSource.Play();
                }
                else if (shieldHumSource.isPlaying)
                {
                    shieldHumSource.Stop();
                }
            }
            prevShieldActive = shieldActive;

            if (chargeHumSource)
            {
                chargeHumSource.transform.position = rightHandPos;
                float r = Mathf.Clamp01(chargeRatio);
                chargeHumSource.pitch = Mathf.Lerp(0.85f, 1.48f, r);
                float targetVol = chargingOrb ? Mathf.Lerp(0.10f, 0.34f, r) : 0f;
                chargeHumSource.volume = Mathf.MoveTowards(chargeHumSource.volume, targetVol, dt * 4.5f);
                if (chargeHumSource.volume > 0.002f)
                {
                    if (!chargeHumSource.isPlaying)
                        chargeHumSource.Play();
                }
                else if (chargeHumSource.isPlaying)
                {
                    chargeHumSource.Stop();
                }
            }
        }

        // --- Preserved Existing Public Signatures (+ 3D overloads) ---

        public void PlayShot(bool charged) => PlayShot(charged, cachedRightHandPos);
        public void PlayShot(bool charged, Vector3 worldPos)
        {
            float pitch = charged ? 1f : UnityEngine.Random.Range(0.95f, 1.06f);
            Play3D(charged ? chargedShot : rapidShot, worldPos, charged ? 0.88f : 0.66f, pitch, VoicePriority.Combat);
        }

        public void PlayHit(int chain) => PlayHit(chain, cachedHeadPos + (host ? host.forward * 2.0f : Vector3.forward * 2.0f));
        public void PlayHit(int chain, Vector3 worldPos)
        {
            float pitch = Mathf.Clamp(1f + (chain - 1) * 0.06f, 1f, 1.65f);
            Play3D(hitTone, worldPos, 0.82f, pitch, VoicePriority.Combat);
        }

        public void PlayBlast() => PlayBlast(cachedHeadPos + (host ? host.forward * 2.4f : Vector3.forward * 2.4f));
        public void PlayBlast(Vector3 worldPos) =>
            Play3D(blastHit, worldPos, 0.92f, 1f, VoicePriority.Critical);

        public void PlayBonus() => PlayBonus(cachedHeadPos + (host ? host.forward * 1.6f : Vector3.forward * 1.6f));
        public void PlayBonus(Vector3 worldPos) =>
            Play3D(bonusHit, worldPos, 0.82f, 1f, VoicePriority.Combat);

        public void PlayEnemyFire() => PlayEnemyFire(cachedHeadPos + (host ? host.forward * 3.0f : Vector3.forward * 3.0f));
        public void PlayEnemyFire(Vector3 worldPos) =>
            Play3D(enemyFire, worldPos, 0.62f, UnityEngine.Random.Range(0.93f, 1.07f), VoicePriority.Combat);

        public void PlayShieldBlock() => PlayShieldBlock(cachedShieldPos);
        public void PlayShieldBlock(Vector3 worldPos) =>
            Play3D(shieldBlock, worldPos, 0.86f, UnityEngine.Random.Range(0.96f, 1.06f), VoicePriority.Critical);

        public void PlayShieldBreak() => PlayShieldBreak(cachedShieldPos);
        public void PlayShieldBreak(Vector3 worldPos) =>
            Play3D(shieldBreak, worldPos, 0.92f, 1f, VoicePriority.Critical);

        public void PlayDamaged() => PlayPlayerHit(cachedHeadPos);
        public void PlayDamaged(Vector3 worldPos) => PlayPlayerHit(worldPos);

        public void PlayDodge() => PlayDodge(cachedHeadPos);
        public void PlayDodge(Vector3 worldPos) =>
            Play3D(dodgeWhoosh, worldPos, 0.56f, 1.08f, VoicePriority.Combat);

        public void PlayDomainExpand() => PlayDomainExpand(cachedHeadPos + (host ? host.forward * 2.2f : Vector3.forward * 2.2f));
        public void PlayDomainExpand(Vector3 worldPos) =>
            Play3D(domainExpand, worldPos, 0.92f, 1f, VoicePriority.Critical);

        public void PlayDomainCollapse() => PlayDomainCollapse(cachedHeadPos + (host ? host.forward * 2.2f : Vector3.forward * 2.2f));
        public void PlayDomainCollapse(Vector3 worldPos) =>
            Play3D(domainCollapse, worldPos, 0.82f, 1f, VoicePriority.Critical);

        public void PlayCountdown(bool go) =>
            Play2D(stingerSource, go ? countdownGo : countdownTick, 0.85f, 1f);

        public void PlayCrossfire(Vector3 point) => Play3D(crossfireCue, point, 0.84f, 1f, VoicePriority.Critical);
        public void PlayGuardianSave() => Play2D(stingerSource, guardianCue, 0.62f, 1f);
        public void PlayTeammateProximity(Vector3 point) => Play3D(teammateCue, point, 0.38f, 1f, VoicePriority.Combat);

        public void PlayDraw() => Play2D(stingerSource, drawCue, 0.78f, 1f);
        public void PlayPerfectParry(Vector3 point) => Play3D(parryCue, point, 0.92f, 1f, VoicePriority.Critical);
        public void PlayBoundaryPulse(Vector3 point) => Play3D(boundaryCue, point, 0.38f, 1f, VoicePriority.Combat);
        public void PlayVictory() => Play2D(stingerSource, victoryFanfare, 0.92f, 1f);
        public void PlayDefeat() => Play2D(stingerSource, defeatTone, 0.88f, 1f);
        public void PlayBossAlarm() => Play2D(stingerSource, bossAlarm, 0.88f, 1f);
        public void PlayBossPhase2() => Play2D(stingerSource, bossPhase2, 0.92f, 1f);

        public void PlayBulwarkHit() => PlayCoverHit(cachedHeadPos + (host ? host.forward * 2.2f : Vector3.forward * 2.2f));
        public void PlayBulwarkHit(Vector3 worldPos) => PlayCoverHit(worldPos);

        public void PlayBulwarkBreak() => PlayCoverBreak(cachedHeadPos + (host ? host.forward * 2.2f : Vector3.forward * 2.2f));
        public void PlayBulwarkBreak(Vector3 worldPos) => PlayCoverBreak(worldPos);

        // --- SCOPE.md Aliases ---

        public void PlayShoot(bool charged = false) => PlayShot(charged);
        public void PlayShoot(bool charged, Vector3 worldPos) => PlayShot(charged, worldPos);

        public void PlayChargeStart() => PlayChargeStart(cachedRightHandPos);
        public void PlayChargeStart(Vector3 worldPos) =>
            Play3D(chargeStartClip, worldPos, 0.62f, 1f, VoicePriority.Combat);

        public void PlayMatchStart()
        {
            PlayCountdown(true);
            PlayVoiceCue("start");
        }

        public void PlayMatchEnd(bool victory = true)
        {
            if (victory)
                PlayVictory();
            else
                PlayDefeat();
        }

        public void PlayMenuClick() => Play2D(uiSource, menuClickClip, 0.62f, 1f);

        public void SetBattlePulseEnabled(bool enabled)
        {
            BattlePulseEnabled = enabled;
            if (!BattlePulseEnabled)
                StopBattlePulse();
        }

        // --- M2 / R4 Contracted Methods ---

        public void PlayHoldDeployTick(float progress)
        {
            float p = Mathf.Clamp01(progress);
            Play2D(uiSource, holdTickClip, Mathf.Lerp(0.32f, 0.68f, p), Mathf.Lerp(0.85f, 1.65f, p));
        }

        public void PlayHoldDeployComplete() => PlayHoldDeployComplete(cachedHeadPos + (host ? host.forward * 2.2f : Vector3.forward * 2.2f));
        public void PlayHoldDeployComplete(Vector3 worldPos) =>
            Play3D(holdCompleteClip, worldPos, 0.86f, 1f, VoicePriority.Critical);

        public void PlayHoldDeployCancel() => Play2D(uiSource, holdCancelClip, 0.52f, 1f);

        public void PlayOrbFlightWhoosh(Vector3 worldPos, float speed)
        {
            float now = Time.unscaledTime;
            if (now - lastWhooshTime < 0.07f)
                return;
            lastWhooshTime = now;

            float norm = Mathf.Clamp01((speed - 2.0f) / 22.0f);
            float vol = Mathf.Lerp(0.24f, 0.56f, norm);
            float pitch = Mathf.Lerp(0.88f, 1.32f, norm);
            Play3D(orbWhooshClip, worldPos, vol, pitch, VoicePriority.AmbientWhoosh);
        }

        public void PlayPveDummyPlace(Vector3 worldPos) =>
            Play3D(pvePlaceClip, worldPos, 0.78f, 1f, VoicePriority.Combat);

        public void PlayPveSpawn(Vector3 worldPos) =>
            Play3D(pveSpawnClip, worldPos, 0.76f, 1f, VoicePriority.Combat);

        public void PlayPveTelegraph(Vector3 worldPos) =>
            Play3D(pveTelegraphClip, worldPos, 0.78f, 1f, VoicePriority.Combat);

        public void PlayCoverHit() => PlayCoverHit(cachedHeadPos + (host ? host.forward * 2.2f : Vector3.forward * 2.2f));
        public void PlayCoverHit(Vector3 worldPos) =>
            Play3D(bulwarkHit, worldPos, 0.84f, UnityEngine.Random.Range(0.95f, 1.07f), VoicePriority.Combat);

        public void PlayCoverBreak() => PlayCoverBreak(cachedHeadPos + (host ? host.forward * 2.2f : Vector3.forward * 2.2f));
        public void PlayCoverBreak(Vector3 worldPos) =>
            Play3D(bulwarkBreak, worldPos, 0.94f, 1f, VoicePriority.Critical);

        public void PlayPlayerHit() => PlayPlayerHit(cachedHeadPos);
        public void PlayPlayerHit(Vector3 worldPos) =>
            Play3D(playerDamaged, worldPos, 0.92f, 1f, VoicePriority.Critical);

        public void PlayPetalDrop() => PlayPetalDrop(cachedHeadPos);
        public void PlayPetalDrop(Vector3 worldPos) =>
            Play3D(petalDropClip, worldPos, 0.74f, 1f, VoicePriority.Combat);

        public void PlayDash() => PlayDash(cachedHeadPos);
        public void PlayDash(Vector3 worldPos) =>
            Play3D(dashBurstClip, worldPos, 0.64f, UnityEngine.Random.Range(0.96f, 1.06f), VoicePriority.Combat);

        public void PlayKO() => PlayKO(cachedHeadPos + (host ? host.forward * 2.5f : Vector3.forward * 2.5f));
        public void PlayKO(Vector3 worldPos) =>
            Play3D(koFinisherClip, worldPos, 0.95f, 1f, VoicePriority.Critical);

        public void PlayUiHover() => Play2D(uiSource, uiHoverClip, 0.36f, 1f);
        public void PlayUiSlider() => Play2D(uiSource, uiSliderClip, 0.52f, 1f);

        public void PlayVoiceCue(string cueId)
        {
            if (disposed || string.IsNullOrEmpty(cueId))
                return;
            if (voiceCues.TryGetValue(cueId, out AudioClip cue) && cue)
                Play2D(voiceSource, cue, 0.72f, 1f);
            else
                Play2D(voiceSource, menuClickClip, 0.45f, 1.08f);
        }

        public void ToggleBattlePulse()
        {
            BattlePulseEnabled = !BattlePulseEnabled;
            if (!BattlePulseEnabled)
                StopBattlePulse();
        }

        public void StopBattlePulse()
        {
            pulseActive = false;
            pulseTimer = 0f;
            pulseFade = 0f;
            pulseStep = 0;
            if (pulseKickSource)
                pulseKickSource.Stop();
            if (pulseBassSource)
                pulseBassSource.Stop();
        }

        public void UpdateBattlePulse(float deltaTime, bool active, bool overdrive, bool bossWave, bool bossEnraged = false)
        {
            if (disposed || !pulseKickSource || !pulseBassSource || !active || !BattlePulseEnabled)
            {
                if (pulseActive)
                    StopBattlePulse();
                return;
            }

            if (!pulseActive)
            {
                pulseActive = true;
                pulseTimer = 0f;
                pulseFade = 0f;
                pulseStep = 0;
            }

            pulseFade = Mathf.Min(1f, pulseFade + deltaTime * 1.8f);
            float bpm = (overdrive && bossWave) || bossEnraged ? 146f
                : (overdrive || bossWave) ? 134f
                : 118f;
            float stepSeconds = 60f / (bpm * 2f);

            pulseTimer -= deltaTime;
            if (pulseTimer > 0f)
                return;

            pulseTimer = Mathf.Max(0.02f, pulseTimer + stepSeconds);
            float gain = pulseFade;

            switch (pulseStep & 7)
            {
                case 0:
                    Play2D(pulseKickSource, pulseKick, 0.78f * gain, 1f);
                    break;
                case 1:
                    Play2D(pulseBassSource, pulseTick, 0.24f * gain, 1f);
                    break;
                case 2:
                    Play2D(pulseBassSource, pulseBass, 0.56f * gain, bossWave ? 0.944f : 1f);
                    break;
                case 3:
                    Play2D(pulseBassSource, pulseTick, 0.28f * gain, 1.08f);
                    break;
                case 4:
                    Play2D(pulseKickSource, pulseKick, 0.70f * gain, 0.96f);
                    if (overdrive || bossWave)
                        Play2D(pulseBassSource, pulseBass, 0.36f * gain, 1f);
                    break;
                case 5:
                    Play2D(pulseBassSource, pulseTick, 0.24f * gain, 1f);
                    break;
                case 6:
                    Play2D(pulseBassSource, pulseBass, 0.62f * gain, bossEnraged ? 1.189f : (bossWave ? 1.122f : 1.059f));
                    break;
                case 7:
                    Play2D(pulseBassSource, pulseTick, 0.30f * gain, 1.12f);
                    if (overdrive || bossEnraged)
                        Play2D(pulseBassSource, pulseBass, 0.40f * gain, 1f);
                    break;
            }
            pulseStep = (pulseStep + 1) & 7;
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            if (Active == this)
                Active = null;

            UnsubscribeProbeEvents();
            StopBattlePulse();

            if (shieldHumSource) shieldHumSource.Stop();
            if (chargeHumSource) chargeHumSource.Stop();
            if (uiSource) uiSource.Stop();
            if (voiceSource) voiceSource.Stop();
            if (stingerSource) stingerSource.Stop();

            for (int i = 0; i < poolVoices.Length; i++)
            {
                if (poolVoices[i] != null && poolVoices[i].Source)
                    poolVoices[i].Source.Stop();
            }

            // Destroy poolRoot (and all PXR_Audio_Spatializer_AudioSource components) before owned context
            if (poolRoot)
                SafeDestroy(poolRoot);

#if UNITY_ANDROID && !UNITY_EDITOR
            if (ownedSpatializerContext)
            {
                SafeDestroy(ownedSpatializerContext);
                ownedSpatializerContext = null;
            }
#endif

            if (pulseKickSource) SafeDestroy(pulseKickSource);
            if (pulseBassSource) SafeDestroy(pulseBassSource);
            if (uiSource) SafeDestroy(uiSource);
            if (voiceSource) SafeDestroy(voiceSource);
            if (stingerSource) SafeDestroy(stingerSource);

            for (int i = 0; i < ownedClips.Count; i++)
            {
                if (ownedClips[i])
                    SafeDestroy(ownedClips[i]);
            }
            ownedClips.Clear();
            voiceCues.Clear();
        }

        private static void SafeDestroy(UnityEngine.Object obj)
        {
            if (!obj)
                return;
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(obj);
            else
                UnityEngine.Object.DestroyImmediate(obj);
        }

        private void Play3D(AudioClip clip, Vector3 worldPos, float volume, float pitch, VoicePriority priority)
        {
            if (disposed || !clip)
                return;

            SpatialVoice slot = AcquireVoiceSlot(priority);
            if (slot == null || !slot.Source)
                return;

            slot.Go.transform.position = worldPos;
            slot.Priority = priority;
            float p = Mathf.Clamp(pitch, 0.5f, 2.0f);
            slot.BusyUntil = Time.unscaledTime + clip.length / p;

            AudioSource src = slot.Source;
            src.Stop();
            src.clip = clip;
            src.pitch = p;
            src.volume = Mathf.Clamp01(volume);
            src.Play();
        }

        private SpatialVoice AcquireVoiceSlot(VoicePriority priority)
        {
            SpatialVoice best = null;
            VoicePriority bestPriority = priority;
            float earliestEnd = float.MaxValue;

            for (int i = 0; i < poolVoices.Length; i++)
            {
                SpatialVoice v = poolVoices[i];
                if (v == null || !v.Source)
                    continue;
                if (!v.Source.isPlaying)
                    return v;
                if (v.Priority <= priority &&
                    (best == null || v.Priority < bestPriority || (v.Priority == bestPriority && v.BusyUntil < earliestEnd)))
                {
                    bestPriority = v.Priority;
                    earliestEnd = v.BusyUntil;
                    best = v;
                }
            }

            return best;
        }

        private static void Play2D(AudioSource src, AudioClip clip, float volume, float pitch)
        {
            if (!src || !clip)
                return;
            src.Stop();
            src.clip = clip;
            src.pitch = Mathf.Clamp(pitch, 0.5f, 2.0f);
            src.volume = Mathf.Clamp01(volume);
            src.Play();
        }

        private static void Configure3DSource(AudioSource src, AnimationCurve rolloff, float doppler, bool loop)
        {
            src.playOnAwake = false;
            src.loop = loop;
            src.spatialBlend = 1.0f;
            src.dopplerLevel = Mathf.Clamp(doppler, 0f, 0.25f);
            src.spread = 18f;
            src.minDistance = MinSpatialDistance;
            src.maxDistance = MaxSpatialDistance;
            src.rolloffMode = AudioRolloffMode.Custom;
            src.SetCustomCurve(AudioSourceCurveType.CustomRolloff, rolloff);
        }

        private static AudioSource Create2DSource(GameObject go, float defaultVolume)
        {
            var src = go.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.loop = false;
            src.spatialBlend = 0f;
            src.dopplerLevel = 0f;
            src.volume = defaultVolume;
            return src;
        }

        private AudioClip Track(AudioClip clip)
        {
            if (clip)
                ownedClips.Add(clip);
            return clip;
        }

        // --- 48 kHz Procedural Synthesis & Acoustic Hygiene ---

        internal static AudioClip FinalizeClip(string name, float[] data, float attackMs = 5f, float releaseMs = 8f,
            float earDipDb = -9.0f, float peakCeiling = 0.92f, bool isLoop = false)
        {
            int count = data.Length;
            if (count <= 0)
                return AudioClip.Create(name, 1, 1, SampleRate, false);

            if (!isLoop)
            {
                int atk = Mathf.Clamp(Mathf.RoundToInt(attackMs * 0.001f * SampleRate), Mathf.Min(count / 3, 144), count / 2);
                int rel = Mathf.Clamp(Mathf.RoundToInt(releaseMs * 0.001f * SampleRate), Mathf.Min(count / 3, 192), count / 2);
                for (int i = 0; i < atk; i++)
                {
                    float g = 0.5f * (1f - Mathf.Cos(Mathf.PI * i / Mathf.Max(1, atk)));
                    data[i] *= g;
                }
                for (int i = 0; i < rel; i++)
                {
                    int idx = count - 1 - i;
                    float g = 0.5f * (1f - Mathf.Cos(Mathf.PI * i / Mathf.Max(1, rel)));
                    data[idx] *= g;
                }
            }

            // RBJ Peaking EQ notch targeting 3.2 - 5.5 kHz ear-canal resonance (f0 = 4250 Hz, Q = 1.1)
            ApplyEarCanalDip(data, 4250f, 1.10f, earDipDb);

            if (!isLoop)
            {
                double sum = 0.0;
                for (int i = 0; i < count; i++)
                    sum += data[i];
                float mean = (float)(sum / count);
                for (int i = 0; i < count; i++)
                    data[i] -= mean;
            }

            float maxAbs = 0f;
            const float softNorm = 1.15f;
            float invAtan = 1f / Mathf.Atan(softNorm);
            for (int i = 0; i < count; i++)
            {
                float s = data[i];
                if (Mathf.Abs(s) > 0.75f)
                    s = Mathf.Atan(s * softNorm) * invAtan;
                data[i] = s;
                float a = Mathf.Abs(s);
                if (a > maxAbs)
                    maxAbs = a;
            }

            if (maxAbs > peakCeiling && maxAbs > 1e-6f)
            {
                float scale = peakCeiling / maxAbs;
                for (int i = 0; i < count; i++)
                    data[i] *= scale;
            }

            if (!isLoop)
            {
                // Guarantee clean zero boundary after biquad ringing
                int edge = Mathf.Clamp(Mathf.RoundToInt(0.003f * SampleRate), 1, count / 4);
                for (int i = 0; i < edge; i++)
                {
                    float g = 0.5f * (1f - Mathf.Cos(Mathf.PI * i / Mathf.Max(1, edge)));
                    data[i] *= g;
                    data[count - 1 - i] *= g;
                }
                data[0] = 0f;
                data[count - 1] = 0f;
            }

            var clip = AudioClip.Create(name, count, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        internal static void ApplyEarCanalDip(float[] data, float f0, float q, float dbGain)
        {
            float a = Mathf.Pow(10f, dbGain / 40f);
            float w0 = 2f * Mathf.PI * f0 / SampleRate;
            float cosW0 = Mathf.Cos(w0);
            float alpha = Mathf.Sin(w0) / (2f * q);

            float b0 = 1f + alpha * a;
            float b1 = -2f * cosW0;
            float b2 = 1f - alpha * a;
            float a0 = 1f + alpha / a;
            float a1 = -2f * cosW0;
            float a2 = 1f - alpha / a;

            float invA0 = 1f / a0;
            b0 *= invA0;
            b1 *= invA0;
            b2 *= invA0;
            a1 *= invA0;
            a2 *= invA0;

            float z1 = 0f;
            float z2 = 0f;
            for (int i = 0; i < data.Length; i++)
            {
                float x = data[i];
                float y = b0 * x + z1;
                z1 = b1 * x - a1 * y + z2;
                z2 = b2 * x - a2 * y;
                data[i] = y;
            }
        }

        private static AudioClip MakeSeamlessHum(string name, float duration, float hz1, float hz2, float hz3, float gain)
        {
            int count = Mathf.Max(256, Mathf.RoundToInt(duration * SampleRate));
            // Snap frequencies to exact integer cycles over clip length for zero-click seamless loop
            float dur = (float)count / SampleRate;
            float f1 = Mathf.Max(1f, Mathf.Round(hz1 * dur)) / dur;
            float f2 = Mathf.Max(1f, Mathf.Round(hz2 * dur)) / dur;
            float f3 = Mathf.Max(1f, Mathf.Round(hz3 * dur)) / dur;

            var data = new float[count];
            for (int i = 0; i < count; i++)
            {
                float time = (float)i / SampleRate;
                float w = Mathf.Sin(Mathf.PI * 2f * f1 * time) * 0.55f
                    + Mathf.Sin(Mathf.PI * 2f * f2 * time) * 0.30f
                    + Mathf.Sin(Mathf.PI * 2f * f3 * time) * 0.15f;
                data[i] = w * gain;
            }
            return FinalizeClip(name, data, 0f, 0f, -9f, 0.90f, isLoop: true);
        }

        private static AudioClip MakeSweep(string name, float duration, float startHz, float endHz, float gain, bool warmHarmonics)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            float phase = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float freq = Mathf.Lerp(startHz, endHz, t);
                phase += Mathf.PI * 2f * freq / SampleRate;
                float env = (1f - t) * (1f - t);
                float wave = warmHarmonics
                    ? Mathf.Sin(phase) * 0.72f + Mathf.Sin(phase * 2f) * 0.18f + Mathf.Sin(phase * 3f) * 0.10f
                    : Mathf.Sin(phase);
                data[i] = wave * env * gain;
            }
            return FinalizeClip(name, data, 5f, 8f);
        }

        private static AudioClip MakeChord(string name, float duration, float hzA, float hzB, float gain)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float time = (float)i / SampleRate;
                float env = 1f - t;
                float wave = Mathf.Sin(Mathf.PI * 2f * hzA * time) * 0.6f
                    + Mathf.Sin(Mathf.PI * 2f * hzB * time) * 0.4f;
                data[i] = wave * env * gain;
            }
            return FinalizeClip(name, data, 5f, 8f);
        }

        private static AudioClip MakeArpeggio(string name, float duration, float[] notes, float gain)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            int seg = Mathf.Max(1, count / notes.Length);
            int xfade = Mathf.Min(seg / 4, Mathf.RoundToInt(0.005f * SampleRate));
            float phase = 0f;
            for (int i = 0; i < count; i++)
            {
                int idx = Mathf.Min(notes.Length - 1, i / seg);
                int inSeg = i - idx * seg;
                float localT = (float)inSeg / seg;
                phase += Mathf.PI * 2f * notes[idx] / SampleRate;

                float segEnv = 1f - localT * 0.55f;
                if (inSeg < xfade)
                    segEnv *= 0.5f * (1f - Mathf.Cos(Mathf.PI * inSeg / Mathf.Max(1, xfade)));
                if (seg - 1 - inSeg < xfade)
                    segEnv *= 0.5f * (1f - Mathf.Cos(Mathf.PI * (seg - 1 - inSeg) / Mathf.Max(1, xfade)));

                float globalEnv = 1f - (float)i / count * 0.5f;
                data[i] = Mathf.Sin(phase) * segEnv * globalEnv * gain;
            }
            return FinalizeClip(name, data, 5f, 10f);
        }

        private static AudioClip MakeExplosion(string name, float duration, float gain)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            uint seed = 0x51A7F3u;
            float lp = 0f;
            float phase = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                seed = seed * 1664525u + 1013904223u;
                float noise = ((seed >> 8) / 16777215f) * 2f - 1f;
                lp = Mathf.Lerp(lp, noise, 0.14f);
                float boomHz = Mathf.Lerp(145f, 36f, t);
                phase += Mathf.PI * 2f * boomHz / SampleRate;
                float boom = Mathf.Sin(phase);
                float env = (1f - t) * (1f - t);
                data[i] = (lp * 0.52f + boom * 0.48f) * env * gain;
            }
            return FinalizeClip(name, data, 6f, 14f);
        }

        private static AudioClip MakeAirWhoosh(string name, float duration, float startHz, float endHz, float gain)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            uint seed = 0x3C6EF372u;
            float lp = 0f;
            float phase = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                seed = seed * 1664525u + 1013904223u;
                float noise = ((seed >> 8) / 16777215f) * 2f - 1f;
                float cutoff = Mathf.Lerp(0.08f, 0.24f, Mathf.Sin(Mathf.PI * t));
                lp = Mathf.Lerp(lp, noise, cutoff);
                float freq = Mathf.Lerp(startHz, endHz, Mathf.Sin(Mathf.PI * 0.5f * t));
                phase += Mathf.PI * 2f * freq / SampleRate;
                float bell = Mathf.Sin(Mathf.PI * t);
                data[i] = (lp * 0.62f + Mathf.Sin(phase) * 0.38f) * bell * gain;
            }
            return FinalizeClip(name, data, 6f, 10f);
        }

        private static AudioClip MakeKoFinisher(string name, float duration, float gain)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            float pSub = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float time = (float)i / SampleRate;
                pSub += Mathf.PI * 2f * Mathf.Lerp(160f, 42f, t) / SampleRate;
                float sub = Mathf.Sin(pSub) * (1f - t) * 0.55f;
                float chord = (Mathf.Sin(Mathf.PI * 2f * 523.25f * time) * 0.5f
                    + Mathf.Sin(Mathf.PI * 2f * 783.99f * time) * 0.3f
                    + Mathf.Sin(Mathf.PI * 2f * 1046.5f * time) * 0.2f) * Mathf.Exp(-t * 3.5f);
                data[i] = (sub + chord * 0.55f) * gain;
            }
            return FinalizeClip(name, data, 5f, 12f);
        }

        private static AudioClip MakeFormantCue(string name, float duration, float hzA, float hzB, float gain)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            float phase = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float freq = Mathf.Lerp(hzA, hzB, Mathf.SmoothStep(0f, 1f, t));
                phase += Mathf.PI * 2f * freq / SampleRate;
                float wave = Mathf.Sin(phase) * 0.65f + Mathf.Sin(phase * 2f) * 0.25f + Mathf.Sin(phase * 3f) * 0.10f;
                float env = Mathf.Sin(Mathf.PI * t);
                data[i] = wave * env * gain;
            }
            return FinalizeClip(name, data, 6f, 10f);
        }

        private static AudioClip MakeDomainSweep(string name, float duration, bool expand)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            float p1 = 0f;
            float p2 = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float bassHz = expand ? Mathf.Lerp(55f, 140f, t * t) : Mathf.Lerp(150f, 48f, t);
                float shimmerHz = expand ? Mathf.Lerp(260f, 980f, t) : Mathf.Lerp(780f, 220f, t);
                p1 += Mathf.PI * 2f * bassHz / SampleRate;
                p2 += Mathf.PI * 2f * shimmerHz / SampleRate;
                float env = 1f - t * 0.85f;
                float wave = Mathf.Sin(p1) * 0.55f + Mathf.Sin(p2) * 0.30f + Mathf.Sin(p2 * 1.5f) * 0.15f;
                data[i] = wave * env * 0.52f;
            }
            return FinalizeClip(name, data, 8f, 15f);
        }

        private static AudioClip MakeBulwarkPing(string name, float duration, float gain)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            uint seed = 0x9E3779B9u;
            float lp = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float time = (float)i / SampleRate;
                seed = seed * 1664525u + 1013904223u;
                float noise = ((seed >> 8) / 16777215f) * 2f - 1f;
                lp = Mathf.Lerp(lp, noise, 0.25f);
                float click = lp * Mathf.Exp(-t * 28f);
                float ring = Mathf.Sin(Mathf.PI * 2f * 1120f * time) * 0.48f
                    + Mathf.Sin(Mathf.PI * 2f * 1680f * time) * 0.32f
                    + Mathf.Sin(Mathf.PI * 2f * 2520f * time) * 0.20f;
                float env = Mathf.Exp(-t * 6.2f);
                data[i] = (ring * env + click * 0.35f) * gain;
            }
            return FinalizeClip(name, data, 5f, 8f);
        }

        private static AudioClip MakeBulwarkShatter(string name, float duration, float gain)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            uint seed = 0x243F6A88u;
            float lp = 0f;
            float pSub = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float time = (float)i / SampleRate;
                seed = seed * 1664525u + 1013904223u;
                float noise = ((seed >> 8) / 16777215f) * 2f - 1f;
                lp = Mathf.Lerp(lp, noise, 0.28f);

                float subHz = Mathf.Lerp(175f, 44f, t);
                pSub += Mathf.PI * 2f * subHz / SampleRate;
                float sub = Mathf.Sin(pSub) * (1f - t) * (1f - t);

                float shardA = Mathf.Sin(Mathf.PI * 2f * Mathf.Lerp(1820f, 620f, t) * time);
                float shardB = Mathf.Sin(Mathf.PI * 2f * Mathf.Lerp(2680f, 880f, t * t) * time);
                float shardEnv = Mathf.Exp(-t * 4.2f);
                float noiseEnv = Mathf.Exp(-t * 5.5f);

                data[i] = (sub * 0.50f + (shardA * 0.28f + shardB * 0.20f) * shardEnv + lp * 0.32f * noiseEnv) * gain;
            }
            return FinalizeClip(name, data, 5f, 12f);
        }

        private static AudioClip MakeBossPhase2(string name, float duration, float gain)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            float pBass = 0f;
            float pLead = 0f;
            uint seed = 0xA5A5F00Du;
            float lp = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float bassHz = t < 0.25f ? Mathf.Lerp(65f, 160f, t / 0.25f) : Mathf.Lerp(160f, 44f, (t - 0.25f) / 0.75f);
                float leadHz = t < 0.30f ? Mathf.Lerp(220f, 660f, t / 0.30f) : Mathf.Lerp(660f, 440f, (t - 0.30f) / 0.70f);
                pBass += Mathf.PI * 2f * bassHz / SampleRate;
                pLead += Mathf.PI * 2f * leadHz / SampleRate;

                seed = seed * 1664525u + 1013904223u;
                float noise = ((seed >> 8) / 16777215f) * 2f - 1f;
                lp = Mathf.Lerp(lp, noise, 0.16f);

                float bass = Mathf.Sin(pBass) * 0.72f + Mathf.Sin(pBass * 2f) * 0.18f + Mathf.Sin(pBass * 3f) * 0.10f;
                float chord = Mathf.Sin(pLead) * 0.5f + Mathf.Sin(pLead * 1.498f) * 0.35f;
                float env = 1f - t * 0.9f;
                data[i] = (bass * 0.48f + chord * 0.32f + lp * 0.26f * (1f - t)) * env * gain;
            }
            return FinalizeClip(name, data, 6f, 14f);
        }

        private static AudioClip MakePulseKick(string name, float duration, float gain)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            float phase = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float freq = Mathf.Lerp(118f, 46f, Mathf.Pow(t, 0.45f));
                phase += Mathf.PI * 2f * freq / SampleRate;
                float env = Mathf.Exp(-t * 5.8f);
                float body = Mathf.Sin(phase);
                data[i] = Mathf.Clamp(body * 1.25f, -1f, 1f) * env * gain;
            }
            return FinalizeClip(name, data, 5f, 8f);
        }

        private static AudioClip MakePulseBass(string name, float duration, float hz, float gain)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            float phase = 0f;
            float lp = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                phase += Mathf.PI * 2f * hz / SampleRate;
                // Band-limited additive saw approximation (harmonics 1..4)
                float raw = Mathf.Sin(phase) * 0.55f
                    + Mathf.Sin(phase * 2f) * 0.24f
                    + Mathf.Sin(phase * 3f) * 0.13f
                    + Mathf.Sin(phase * 4f) * 0.08f;
                float cutoff = Mathf.Lerp(0.24f, 0.08f, t);
                lp = Mathf.Lerp(lp, raw, cutoff);
                float env = Mathf.Exp(-t * 4.5f);
                data[i] = lp * env * gain;
            }
            return FinalizeClip(name, data, 5f, 8f);
        }

        private static AudioClip MakePulseTick(string name, float duration, float gain)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(duration * SampleRate));
            var data = new float[count];
            uint seed = 0x7F4A7C15u;
            float lp = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                float time = (float)i / SampleRate;
                seed = seed * 1664525u + 1013904223u;
                float n = ((seed >> 8) / 16777215f) * 2f - 1f;
                lp = Mathf.Lerp(lp, n, 0.22f);
                float ping = Mathf.Sin(Mathf.PI * 2f * 1760f * time) * 0.42f;
                float env = Mathf.Exp(-t * 11f);
                data[i] = (lp * 0.55f + ping) * env * gain;
            }
            return FinalizeClip(name, data, 5f, 8f);
        }
    }
}
