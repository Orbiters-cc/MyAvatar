using VRC.SDKBase.Editor;
using VRC.SDKBase.Editor.BuildPipeline;

namespace Orbiters.MyAvatar.Editor
{
    /// <summary>What the VRChat SDK is building, for the checks that only stop a publish.</summary>
    internal static class VrcSdkPublish
    {
        /// <summary>
        /// Whether the SDK builds an avatar to publish it (not Build &amp; Test). SDKs before 3.7.6 don't say which: never
        /// there, so those checks stay out of the way.
        /// </summary>
        internal static bool IsAvatarPublish(VRCSDKRequestedBuildType requestedBuildType)
        {
#if MYAVATAR_VRCSDK_3_7_6_OR_NEWER
            return requestedBuildType == VRCSDKRequestedBuildType.Avatar && VRC_SdkBuilder.ActiveBuildType == VRC_SdkBuilder.BuildType.Publish;
#else
            return false;
#endif
        }
    }
}
