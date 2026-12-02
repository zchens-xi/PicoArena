using System;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PicoArena.Tests.EditMode
{
    public sealed class ArenaAudioTests
    {
        private GameObject hostGo;
        private ArenaAudio audioFx;

        [TearDown]
        public void TearDown()
        {
            audioFx?.Dispose();
            audioFx = null;
            if (hostGo)
            {
                Object.DestroyImmediate(hostGo);
                hostGo = null;
            }
            GameObject strayPool = GameObject.Find("HADO 3D Audio Pool");
            if (strayPool)
                Object.DestroyImmediate(strayPool);
        }

        private static float ComputeRms(float[] buf, int start, int count)
        {
            double sum = 0.0;
            int end = Mathf.Min(buf.Length, start + count);
            int n = Mathf.Max(1, end - start);
            for (int i = start; i < end; i++)
                sum += buf[i] * buf[i];
            return Mathf.Sqrt((float)(sum / n));
        }

        [Test]
        public void ApplyEarCanalDip_Attenuates4250HzSignificantlyMoreThan500Hz()
        {
            int count = ArenaAudio.SampleRate / 2; // 0.5s
            var highTone = new float[count];
            var lowTone = new float[count];
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / ArenaAudio.SampleRate;
                highTone[i] = Mathf.Sin(2f * Mathf.PI * 4250f * t) * 0.5f;
                lowTone[i] = Mathf.Sin(2f * Mathf.PI * 500f * t) * 0.5f;
            }

            float highBefore = ComputeRms(highTone, 4096, count - 4096);
            float lowBefore = ComputeRms(lowTone, 4096, count - 4096);

            ArenaAudio.ApplyEarCanalDip(highTone, 4250f, 1.10f, -9.0f);
            ArenaAudio.ApplyEarCanalDip(lowTone, 4250f, 1.10f, -9.0f);

            float highAfter = ComputeRms(highTone, 4096, count - 4096);
            float lowAfter = ComputeRms(lowTone, 4096, count - 4096);

            float highRatio = highAfter / highBefore;
            float lowRatio = lowAfter / lowBefore;

            Assert.That(highRatio, Is.LessThan(0.45f), $"Expected 4250 Hz notch attenuation, got ratio={highRatio}");
            Assert.That(lowRatio, Is.GreaterThan(0.90f), $"Expected 500 Hz control near unity, got ratio={lowRatio}");
        }

        [Test]
        public void FinalizeClip_Enforces48kHzZeroEdgesSoftAttackAndPeakCeiling()
        {
            int count = 4800; // 0.1s at 48 kHz
            var raw = new float[count];
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / ArenaAudio.SampleRate;
                // Deliberately full-scale 1.8 amplitude square/sine mix to exercise soft-clip & ceiling
                raw[i] = 1.8f * Mathf.Cos(2f * Mathf.PI * 220f * t);
            }

            AudioClip clip = ArenaAudio.FinalizeClip("TestHygiene", raw, attackMs: 5f, releaseMs: 8f, earDipDb: -9f, peakCeiling: 0.92f, isLoop: false);
            try
            {
                Assert.IsNotNull(clip);
                Assert.AreEqual(48000, clip.frequency);
                Assert.AreEqual(count, clip.samples);

                var samples = new float[count];
                Assert.IsTrue(clip.GetData(samples, 0));

                Assert.That(samples[0], Is.EqualTo(0f).Within(1e-6f));
                Assert.That(samples[count - 1], Is.EqualTo(0f).Within(1e-6f));
                // Soft attack ramp keeps earliest samples small
                Assert.That(Mathf.Abs(samples[1]), Is.LessThan(0.05f));

                float maxAbs = 0f;
                for (int i = 0; i < samples.Length; i++)
                {
                    float a = Mathf.Abs(samples[i]);
                    if (a > maxAbs) maxAbs = a;
                }
                Assert.That(maxAbs, Is.LessThanOrEqualTo(0.92f + 1e-4f));
            }
            finally
            {
                if (clip)
                    Object.DestroyImmediate(clip);
            }
        }

        [Test]
        public void ArenaAudio_Initializes48kHzPoolAndContract2CuesAndDisposesCleanlyInEditMode()
        {
            hostGo = new GameObject("AudioHost");
            hostGo.AddComponent<AudioListener>();
            audioFx = new ArenaAudio(hostGo.transform);

            Assert.AreEqual(48000, audioFx.SampleRateHz);
            Assert.AreEqual(14, audioFx.PoolCapacity);
            Assert.IsFalse(audioFx.IsPicoSpatializerActive);
            Assert.Greater(audioFx.ownedClips.Count, 20);

            for (int i = 0; i < audioFx.PoolCapacity; i++)
            {
                AudioSource src = audioFx.GetPoolSource(i);
                Assert.IsNotNull(src);
                Assert.That(src.spatialBlend, Is.EqualTo(1.0f).Within(1e-5f));
                Assert.That(src.dopplerLevel, Is.LessThanOrEqualTo(0.25f));
                Assert.That(src.minDistance, Is.EqualTo(0.85f).Within(1e-4f));
                Assert.That(src.maxDistance, Is.EqualTo(16.0f).Within(1e-4f));
            }

            // Exercise V2 & Contract 2 methods cleanly
            Assert.DoesNotThrow(() =>
            {
                audioFx.UpdateSpatialContext(0.016f, Vector3.up * 1.6f, new Vector3(0.2f, 1.3f, 0.3f), new Vector3(-0.2f, 1.3f, 0.3f), false, new Vector3(0f, 1.3f, 0.6f), false, 0f, 3, 3);
                audioFx.PlayHoldDeployTick(0.5f);
                audioFx.PlayHoldDeployComplete();
                audioFx.PlayHoldDeployCancel();
                audioFx.PlayOrbFlightWhoosh(new Vector3(0f, 1.3f, 2f), 12f);
                audioFx.PlayPveDummyPlace(new Vector3(0f, 0f, 3f));
                audioFx.PlayPveSpawn(new Vector3(0f, 0f, 3f));
                audioFx.PlayPveTelegraph(new Vector3(0f, 1.2f, 3f));
                audioFx.PlayCoverHit(new Vector3(1f, 1f, 2f));
                audioFx.PlayCoverBreak(new Vector3(1f, 1f, 2f));
                audioFx.PlayPlayerHit(new Vector3(0f, 1.4f, 0f));
                audioFx.PlayPetalDrop(new Vector3(0f, 1.4f, 0f));
                audioFx.PlayDash(Vector3.zero);
                audioFx.PlayKO(new Vector3(0f, 1.2f, 3f));
                audioFx.PlayUiHover();
                audioFx.PlayUiSlider();
                audioFx.PlayVoiceCue("countdown_3");
                audioFx.SetBattlePulseEnabled(false);
                audioFx.Dispose();
                audioFx.Dispose(); // idempotent double dispose
            });
            Assert.AreEqual(0, audioFx.ownedClips.Count);
            audioFx = null;
        }
    }
}
