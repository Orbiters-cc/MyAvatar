using UnityEngine;
using VRC.SDKBase;

namespace Orbiters.MyAvatar
{
    /// <summary>
    /// Marks an object My Avatar left out of uploads (tagged EditorOnly) for a tool it added in its place: another
    /// locomotion when GoGoLoco went on. Removing that tool gives the object back its own tag, and only objects carrying this
    /// mark: one the person tagged EditorOnly themselves stays as they left it. Left out of uploads with its object.
    /// </summary>
    [DisallowMultipleComponent, AddComponentMenu("")]
    [HelpURL("https://orbiters.cc")]
    public sealed class MyAvatarLeftOut : MonoBehaviour, IEditorOnly
    {
        /// <summary>The tool this object made way for ("GoGoLoco").</summary>
        public string madeWayFor;
        /// <summary>The object's tag before My Avatar tagged it EditorOnly.</summary>
        public string previousTag = "Untagged";
    }
}
