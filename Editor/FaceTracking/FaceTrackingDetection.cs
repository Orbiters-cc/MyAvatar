using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Orbiters.Toolkit.Editor.VRChat.Parameters;
using Orbiters.Toolkit.Editor.VRChat;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace Orbiters.MyAvatar.Editor.FaceTracking
{
    /// <summary>What the avatar has for face tracking: its face, the standard it fits best, and any setup already there.</summary>
    internal sealed class FaceTrackingReport
    {
        public SkinnedMeshRenderer Face;
        public FaceTrackingStandard Standard;
        public int Found, Needed;
        public List<string> Missing = new List<string>();
        /// <summary>The standard's core shapes by part: the eyes (with the brows) and the mouth (jaw, lips, cheeks, tongue).</summary>
        public FaceTrackingPart Eyes = new FaceTrackingPart("Eyes"), Mouth = new FaceTrackingPart("Mouth");
        /// <summary>The setup My Avatar put on this avatar, if any (Native or Legacy).</summary>
        public MyAvatarFaceTracking Ours;
        /// <summary>Another face tracking setup found on the avatar (what it is), or null.</summary>
        public string Existing;
        public GameObject ExistingObject;
        /// <summary>
        /// Face tracking set up on the avatar outside <see cref="Ours"/>, with what gave it away (a template's prefab, its
        /// parameters in the expression parameters or controllers, its layers, its menu); empty when none. Beside
        /// <see cref="Ours"/>, the avatar has face tracking twice.
        /// </summary>
        public ForeignSetup Foreign = new ForeignSetup();
        /// <summary>Whether <see cref="Existing"/> is a legacy OSC setup that can be migrated to native face tracking.</summary>
        public bool ExistingIsLegacy;
        /// <summary>Whether <see cref="Existing"/> is already VRChat native face tracking (Pawlygon or descriptor).</summary>
        public bool ExistingIsNative;
        /// <summary>How many of VRChat's 102 native Unified Expressions keys resolve on <see cref="Face"/>.</summary>
        public int NativeMappedKeys;
        /// <summary>Computed extra synced parameter bits the legacy Adjerry91 template would add on this avatar.</summary>
        public int LegacyExtraBits;
        public bool MeasuredTemplate;
        /// <summary>Synced parameter bits this avatar currently uses (before compression).</summary>
        public int CurrentSyncedBits;
        /// <summary>Remaining synced bits out of 256 if the legacy template were added (negative when over limit).</summary>
        public int RemainingAfterLegacy => ParameterBudget.MaxSyncedBits - (CurrentSyncedBits + LegacyExtraBits);
        public bool OverBudgetWithLegacy => RemainingAfterLegacy < 0;

        // Worth setting up when one part has most of its shapes: a face made for lip tracking only (or eyes only) still moves.
        public bool Ready => Standard != null && (Eyes.Ready || Mouth.Ready);
        public bool NativeReady => NativeMappedKeys > 0;
        public bool SetUp => Ours != null || Existing != null;
        public bool IsNative => Ours != null && Ours.mode == FaceTrackingMode.Native;
        public bool IsLegacy => Ours != null && Ours.mode == FaceTrackingMode.Legacy;
        /// <summary>The features this face can show: a part without a single shape of the standard is left out.</summary>
        public FaceTrackingFeatures Trackable => FaceTrackingDetection.Features(Eyes.Found > 0, Mouth.Found > 0);
    }

    /// <summary>One part of the face a standard animates: how many of its core shapes the face has, and which are missing.</summary>
    internal sealed class FaceTrackingPart
    {
        public readonly string Name;
        public int Found, Needed;
        public readonly List<string> Missing = new List<string>();
        public FaceTrackingPart(string name) { Name = name; }

        // "Most of the blendshapes": three quarters of the part's core shapes.
        public bool Ready => Needed > 0 && Found * 4 >= Needed * 3;
    }

    internal static class FaceTrackingDetection
    {
        internal const string PackageId = "adjerry91.vrcft.templates";
        internal const string PackageFolder = "Packages/" + PackageId;
        internal const string Repository = "https://github.com/Adjerry91/VRCFaceTracking-Templates";
        /// <summary>How to install VRCFaceTracking, the desktop app that sends the tracker's data to VRChat.</summary>
        internal const string VrcftInstall = "https://docs.vrcft.io/docs/vrcft-software/vrcft";

        /// <summary>The installed templates' version, or null.</summary>
        internal static string TemplatesVersion => UnityEditor.PackageManager.PackageInfo.FindForAssetPath(PackageFolder)?.version;
        internal const string Credit = "Face tracking blendshapes are animated by Adjerry91’s Face Tracking Templates";
        // VRCFaceTracking's parameters: "v2/JawOpen", "FT/v2/EyeLidLeft", and the tracking state flags.
        private static readonly Regex TrackingParameter = new Regex(@"^(?:FT/)?v2/", RegexOptions.CultureInvariant);

        internal static bool TemplatesInstalled => AssetDatabase.IsValidFolder(PackageFolder);

        public static FaceTrackingReport Inspect(Transform root)
        {
            var report = new FaceTrackingReport();
            if (root == null) return report;
            report.Ours = root.GetComponentsInChildren<MyAvatarFaceTracking>(true)
                .FirstOrDefault(m => m != null && !FaceTrackingNative.IsEditorOnly(m.transform, root));
            report.Existing = ExistingSetup(root, report.Ours, out report.ExistingObject, out report.ExistingIsNative, out report.ExistingIsLegacy);
            report.Foreign = Foreign(root, report.Ours);
            report.Face = Face(root);
            if (report.Face == null) return report;
            var rawShapes = Shapes(report.Face.sharedMesh).ToList();
            var shapes = FaceTrackingNames.Index(rawShapes);
            var ours = report.Ours != null && report.Ours.mode == FaceTrackingMode.Legacy ? FaceTrackingStandard.Find(report.Ours.standard) : null;
            // The standard whose usable parts (those with most of their shapes) cover most of it; else the best covered one.
            // Ties go to the first: Unified Expressions is what VRCFaceTracking speaks natively.
            (int usable, int found)? best = null;
            foreach (var standard in ours != null ? new[] { ours } : FaceTrackingStandard.All)
            {
                var (eyes, mouth) = Parts(standard, shapes);
                int found = eyes.Found + mouth.Found, usable = (eyes.Ready ? eyes.Found : 0) + (mouth.Ready ? mouth.Found : 0);
                if (best != null && !Better(usable, found, standard.Core.Length, best.Value.usable, best.Value.found, report.Needed)) continue;
                best = (usable, found);
                report.Standard = standard; report.Found = found; report.Needed = standard.Core.Length;
                report.Missing = eyes.Missing.Concat(mouth.Missing).ToList();
                report.Eyes = eyes; report.Mouth = mouth;
            }
            report.NativeMappedKeys = FaceTrackingNativeKeys.ResolveAll(rawShapes, useAllKeys: true).Count;
            if (report.Standard != null)
            {
                var budget = AvatarParameterBudget.Estimate(root.gameObject);
                var descriptor = root.GetComponent<VRCAvatarDescriptor>();
                var parameters = descriptor != null && descriptor.customExpressions ? descriptor.expressionParameters : null;
                int descriptorBits = parameters?.parameters?.Sum(FaceTrackingFeatureSet.SyncedCost) ?? 0;
                report.CurrentSyncedBits = budget.TotalBeforeCompression - budget.DescriptorBits + descriptorBits;
                report.LegacyExtraBits = EstimateLegacyExtraBits(root, report);
            }
            return report;
        }

        /// <summary>
        /// Computes the real extra synced parameter bits the legacy Adjerry91 template will add on <paramref name="root"/>:
        /// uses the installed template prefab's actual parameter assets when present (filtered by trackable parts, excluding
        /// globals already synced on the avatar), else the standard's measured per-part bit cost minus overlapping globals.
        /// </summary>
        internal static int EstimateLegacyExtraBits(Transform root, FaceTrackingReport report)
        {
            if (report?.Standard == null) return 0;
            var descriptor = root != null ? root.GetComponent<VRCAvatarDescriptor>() : null;
            var existingSynced = new HashSet<string>(StringComparer.Ordinal);
            if (descriptor != null && descriptor.customExpressions && descriptor.expressionParameters?.parameters != null)
                foreach (var p in descriptor.expressionParameters.parameters)
                    if (p != null && !string.IsNullOrEmpty(p.name) && AvatarParameterBudget.IsSynced(p))
                        existingSynced.Add(p.name);

            if (TemplatesInstalled)
            {
                string guid = AssetDatabase.FindAssets(report.Standard.Prefab + " t:Prefab", new[] { PackageFolder })
                    .FirstOrDefault(g => System.IO.Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(g)) == report.Standard.Prefab);
                var prefab = guid != null ? AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid)) : null;
                if (prefab != null)
                {
                    report.MeasuredTemplate = true;
                    foreach (var (feature, asset) in FaceTrackingFeatureSet.ControllerAssets(root.gameObject))
                        foreach (var p in asset.parameters ?? Array.Empty<VRCExpressionParameters.Parameter>())
                            if (p != null && AvatarParameterBudget.IsSynced(p) && VrcFury.IsGlobalParameter(feature, p.name))
                                existingSynced.Add(p.name);
                    int bits = 0;
                    foreach (var group in FaceTrackingFeatureSet.ControllerAssets(prefab).GroupBy(pair => pair.feature))
                    {
                        var local = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var p in group.SelectMany(pair => pair.asset.parameters ?? Array.Empty<VRCExpressionParameters.Parameter>()))
                        {
                            if (p == null || string.IsNullOrEmpty(p.name) || !FaceTrackingFeatureSet.Kept(p.name, report.Trackable) ||
                                !AvatarParameterBudget.IsSynced(p)) continue;
                            var names = VrcFury.IsGlobalParameter(group.Key, p.name) ? existingSynced : local;
                            if (names.Add(p.name)) bits += FaceTrackingFeatureSet.SyncedCost(p);
                        }
                    }
                    return bits;
                }
            }

            // The package version and global parameter names are unknown until it is installed.
            return report.Standard.BitsFor(report.Eyes.Found > 0, report.Mouth.Found > 0);
        }

        // a/aTotal against b/bTotal: more of the standard usable first, then more of it found.
        private static bool Better(int aUsable, int aFound, int aTotal, int bUsable, int bFound, int bTotal)
        {
            long usable = (long)aUsable * bTotal - (long)bUsable * aTotal;
            return usable != 0 ? usable > 0 : (long)aFound * bTotal > (long)bFound * aTotal;
        }

        /// <summary>The eye and brow shapes of a standard ("EyeClosedLeft", "browDownLeft", "Eye_Left_Blink"); the rest is the mouth's.</summary>
        internal static bool IsEyes(string coreShape) =>
            coreShape.StartsWith("eye", StringComparison.OrdinalIgnoreCase) || coreShape.StartsWith("brow", StringComparison.OrdinalIgnoreCase);

        /// <summary>How much of <paramref name="standard"/>'s eyes and mouth the face with <paramref name="shapes"/> (<see cref="FaceTrackingNames.Index"/>) has.</summary>
        internal static (FaceTrackingPart eyes, FaceTrackingPart mouth) Parts(FaceTrackingStandard standard, IReadOnlyDictionary<string, string> shapes)
        {
            var eyes = new FaceTrackingPart("Eyes"); var mouth = new FaceTrackingPart("Mouth");
            foreach (string name in standard.Core)
            {
                var part = IsEyes(name) ? eyes : mouth;
                part.Needed++;
                if (FaceTrackingNames.Resolve(name, shapes) != null) part.Found++; else part.Missing.Add(name);
            }
            return (eyes, mouth);
        }

        /// <summary>The features of the eyes (pupils and brows with them) and of the mouth (its parts, tongue and cheeks).</summary>
        internal static FaceTrackingFeatures Features(bool eyes, bool mouth) =>
            (eyes ? FaceTrackingFeatures.Eyes | FaceTrackingFeatures.Pupils | FaceTrackingFeatures.Brows : FaceTrackingFeatures.None) |
            (mouth ? FaceTrackingFeatures.All & ~(FaceTrackingFeatures.Eyes | FaceTrackingFeatures.Pupils | FaceTrackingFeatures.Brows) : FaceTrackingFeatures.None);

        /// <summary>
        /// The features <paramref name="face"/> can show with <paramref name="standard"/>'s template: a part without any of its
        /// shapes moves nothing, so its parameters are left out (they come back once the face has them). All when unknown.
        /// </summary>
        internal static FaceTrackingFeatures Trackable(FaceTrackingStandard standard, Mesh face)
        {
            if (standard == null || face == null) return FaceTrackingFeatures.All;
            var (eyes, mouth) = Parts(standard, FaceTrackingNames.Index(Shapes(face)));
            return Features(eyes.Found > 0, mouth.Found > 0);
        }

        /// <summary>The mesh with the face: the one lip sync uses, else "Body", else the one with the most blendshapes.</summary>
        internal static SkinnedMeshRenderer Face(Transform root)
        {
            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            var viseme = descriptor != null ? descriptor.VisemeSkinnedMesh : null;
            if (viseme != null && viseme.sharedMesh != null && viseme.sharedMesh.blendShapeCount > 0) return viseme;
            var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh != null && r.sharedMesh.blendShapeCount > 0).ToList();
            return renderers.FirstOrDefault(r => r.name == "Body") ?? renderers.OrderByDescending(r => r.sharedMesh.blendShapeCount).FirstOrDefault();
        }

        internal static IEnumerable<string> Shapes(Mesh mesh)
        {
            for (int i = 0; mesh != null && i < mesh.blendShapeCount; i++) yield return mesh.GetBlendShapeName(i);
        }

        /// <summary>Every sign of a face tracking setup on <paramref name="root"/> that is not <paramref name="ours"/>.</summary>
        internal static ForeignSetup Foreign(Transform root, MyAvatarFaceTracking ours)
        {
            var skip = ours != null ? ours.transform : null;
            var found = DuplicateSetups.Find(root, DuplicateSetups.FaceTracking, skip);
            if (root == null) return found;
            // Pawlygon's components unpacked from its prefab, and native face tracking set on the descriptor by hand.
            var pawlygon = FaceTrackingNative.FindExternalPawlygon(root, skip);
            if (pawlygon != null && !DuplicateSetups.FaceTracking.IsPackageAsset(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(pawlygon.gameObject)))
                found.Add("Pawlygon native face tracking on “" + pawlygon.name + "”", pawlygon.gameObject);
            if (ours == null && FaceTrackingNative.HasDescriptorNativeSetup(root.GetComponent<VRCAvatarDescriptor>()))
                found.Add("native face tracking turned on in the avatar descriptor", root.gameObject);
            return found;
        }

        // Native setups (external Pawlygon or direct descriptor enableFaceTracking), Adjerry91's / Pawlygon 1.x templates,
        // or VRCFaceTracking parameters already in the avatar's menu parameters or FX controller.
        private static string ExistingSetup(Transform root, MyAvatarFaceTracking ours, out GameObject found, out bool isNative, out bool isLegacy)
        {
            isNative = false; isLegacy = false; found = null;
            var skip = ours != null ? ours.transform : null;

            var pawlygon = FaceTrackingNative.FindExternalPawlygon(root, skip);
            if (pawlygon != null)
            {
                found = pawlygon.gameObject;
                isNative = true;
                return "Pawlygon native face tracking on “" + found.name + "”";
            }

            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            if (ours == null && FaceTrackingNative.HasDescriptorNativeSetup(descriptor))
            {
                found = descriptor.gameObject;
                isNative = true;
                return "VRChat native face tracking on the avatar descriptor";
            }

            found = PackageUse.Prefab(root, IsTemplateAsset, skip);
            if (found != null && !FaceTrackingNative.IsEditorOnly(found.transform, root))
            {
                isLegacy = true;
                return found.name.IndexOf("Pawlygon", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "Pawlygon VRCFT 1.x template “" + found.name + "”"
                    : "Adjerry91’s template “" + found.name + "”";
            }
            found = null;

            var component = PackageUse.Component(root, IsTemplateAsset, skip);
            if (component != null && !FaceTrackingNative.IsEditorOnly(component.transform, root))
            {
                found = component.gameObject;
                isLegacy = true;
                return "a legacy face tracking template on “" + component.name + "”";
            }

            if (descriptor == null) return null;
            if (descriptor.expressionParameters != null && descriptor.expressionParameters.parameters != null &&
                descriptor.expressionParameters.parameters.Any(p => p != null && TrackingParameter.IsMatch(p.name ?? "")))
            {
                isLegacy = true;
                return "VRCFaceTracking parameters in “" + descriptor.expressionParameters.name + "”";
            }
            var fx = (descriptor.baseAnimationLayers ?? Array.Empty<VRCAvatarDescriptor.CustomAnimLayer>())
                .FirstOrDefault(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController as AnimatorController;
            if (fx != null && fx.parameters.Any(p => TrackingParameter.IsMatch(p.name)))
            {
                isLegacy = true;
                return "VRCFaceTracking parameters in the FX controller “" + fx.name + "”";
            }
            return null;
        }

        private static bool IsTemplateAsset(string path) => !string.IsNullOrEmpty(path) &&
            (path.StartsWith(PackageFolder + "/", StringComparison.Ordinal) ||
             path.StartsWith(FaceTrackingNative.PawlygonPackageFolder + "/Deprecated/", StringComparison.Ordinal));
    }
}
