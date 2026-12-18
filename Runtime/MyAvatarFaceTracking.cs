using System;
using System.Collections.Generic;
using UnityEngine;
using VRC.SDKBase;

namespace Orbiters.MyAvatar
{
    /// <summary>How much the face tracking smooths what VRCFaceTracking sends, as the template's "Local Smoothing" starts.</summary>
    public enum FaceTrackingSmoothing { Responsive, Balanced, Smooth }

    /// <summary>
    /// The face tracker the quick settings are for: a tracker keeps only the features it sends, Custom lets the creator
    /// choose; Everything is the template as it comes, until a tracker is chosen.
    /// </summary>
    public enum FaceTrackingPreset { Everything, MetaQuest, Vive, ARKit, Custom }

    /// <summary>The face tracking features others see: each one costs synced parameter bits.</summary>
    [Flags]
    public enum FaceTrackingFeatures
    {
        None = 0,
        Eyes = 1 << 0,
        Pupils = 1 << 1,
        Brows = 1 << 2,
        Mouth = 1 << 3,
        Tongue = 1 << 4,
        Cheeks = 1 << 5,
        Nose = 1 << 6,
        TongueDirections = 1 << 7,
        LipPress = 1 << 8,
        LipTighteners = 1 << 9,
        All = Eyes | Pupils | Brows | Mouth | Tongue | Cheeks | Nose | TongueDirections | LipPress | LipTighteners,
    }

    /// <summary>Which face tracking system My Avatar set up on this avatar (Legacy = 0 keeps earlier avatars unchanged).</summary>
    public enum FaceTrackingMode { Legacy = 0, Native = 1 }

    /// <summary>
    /// Face tracking as My Avatar set it up: VRChat's native face tracking (via Pawlygon VRC Facetracking, 0 synced bits)
    /// or the legacy Adjerry91 OSC template. Settings apply to the upload copy only (the template's files never change).
    /// Editor only.
    /// </summary>
    [DisallowMultipleComponent, AddComponentMenu("")]
    public sealed class MyAvatarFaceTracking : MonoBehaviour, IEditorOnly
    {
        public FaceTrackingMode mode = FaceTrackingMode.Legacy;
        public string standard;
        public SkinnedMeshRenderer face;
        [Tooltip("The face tracker the quick settings are for (legacy OSC template). Custom shows every setting.")]
        public FaceTrackingPreset preset = FaceTrackingPreset.Everything;
        [Tooltip("How much the face smooths VRCFaceTracking's values (legacy OSC template): the starting value of Local Smoothing, and a slower mouth.")]
        public FaceTrackingSmoothing smoothing = FaceTrackingSmoothing.Balanced;
        [Tooltip("The features synced to other players (legacy OSC template). Features left out are removed from the uploaded avatar's parameters.")]
        public FaceTrackingFeatures synced = FaceTrackingFeatures.All;
        [Tooltip("Smiles and frowns full at 80 %, a smile with the lip raised becomes a grin (the face's own, or one made from its cheek and eye squints), and Rexouium lip/cheek/eye weights apply.")]
        public bool expressiveMouth = true;
        [Tooltip("Pause hand-gesture expressions, blinks and ear-gesture mouth moves while native face tracking is active (0 synced bits, non-destructive).")]
        public bool guardAvatarAnimations = true;
        [Tooltip("Overall strength multiplier applied to native face tracking blendshapes (1 = default).")]
        [Range(0.5f, 2f)] public float trackingStrength = 1f;
        [Tooltip("Enable Pawlygon's Pupil Emulation component at upload (adds 1–3 synced bits when the avatar has pupil blendshapes).")]
        public bool pupilEmulation = false;
        /// <summary>
        /// The native mappings (Pawlygon's key overrides) My Avatar wrote for the face: worked out again for the face whenever
        /// the body changes. Mappings the person set themselves are not here and stay.
        /// </summary>
        [HideInInspector] public List<FaceTrackingMapping> mapped = new List<FaceTrackingMapping>();
    }

    /// <summary>A native tracking key and the face's blendshape it moves.</summary>
    [Serializable]
    public struct FaceTrackingMapping
    {
        public string key;
        public string blendshape;
    }
}
