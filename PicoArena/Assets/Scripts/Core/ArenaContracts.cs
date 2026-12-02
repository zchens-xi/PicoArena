using System;
using UnityEngine;

namespace PicoArena
{
    /// <summary>
    /// Platform-agnostic contract for MR spatial-anchor & Hold-A domain deployment events.
    /// Implemented by <see cref="ArenaProbe"/> in the platform shell so Audio, Visuals,
    /// and future extracted gameplay modules do not depend on PICO SDK types.
    /// </summary>
    public interface IArenaAnchorProvider
    {
        event Action<float> OnHoldChargeProgress;
        event Action<Vector3> OnDomainDeployed;
        event Action OnDomainAligned;
        event Action OnHoldCanceled;

        Transform ArenaRoot { get; }
        bool AnchorLocated { get; }
        Func<bool> CombatActiveProvider { get; set; }
    }

    /// <summary>
    /// Lightweight runtime service locator for the active <see cref="IArenaAnchorProvider"/>,
    /// allowing Audio and Gameplay subsystems to subscribe without FindObjectOfType&lt;ArenaProbe&gt;.
    /// </summary>
    public static class ArenaDomainRegistry
    {
        public static IArenaAnchorProvider AnchorProvider { get; private set; }

        public static void RegisterAnchorProvider(IArenaAnchorProvider provider)
        {
            AnchorProvider = provider;
        }

        public static void UnregisterAnchorProvider(IArenaAnchorProvider provider)
        {
            if (ReferenceEquals(AnchorProvider, provider))
                AnchorProvider = null;
        }
    }

    /// <summary>
    /// Decoupled audio notification bus so Visuals (e.g. PracticeStage orb flight FX)
    /// can emit spatial audio cues without referencing PicoArena.Audio or PICO Spatializer.
    /// </summary>
    public static class ArenaAudioEvents
    {
        public static event Action<Vector3, float> OrbFlightWhoosh;

        public static void RaiseOrbFlightWhoosh(Vector3 worldPos, float speed)
        {
            OrbFlightWhoosh?.Invoke(worldPos, speed);
        }
    }
}
