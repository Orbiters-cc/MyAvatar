using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Orbiters.Toolkit.Editor.Animations;
using Orbiters.Toolkit.Editor.VRChat.BlendShapes;
using Orbiters.Toolkit.Editor.VRChat.Build;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;
using VRC.SDKBase.Editor.BuildPipeline;
using Object = UnityEngine.Object;
using Orbiters.Toolkit.Editor.VRChat;

namespace Orbiters.MyAvatar.Editor.FaceTracking
{
    /// <summary>
    /// My Avatar's non-destructive build pipeline around Pawlygon's native VRChat Face Tracking (SDK 3.10.6+):
    /// <list type="bullet">
    /// <item><c>-11600</c> (<see cref="Prepare"/>): fills non-standard blendshape overrides (e.g. Rexouium 1.6's
    /// <c>LipTrack_*</c>, <c>Blink_L/R</c>, <c>EyesWide_L/R</c>) on the build copy before Pawlygon runs at <c>-11500</c>,
    /// and removes <c>PawlygonFTPupilEmulation</c> on the build copy unless opted in (keeping 0 synced bits by default);</item>
    /// <item><c>-11400</c> (<see cref="TuneDescriptor"/>): runs right after Pawlygon (<c>-11500</c>) and before NDMF
    /// (<c>-11000</c>) / VRCFury (<c>-10000</c>) blendshape optimizers, carrying My Avatar's Rexouium adjustments
    /// (natural smile / sculpted <c>Grin_L/R</c> or squint grin, 80% smile/frown gain, shape weights, coupled secondary
    /// shapes like <c>MouthNarrow</c>/<c>BrowUp</c>/<c>LookUp_L/R</c>/<c>LookDown_L/R</c>, diagonal tongue morphs),
    /// eye-white protection, and expression strength scale into native descriptor multipliers and expressions;</item>
    /// <item><c>-9010</c> (via <see cref="FaceTrackingBuild.Apply"/> → <see cref="GateNativeFx"/>): non-destructively
    /// pauses unguarded hand-gesture expression layers (<c>UserFaceTracking</c>), blinks (<c>UserEyeTracking</c>), and
    /// ear-gesture jaw/tongue/mouth moves (non-synced <c>MyAvatarFT/LipQuiet</c>) with 0 synced parameter bits.</item>
    /// </list>
    /// </summary>
    internal static class FaceTrackingNativeBuild
    {
        internal const string UserFaceTracking = "UserFaceTracking";
        internal const string UserEyeTracking = "UserEyeTracking";
        internal const string NativeLipQuiet = "MyAvatarFT/LipQuiet";
        private const string NativeMouthDriverLayer = "My Avatar FT - Mouth Quiet";

        // Same Ultirex/Rexouium blendshape weights and coupled shapes as FaceTrackingBuild.Tuning.cs.
        internal static readonly Dictionary<string, (float scale, string with, float factor)> RexouiumRules =
            new Dictionary<string, (float, string, float)>(StringComparer.Ordinal)
            {
                ["LipTrack_LipCornerLowDown_L"] = (.2f, null, 0f), ["LipTrack_LipCornerLowDown_R"] = (.2f, null, 0f),
                ["LipTrack_CheekPuff_L"] = (.714f, null, 0f), ["LipTrack_CheekPuff_R"] = (.714f, null, 0f),
                ["LipTrack_LowerLipLeft"] = (.426f, null, 0f), ["LipTrack_LowerLipRight"] = (.426f, null, 0f),
                ["LipTrack_UpperLipLeft"] = (.105f, null, 0f), ["LipTrack_UpperLipRight"] = (.105f, null, 0f),
                ["LipTrack_Pout_Pucker"] = (.2f, "MouthNarrow", .6f),
                ["EyesWide_L"] = (1f, "BrowUp", .138f), ["EyesWide_R"] = (1f, "BrowUp", .138f),
                ["Eye_LookUp_L"] = (1f, "LookUp_L", 1f), ["Eye_LookUp_R"] = (1f, "LookUp_R", 1f),
                ["Eye_LookDown_L"] = (1f, "LookDown_L", 1f), ["Eye_LookDown_R"] = (1f, "LookDown_R", 1f),
            };

        internal sealed class NativePlan
        {
            public string FacePath;
            public Mesh Face;
            public Transform Root;
            public bool Expressive;
            public float TrackingStrength;
            public bool GuardAvatarAnimations;
            public bool TongueMorphsEnabled;
            public HashSet<string> TrackedShapes = new HashSet<string>(StringComparer.Ordinal);
        }

        private sealed class Planned { public NativePlan Plan; }

        internal static NativePlan TakePlan(GameObject avatar)
        {
            var planned = BuildContext.For(avatar).State<Planned>();
            var plan = planned.Plan;
            planned.Plan = null;
            return plan;
        }

#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
        // A later merge can add expressions after our tuning pass. Keep only a weak reference to
        // each build clone, including when another callback aborts its build before final validation.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameObject, object> Tuned =
            new System.Runtime.CompilerServices.ConditionalWeakTable<GameObject, object>();

        internal sealed class NativeTuningResult
        {
            public int Grins, Gains, WeightedShapes, CoupledShapes, DiagonalTongues, EyeWhite;
            public float Strength;
            public bool Expressive;

            public override string ToString() =>
                (Expressive
                    ? $"Rexouium/mouth tuning: {Grins} grins, {Gains} smile/frown gains, {WeightedShapes} weighted shapes, {CoupledShapes} coupled shapes" +
                      (DiagonalTongues > 0 ? $", {DiagonalTongues} diagonal tongue morphs" : "") + "."
                    : "Raw native mapping (natural smile & mouth weights off).") +
                (!Mathf.Approximately(Strength, 1f) ? $" Expression strength {Strength:P0}." : "") +
                (EyeWhite > 0 ? $" {EyeWhite} eye-white shapes eased." : "");
        }

#endif

        // Before Pawlygon's FTDescriptorBuildHook (-11500).
        internal sealed class Prepare : IVRCSDKPreprocessAvatarCallback
        {
            public int callbackOrder => -11600;

            public bool OnPreprocessAvatar(GameObject avatar)
            {
                var planned = BuildContext.For(avatar).State<Planned>();
                planned.Plan = null;
#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
                Tuned.Remove(avatar);
#endif
                var markers = avatar.GetComponentsInChildren<MyAvatarFaceTracking>(true)
                    .Where(m => !AvatarScope.LeftOut(m.transform, avatar.transform)).ToList();
                var marker = markers.FirstOrDefault(m => m.mode == FaceTrackingMode.Native);
                if (marker == null) return true;
                string problem = FaceTrackingNative.SdkRequirementMessage() ?? FaceTrackingNative.TemplateProblem();
                // The packages can be changed in one click: offered right away, or the person is left with an upload that stops.
                bool repairable = problem != null && FaceTrackingNative.PackagesNeedChange;
                if (problem == null && (markers.Count != 1 || FaceTrackingNative.FindComponent(marker.gameObject, FaceTrackingNative.TypeFaceTracking) == null))
                    problem = "Restore the Pawlygon native tracking prefab and keep one active tracking setup on this avatar.";
                if (problem != null)
                {
                    if (repairable) problem += " " + FaceTrackingRepairWindow.Hint;
                    Debug.LogError("[My Avatar] " + problem, avatar);
                    if (repairable) FaceTrackingRepairWindow.Offer();
                    return false;
                }

                var face = FaceTrackingSetup.CurrentFace(marker, avatar.transform);
                if (face == null || EditorUtility.IsPersistent(avatar) || UnityEditor.SceneManagement.PrefabStageUtility.GetPrefabStage(avatar) != null)
                {
                    Debug.LogError("[My Avatar] Native tracking needs a build copy with a valid face mesh.", avatar);
                    return false;
                }
                FaceTrackingNative.SyncNonAutoFillOverrides(marker.gameObject, avatar.transform, face, undo: false);

                // Pawlygon's FTAvatarUtils.GetBuildComponents ignores MonoBehaviour.enabled; destroy Pupil Emulation
                // on the build copy when not opted in so it adds 0 synced bits and 0 extra FX layers.
                if (!marker.pupilEmulation)
                {
                    var pupil = FaceTrackingNative.FindComponent(marker.gameObject, FaceTrackingNative.TypePupilEmulation);
                    if (pupil != null) Object.DestroyImmediate(pupil);
                }

                var settings = FaceTrackingNative.ReadSettings(marker.gameObject);
                // The upstream guard builder generates synced parameters for existing blink/lip readers even
                // with its gesture menu off. Core tracking uses our receiver-side guards instead.
                if (!settings.GuardGestures)
                {
                    var guards = FaceTrackingNative.FindComponent(marker.gameObject, FaceTrackingNative.TypeGuards);
                    if (guards != null) Object.DestroyImmediate(guards);
                }
                planned.Plan = new NativePlan
                {
                    FacePath = face != null ? AnimationUtility.CalculateTransformPath(face.transform, avatar.transform) : "",
                    Face = face != null ? face.sharedMesh : null,
                    Root = avatar.transform,
                    Expressive = marker.expressiveMouth,
                    TrackingStrength = Mathf.Clamp(marker.trackingStrength <= 0f ? 1f : marker.trackingStrength, .5f, 1.5f),
                    GuardAvatarAnimations = marker.guardAvatarAnimations,
                    TongueMorphsEnabled = settings.TongueMorphs != NativeTongueMorphMode.Off,
                };
                return true;
            }
        }

#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
        // Right after Pawlygon (-11500), before NDMF (-11000) and VRCFury (-10000) blendshape optimizers.
        internal sealed class TuneDescriptor : IVRCSDKPreprocessAvatarCallback
        {
            public int callbackOrder => -11400;

            public bool OnPreprocessAvatar(GameObject avatar)
            {
                var planned = BuildContext.For(avatar).State<Planned>();
                var plan = planned.Plan;
                if (plan == null) return true;
                var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
                if (descriptor == null || !descriptor.enableFaceTracking || descriptor.faceTrackingMeshes == null ||
                    !descriptor.faceTrackingMeshes.Any(m => m != null && m.sharedMesh != null))
                {
                    Debug.LogError("[My Avatar] Pawlygon did not build a native face tracking mesh. Check the prefab and its mesh selection.", avatar);
                    return false;
                }

                var result = ApplyTuning(descriptor, plan.Face, plan.Expressive, plan.TrackingStrength, plan.TongueMorphsEnabled);
                CollectTrackedShapes(descriptor, plan.TrackedShapes);
                EditorUtility.SetDirty(descriptor);

                var warnings = CollectExpressionWarnings(descriptor);
                if (warnings.Count > 0)
                {
                    Debug.LogError("[My Avatar] Native face tracking expressions failed SDK validation. " + string.Join(" ", warnings), descriptor);
                    return false;
                }

                Tuned.GetValue(avatar, _ => new object());
                Debug.Log($"[My Avatar] Native face tracking ({avatar.name}): {result}");
                return true;
            }
        }

        internal sealed class ValidateMergedDescriptor : IVRCSDKPreprocessAvatarCallback
        {
            public int callbackOrder => int.MaxValue;
            public bool OnPreprocessAvatar(GameObject avatar)
            {
                if (!Tuned.Remove(avatar)) return true;
                var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
                if (descriptor != null && descriptor.enableFaceTracking && descriptor.faceTrackingMeshes != null &&
                    descriptor.faceTrackingMeshes.Any(m => m != null && m.sharedMesh != null))
                {
                    var warnings = CollectExpressionWarnings(descriptor);
                    if (warnings.Count == 0) return true;
                    Debug.LogError("[My Avatar] The merged face tracking expressions failed SDK validation. " + string.Join(" ", warnings), avatar);
                }
                else Debug.LogError("[My Avatar] Native face tracking lost its mesh during the build.", avatar);
                return false;
            }
        }

        internal static List<string> CollectExpressionWarnings(VRCAvatarDescriptor descriptor) =>
            descriptor != null ? FaceTrackingExpressionValidator.CollectWarnings(descriptor) : new List<string>();

        /// <summary>
        /// Applies My Avatar's native tuning onto <paramref name="descriptor"/> (which already holds Pawlygon's or a
        /// preview's sets &amp; behaviors): expression strength, eye-white protection, Rexouium weights &amp; coupled shapes,
        /// 80% smile/frown gain, natural smile / sculpted <c>Grin_L/R</c> (or squint grin), and diagonal tongue morphs.
        /// </summary>
        internal static NativeTuningResult ApplyTuning(VRCAvatarDescriptor descriptor, Mesh fallbackFace, bool expressive,
            float trackingStrength = 1f, bool tongueMorphsEnabled = true)
        {
            float strength = Mathf.Clamp(trackingStrength <= 0f ? 1f : trackingStrength, .5f, 1.5f);
            var result = new NativeTuningResult { Expressive = expressive, Strength = strength };
            if (descriptor == null || !descriptor.enableFaceTracking) return result;

            descriptor.faceTrackingBlendshapesSetList ??= new List<VRCAvatarDescriptor.FaceTrackingBlendshapesSet>();
            descriptor.faceTrackingParameterBehaviors ??= new List<VRCAvatarDescriptor.FaceTrackingParameterBehavior>();

            var sets = descriptor.faceTrackingBlendshapesSetList.Where(set => set?.setName == FaceTrackingNative.BaseSetName).ToList();
            if (sets.Count == 0) return result;
            var allBehaviors = descriptor.faceTrackingParameterBehaviors;
            var behaviors = allBehaviors.Where(b => b?.weightBlendSetName == FaceTrackingNative.BaseSetName).ToList();
            var original = behaviors.ToList();
            void CommitBehaviors()
            {
                allBehaviors.RemoveAll(b => original.Contains(b) && !behaviors.Contains(b));
                allBehaviors.AddRange(behaviors.Where(b => !original.Contains(b)));
            }
            var meshShapes = MeshShapeSet(descriptor, fallbackFace);

            // 1. Expression strength (scales non-basic expression keys >= 10 so blinks & eye look stay crisp and exact).
            if (!Mathf.Approximately(strength, 1f))
            {
                foreach (var set in sets)
                {
                    if (set?.faceTrackingBlendshapeNames == null) continue;
                    EnsureMultipliers(set);
                    int len = Math.Min(set.faceTrackingBlendshapeNames.Length, set.faceTrackingBlendshapeMultipliers.Length);
                    for (int k = FaceTrackingNativeKeys.BasicKeyCount; k < len; k++)
                        if (!string.IsNullOrEmpty(set.faceTrackingBlendshapeNames[k]))
                            set.faceTrackingBlendshapeMultipliers[k] = Mathf.Clamp(set.faceTrackingBlendshapeMultipliers[k] * strength, 0f, 10f);
                }
                foreach (var b in behaviors)
                {
                    if (b == null || b.targetMode != VRCAvatarDescriptor.ParameterBehaviorTargetMode.ApplyToBlendshape) continue;
                    if (b.combineMode == VRCAvatarDescriptor.ParameterBehaviorCombineMode.Custom && !string.IsNullOrWhiteSpace(b.customExpression))
                        b.customExpression = $"clamp(({b.customExpression}) * {Num(strength)}, 0, 1)";
                }
            }

            if (!HasRexouiumFace(fallbackFace))
            {
                result.Expressive = false;
                return result;
            }

            // 2. Eye-white ("sanpaku") protection — always applies when both iris-shrink and wide-eye shapes are tracked.
            var mappedBefore = new HashSet<string>(StringComparer.Ordinal);
            CollectTrackedShapes(descriptor, mappedBefore);
            if (mappedBefore.Any(FaceTrackingBuild.IrisShrink) && mappedBefore.Any(FaceTrackingBuild.WideEye))
            {
                foreach (var set in sets)
                {
                    if (set?.faceTrackingBlendshapeNames == null) continue;
                    EnsureMultipliers(set);
                    for (int k = 0; k < set.faceTrackingBlendshapeNames.Length; k++)
                    {
                        string shape = set.faceTrackingBlendshapeNames[k];
                        if (string.IsNullOrEmpty(shape)) continue;
                        if (FaceTrackingBuild.IrisShrink(shape)) { set.faceTrackingBlendshapeNames[k] = ""; result.EyeWhite++; }
                        else if (FaceTrackingBuild.WideEye(shape))
                        {
                            set.faceTrackingBlendshapeMultipliers[k] = Mathf.Clamp(set.faceTrackingBlendshapeMultipliers[k] * FaceTrackingBuild.WideEyes, 0f, 10f);
                            result.EyeWhite++;
                        }
                    }
                }
                for (int i = behaviors.Count - 1; i >= 0; i--)
                {
                    var b = behaviors[i];
                    if (b == null || b.targetMode != VRCAvatarDescriptor.ParameterBehaviorTargetMode.ApplyToBlendshape) continue;
                    if (FaceTrackingBuild.IrisShrink(b.targetBlendshapeName ?? "")) { behaviors.RemoveAt(i); result.EyeWhite++; }
                    else if (FaceTrackingBuild.WideEye(b.targetBlendshapeName ?? "") && b.combineMode == VRCAvatarDescriptor.ParameterBehaviorCombineMode.Custom && !string.IsNullOrWhiteSpace(b.customExpression))
                    {
                        b.customExpression = $"({b.customExpression}) * {Num(FaceTrackingBuild.WideEyes)}";
                        result.EyeWhite++;
                    }
                }
            }

            string defaultSetName = sets.FirstOrDefault(s => s != null && !string.IsNullOrEmpty(s.setName))?.setName ?? "";

            // 3. Diagonal tongue morphs without the "Morph" suffix (e.g. Rexouium 1.6 LipTrack_TongueUpLeft, Rexouium 1.7 TongueUpLeft).
            if (descriptor.useAllTrackingKeys && tongueMorphsEnabled)
                result.DiagonalTongues = AddRexouiumDiagonalTongues(sets, behaviors, meshShapes, defaultSetName, strength);

            if (!expressive) { CommitBehaviors(); return result; }

            // 4. Snapshot key -> shape mappings BEFORE unmapping shapes for grins/coupled rules.
            var keyToShape = new Dictionary<string, (string shape, float mult, string setName)>(StringComparer.Ordinal);
            var shapeToKeys = new Dictionary<string, List<(string key, float mult, string setName)>>(StringComparer.Ordinal);
            foreach (var set in sets)
            {
                if (set?.faceTrackingBlendshapeNames == null) continue;
                EnsureMultipliers(set);
                int len = Math.Min(set.faceTrackingBlendshapeNames.Length, FaceTrackingNativeKeys.KeyCount);
                for (int k = 0; k < len; k++)
                {
                    string shape = set.faceTrackingBlendshapeNames[k];
                    if (string.IsNullOrEmpty(shape)) continue;
                    string key = FaceTrackingNativeKeys.AllKeys[k];
                    float mult = set.faceTrackingBlendshapeMultipliers[k];
                    if (!keyToShape.ContainsKey(key)) keyToShape[key] = (shape, mult, set.setName ?? "");
                    if (!shapeToKeys.TryGetValue(shape, out var list)) shapeToKeys[shape] = list = new List<(string, float, string)>();
                    list.Add((key, mult, set.setName ?? ""));
                }
            }

            // 5. Rexouium shape weights + coupled secondary shapes (MouthNarrow, BrowUp, LookUp_L/R, LookDown_L/R).
            var coupled = new Dictionary<string, (List<string> terms, string setName)>(StringComparer.Ordinal);
            foreach (var kvp in RexouiumRules)
            {
                string triggerShape = kvp.Key;
                var (scale, withShape, factor) = kvp.Value;
                if (!shapeToKeys.TryGetValue(triggerShape, out var drivers) || drivers.Count == 0) continue;

                if (!Mathf.Approximately(scale, 1f))
                {
                    foreach (var set in sets)
                    {
                        if (set?.faceTrackingBlendshapeNames == null) continue;
                        EnsureMultipliers(set);
                        for (int k = 0; k < set.faceTrackingBlendshapeNames.Length; k++)
                        {
                            if (set.faceTrackingBlendshapeNames[k] != triggerShape) continue;
                            set.faceTrackingBlendshapeMultipliers[k] = Mathf.Clamp(set.faceTrackingBlendshapeMultipliers[k] * scale, 0f, 10f);
                            result.WeightedShapes++;
                        }
                    }
                    foreach (var b in behaviors)
                    {
                        if (b == null || b.targetMode != VRCAvatarDescriptor.ParameterBehaviorTargetMode.ApplyToBlendshape || b.targetBlendshapeName != triggerShape) continue;
                        if (b.combineMode == VRCAvatarDescriptor.ParameterBehaviorCombineMode.Custom && !string.IsNullOrWhiteSpace(b.customExpression))
                        {
                            b.customExpression = $"({b.customExpression}) * {Num(scale)}";
                            result.WeightedShapes++;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(withShape) && meshShapes.Contains(withShape))
                {
                    // Build the trigger expression (average when 4 pucker keys share LipTrack_Pout_Pucker, single key otherwise).
                    var distinctKeys = drivers.Select(d => d.key).Distinct(StringComparer.Ordinal).ToList();
                    string inputExpr = distinctKeys.Count == 1
                        ? distinctKeys[0]
                        : $"({string.Join(" + ", distinctKeys)}) / {distinctKeys.Count}";
                    bool basic = distinctKeys.All(k => FaceTrackingNativeKeys.IsBasic(FaceTrackingNativeKeys.IndexOf(k)));
                    float effectiveFactor = basic ? factor : factor * strength;
                    string term = Mathf.Approximately(effectiveFactor, 1f) ? inputExpr : $"{inputExpr} * {Num(effectiveFactor)}";
                    if (!coupled.TryGetValue(withShape, out var entry))
                        coupled[withShape] = entry = (new List<string>(), drivers[0].setName);
                    entry.terms.Add(term);
                }
            }

            foreach (var kvp in coupled)
            {
                string target = kvp.Key;
                var (terms, setName) = kvp.Value;
                string expr = terms.Count == 1 ? terms[0] : $"clamp({string.Join(" + ", terms)}, 0, 1)";
                // VRChat native FT takes the highest value across sets and ApplyToBlendshape behaviors, so even if
                // a shape like BrowUp is also mapped to a brow key in a set, adding this behavior lifts it cleanly on wide eyes.
                AddOrMaxBehavior(behaviors, target, expr, string.IsNullOrEmpty(setName) ? defaultSetName : setName);
                result.CoupledShapes++;
            }

            // 6. 80% full frown (1.25× multiplier on MouthFrownLeft / MouthFrownRight).
            const float gain = 1f / FaceTrackingBuild.FullSmile; // 1.25f
            foreach (string frownKey in new[] { "MouthFrownLeft", "MouthFrownRight" })
            {
                int k = FaceTrackingNativeKeys.IndexOf(frownKey);
                bool scaledInSet = false;
                foreach (var set in sets)
                {
                    if (set?.faceTrackingBlendshapeNames == null || k >= set.faceTrackingBlendshapeNames.Length) continue;
                    if (string.IsNullOrEmpty(set.faceTrackingBlendshapeNames[k])) continue;
                    EnsureMultipliers(set);
                    set.faceTrackingBlendshapeMultipliers[k] = Mathf.Clamp(set.faceTrackingBlendshapeMultipliers[k] * gain, 0f, 10f);
                    scaledInSet = true;
                }
                if (scaledInSet) { result.Gains++; continue; }
                // If Pawlygon's limitFrownByMouthSideways moved frown into an ApplyToBlendshape behavior, scale that behavior.
                if (keyToShape.TryGetValue(frownKey, out var info))
                {
                    var beh = FindBlendshapeBehavior(behaviors, info.shape);
                    if (beh != null && beh.combineMode == VRCAvatarDescriptor.ParameterBehaviorCombineMode.Custom && !string.IsNullOrWhiteSpace(beh.customExpression))
                    {
                        beh.customExpression = $"clamp(({beh.customExpression}) * {Num(gain)}, 0, 1)";
                        result.Gains++;
                    }
                }
            }

            // 7. Natural smile & sculpted Grin_L / Grin_R (or cheek/eye squint grin on faces without sculpted Grin).
            if (descriptor.useAllTrackingKeys)
            {
                var meshIndex = FaceTrackingNames.Index(meshShapes);
                foreach (string side in new[] { "Left", "Right" })
                {
                    string pullKey = "MouthCornerPull" + side;
                    string slantKey = "MouthCornerSlant" + side;
                    string upKey = "MouthUpperUp" + side;

                    string smileShape = MappedShape(sets, behaviors, pullKey) ?? MappedShape(sets, behaviors, slantKey);
                    string upShape = MappedShape(sets, behaviors, upKey);
                    if (string.IsNullOrEmpty(smileShape) || !meshShapes.Contains(smileShape)) continue;
                    if (upShape == null || !meshShapes.Contains(upShape)) upShape = null;

                    // Determine smile input expression (max of Pull & Slant if both map to the same shape so trackers
                    // that only send Pull — like LiveLink/iPhone — reach full 1.0, and trackers sending Slant also work).
                    bool slantSameShape = keyToShape.TryGetValue(slantKey, out var slantInfo) && slantInfo.shape == smileShape;
                    bool pullMapped = keyToShape.ContainsKey(pullKey);
                    string smileInput = pullMapped && slantSameShape ? $"max({pullKey}, {slantKey})"
                        : pullMapped ? pullKey : slantKey;
                    float smileMult = gain * (keyToShape.TryGetValue(pullMapped ? pullKey : slantKey, out var smInfo) ? smInfo.mult : strength);
                    string setName = !string.IsNullOrEmpty(smInfo.setName) ? smInfo.setName : defaultSetName;

                    string grinShape = "Grin_" + side[0];
                    bool sculpted = meshShapes.Contains(grinShape);
                    string cheekShape = sculpted ? null : (MappedShape(sets, behaviors, "CheekSquint" + side) ?? FaceTrackingNames.Resolve("CheekSquint" + side, meshIndex));
                    string squintShape = sculpted ? null : (MappedShape(sets, behaviors, "EyeSquint" + side) ?? FaceTrackingNames.Resolve("EyeSquint" + side, meshIndex));

                    // If we cannot form a grin (no MouthUpperUp, or neither sculpted Grin nor cheek/squint), still apply the 1.25× smile gain!
                    if (string.IsNullOrEmpty(upShape) || (!sculpted && cheekShape == null && squintShape == null))
                    {
                        foreach (string sk in new[] { pullKey, slantKey })
                        {
                            int idx = FaceTrackingNativeKeys.IndexOf(sk);
                            foreach (var set in sets)
                            {
                                if (set?.faceTrackingBlendshapeNames == null || idx >= set.faceTrackingBlendshapeNames.Length) continue;
                                if (set.faceTrackingBlendshapeNames[idx] != smileShape) continue;
                                EnsureMultipliers(set);
                                set.faceTrackingBlendshapeMultipliers[idx] = Mathf.Clamp(set.faceTrackingBlendshapeMultipliers[idx] * gain, 0f, 10f);
                            }
                        }
                        result.Gains++;
                        continue;
                    }

                    // Preserve any existing Pawlygon emulation expression on MouthUpperUp (e.g. limitLipsByFunnel).
                    var existingUpBeh = FindBlendshapeBehavior(behaviors, upShape);
                    string upInput;
                    if (existingUpBeh != null && existingUpBeh.combineMode == VRCAvatarDescriptor.ParameterBehaviorCombineMode.Custom && !string.IsNullOrWhiteSpace(existingUpBeh.customExpression))
                    {
                        upInput = $"({existingUpBeh.customExpression})";
                    }
                    else
                    {
                        float upMult = keyToShape.TryGetValue(upKey, out var upInfo) ? upInfo.mult : strength;
                        upInput = Mathf.Approximately(upMult, 1f) ? upKey : $"clamp({upKey} * {Num(upMult)}, 0, 1)";
                    }

                    string s = $"clamp({smileInput} * {Num(smileMult)}, 0, 1)";
                    string u = upInput;

                    // Unmap smileShape and upShape from sets (only their smile/up keys) and replace with exact bilinear expressions.
                    UnmapShapeKeys(sets, smileShape, pullKey, slantKey);
                    UnmapShapeKeys(sets, upShape, upKey);
                    RemoveBlendshapeBehaviors(behaviors, smileShape);
                    RemoveBlendshapeBehaviors(behaviors, upShape);

                    if (sculpted)
                    {
                        RemoveBlendshapeBehaviors(behaviors, grinShape);
                        // Exact algebraic equivalent of FaceTrackingBuild.Tuning.cs bilinear BlendTree:
                        // (0,0)->(0,0,0), (0,1)->(0,50,0), (0.8,0)->(100,0,0), (0.8,1)->(61.4,0,100).
                        behaviors.Add(CreateBlendshapeBehavior(grinShape, $"{s} * {u}", setName));
                        behaviors.Add(CreateBlendshapeBehavior(smileShape, $"{s} * (1 - 0.386 * {u})", setName));
                        behaviors.Add(CreateBlendshapeBehavior(upShape, $"(1 - {s}) * 0.5 * {u}", setName));
                    }
                    else
                    {
                        // Non-sculpted grin: full smile + raised upper lip lifts cheeks (50%) and eye squint (20%).
                        behaviors.Add(CreateBlendshapeBehavior(smileShape, s, setName));
                        behaviors.Add(CreateBlendshapeBehavior(upShape, $"(0.5 + 0.1 * {s}) * {u}", setName));
                        if (!string.IsNullOrEmpty(cheekShape))
                            AddOrMaxBehavior(behaviors, cheekShape, $"0.5 * {s} * {u}", setName);
                        if (!string.IsNullOrEmpty(squintShape))
                            AddOrMaxBehavior(behaviors, squintShape, $"0.2 * {s} * {u}", setName);
                    }
                    result.Grins++;
                    result.Gains++;
                }
            }

            CommitBehaviors();
            return result;
        }

        private static int AddRexouiumDiagonalTongues(List<VRCAvatarDescriptor.FaceTrackingBlendshapesSet> sets,
            List<VRCAvatarDescriptor.FaceTrackingParameterBehavior> behaviors, HashSet<string> meshShapes, string setName, float strength)
        {
            var index = FaceTrackingNames.Index(meshShapes);
            var existingBehaviors = new HashSet<string>(behaviors
                .Where(b => b != null && b.targetMode == VRCAvatarDescriptor.ParameterBehaviorTargetMode.ApplyToBlendshape && !string.IsNullOrEmpty(b.targetBlendshapeName))
                .Select(b => b.targetBlendshapeName), StringComparer.Ordinal);
            var mappedInSets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var set in sets)
                if (set?.faceTrackingBlendshapeNames != null)
                    foreach (string s in set.faceTrackingBlendshapeNames)
                        if (!string.IsNullOrEmpty(s)) mappedInSets.Add(s);

            bool HasKey(string key)
            {
                int k = FaceTrackingNativeKeys.IndexOf(key);
                return k >= 0 && sets.Any(s => s?.faceTrackingBlendshapeNames != null && k < s.faceTrackingBlendshapeNames.Length && !string.IsNullOrEmpty(s.faceTrackingBlendshapeNames[k]));
            }

            (string template, string v, string h)[] pairs =
            {
                ("TongueUpLeftMorph", "TongueUp", "TongueLeft"),
                ("TongueUpRightMorph", "TongueUp", "TongueRight"),
                ("TongueDownLeftMorph", "TongueDown", "TongueLeft"),
                ("TongueDownRightMorph", "TongueDown", "TongueRight"),
            };

            int added = 0;
            foreach (var (template, v, h) in pairs)
            {
                if (!HasKey(v) || !HasKey(h)) continue;
                string shape = FaceTrackingNames.Resolve(template, index);
                if (string.IsNullOrEmpty(shape) || mappedInSets.Contains(shape) || existingBehaviors.Contains(shape)) continue;
                string expr = Mathf.Approximately(strength, 1f)
                    ? $"{v} * {h}"
                    : $"clamp({v} * {h} * {Num(strength)}, 0, 1)";
                behaviors.Add(CreateBlendshapeBehavior(shape, expr, setName));
                existingBehaviors.Add(shape);
                added++;
            }
            return added;
        }

        // ---- In-memory Preview Descriptor (zero disk assets, instant for Live Test, batch renders, and tests) ----

        /// <summary>
        /// Populates <paramref name="descriptor"/> in memory with the exact native face tracking setup that Pawlygon +
        /// My Avatar will produce at upload, using <paramref name="settings"/> (or reading them from <paramref name="marker"/>).
        /// Leaves the scene avatar untouched; designed for preview copies and unit tests.
        /// </summary>
        internal static NativeTuningResult BuildPreviewDescriptor(VRCAvatarDescriptor descriptor, Transform root,
            MyAvatarFaceTracking marker, NativeFaceTrackingSettings settings = null)
        {
            if (descriptor == null || root == null) return new NativeTuningResult();
            settings ??= marker != null ? FaceTrackingNative.ReadSettings(marker.gameObject) : new NativeFaceTrackingSettings();
            var fallbackFace = FaceTrackingSetup.CurrentFace(marker, root) ?? Orbiters.Toolkit.Editor.VRChat.FaceTrackingFit.Face(root);
            var meshes = marker != null
                ? FaceTrackingNative.ResolvedMeshes(marker.gameObject, root, fallbackFace)
                : (fallbackFace != null ? new List<SkinnedMeshRenderer> { fallbackFace } : new List<SkinnedMeshRenderer>());
            if (meshes.Count == 0)
            {
                descriptor.enableFaceTracking = false;
                return new NativeTuningResult();
            }

            var blendshapes = FaceTrackingNativeKeys.BlendshapesOf(meshes);
            var resolved = FaceTrackingNativeKeys.ResolveAll(blendshapes, settings.UseAllTrackingKeys);

            // Apply explicit user overrides (empty string unmaps).
            foreach (var (key, shape) in settings.KeyOverrides)
            {
                int idx = FaceTrackingNativeKeys.IndexOf(key);
                if (idx < 0 || (!settings.UseAllTrackingKeys && !FaceTrackingNativeKeys.IsBasic(idx))) continue;
                if (string.IsNullOrEmpty(shape)) resolved.Remove(key);
                else if (Array.IndexOf(blendshapes, shape) >= 0) resolved[key] = shape;
            }

            var baseSet = new VRCAvatarDescriptor.FaceTrackingBlendshapesSet
            {
                setName = FaceTrackingNative.BaseSetName,
                setWeight = 1f,
                faceTrackingBlendshapeNames = Enumerable.Repeat("", FaceTrackingNativeKeys.KeyCount).ToArray(),
                faceTrackingBlendshapeMultipliers = Enumerable.Repeat(1f, FaceTrackingNativeKeys.KeyCount).ToArray(),
                visemeBlendshapeNames = Enumerable.Repeat("", FaceTrackingNativeKeys.VisemeNames.Length).ToArray(),
                visemeBlendshapeMultipliers = Enumerable.Repeat(1f, FaceTrackingNativeKeys.VisemeNames.Length).ToArray(),
            };

            foreach (var kvp in resolved)
            {
                int k = FaceTrackingNativeKeys.IndexOf(kvp.Key);
                if (k >= 0 && k < FaceTrackingNativeKeys.KeyCount)
                    baseSet.faceTrackingBlendshapeNames[k] = kvp.Value;
            }
            foreach (var (key, mult) in settings.KeyMultipliers)
            {
                int k = FaceTrackingNativeKeys.IndexOf(key);
                if (k >= 0 && k < FaceTrackingNativeKeys.KeyCount && !string.IsNullOrEmpty(baseSet.faceTrackingBlendshapeNames[k]))
                    baseSet.faceTrackingBlendshapeMultipliers[k] = Mathf.Clamp(mult, 0f, 10f);
            }

            var behaviors = new List<VRCAvatarDescriptor.FaceTrackingParameterBehavior>();

            // Tongue steps (e.g. Tongue_LongStep1 + Tongue_LongStep2) when selected or Auto without a single TongueOut.
            ApplyPreviewTongueSteps(settings, blendshapes, baseSet, behaviors);

            // Visemes.
            if (settings.LipSync == NativeLipSyncMode.FaceTrackingVisemes)
            {
                int mappedVisemes = 0;
                if (descriptor.lipSync == VRC_AvatarDescriptor.LipSyncStyle.VisemeBlendShape &&
                    descriptor.VisemeBlendShapes != null && descriptor.VisemeBlendShapes.Length >= FaceTrackingNativeKeys.VisemeNames.Length)
                {
                    if (descriptor.VisemeSkinnedMesh != null && !meshes.Contains(descriptor.VisemeSkinnedMesh) && meshes.Count < FaceTrackingNative.MaxMeshes)
                        meshes.Add(descriptor.VisemeSkinnedMesh);
                    for (int v = 0; v < FaceTrackingNativeKeys.VisemeNames.Length; v++)
                    {
                        string shape = descriptor.VisemeBlendShapes[v];
                        if (!string.IsNullOrEmpty(shape) && Array.IndexOf(blendshapes, shape) >= 0)
                        {
                            baseSet.visemeBlendshapeNames[v] = shape;
                            mappedVisemes++;
                        }
                    }
                }
                if (mappedVisemes == 0)
                {
                    for (int v = 0; v < FaceTrackingNativeKeys.VisemeNames.Length; v++)
                    {
                        string shape = VisemeShapes.Find(blendshapes, v);
                        if (!string.IsNullOrEmpty(shape)) { baseSet.visemeBlendshapeNames[v] = shape; mappedVisemes++; }
                    }
                }
                if (mappedVisemes > 0)
                    descriptor.lipSync = VRC_AvatarDescriptor.LipSyncStyle.VisemeBlendShapeFaceTracking;
            }

            // Eyelids & Eye Gaze.
            bool hasEyelids = !string.IsNullOrEmpty(baseSet.faceTrackingBlendshapeNames[8]) && !string.IsNullOrEmpty(baseSet.faceTrackingBlendshapeNames[9]);
            bool hasEyeLook = Enumerable.Range(0, 8).Any(k => !string.IsNullOrEmpty(baseSet.faceTrackingBlendshapeNames[k]));
            var eye = descriptor.customEyeLookSettings;
            bool hasEyeBones = descriptor.enableEyeLook && eye.leftEye != null && eye.rightEye != null;
            if (settings.Eyelids == NativeEyelidMode.FaceTracking && hasEyelids)
            {
                descriptor.enableEyeLook = true;
                eye.eyelidType = VRCAvatarDescriptor.EyelidType.FaceTracking;
            }
            switch (settings.EyeGaze)
            {
                case NativeGazeMode.Auto:
                    if (hasEyeLook) eye.eyeGazeMode = hasEyeBones ? VRCAvatarDescriptor.CustomEyeLookSettings.EyeGazeMode.Both : VRCAvatarDescriptor.CustomEyeLookSettings.EyeGazeMode.FaceTracking;
                    else if (hasEyeBones) eye.eyeGazeMode = VRCAvatarDescriptor.CustomEyeLookSettings.EyeGazeMode.BoneRotation;
                    break;
                case NativeGazeMode.Both: eye.eyeGazeMode = VRCAvatarDescriptor.CustomEyeLookSettings.EyeGazeMode.Both; break;
                case NativeGazeMode.FaceTracking: eye.eyeGazeMode = VRCAvatarDescriptor.CustomEyeLookSettings.EyeGazeMode.FaceTracking; break;
                case NativeGazeMode.BoneRotation: eye.eyeGazeMode = VRCAvatarDescriptor.CustomEyeLookSettings.EyeGazeMode.BoneRotation; break;
            }
            descriptor.customEyeLookSettings = eye;

            // Pawlygon Emulations & Limits (mirrors Pawlygon's FTEmulationPlan so Live Test shows them accurately).
            if (settings.HasEmulation && settings.UseAllTrackingKeys)
                ApplyPreviewEmulations(settings, baseSet, behaviors);

            descriptor.enableFaceTracking = true;
            descriptor.useAllTrackingKeys = settings.UseAllTrackingKeys;
            descriptor.visemeDampenMode = (VRCAvatarDescriptor.VisemeDampenMode)(int)settings.VisemeDampenMode;
            descriptor.visemeDampenAmount = Mathf.Clamp01(settings.VisemeDampenAmount);
            descriptor.faceTrackingMeshes = meshes;
            descriptor.faceTrackingBlendshapesSetList = new List<VRCAvatarDescriptor.FaceTrackingBlendshapesSet> { baseSet };
            descriptor.faceTrackingParameterBehaviors = behaviors;

            bool expressive = marker == null || marker.expressiveMouth;
            float strength = marker != null ? marker.trackingStrength : 1f;
            return ApplyTuning(descriptor, fallbackFace != null ? fallbackFace.sharedMesh : null, expressive, strength,
                settings.TongueMorphs != NativeTongueMorphMode.Off);
        }

        private static void ApplyPreviewTongueSteps(NativeFaceTrackingSettings settings, string[] blendshapes,
            VRCAvatarDescriptor.FaceTrackingBlendshapesSet baseSet, List<VRCAvatarDescriptor.FaceTrackingParameterBehavior> behaviors)
        {
            if (!settings.UseAllTrackingKeys || settings.TongueMode == NativeTongueMode.TongueOut) return;
            string step1 = null, step2 = null;
            foreach (string s in blendshapes)
            {
                string n = FaceTrackingNames.Normalize(s).Replace("tounge", "tongue");
                if (n.Contains("tongue") && n.EndsWith("step1", StringComparison.Ordinal)) step1 ??= s;
                else if (n.Contains("tongue") && n.EndsWith("step2", StringComparison.Ordinal)) step2 ??= s;
            }
            if (step1 == null || step2 == null) return;
            int idx = FaceTrackingNativeKeys.IndexOf("TongueOut");
            string current = idx >= 0 ? baseSet.faceTrackingBlendshapeNames[idx] : "";
            if (settings.TongueMode == NativeTongueMode.Auto && !string.IsNullOrEmpty(current) && current != step1 && current != step2)
                return; // single TongueOut wins in Auto
            float mult = idx >= 0 ? baseSet.faceTrackingBlendshapeMultipliers[idx] : 1f;
            string val = Mathf.Approximately(mult, 1f) ? "TongueOut" : $"(TongueOut * {Num(mult)})";
            if (idx >= 0) baseSet.faceTrackingBlendshapeNames[idx] = "";
            behaviors.Add(CreateBlendshapeBehavior(step1, $"clamp({val} * 2, 0, 1)", baseSet.setName));
            behaviors.Add(CreateBlendshapeBehavior(step2, $"clamp({val} * 2 - 1, 0, 1)", baseSet.setName));
        }

        private static void ApplyPreviewEmulations(NativeFaceTrackingSettings s, VRCAvatarDescriptor.FaceTrackingBlendshapesSet set,
            List<VRCAvatarDescriptor.FaceTrackingParameterBehavior> behaviors)
        {
            const string Funnel = "(LipFunnelUpperLeft + LipFunnelUpperRight + LipFunnelLowerLeft + LipFunnelLowerRight) / 4";
            const string MouthRight = "(MouthUpperRight + MouthLowerRight - MouthUpperLeft - MouthLowerLeft) / 2";
            const string MouthLeft = "(MouthUpperLeft + MouthLowerLeft - MouthUpperRight - MouthLowerRight) / 2";

            var emuByShape = new Dictionary<string, (List<int> keys, List<string> emus, List<string> limits)>(StringComparer.Ordinal);
            void Touch(string keyName, string emu, string limit)
            {
                int k = FaceTrackingNativeKeys.IndexOf(keyName);
                if (k < 0 || k >= set.faceTrackingBlendshapeNames.Length) return;
                string shape = set.faceTrackingBlendshapeNames[k];
                if (string.IsNullOrEmpty(shape)) return;
                if (!emuByShape.TryGetValue(shape, out var entry))
                {
                    var keys = new List<int>();
                    for (int i = 0; i < set.faceTrackingBlendshapeNames.Length; i++)
                        if (set.faceTrackingBlendshapeNames[i] == shape) keys.Add(i);
                    emuByShape[shape] = entry = (keys, new List<string>(), new List<string>());
                }
                if (emu != null) entry.emus.Add(emu);
                if (limit != null && !entry.limits.Contains(limit)) entry.limits.Add(limit);
            }

            string Scale(string term, float amt) => Mathf.Approximately(amt, 1f) ? term : $"{term} * {Num(amt)}";

            if (s.TongueOpensJaw) Touch("JawOpen", Scale("TongueOut", s.TongueOpensJawAmount), null);
            foreach (string side in new[] { "Left", "Right" })
            {
                if (s.BrowsUpWithWideEyes)
                {
                    string term = Scale($"EyeWide{side}", s.BrowsUpWithWideEyesAmount);
                    Touch($"BrowInnerUp{side}", term, null);
                    Touch($"BrowOuterUp{side}", term, null);
                }
                if (s.BrowsDownWithSquint) Touch($"BrowLowerer{side}", Scale($"EyeSquint{side}", s.BrowsDownWithSquintAmount), null);
                if (s.AngryBrows) Touch($"BrowLowerer{side}", Scale($"max(NoseSneer{side}, MouthRaiserLower)", s.AngryBrowsAmount), null);
                if (s.SadBrows) Touch($"BrowInnerUp{side}", $"min(MouthFrownLeft, MouthFrownRight) * {Num(s.SadBrowsAmount / .7f)} * clamp(1 - MouthClosed / 2, 0, 1)", null);
            }
            if (s.LimitFunnelByChinRaise)
                foreach (string k in new[] { "LipFunnelUpperLeft", "LipFunnelUpperRight", "LipFunnelLowerLeft", "LipFunnelLowerRight" })
                    Touch(k, null, "clamp(1 - MouthRaiserLower / 1.5, 0, 1)");
            if (s.LimitRaisersByMouthClosed)
            {
                Touch("MouthRaiserUpper", null, "clamp(1 - MouthClosed, 0, 1)");
                Touch("MouthRaiserLower", null, "clamp(1 - MouthClosed, 0, 1)");
            }
            if (s.LimitTongueByFunnel) Touch("TongueOut", null, $"clamp(1 - {Funnel} / 0.7, 0, 1)");
            if (s.LimitLipsByFunnel)
                foreach (string k in new[] { "MouthUpperUpLeft", "MouthUpperUpRight", "MouthLowerDownLeft", "MouthLowerDownRight", "LipPuckerUpperLeft", "LipPuckerUpperRight", "LipPuckerLowerLeft", "LipPuckerLowerRight" })
                    Touch(k, null, $"clamp(1 - {Funnel}, 0, 1)");
            if (s.LimitJawByMouthSideways)
            {
                Touch("JawLeft", null, $"clamp(1 - abs({MouthRight}) / 2, 0, 1)");
                Touch("JawRight", null, $"clamp(1 - abs({MouthRight}) / 2, 0, 1)");
            }
            if (s.LimitFrownByMouthSideways)
            {
                Touch("MouthFrownRight", null, $"clamp(1 - max({MouthRight}, 0) / 3, 0, 1)");
                Touch("MouthFrownLeft", null, $"clamp(1 - max({MouthLeft}, 0) / 3, 0, 1)");
            }
            if (s.LimitLipSuckByMouthClosed)
                foreach (string k in new[] { "LipSuckUpperLeft", "LipSuckUpperRight", "LipSuckLowerLeft", "LipSuckLowerRight" })
                    Touch(k, null, "clamp(1 - MouthClosed / 3, 0, 1)");

            foreach (var kvp in emuByShape)
            {
                string shape = kvp.Key;
                var (keys, emus, limits) = kvp.Value;
                string tracked = keys.Count == 1
                    ? ScaledKey(keys[0], set.faceTrackingBlendshapeMultipliers[keys[0]])
                    : $"({string.Join(" + ", keys.Select(k => ScaledKey(k, set.faceTrackingBlendshapeMultipliers[k])))}) / {keys.Count}";
                string val = emus.Aggregate(tracked, (cur, e) => $"max({cur}, {e})");
                if (limits.Count > 0) val = $"{(emus.Count > 0 ? val : Wrap(val))} * {string.Join(" * ", limits)}";
                foreach (int k in keys) set.faceTrackingBlendshapeNames[k] = "";
                RemoveBlendshapeBehaviors(behaviors, shape);
                behaviors.Add(CreateBlendshapeBehavior(shape, val, set.setName));
            }
        }

        private static string ScaledKey(int keyIndex, float mult)
        {
            string name = FaceTrackingNativeKeys.AllKeys[keyIndex];
            return Mathf.Approximately(mult, 1f) ? name : $"{name} * {Num(mult)}";
        }

        private static string Wrap(string value) => value.Contains(' ') ? $"({value})" : value;

        // ---- Descriptor helpers ----

        internal static void CollectTrackedShapes(VRCAvatarDescriptor descriptor, HashSet<string> target)
        {
            if (descriptor == null || target == null) return;
            foreach (var set in descriptor.faceTrackingBlendshapesSetList ?? Enumerable.Empty<VRCAvatarDescriptor.FaceTrackingBlendshapesSet>())
            {
                if (set?.faceTrackingBlendshapeNames == null) continue;
                foreach (string name in set.faceTrackingBlendshapeNames)
                    if (!string.IsNullOrEmpty(name)) target.Add(name);
            }
            foreach (var b in descriptor.faceTrackingParameterBehaviors ?? Enumerable.Empty<VRCAvatarDescriptor.FaceTrackingParameterBehavior>())
                if (b != null && b.targetMode == VRCAvatarDescriptor.ParameterBehaviorTargetMode.ApplyToBlendshape && !string.IsNullOrEmpty(b.targetBlendshapeName))
                    target.Add(b.targetBlendshapeName);
        }

        private static HashSet<string> MeshShapeSet(VRCAvatarDescriptor descriptor, Mesh fallback)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (descriptor?.faceTrackingMeshes != null)
                foreach (var smr in descriptor.faceTrackingMeshes)
                    if (smr != null && smr.sharedMesh != null)
                        foreach (string s in FaceTrackingDetection.Shapes(smr.sharedMesh)) set.Add(s);
            if (set.Count == 0 && fallback != null)
                foreach (string s in FaceTrackingDetection.Shapes(fallback)) set.Add(s);
            return set;
        }

        private static void EnsureMultipliers(VRCAvatarDescriptor.FaceTrackingBlendshapesSet set)
        {
            int n = set.faceTrackingBlendshapeNames.Length;
            if (set.faceTrackingBlendshapeMultipliers == null || set.faceTrackingBlendshapeMultipliers.Length < n)
            {
                var arr = Enumerable.Repeat(1f, n).ToArray();
                if (set.faceTrackingBlendshapeMultipliers != null)
                    Array.Copy(set.faceTrackingBlendshapeMultipliers, arr, Math.Min(set.faceTrackingBlendshapeMultipliers.Length, n));
                set.faceTrackingBlendshapeMultipliers = arr;
            }
        }

        private static string MappedShape(List<VRCAvatarDescriptor.FaceTrackingBlendshapesSet> sets,
            List<VRCAvatarDescriptor.FaceTrackingParameterBehavior> behaviors, string keyName)
        {
            int k = FaceTrackingNativeKeys.IndexOf(keyName);
            if (k >= 0)
            {
                foreach (var set in sets)
                    if (set?.faceTrackingBlendshapeNames != null && k < set.faceTrackingBlendshapeNames.Length && !string.IsNullOrEmpty(set.faceTrackingBlendshapeNames[k]))
                        return set.faceTrackingBlendshapeNames[k];
            }
            // If Pawlygon's FTEmulation already moved the key out of the set into an ApplyToBlendshape behavior, find it by expression token.
            foreach (var b in behaviors)
            {
                if (b == null || b.targetMode != VRCAvatarDescriptor.ParameterBehaviorTargetMode.ApplyToBlendshape) continue;
                if (b.combineMode == VRCAvatarDescriptor.ParameterBehaviorCombineMode.Custom &&
                    !string.IsNullOrEmpty(b.targetBlendshapeName) && ContainsIdentifier(b.customExpression, keyName))
                    return b.targetBlendshapeName;
            }
            return null;
        }

        private static bool ContainsIdentifier(string expr, string ident)
        {
            if (string.IsNullOrEmpty(expr) || string.IsNullOrEmpty(ident)) return false;
            int start = 0;
            while ((start = expr.IndexOf(ident, start, StringComparison.Ordinal)) >= 0)
            {
                bool leftOk = start == 0 || !(char.IsLetterOrDigit(expr[start - 1]) || expr[start - 1] == '_');
                int end = start + ident.Length;
                bool rightOk = end >= expr.Length || !(char.IsLetterOrDigit(expr[end]) || expr[end] == '_');
                if (leftOk && rightOk) return true;
                start = end;
            }
            return false;
        }

        private static void UnmapShapeKeys(List<VRCAvatarDescriptor.FaceTrackingBlendshapesSet> sets, string shape, params string[] keys)
        {
            foreach (string key in keys)
            {
                int k = FaceTrackingNativeKeys.IndexOf(key);
                if (k < 0) continue;
                foreach (var set in sets)
                    if (set?.faceTrackingBlendshapeNames != null && k < set.faceTrackingBlendshapeNames.Length && set.faceTrackingBlendshapeNames[k] == shape)
                        set.faceTrackingBlendshapeNames[k] = "";
            }
        }

        private static VRCAvatarDescriptor.FaceTrackingParameterBehavior FindBlendshapeBehavior(
            List<VRCAvatarDescriptor.FaceTrackingParameterBehavior> behaviors, string shape) =>
            behaviors.FirstOrDefault(b => b != null && b.targetMode == VRCAvatarDescriptor.ParameterBehaviorTargetMode.ApplyToBlendshape && b.targetBlendshapeName == shape);

        private static void RemoveBlendshapeBehaviors(List<VRCAvatarDescriptor.FaceTrackingParameterBehavior> behaviors, string shape) =>
            behaviors.RemoveAll(b => b != null && b.targetMode == VRCAvatarDescriptor.ParameterBehaviorTargetMode.ApplyToBlendshape && b.targetBlendshapeName == shape);

        private static void AddOrMaxBehavior(List<VRCAvatarDescriptor.FaceTrackingParameterBehavior> behaviors, string shape, string expr, string setName)
        {
            var existing = FindBlendshapeBehavior(behaviors, shape);
            if (existing != null && existing.combineMode == VRCAvatarDescriptor.ParameterBehaviorCombineMode.Custom && !string.IsNullOrWhiteSpace(existing.customExpression))
            {
                existing.customExpression = $"max({existing.customExpression}, {expr})";
                return;
            }
            behaviors.Add(CreateBlendshapeBehavior(shape, expr, setName));
        }

        internal static VRCAvatarDescriptor.FaceTrackingParameterBehavior CreateBlendshapeBehavior(string blendshape, string expression, string setName) =>
            new VRCAvatarDescriptor.FaceTrackingParameterBehavior
            {
                targetMode = VRCAvatarDescriptor.ParameterBehaviorTargetMode.ApplyToBlendshape,
                targetBlendshapeName = blendshape,
                weightBlendSetName = setName ?? "",
                outputParameterName = "",
                targetBlendSetName = "",
                inputTrackingKeys = Array.Empty<int>(),
                inputTrackingKeyNames = Array.Empty<string>(),
                inputInverted = Array.Empty<bool>(),
                combineMode = VRCAvatarDescriptor.ParameterBehaviorCombineMode.Custom,
                customExpression = expression,
            };

        private static string Num(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
#endif

        internal static bool HasRexouiumFace(Mesh mesh)
        {
            if (mesh == null) return false;
            if (mesh.name.IndexOf("Rexouium", StringComparison.OrdinalIgnoreCase) >= 0 ||
                System.IO.Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(mesh)).IndexOf("Rexouium", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return mesh.GetBlendShapeIndex("LipTrack_LipCornerTopUp_L") >= 0 &&
                   mesh.GetBlendShapeIndex("LipTrack_Pout_Pucker") >= 0 &&
                   mesh.GetBlendShapeIndex("LipTrack_JawFoward") >= 0;
        }

        // ---- Non-destructive FX gating for Native Face Tracking (0 synced parameter bits) ----

        /// <summary>
        /// Non-destructively gates unguarded hand-gesture expression layers (<c>UserFaceTracking</c>), blink transitions
        /// (<c>UserEyeTracking</c>), and ear-gesture jaw/tongue/mouth moves (local+remote non-synced float
        /// <c>MyAvatarFT/LipQuiet</c> driven from <c>UserFaceTracking</c>) on an editable build copy of the FX controller.
        /// Uses 0 synced avatar parameter bits.
        /// </summary>
        internal static (int gated, int quieted) GateNativeFx(AnimatorController fx, string facePath, Mesh face, Transform root,
            HashSet<string> trackedShapes)
        {
            if (fx == null || face == null) return (0, 0);
            var (gated, quieted) = FaceTrackingBuild.GateNative(fx, facePath, face, root, trackedShapes ?? new HashSet<string>(StringComparer.Ordinal));
            if (quieted > 0) EnsureNativeLipQuietDriver(fx);
            return (gated, quieted);
        }

        // Adds a tiny 2-state FX layer that mirrors VRChat's built-in UserFaceTracking (Bool, derived by VRChat
        // from the tracking available on each client) into the animator float MyAvatarFT/LipQuiet (0 or 1) for 1D ear-gesture blend trees.
        private static void EnsureNativeLipQuietDriver(AnimatorController fx)
        {
            if (fx.layers.Any(l => l.name == NativeMouthDriverLayer)) return;
            EnsureParam(fx, UserFaceTracking, AnimatorControllerParameterType.Bool);
            EnsureParam(fx, NativeLipQuiet, AnimatorControllerParameterType.Float);

            var machine = new AnimatorStateMachine { name = NativeMouthDriverLayer, hideFlags = HideFlags.HideInHierarchy };
            var off = new AnimatorState { name = "Face Tracking Off", hideFlags = HideFlags.HideInHierarchy, writeDefaultValues = false };
            var on = new AnimatorState { name = "Face Tracking On", hideFlags = HideFlags.HideInHierarchy, writeDefaultValues = false };

            var offDriver = ScriptableObject.CreateInstance<VRCAvatarParameterDriver>();
            offDriver.hideFlags = HideFlags.HideInHierarchy;
            offDriver.localOnly = false;
            offDriver.parameters = new List<VRC_AvatarParameterDriver.Parameter>
            {
                new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Set, name = NativeLipQuiet, value = 0f },
            };
            off.behaviours = new StateMachineBehaviour[] { offDriver };

            var onDriver = ScriptableObject.CreateInstance<VRCAvatarParameterDriver>();
            onDriver.hideFlags = HideFlags.HideInHierarchy;
            onDriver.localOnly = false;
            onDriver.parameters = new List<VRC_AvatarParameterDriver.Parameter>
            {
                new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Set, name = NativeLipQuiet, value = 1f },
            };
            on.behaviours = new StateMachineBehaviour[] { onDriver };

            var toOn = new AnimatorStateTransition
            {
                destinationState = on, hasExitTime = false, hasFixedDuration = true, duration = 0f, canTransitionToSelf = false,
                hideFlags = HideFlags.HideInHierarchy,
                conditions = new[] { new AnimatorCondition { mode = AnimatorConditionMode.If, parameter = UserFaceTracking } },
            };
            var toOff = new AnimatorStateTransition
            {
                destinationState = off, hasExitTime = false, hasFixedDuration = true, duration = 0f, canTransitionToSelf = false,
                hideFlags = HideFlags.HideInHierarchy,
                conditions = new[] { new AnimatorCondition { mode = AnimatorConditionMode.IfNot, parameter = UserFaceTracking } },
            };
            off.transitions = new[] { toOn };
            on.transitions = new[] { toOff };

            machine.states = new[]
            {
                new ChildAnimatorState { state = off, position = new Vector3(240, 40, 0) },
                new ChildAnimatorState { state = on, position = new Vector3(240, 140, 0) },
            };
            machine.defaultState = off;

            if (AssetDatabase.Contains(fx))
            {
                AssetDatabase.AddObjectToAsset(machine, fx);
                AssetDatabase.AddObjectToAsset(off, fx);
                AssetDatabase.AddObjectToAsset(on, fx);
                AssetDatabase.AddObjectToAsset(offDriver, fx);
                AssetDatabase.AddObjectToAsset(onDriver, fx);
                AssetDatabase.AddObjectToAsset(toOn, fx);
                AssetDatabase.AddObjectToAsset(toOff, fx);
            }

            fx.layers = fx.layers.Append(new AnimatorControllerLayer
            {
                name = NativeMouthDriverLayer, defaultWeight = 1f, stateMachine = machine,
            }).ToArray();
            EditorUtility.SetDirty(fx);
        }

        private static void EnsureParam(AnimatorController fx, string name, AnimatorControllerParameterType type)
        {
            if (fx.parameters.Any(p => p.name == name)) return;
            fx.parameters = fx.parameters.Append(new AnimatorControllerParameter { name = name, type = type }).ToArray();
        }
    }
}
