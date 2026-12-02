using System;
using NUnit.Framework;
using UnityEngine;

namespace PicoArena.Tests.EditMode
{
    public sealed class ArchitectureBoundaryTests
    {
        private sealed class FakeAnchorProvider : IArenaAnchorProvider
        {
            public event Action<float> OnHoldChargeProgress;
            public event Action<Vector3> OnDomainDeployed;
            public event Action OnDomainAligned;
            public event Action OnHoldCanceled;

            public Transform ArenaRoot => null;
            public bool AnchorLocated { get; set; }
            public Func<bool> CombatActiveProvider { get; set; }

            public void EmitProgress(float p) => OnHoldChargeProgress?.Invoke(p);
            public void EmitDeployed(Vector3 pos) => OnDomainDeployed?.Invoke(pos);
            public void EmitAligned() => OnDomainAligned?.Invoke();
            public void EmitCanceled() => OnHoldCanceled?.Invoke();
        }

        [Test]
        public void CoreAssemblyTypesLiveInPicoArenaCoreWithoutPicoSdkDependency()
        {
            var coreAsm = typeof(ArenaSpace).Assembly;
            Assert.AreEqual("PicoArena.Core", coreAsm.GetName().Name);
            Assert.AreEqual(coreAsm, typeof(HoldDeployTracker).Assembly);
            Assert.AreEqual(coreAsm, typeof(IArenaAnchorProvider).Assembly);
            Assert.AreEqual(coreAsm, typeof(ArenaMode).Assembly);
            Assert.AreEqual(coreAsm, typeof(TargetKind).Assembly);
            Assert.AreEqual(coreAsm, typeof(DirectorCameraMode).Assembly);

            foreach (var referenced in coreAsm.GetReferencedAssemblies())
                Assert.AreNotEqual("Unity.XR.PICO", referenced.Name, "PicoArena.Core must stay PICO-SDK-free");
        }

        [Test]
        public void VisualsAudioNetworkAssembliesAreIsolatedAndSdkFree()
        {
            var visualsAsm = typeof(HadoMeshFactory).Assembly;
            var stageAsm = typeof(PracticeStage).Assembly;
            var audioAsm = typeof(ArenaAudio).Assembly;
            var netAsm = typeof(ArenaLanSync).Assembly;
            var fpvAsm = typeof(ArenaFpvCapture).Assembly;

            Assert.AreEqual("PicoArena.Visuals", visualsAsm.GetName().Name);
            Assert.AreEqual(visualsAsm, stageAsm);
            Assert.AreEqual("PicoArena.Audio", audioAsm.GetName().Name);
            Assert.AreEqual("PicoArena.Network", netAsm.GetName().Name);
            Assert.AreEqual(netAsm, fpvAsm);

            foreach (var asm in new[] { visualsAsm, audioAsm, netAsm })
            {
                foreach (var referenced in asm.GetReferencedAssemblies())
                {
                    Assert.AreNotEqual("Unity.XR.PICO", referenced.Name, $"{asm.GetName().Name} must not reference Unity.XR.PICO");
                    Assert.AreNotEqual("PicoArena", referenced.Name, $"{asm.GetName().Name} must not depend back on PicoArena shell");
                }
            }
        }

        [Test]
        public void AudioEventsAndAnchorRegistryDecoupleSubsystemsCleanly()
        {
            var fake = new FakeAnchorProvider { AnchorLocated = true };
            ArenaDomainRegistry.RegisterAnchorProvider(fake);
            try
            {
                Assert.AreSame(fake, ArenaDomainRegistry.AnchorProvider);

                int whooshCalls = 0;
                Vector3 capturedPos = Vector3.zero;
                float capturedSpeed = 0f;
                Action<Vector3, float> listener = (pos, spd) =>
                {
                    whooshCalls++;
                    capturedPos = pos;
                    capturedSpeed = spd;
                };

                ArenaAudioEvents.OrbFlightWhoosh += listener;
                try
                {
                    ArenaAudioEvents.RaiseOrbFlightWhoosh(new Vector3(1f, 2f, 3f), 14.5f);
                    Assert.AreEqual(1, whooshCalls);
                    Assert.AreEqual(new Vector3(1f, 2f, 3f), capturedPos);
                    Assert.AreEqual(14.5f, capturedSpeed, 1e-4f);
                }
                finally
                {
                    ArenaAudioEvents.OrbFlightWhoosh -= listener;
                }
            }
            finally
            {
                ArenaDomainRegistry.UnregisterAnchorProvider(fake);
                Assert.IsNull(ArenaDomainRegistry.AnchorProvider);
            }
        }
    }
}
