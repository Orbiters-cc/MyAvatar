using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Orbiters.Toolkit.Editor.VRChat;
using Orbiters.Toolkit.Editor.VRChat.Parameters;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace Orbiters.MyAvatar.Editor.FaceTracking
{
    /// <summary>A face tracking feature others can see, and the one it needs to move at all.</summary>
    internal sealed class FaceTrackingFeature
    {
        public readonly FaceTrackingFeatures Flag, Parent;
        public readonly string Label, Detail;

        private FaceTrackingFeature(FaceTrackingFeatures flag, FaceTrackingFeatures parent, string label, string detail)
        { Flag = flag; Parent = parent; Label = label; Detail = detail; }

        // Pupils and brows are weighted by EyeTrackingActive in the templates, the mouth's parts and cheeks by LipTrackingActive.
        // A child comes after its parent: a feature is only effective when its parent is.
        public static readonly FaceTrackingFeature[] All =
        {
            new FaceTrackingFeature(FaceTrackingFeatures.Eyes, FaceTrackingFeatures.None, "Eyes", "Where you look, blinks and squints"),
            new FaceTrackingFeature(FaceTrackingFeatures.Pupils, FaceTrackingFeatures.Eyes, "Pupils", "Dilation, for eye trackers that measure it (Vive does; iPhone and Quest Pro don't)"),
            new FaceTrackingFeature(FaceTrackingFeatures.Brows, FaceTrackingFeatures.Eyes, "Brows", "Raised and frowning brows (not on Vive)"),
            new FaceTrackingFeature(FaceTrackingFeatures.Mouth, FaceTrackingFeatures.None, "Mouth", "Jaw, lips, smiles and frowns"),
            new FaceTrackingFeature(FaceTrackingFeatures.LipPress, FaceTrackingFeatures.Mouth, "Lip press", "Pressed lips and a raised upper lip (iPhone and Quest Pro, not Vive)"),
            new FaceTrackingFeature(FaceTrackingFeatures.LipTighteners, FaceTrackingFeatures.Mouth, "Lip tighteners", "Tightened lips (Quest Pro only)"),
            new FaceTrackingFeature(FaceTrackingFeatures.Nose, FaceTrackingFeatures.Mouth, "Nose", "Sneer (iPhone and Quest Pro, not Vive)"),
            new FaceTrackingFeature(FaceTrackingFeatures.Tongue, FaceTrackingFeatures.Mouth, "Tongue", "Sticking out"),
            new FaceTrackingFeature(FaceTrackingFeatures.TongueDirections, FaceTrackingFeatures.Tongue, "Tongue direction", "Side to side, up and down and roll (Vive only)"),
            new FaceTrackingFeature(FaceTrackingFeatures.Cheeks, FaceTrackingFeatures.Mouth, "Cheeks", "Puffed and sucked in (iPhones can't suck in)"),
        };

        /// <summary>
        /// The trackers: what each one sends, per VRCFaceTracking's compatibility table (docs.vrcft.io, Avatars,
        /// Compatibility), so nothing it cannot drive costs bits.
        /// </summary>
        public static readonly (FaceTrackingPreset preset, string label, string sub, FaceTrackingFeatures features, string note)[] Trackers =
        {
            (FaceTrackingPreset.MetaQuest, "Meta Quest", "Quest Pro",
                FaceTrackingFeatures.Eyes | FaceTrackingFeatures.Brows | FaceTrackingFeatures.Mouth | FaceTrackingFeatures.LipPress |
                FaceTrackingFeatures.LipTighteners | FaceTrackingFeatures.Nose | FaceTrackingFeatures.Tongue | FaceTrackingFeatures.Cheeks,
                "Quest Pro (Meta Movement): no pupil dilation, and the tongue only sticks out."),
            (FaceTrackingPreset.Vive, "Vive", "SRanipal",
                FaceTrackingFeatures.Eyes | FaceTrackingFeatures.Pupils | FaceTrackingFeatures.Mouth | FaceTrackingFeatures.Tongue |
                FaceTrackingFeatures.TongueDirections | FaceTrackingFeatures.Cheeks,
                "Vive Pro Eye and Facial Tracker: pupils and the tongue in every direction, but no brows, nose, lip press or tighteners."),
            (FaceTrackingPreset.ARKit, "Apple", "ARKit",
                FaceTrackingFeatures.Eyes | FaceTrackingFeatures.Brows | FaceTrackingFeatures.Mouth | FaceTrackingFeatures.LipPress |
                FaceTrackingFeatures.Nose | FaceTrackingFeatures.Tongue | FaceTrackingFeatures.Cheeks,
                "iPhone and iPad: no pupil dilation, no lip tighteners, and the tongue only sticks out."),
        };

        /// <summary>The features a tracker sends; Everything and Custom keep <paramref name="current"/>.</summary>
        public static FaceTrackingFeatures FeaturesOf(FaceTrackingPreset preset, FaceTrackingFeatures current)
        {
            foreach (var tracker in Trackers) if (tracker.preset == preset) return tracker.features;
            return current;
        }

        /// <summary>
        /// Chooses <paramref name="preset"/> on <paramref name="marker"/>: a tracker keeps its features with the recommended
        /// smoothing and the expressive mouth; Custom starts from what was chosen.
        /// </summary>
        public static void Choose(MyAvatarFaceTracking marker, FaceTrackingPreset preset)
        {
            marker.preset = preset;
            if (preset == FaceTrackingPreset.Custom || preset == FaceTrackingPreset.Everything) return;
            marker.synced = FeaturesOf(preset, marker.synced);
            marker.smoothing = FaceTrackingSmoothing.Balanced;
            marker.expressiveMouth = true;
        }
    }

    /// <summary>
    /// The template's synced parameters by feature: what each costs, and what a build leaves out. VRCFaceTracking only
    /// drives the parameters it finds on the avatar, so a feature whose parameters are gone simply stays at rest and
    /// costs nothing.
    /// </summary>
    internal static class FaceTrackingFeatureSet
    {
        internal const string EyeTrackingActive = "EyeTrackingActive", LipTrackingActive = "LipTrackingActive", EyeDilationEnable = "EyeDilationEnable";

        /// <summary>The feature a template parameter belongs to ("FT/v2/JawX4" is the mouth's); None for its state and settings.</summary>
        internal static FaceTrackingFeatures FeatureOf(string name)
        {
            if (string.IsNullOrEmpty(name)) return FaceTrackingFeatures.None;
            if (name == EyeTrackingActive) return FaceTrackingFeatures.Eyes;
            if (name == LipTrackingActive) return FaceTrackingFeatures.Mouth;
            if (name == EyeDilationEnable) return FaceTrackingFeatures.Pupils;
            int at = name.IndexOf("v2/", StringComparison.Ordinal);
            if (at < 0) return FaceTrackingFeatures.None;
            string v2 = name.Substring(at + 3);
            if (v2.StartsWith("Pupil", StringComparison.Ordinal) || v2.StartsWith("EyesDilation", StringComparison.Ordinal)) return FaceTrackingFeatures.Pupils;
            if (v2.StartsWith("Brow", StringComparison.Ordinal)) return FaceTrackingFeatures.Brows;
            if (v2.StartsWith("Eye", StringComparison.Ordinal)) return FaceTrackingFeatures.Eyes;
            if (v2.StartsWith("TongueOut", StringComparison.Ordinal)) return FaceTrackingFeatures.Tongue;
            if (v2.StartsWith("Tongue", StringComparison.Ordinal)) return FaceTrackingFeatures.TongueDirections;
            if (v2.StartsWith("Cheek", StringComparison.Ordinal)) return FaceTrackingFeatures.Cheeks;
            if (v2.StartsWith("Nose", StringComparison.Ordinal)) return FaceTrackingFeatures.Nose;
            if (v2.StartsWith("MouthPress", StringComparison.Ordinal) || v2.StartsWith("MouthRaiserUpper", StringComparison.Ordinal)) return FaceTrackingFeatures.LipPress;
            if (v2.StartsWith("MouthTightener", StringComparison.Ordinal)) return FaceTrackingFeatures.LipTighteners;
            return FaceTrackingFeatures.Mouth;
        }

        /// <summary>The chosen features that can move: pupils and brows need the eyes; the mouth's parts, the tongue and cheeks the mouth.</summary>
        internal static FaceTrackingFeatures Effective(FaceTrackingFeatures chosen)
        {
            foreach (var feature in FaceTrackingFeature.All)
                if (feature.Parent != FaceTrackingFeatures.None && (chosen & feature.Parent) == 0) chosen &= ~feature.Flag;
            return chosen;
        }

        internal static bool Kept(string parameter, FaceTrackingFeatures synced)
        {
            var feature = FeatureOf(parameter);
            return feature == FaceTrackingFeatures.None || (Effective(synced) & feature) != 0;
        }

        /// <summary>What the template on the avatar costs: the bits of its state and settings, then of each feature it has.</summary>
        internal sealed class Costs
        {
            public int Base;
            public readonly Dictionary<FaceTrackingFeatures, int> Features = new Dictionary<FaceTrackingFeatures, int>();
            public int Total(FaceTrackingFeatures synced) =>
                Base + Features.Where(f => (Effective(synced) & f.Key) != 0).Sum(f => f.Value);
            public int All => Base + Features.Values.Sum();
            public bool Has(FaceTrackingFeatures feature) => Features.ContainsKey(feature);
        }

        internal static Costs CostsOf(GameObject template)
        {
            var costs = new Costs();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var parameter in Parameters(template))
            {
                if (!parameter.networkSynced || !seen.Add(parameter.name)) continue;
                int bits = SyncedCost(parameter);
                var feature = FeatureOf(parameter.name);
                if (feature == FaceTrackingFeatures.None) costs.Base += bits;
                else costs.Features[feature] = (costs.Features.TryGetValue(feature, out int sum) ? sum : 0) + bits;
            }
            return costs;
        }

        /// <summary>The template's parameters a build with <paramref name="synced"/> leaves out.</summary>
        internal static HashSet<string> Removed(IEnumerable<string> parameters, FaceTrackingFeatures synced) =>
            new HashSet<string>(parameters.Where(p => !Kept(p, synced)), StringComparer.Ordinal);

        /// <summary>The parameters of the template's VRCFury Full Controllers (its face and eye rotation controllers).</summary>
        internal static IEnumerable<VRCExpressionParameters.Parameter> Parameters(GameObject template) =>
            ControllerAssets(template).SelectMany(a => a.asset.parameters ?? Array.Empty<VRCExpressionParameters.Parameter>()).Where(p => p != null && !string.IsNullOrEmpty(p.name));

        internal static IEnumerable<(object feature, VRCExpressionParameters asset)> ControllerAssets(GameObject template)
        {
            if (template == null) yield break;
            foreach (var (component, feature, kind) in VrcFury.Features(template))
            {
                // What uploads leave out (a setup replaced for another body, tagged EditorOnly) brings no parameter.
                if (kind != "FullController" || AvatarScope.LeftOut(component.transform, template.transform) || !(VrcFury.Field(feature, "prms") is IEnumerable entries)) continue;
                foreach (var entry in entries)
                    if (VrcFury.ObjectReference(VrcFury.Field(entry, "parameters")) is VRCExpressionParameters asset)
                        yield return (feature, asset);
            }
        }

        internal static int SyncedCost(VRCExpressionParameters.Parameter p)
        {
            if (p == null || !AvatarParameterBudget.IsSynced(p)) return 0;
            return ParameterBits.Of(p.valueType);
        }

        // Every parameter budget (My Avatar's, the gallery's, the Toolkit's) counts the template as it will upload.
        [InitializeOnLoadMethod]
        private static void CountAsBuilt()
        {
            AvatarParameterBudget.FaceTrackingOwners.Add(go => go != null && go.GetComponentInParent<MyAvatarFaceTracking>(true) != null);
            AvatarParameterBudget.BuildRemovedParameters.Add(component =>
            {
                var marker = component != null ? component.GetComponentInParent<MyAvatarFaceTracking>(true) : null;
                if (marker == null || marker.mode == FaceTrackingMode.Native) return null;
                var synced = Built(marker);
                return synced == FaceTrackingFeatures.All ? null : Removed(Parameters(component.gameObject).Select(p => p.name), synced);
            });
        }

        /// <summary>
        /// The features an upload keeps: the chosen ones the face has shapes for, that face being the one the build animates
        /// (the marker's, or the face found on the avatar when the marker's is gone, as <see cref="FaceTrackingBuild"/> does).
        /// </summary>
        internal static FaceTrackingFeatures Built(MyAvatarFaceTracking marker)
        {
            if (marker == null) return FaceTrackingFeatures.None;
            var descriptor = marker.GetComponentInParent<VRC.SDKBase.VRC_AvatarDescriptor>(true);
            var face = descriptor != null ? FaceTrackingSetup.CurrentFace(marker, descriptor.transform) : marker.face;
            return marker.synced & FaceTrackingDetection.Trackable(FaceTrackingStandard.Find(marker.standard), face != null ? face.sharedMesh : null);
        }
    }
}
