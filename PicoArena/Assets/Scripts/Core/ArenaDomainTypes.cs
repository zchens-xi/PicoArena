namespace PicoArena
{
    internal enum ArenaMode
    {
        TargetDrill,
        PveCampaign,
        LanDuel
    }

    internal enum FlowState
    {
        Title,
        ModeSelect,
        PracticeSetup,
        OnlineRoomBrowse,
        OnlineRoomWait,
        Countdown,
        Playing,
        Summary,
        DirectorMonitor
    }

    internal enum HadoBuild
    {
        Rapid, // Fast fire & high speed
        Titan, // Huge energy balls & heavy damage
        Aegis  // 5-HP shield & easy Parry Reflect
    }

    internal enum PowerUpKind
    {
        Overclock,
        Restore,
        UltSurge
    }

    internal enum EnemyArchetype
    {
        Scout,
        Bulwark,
        Boss
    }

    internal enum PracticeDifficulty
    {
        Easy = 0,
        Normal = 1,
        Hard = 2
    }

    internal enum TargetKind
    {
        Standard,
        Blast,
        Gold
    }

    internal enum DirectorCameraMode
    {
        FreeCruise = 0,
        PlayerFpv = 1,
        OverShoulder = 2,
        MultiWall = 3
    }
}
