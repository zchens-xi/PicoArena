#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine;

namespace PicoArena
{
    // ADB-driven, non-production test hooks. Only active when the app is launched
    // with the -pico-selftest command-line flag.
    public sealed partial class ArenaProbe
    {
        internal bool SelfTestPrimaryDown;
        internal bool SelfTestSecondaryDown;
        internal bool SelfTestGripDown;
        internal Vector3 SelfTestControllerLocalPosition;
        internal Quaternion SelfTestControllerLocalRotation = Quaternion.identity;

        internal bool SelfTestChargeIndicatorVisible =>
            chargeIndicatorRoot && chargeIndicatorRoot.gameObject.activeSelf;

        internal string SelfTestAnchorGuideText =>
            anchorGuideLabel ? anchorGuideLabel.text : "";
    }
}
#endif
