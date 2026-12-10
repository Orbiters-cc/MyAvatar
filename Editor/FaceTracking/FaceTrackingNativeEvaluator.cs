using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace Orbiters.MyAvatar.Editor.FaceTracking
{
    /// <summary>
    /// Evaluates VRChat's native Face Tracking configuration (SDK 3.10.6+) directly in Edit Mode for live preview and
    /// batch verification: Blendshapes Sets (highest value wins across active sets), Parameter Behaviors (Max, Min, Add,
    /// Multiply, and Custom math expressions with <c>+ - * / abs() min() max() clamp()</c>), LimitBlendshapeMin/Max,
    /// ApplyBlendSetWeight, and Eye Look bone rotations.
    /// </summary>
    internal sealed class FaceTrackingNativeEvaluator
    {
        /// <summary>Parses and evaluates VRChat native Face Tracking custom expressions.</summary>
        internal static class Expression
        {
            private struct Parser
            {
                private readonly string text;
                private readonly Func<string, float> lookup;
                private int pos;

                public Parser(string text, Func<string, float> lookup)
                {
                    this.text = text ?? "";
                    this.lookup = lookup;
                    pos = 0;
                }

                public float Parse()
                {
                    float v = ParseAddSub();
                    SkipSpace();
                    return float.IsNaN(v) || float.IsInfinity(v) ? 0f : v;
                }

                private void SkipSpace()
                {
                    while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
                }

                private float ParseAddSub()
                {
                    float left = ParseMulDiv();
                    while (true)
                    {
                        SkipSpace();
                        if (pos >= text.Length) break;
                        char c = text[pos];
                        if (c != '+' && c != '-') break;
                        pos++;
                        float right = ParseMulDiv();
                        left = c == '+' ? left + right : left - right;
                    }
                    return left;
                }

                private float ParseMulDiv()
                {
                    float left = ParseUnary();
                    while (true)
                    {
                        SkipSpace();
                        if (pos >= text.Length) break;
                        char c = text[pos];
                        if (c != '*' && c != '/') break;
                        pos++;
                        float right = ParseUnary();
                        if (c == '*') left *= right;
                        else left = Math.Abs(right) < 1e-8f ? 0f : left / right;
                    }
                    return left;
                }

                private float ParseUnary()
                {
                    SkipSpace();
                    if (pos < text.Length && text[pos] == '-')
                    {
                        pos++;
                        return -ParseUnary();
                    }
                    return ParsePrimary();
                }

                private float ParsePrimary()
                {
                    SkipSpace();
                    if (pos >= text.Length) return 0f;
                    char c = text[pos];
                    if (c == '(')
                    {
                        pos++;
                        float inner = ParseAddSub();
                        SkipSpace();
                        if (pos < text.Length && text[pos] == ')') pos++;
                        return inner;
                    }
                    if (char.IsDigit(c) || c == '.')
                    {
                        int start = pos;
                        while (pos < text.Length && (char.IsDigit(text[pos]) || text[pos] == '.')) pos++;
                        return float.TryParse(text.Substring(start, pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out float num) ? num : 0f;
                    }
                    if (char.IsLetter(c) || c == '_')
                    {
                        int start = pos;
                        while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] == '_')) pos++;
                        string id = text.Substring(start, pos - start);
                        SkipSpace();
                        if (pos < text.Length && text[pos] == '(')
                        {
                            pos++;
                            float a = ParseAddSub();
                            float b = 0f, d = 0f;
                            SkipSpace();
                            if (pos < text.Length && text[pos] == ',') { pos++; b = ParseAddSub(); }
                            SkipSpace();
                            if (pos < text.Length && text[pos] == ',') { pos++; d = ParseAddSub(); }
                            SkipSpace();
                            if (pos < text.Length && text[pos] == ')') pos++;
                            switch (id)
                            {
                                case "abs": return Math.Abs(a);
                                case "min": return Math.Min(a, b);
                                case "max": return Math.Max(a, b);
                                case "clamp": return b <= d ? Math.Max(b, Math.Min(d, a)) : Math.Max(d, Math.Min(b, a));
                                default: return a;
                            }
                        }
                        return lookup(id);
                    }
                    pos++;
                    return 0f;
                }
            }

            internal static float Evaluate(string expression, Func<string, float> lookup)
            {
                if (string.IsNullOrWhiteSpace(expression)) return 0f;
                return new Parser(expression, lookup).Parse();
            }
        }

        /// <summary>Converts a <see cref="UnifiedFace"/> (from simulator or iPhone) into VRChat's 102 native tracking keys (0..1).</summary>
        internal static void FillKeys(UnifiedFace face, float[] keys)
        {
            if (keys == null || keys.Length < FaceTrackingNativeKeys.KeyCount) return;
            Array.Clear(keys, 0, FaceTrackingNativeKeys.KeyCount);
            if (face == null) return;

            // Eye gaze: RightGaze.x > 0 looks right (out for right eye, in for left eye).
            keys[0] = Mathf.Clamp01(face.RightGaze.x);   // EyeLookOutRight
            keys[1] = Mathf.Clamp01(-face.RightGaze.x);  // EyeLookInRight
            keys[2] = Mathf.Clamp01(face.RightGaze.y);   // EyeLookUpRight
            keys[3] = Mathf.Clamp01(-face.RightGaze.y);  // EyeLookDownRight
            keys[4] = Mathf.Clamp01(-face.LeftGaze.x);   // EyeLookOutLeft
            keys[5] = Mathf.Clamp01(face.LeftGaze.x);    // EyeLookInLeft
            keys[6] = Mathf.Clamp01(face.LeftGaze.y);    // EyeLookUpLeft
            keys[7] = Mathf.Clamp01(-face.LeftGaze.y);   // EyeLookDownLeft

            // Eyelids: 0 open -> 1 closed.
            keys[8] = Mathf.Clamp01(1f - face.RightOpenness); // EyeClosedRight
            keys[9] = Mathf.Clamp01(1f - face.LeftOpenness);  // EyeClosedLeft

            // Pupils: dilation (> 0.5) / constriction (< 0.5) from normalized pupil diameter.
            float span = face.MaxDilation - face.MinDilation;
            if (span > 1e-4f)
            {
                float rNorm = Mathf.Clamp01((face.RightPupil - face.MinDilation) / span);
                float lNorm = Mathf.Clamp01((face.LeftPupil - face.MinDilation) / span);
                keys[10] = Mathf.Clamp01((rNorm - .5f) * 2f); // EyeDilationRight
                keys[11] = Mathf.Clamp01((lNorm - .5f) * 2f); // EyeDilationLeft
                keys[12] = Mathf.Clamp01((.5f - rNorm) * 2f); // EyeConstrictRight
                keys[13] = Mathf.Clamp01((.5f - lNorm) * 2f); // EyeConstrictLeft
            }

            // Remaining 88 Unified Expressions keys (indices 14..101 match Ue enum order 0..87 identically!).
            for (int ue = 0; ue < (int)Ue.Max && 14 + ue < FaceTrackingNativeKeys.KeyCount; ue++)
                keys[14 + ue] = Mathf.Clamp01(face.Shapes[ue]);
        }

#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
        private readonly VRCAvatarDescriptor descriptor;
        private readonly List<(SkinnedMeshRenderer smr, Dictionary<string, int> shapeIndices)> meshes =
            new List<(SkinnedMeshRenderer, Dictionary<string, int>)>();
        private readonly Dictionary<string, float> weights = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly Dictionary<string, float> minLimits = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly Dictionary<string, float> maxLimits = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly Dictionary<string, float> setWeights = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly Dictionary<string, float> forwarded = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly float[] keys = new float[FaceTrackingNativeKeys.KeyCount];
        private readonly float[] visemes = new float[FaceTrackingNativeKeys.VisemeNames.Length];
        private readonly Quaternion leftEyeRest, rightEyeRest;
        private readonly bool hasEyeRest;

        internal IReadOnlyDictionary<string, float> LastWeights => weights;
        internal IReadOnlyDictionary<string, float> ForwardedParameters => forwarded;

        internal FaceTrackingNativeEvaluator(VRCAvatarDescriptor descriptor)
        {
            this.descriptor = descriptor;
            if (descriptor?.faceTrackingMeshes != null)
            {
                foreach (var smr in descriptor.faceTrackingMeshes)
                {
                    if (smr == null || smr.sharedMesh == null) continue;
                    var map = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (int i = 0; i < smr.sharedMesh.blendShapeCount; i++)
                    {
                        string name = smr.sharedMesh.GetBlendShapeName(i);
                        if (!map.ContainsKey(name)) map[name] = i;
                    }
                    meshes.Add((smr, map));
                }
            }
            if (descriptor != null && descriptor.enableEyeLook)
            {
                var eye = descriptor.customEyeLookSettings;
                if (eye.leftEye != null && eye.rightEye != null)
                {
                    leftEyeRest = ValidQuat(eye.eyesLookingStraight.left) ? eye.eyesLookingStraight.left : eye.leftEye.localRotation;
                    rightEyeRest = ValidQuat(eye.eyesLookingStraight.right) ? eye.eyesLookingStraight.right : eye.rightEye.localRotation;
                    hasEyeRest = true;
                }
            }
        }

        /// <summary>Evaluates <paramref name="face"/> against the descriptor's native face tracking and writes weights to its meshes.</summary>
        internal void Evaluate(UnifiedFace face, float voice = 0f)
        {
            FillKeys(face, keys);
            EvaluateKeys(keys, voice);
        }

        /// <summary>Evaluates raw 0..1 tracking keys (length 102) against the descriptor and applies blendshapes + eye bones.</summary>
        internal void EvaluateKeys(float[] keyValues, float voice = 0f, float[] visemeValues = null)
        {
            if (descriptor == null || !descriptor.enableFaceTracking) return;
            if (keyValues != keys) Array.Copy(keyValues, keys, Math.Min(keyValues.Length, keys.Length));
            Array.Clear(visemes, 0, visemes.Length);
            if (visemeValues != null) Array.Copy(visemeValues, visemes, Math.Min(visemeValues.Length, visemes.Length));

            weights.Clear();
            minLimits.Clear();
            maxLimits.Clear();
            setWeights.Clear();
            forwarded.Clear();

            var sets = descriptor.faceTrackingBlendshapesSetList;
            if (sets != null)
            {
                for (int i = 0; i < sets.Count; i++)
                {
                    var set = sets[i];
                    if (set != null && !string.IsNullOrEmpty(set.setName))
                        setWeights[set.setName] = Mathf.Clamp01(set.setWeight);
                }
            }

            float LookupInput(string name)
            {
                if (name == "Voice") return Mathf.Clamp01(voice);
                if (name.StartsWith("Viseme_", StringComparison.Ordinal))
                {
                    string v = name.Substring(7);
                    for (int i = 0; i < FaceTrackingNativeKeys.VisemeNames.Length; i++)
                        if (string.Equals(FaceTrackingNativeKeys.VisemeNames[i], v, StringComparison.OrdinalIgnoreCase))
                            return Mathf.Clamp01(visemes[i]);
                    return 0f;
                }
                int idx = FaceTrackingNativeKeys.IndexOf(name);
                if (idx < 0) return 0f;
                if (!descriptor.useAllTrackingKeys && !FaceTrackingNativeKeys.IsBasic(idx)) return 0f;
                return Mathf.Clamp01(keys[idx]);
            }

            float ReadBehaviorValue(VRCAvatarDescriptor.FaceTrackingParameterBehavior b, bool signed)
            {
                float v;
                if (b.combineMode == VRCAvatarDescriptor.ParameterBehaviorCombineMode.Custom)
                {
                    v = Expression.Evaluate(b.customExpression, LookupInput);
                }
                else
                {
                    int n = b.inputTrackingKeys != null ? Math.Min(b.inputTrackingKeys.Length, 32) : 0;
                    if (n == 0) return 0f;
                    v = b.combineMode == VRCAvatarDescriptor.ParameterBehaviorCombineMode.Min ||
                        b.combineMode == VRCAvatarDescriptor.ParameterBehaviorCombineMode.Multiply ? 1f : 0f;
                    for (int i = 0; i < n; i++)
                    {
                        float x = ReadInputIndex(b.inputTrackingKeys[i], voice);
                        if (b.inputInverted != null && i < b.inputInverted.Length && b.inputInverted[i]) x = 1f - x;
                        switch (b.combineMode)
                        {
                            case VRCAvatarDescriptor.ParameterBehaviorCombineMode.Max: v = i == 0 ? x : Math.Max(v, x); break;
                            case VRCAvatarDescriptor.ParameterBehaviorCombineMode.Min: v = i == 0 ? x : Math.Min(v, x); break;
                            case VRCAvatarDescriptor.ParameterBehaviorCombineMode.Add: v += x; break;
                            case VRCAvatarDescriptor.ParameterBehaviorCombineMode.Multiply: v *= x; break;
                        }
                    }
                }
                return signed ? Mathf.Clamp(v, -1f, 1f) : Mathf.Clamp01(v);
            }

            var behaviors = descriptor.faceTrackingParameterBehaviors;
            // Pass 1: ApplyBlendSetWeight behaviors update set weights before sets are sampled.
            if (behaviors != null)
            {
                foreach (var b in behaviors)
                {
                    if (b == null || b.targetMode != VRCAvatarDescriptor.ParameterBehaviorTargetMode.ApplyBlendSetWeight) continue;
                    if (!string.IsNullOrEmpty(b.targetBlendSetName) && setWeights.ContainsKey(b.targetBlendSetName))
                        setWeights[b.targetBlendSetName] = ReadBehaviorValue(b, signed: false);
                }
            }

            bool gazeShapesEnabled = !descriptor.enableEyeLook ||
                descriptor.customEyeLookSettings.eyeGazeMode != VRCAvatarDescriptor.CustomEyeLookSettings.EyeGazeMode.BoneRotation;
            bool blinkShapesEnabled = !descriptor.enableEyeLook ||
                descriptor.customEyeLookSettings.eyelidType == VRCAvatarDescriptor.EyelidType.FaceTracking ||
                descriptor.customEyeLookSettings.eyelidType == VRCAvatarDescriptor.EyelidType.None;

            // Pass 2: Blendshapes Sets (highest value wins across active sets).
            if (sets != null)
            {
                foreach (var set in sets)
                {
                    if (set == null || set.faceTrackingBlendshapeNames == null) continue;
                    float w = !string.IsNullOrEmpty(set.setName) && setWeights.TryGetValue(set.setName, out float sw) ? sw : Mathf.Clamp01(set.setWeight);
                    int count = Math.Min(set.faceTrackingBlendshapeNames.Length, FaceTrackingNativeKeys.KeyCount);
                    for (int k = 0; k < count; k++)
                    {
                        string shape = set.faceTrackingBlendshapeNames[k];
                        if (string.IsNullOrEmpty(shape)) continue;
                        if (!descriptor.useAllTrackingKeys && !FaceTrackingNativeKeys.IsBasic(k)) continue;
                        if (k < 8 && !gazeShapesEnabled) continue;
                        if ((k == 8 || k == 9) && !blinkShapesEnabled) continue;
                        float mult = set.faceTrackingBlendshapeMultipliers != null && k < set.faceTrackingBlendshapeMultipliers.Length
                            ? Mathf.Clamp(set.faceTrackingBlendshapeMultipliers[k], 0f, 10f) : 1f;
                        float value = Mathf.Clamp01(keys[k] * mult) * w;
                        if (!weights.TryGetValue(shape, out float prev) || value > prev) weights[shape] = value;
                    }
                }
            }

            // Pass 3: ApplyToBlendshape, Limits, and ForwardToAnimator behaviors.
            if (behaviors != null)
            {
                foreach (var b in behaviors)
                {
                    if (b == null) continue;
                    switch (b.targetMode)
                    {
                        case VRCAvatarDescriptor.ParameterBehaviorTargetMode.ForwardToAnimator:
                            if (!string.IsNullOrEmpty(b.outputParameterName))
                                forwarded[b.outputParameterName] = ReadBehaviorValue(b, signed: b.combineMode == VRCAvatarDescriptor.ParameterBehaviorCombineMode.Custom);
                            break;
                        case VRCAvatarDescriptor.ParameterBehaviorTargetMode.ApplyToBlendshape:
                            if (string.IsNullOrEmpty(b.targetBlendshapeName)) break;
                            float applyWeight = WeightOf(b.weightBlendSetName);
                            float applied = ReadBehaviorValue(b, signed: false) * applyWeight;
                            if (!weights.TryGetValue(b.targetBlendshapeName, out float existing) || applied > existing)
                                weights[b.targetBlendshapeName] = applied;
                            break;
                        case VRCAvatarDescriptor.ParameterBehaviorTargetMode.LimitBlendshapeMin:
                            if (string.IsNullOrEmpty(b.targetBlendshapeName)) break;
                            float minVal = ReadBehaviorValue(b, signed: false) * WeightOf(b.weightBlendSetName);
                            if (!minLimits.TryGetValue(b.targetBlendshapeName, out float prevMin) || minVal > prevMin)
                                minLimits[b.targetBlendshapeName] = minVal;
                            break;
                        case VRCAvatarDescriptor.ParameterBehaviorTargetMode.LimitBlendshapeMax:
                            if (string.IsNullOrEmpty(b.targetBlendshapeName)) break;
                            float maxVal = Mathf.Lerp(1f, ReadBehaviorValue(b, signed: false), WeightOf(b.weightBlendSetName));
                            if (!maxLimits.TryGetValue(b.targetBlendshapeName, out float prevMax) || maxVal < prevMax)
                                maxLimits[b.targetBlendshapeName] = maxVal;
                            break;
                    }
                }
            }

            // Apply limits and write to every face tracking SkinnedMeshRenderer.
            foreach (var (smr, map) in meshes)
            {
                if (smr == null) continue;
                foreach (var pair in map)
                {
                    float val = weights.TryGetValue(pair.Key, out float w) ? w : 0f;
                    if (minLimits.TryGetValue(pair.Key, out float lo) && val < lo) val = lo;
                    if (maxLimits.TryGetValue(pair.Key, out float hi) && val > hi) val = hi;
                    smr.SetBlendShapeWeight(pair.Value, Mathf.Clamp01(val) * 100f);
                }
            }

            // Apply eye bone rotations when Eye Look rotates eye bones.
            ApplyEyeBones();
        }

        private float WeightOf(string setName) =>
            string.IsNullOrEmpty(setName) ? 1f : setWeights.TryGetValue(setName, out float w) ? w : 1f;

        private float ReadInputIndex(int index, float voice)
        {
            if (index == (int)VRCAvatarDescriptor.FaceTrackingKey.Max) return Mathf.Clamp01(voice);
            if (index >= VRCAvatarDescriptor.FaceTrackingVisemeInputStart &&
                index < VRCAvatarDescriptor.FaceTrackingVisemeInputStart + visemes.Length)
                return Mathf.Clamp01(visemes[index - VRCAvatarDescriptor.FaceTrackingVisemeInputStart]);
            if (index >= 0 && index < keys.Length)
            {
                if (!descriptor.useAllTrackingKeys && !FaceTrackingNativeKeys.IsBasic(index)) return 0f;
                return Mathf.Clamp01(keys[index]);
            }
            return 0f;
        }

        private void ApplyEyeBones()
        {
            if (!hasEyeRest || descriptor == null || !descriptor.enableEyeLook) return;
            var eye = descriptor.customEyeLookSettings;
            if (eye.leftEye == null || eye.rightEye == null) return;
            // Shapes only: tracking leaves the eye bones looking straight (a gaze from an earlier mode must not stay behind).
            if (eye.eyeGazeMode == VRCAvatarDescriptor.CustomEyeLookSettings.EyeGazeMode.FaceTracking)
            {
                eye.leftEye.localRotation = leftEyeRest;
                eye.rightEye.localRotation = rightEyeRest;
                return;
            }

            // Left eye: out=Left (4), in=Right (5), up (6), down (7). Right eye: out=Right (0), in=Left (1), up (2), down (3).
            Quaternion leftYaw = keys[4] >= keys[5]
                ? SlerpEye(leftEyeRest, eye.eyesLookingLeft.left, keys[4])
                : SlerpEye(leftEyeRest, eye.eyesLookingRight.left, keys[5]);
            Quaternion leftPitch = keys[6] >= keys[7]
                ? SlerpEye(leftEyeRest, eye.eyesLookingUp.left, keys[6])
                : SlerpEye(leftEyeRest, eye.eyesLookingDown.left, keys[7]);
            eye.leftEye.localRotation = CombineEye(leftEyeRest, leftYaw, leftPitch);

            Quaternion rightYaw = keys[1] >= keys[0]
                ? SlerpEye(rightEyeRest, eye.eyesLookingLeft.right, keys[1])
                : SlerpEye(rightEyeRest, eye.eyesLookingRight.right, keys[0]);
            Quaternion rightPitch = keys[2] >= keys[3]
                ? SlerpEye(rightEyeRest, eye.eyesLookingUp.right, keys[2])
                : SlerpEye(rightEyeRest, eye.eyesLookingDown.right, keys[3]);
            eye.rightEye.localRotation = CombineEye(rightEyeRest, rightYaw, rightPitch);
        }

        private static bool ValidQuat(Quaternion q) => q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w > 1e-6f;

        private static Quaternion SlerpEye(Quaternion rest, Quaternion target, float t) =>
            ValidQuat(target) ? Quaternion.Slerp(rest, target, Mathf.Clamp01(t)) : rest;

        private static Quaternion CombineEye(Quaternion rest, Quaternion yaw, Quaternion pitch)
        {
            Quaternion inv = Quaternion.Inverse(rest);
            return rest * (inv * yaw) * (inv * pitch);
        }
#endif
    }
}
