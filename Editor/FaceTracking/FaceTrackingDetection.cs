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
        /// <summary>Another face tracking setup found on the avatar (what it is, native first), or null.</summary>
        public string Existing;
        public GameObject ExistingObject;
        /// <summary>
        /// Face tracking set up on the avatar outside <see cref="Ours"/>, with what gave it away (a template's prefab, its
        /// parameters in the expression parameters or controllers, its layers, its menu); empty when none. Beside
        /// <see cref="Ours"/>, the avatar has face tracking twice.
        /// </summary>
        public ForeignSetup Foreign = new ForeignSetup();
        /// <summary>
        /// How the face tracking on the avatar fits <see cref="Face"/> (<see cref="FaceTrackingFit.Of"/>: what MCB's warning
        /// after an install shows too): null when there is none, or it moves no shape of the face.
        /// </summary>
        public FaceTrackingFit Fit;
        /// <summary>Setups My Avatar left out of uploads for its own face tracking (made for another body).</summary>
        public List<GameObject> LeftOut = new List<GameObject>();
        /// <summary>Whether <see cref="Existing"/> is a legacy OSC setup that can be migrated to native face tracking.</summary>
        public bool ExistingIsLegacy;
        /// <summary>Whether a setup on the avatar (not My Avatar's) is made of Adjerry91's templates: its prefab, controllers or parameters.</summary>
        public bool ExistingIsAdjerry;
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

        internal static bool TemplatesInstalled => AssetDatabase.IsValidFolder(PackageFolder);

        public static FaceTrackingReport Inspect(Transform root)
        {
            var report = new FaceTrackingReport();
            if (root == null) return report;
            report.Ours = AvatarScope.Components<MyAvatarFaceTracking>(root)
                .FirstOrDefault(m => m != null && !AvatarScope.LeftOut(m.transform, root));
            var setups = Setups(root, report.Ours);
            var others = FaceTrackingReplace.Others(root);
            report.Existing = ExistingSetup(root, setups, others, out report.ExistingObject, out report.ExistingIsNative, out report.ExistingIsLegacy);
            report.Foreign = Foreign(root, setups, others);
            report.ExistingIsAdjerry = setups.Any(FromAdjerry);
            report.LeftOut = FaceTrackingReplace.LeftOut(root);
            report.Face = FaceTrackingFit.Face(root);
            if (report.Face == null) return report;
            // How what brings tracked values fits the face: the verdict MCB's warning after an install shows too.
            report.Fit = FaceTrackingFit.Of(root, report.Face);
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

        internal static IEnumerable<string> Shapes(Mesh mesh)
        {
            for (int i = 0; mesh != null && i < mesh.blendShapeCount; i++) yield return mesh.GetBlendShapeName(i);
        }

        /// <summary>
        /// The face tracking setups of <paramref name="root"/> that are not <paramref name="ours"/> (<see cref="FaceTrackingSetups"/>):
        /// what brings tracking to the avatar, not what reads it. Native face tracking turned on in the descriptor is ours
        /// once My Avatar's face tracking is on.
        /// </summary>
        internal static List<FaceTrackingSetups.Setup> Setups(Transform root, MyAvatarFaceTracking ours)
        {
            var skip = ours != null ? ours.transform : null;
            return FaceTrackingSetups.Find(root).Where(s => (skip == null || !s.Object.transform.IsChildOf(skip)) &&
                                                            !(ours != null && s.Native && s.By is VRCAvatarDescriptor)).ToList();
        }

        /// <summary>Every face tracking setup on <paramref name="root"/> that is not <paramref name="ours"/>, each said with the object bringing it.</summary>
        internal static ForeignSetup Foreign(Transform root, MyAvatarFaceTracking ours) => Foreign(root, Setups(root, ours), FaceTrackingReplace.Others(root));

        private static ForeignSetup Foreign(Transform root, List<FaceTrackingSetups.Setup> setups, List<GameObject> others)
        {
            var found = new ForeignSetup();
            if (root == null) return found;
            foreach (var setup in setups)
            {
                // Parts of one template going as one are said as that template, once.
                if (Whole(setup, others, root) is GameObject whole) found.Add("face tracking on “" + whole.name + "”", whole);
                // The avatar's own (its descriptor, a component on its root object) has no object of its own to select.
                else found.Add(Said(setup, root), setup.Object != root.gameObject ? setup.Object : null);
            }
            return found;
        }

        // What leaving a setup out leaves out when it is part of a template going as one (FaceTrackingReplace.Others), else null.
        private static GameObject Whole(FaceTrackingSetups.Setup setup, List<GameObject> others, Transform root) =>
            setup.Native ? null : others.FirstOrDefault(o => o != root.gameObject && o != setup.Object && setup.Object.transform.IsChildOf(o.transform));

        // A setup as the frames say it: "Pawlygon native face tracking on “X”", "face tracking on “X”", "22 tracked values in
        // “Params” read by the FX controller".
        private static string Said(FaceTrackingSetups.Setup setup, Transform root)
        {
            if (setup.Native)
                return setup.By is VRCAvatarDescriptor ? "native face tracking turned on in the avatar descriptor"
                    : setup.Kind == "Pawlygon native face tracking" ? "Pawlygon native face tracking on “" + setup.Object.name + "”"
                    : "native face tracking in the VRCFury Full Controller on “" + setup.Object.name + "”";
            if (setup.By is VRCAvatarDescriptor)
                return setup.Values.Count + " tracked values in “" + setup.Parameters.name + "” read by " +
                       AvatarLeftOut.And(setup.Controllers.Select(c => "“" + c.name + "”").ToList()) + (setup.Controllers.Count == 1 ? "" : " controllers");
            return "face tracking on “" + setup.Object.name + "”";
        }

        // The first setup found: native first (Pawlygon's, or set on the descriptor), else what brings tracked values (a
        // template, a creator's VRCFury or Modular Avatar setup, the avatar's own parameters).
        private static string ExistingSetup(Transform root, List<FaceTrackingSetups.Setup> setups, List<GameObject> others, out GameObject found, out bool isNative, out bool isLegacy)
        {
            var setup = setups.FirstOrDefault(s => s.Native) ?? setups.FirstOrDefault();
            isNative = setup != null && setup.Native; isLegacy = setup != null && !setup.Native;
            // The avatar's own (its descriptor, a component on its root object) has no object of its own to select.
            found = setup != null && setup.Object != root.gameObject ? setup.Object : null;
            if (setup == null) return null;
            if (setup.Native)
                return setup.By is VRCAvatarDescriptor ? "VRChat native face tracking on the avatar descriptor" : Said(setup, root);
            if (setup.By is VRCAvatarDescriptor) return "VRCFaceTracking parameters in “" + setup.Parameters.name + "”";
            // A part of a template going as one is said as that template.
            var shown = Whole(setup, others, root) ?? setup.Object;
            found = shown;
            string prefab = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(shown);
            if (IsTemplateAsset(prefab))
                return prefab.StartsWith(FaceTrackingNative.PawlygonPackageFolder + "/", StringComparison.Ordinal)
                    ? "Pawlygon VRCFT 1.x template “" + shown.name + "”"
                    : "Adjerry91’s template “" + shown.name + "”";
            return "face tracking brought by “" + shown.name + "”" + (shown == root.gameObject ? " itself" : "");
        }

        // Made of Adjerry91's templates: its prefab, a controller or its parameters are the package's files.
        private static bool FromAdjerry(FaceTrackingSetups.Setup setup)
        {
            bool Adjerry(string path) => !string.IsNullOrEmpty(path) && path.StartsWith(PackageFolder + "/", StringComparison.Ordinal);
            return !setup.Native && (Adjerry(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(setup.Object)) ||
                                     setup.Controllers.Any(c => Adjerry(AssetDatabase.GetAssetPath(c))) ||
                                     setup.Parameters != null && Adjerry(AssetDatabase.GetAssetPath(setup.Parameters)));
        }

        /// <summary>One of the template packages' files: Adjerry91's templates, Pawlygon's deprecated 1.x ones.</summary>
        internal static bool IsTemplateAsset(string path) => !string.IsNullOrEmpty(path) &&
            (path.StartsWith(PackageFolder + "/", StringComparison.Ordinal) ||
             path.StartsWith(FaceTrackingNative.PawlygonPackageFolder + "/Deprecated/", StringComparison.Ordinal));
    }
}
