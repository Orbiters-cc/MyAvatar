using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor.FaceTracking
{
    /// <summary>
    /// Maps VRChat's 102 native Unified Expressions tracking keys onto any avatar's blendshapes: first through VRChat
    /// SDK 3.10.6's own auto-fill table (preferring Unified Expressions over ARKit overlaps), then through My Avatar's
    /// alias resolver (<see cref="FaceTrackingNames"/>) so avatars named their own way (Rexouium's <c>LipTrack_*</c>,
    /// <c>Blink_L/R</c>, <c>EyesWide_L/R</c>, <c>Eye_Look*_L/R</c>) map automatically with Pawlygon VRC Facetracking.
    /// Compiles on every supported VRChat SDK (3.7.x through 3.10.6+).
    /// </summary>
    internal static class FaceTrackingNativeKeys
    {
        /// <summary>The 102 Unified Expressions tracking keys in VRChat's exact native order (VRCAvatarDescriptor.FaceTrackingKey / /tracking/face/v1).</summary>
        internal static readonly string[] AllKeys =
        {
            // 0..7: Eye Look (basic)
            "EyeLookOutRight", "EyeLookInRight", "EyeLookUpRight", "EyeLookDownRight",
            "EyeLookOutLeft", "EyeLookInLeft", "EyeLookUpLeft", "EyeLookDownLeft",
            // 8..9: Eyelids (basic)
            "EyeClosedRight", "EyeClosedLeft",
            // 10..17: Eyes
            "EyeDilationRight", "EyeDilationLeft", "EyeConstrictRight", "EyeConstrictLeft",
            "EyeSquintRight", "EyeSquintLeft", "EyeWideRight", "EyeWideLeft",
            // 18..25: Brows
            "BrowPinchRight", "BrowPinchLeft", "BrowLowererRight", "BrowLowererLeft",
            "BrowInnerUpRight", "BrowInnerUpLeft", "BrowOuterUpRight", "BrowOuterUpLeft",
            // 26..29: Nose
            "NasalDilationRight", "NasalDilationLeft", "NasalConstrictRight", "NasalConstrictLeft",
            // 30..35: Cheek
            "CheekSquintRight", "CheekSquintLeft", "CheekPuffRight", "CheekPuffLeft", "CheekSuckRight", "CheekSuckLeft",
            // 36..43: Jaw
            "JawOpen", "JawRight", "JawLeft", "JawForward", "JawBackward", "JawClench", "JawMandibleRaise", "MouthClosed",
            // 44..57: Lip
            "LipSuckUpperRight", "LipSuckUpperLeft", "LipSuckLowerRight", "LipSuckLowerLeft",
            "LipSuckCornerRight", "LipSuckCornerLeft",
            "LipFunnelUpperRight", "LipFunnelUpperLeft", "LipFunnelLowerRight", "LipFunnelLowerLeft",
            "LipPuckerUpperRight", "LipPuckerUpperLeft", "LipPuckerLowerRight", "LipPuckerLowerLeft",
            // 58..85: Mouth
            "MouthUpperUpRight", "MouthUpperUpLeft", "MouthUpperDeepenRight", "MouthUpperDeepenLeft",
            "NoseSneerRight", "NoseSneerLeft",
            "MouthLowerDownRight", "MouthLowerDownLeft",
            "MouthUpperRight", "MouthUpperLeft", "MouthLowerRight", "MouthLowerLeft",
            "MouthCornerPullRight", "MouthCornerPullLeft", "MouthCornerSlantRight", "MouthCornerSlantLeft",
            "MouthFrownRight", "MouthFrownLeft", "MouthStretchRight", "MouthStretchLeft",
            "MouthDimpleRight", "MouthDimpleLeft", "MouthRaiserUpper", "MouthRaiserLower",
            "MouthPressRight", "MouthPressLeft", "MouthTightenerRight", "MouthTightenerLeft",
            // 86..97: Tongue
            "TongueOut", "TongueUp", "TongueDown", "TongueRight", "TongueLeft", "TongueRoll",
            "TongueBendDown", "TongueCurlUp", "TongueSquish", "TongueFlat", "TongueTwistRight", "TongueTwistLeft",
            // 98..101: Throat
            "SoftPalateClose", "ThroatSwallow", "NeckFlexRight", "NeckFlexLeft",
        };

        /// <summary>The 15 VRChat visemes in <c>VRC_AvatarDescriptor.Viseme</c> order.</summary>
        internal static readonly string[] VisemeNames =
        {
            "sil", "PP", "FF", "TH", "DD", "kk", "CH", "SS", "nn", "RR", "aa", "E", "ih", "oh", "ou",
        };

        internal const int KeyCount = 102;
        internal const int BasicKeyCount = 10;

        private static readonly Dictionary<string, int> KeyIndices = BuildIndices();

        // ARKit's camelCase spellings: when a face has both Unified Expressions and ARKit shapes, UE takes priority so
        // ARKit fill-ins don't double-drive a second key alongside UE (mirrors Pawlygon's DropArkitOverlaps).
        private static readonly HashSet<string> ArkitNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "eyeBlinkLeft", "eyeLookDownLeft", "eyeLookInLeft", "eyeLookOutLeft", "eyeLookUpLeft", "eyeSquintLeft", "eyeWideLeft",
            "eyeBlinkRight", "eyeLookDownRight", "eyeLookInRight", "eyeLookOutRight", "eyeLookUpRight", "eyeSquintRight", "eyeWideRight",
            "jawForward", "jawLeft", "jawRight", "jawOpen", "mouthClose", "mouthFunnel", "mouthPucker", "mouthLeft", "mouthRight",
            "mouthSmileLeft", "mouthSmileRight", "mouthFrownLeft", "mouthFrownRight", "mouthDimpleLeft", "mouthDimpleRight",
            "mouthStretchLeft", "mouthStretchRight", "mouthRollLower", "mouthRollUpper", "mouthShrugLower", "mouthShrugUpper",
            "mouthPressLeft", "mouthPressRight", "mouthLowerDownLeft", "mouthLowerDownRight", "mouthUpperUpLeft", "mouthUpperUpRight",
            "browDownLeft", "browDownRight", "browInnerUp", "browOuterUpLeft", "browOuterUpRight", "cheekPuff", "cheekSquintLeft",
            "cheekSquintRight", "noseSneerLeft", "noseSneerRight", "tongueOut",
        };

        // Keys that should not fall back to generic combined aliases when their primary sibling already matched an exact UE shape.
        private static readonly Dictionary<string, string> ExactPrimarySibling = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["MouthCornerSlantLeft"] = "MouthCornerPullLeft",
            ["MouthCornerSlantRight"] = "MouthCornerPullRight",
            ["BrowPinchLeft"] = "BrowLowererLeft",
            ["BrowPinchRight"] = "BrowLowererRight",
        };

        private static Dictionary<string, int> BuildIndices()
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < AllKeys.Length; i++) map[AllKeys[i]] = i;
            return map;
        }

        internal static bool IsBasic(int index) => index >= 0 && index < BasicKeyCount;

        internal static bool IsEyeOrBrow(int index) => index >= 0 && index < 26;

        internal static int IndexOf(string keyName) =>
            !string.IsNullOrEmpty(keyName) && KeyIndices.TryGetValue(keyName, out int index) ? index : -1;

#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
        private static readonly MethodInfo SdkFindKey =
            Type.GetType("VRC.SDK3A.Editor.FaceTrackingAutoFill, VRC.SDK3A.Editor")
                ?.GetMethod("FindFaceTrackingBlendshape", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
#endif

        /// <summary>What VRChat SDK 3.10.6's own auto-fill (and Pawlygon's default matching) maps for <paramref name="keyIndex"/>, or null.</summary>
        internal static string SdkAutoMatch(string[] blendshapes, int keyIndex)
        {
            if (blendshapes == null || blendshapes.Length == 0 || keyIndex < 0 || keyIndex >= KeyCount) return null;
#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
            if (SdkFindKey != null)
            {
                var withoutArkit = blendshapes.Where(b => !ArkitNames.Contains(b)).ToArray();
                int idx = (int)SdkFindKey.Invoke(null, new object[] { withoutArkit, (VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.FaceTrackingKey)keyIndex, null });
                if (idx >= 0) return withoutArkit[idx];
                if (withoutArkit.Length < blendshapes.Length)
                {
                    idx = (int)SdkFindKey.Invoke(null, new object[] { blendshapes, (VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.FaceTrackingKey)keyIndex, null });
                    if (idx >= 0) return blendshapes[idx];
                }
                return null;
            }
#endif
            string key = AllKeys[keyIndex];
            return Array.IndexOf(blendshapes, key) >= 0 ? key : null;
        }

        /// <summary>Whether VRChat SDK's auto-fill (used by Pawlygon's Auto mesh mode) finds at least one key on <paramref name="blendshapes"/>.</summary>
        internal static bool HasSdkAutoMatch(string[] blendshapes)
        {
            if (blendshapes == null || blendshapes.Length == 0) return false;
            for (int i = 0; i < KeyCount; i++)
                if (SdkAutoMatch(blendshapes, i) != null) return true;
            return false;
        }

        // What ResolveAll answered for the last few faces, by their shape names.
        private static readonly Dictionary<string, Dictionary<string, string>> Resolved = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        /// <summary>
        /// Resolves every native tracking key onto <paramref name="blendshapes"/>: VRChat SDK's own auto-fill first, then
        /// My Avatar's alias table (<see cref="FaceTrackingNames"/>, preferring <c>LipTrack_*</c> mouth shapes on faces that
        /// carry a dedicated LipTrack set like Rexouium 1.6).
        /// </summary>
        internal static Dictionary<string, string> ResolveAll(IEnumerable<string> blendshapes, bool useAllKeys = true)
        {
            var names = (blendshapes ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal).ToArray();
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (names.Length == 0) return result;

            // The answer depends on the names alone, and the face tracking card asks at every change of the avatar.
            string asked = (useAllKeys ? "all\n" : "basic\n") + string.Join("\n", names);
            if (Resolved.TryGetValue(asked, out var known)) return new Dictionary<string, string>(known, StringComparer.Ordinal);

            var exactSet = new HashSet<string>(names, StringComparer.Ordinal);
            var fullIndex = FaceTrackingNames.Index(names);
            // Faces with a dedicated LipTrack_* set (Rexouium 1.6) also carry manual expression shapes like CheekPuff_L;
            // prefer their LipTrack_* shapes for non-eye/brow keys so tracking drives the sculpted tracking shapes.
            var lipTrackNames = names.Where(n => n.StartsWith("LipTrack_", StringComparison.OrdinalIgnoreCase)).ToArray();
            var lipTrackIndex = lipTrackNames.Length >= 5 ? FaceTrackingNames.Index(lipTrackNames) : null;

            int limit = useAllKeys ? KeyCount : BasicKeyCount;

            // Pass 1: exact UE matches and SDK AutoFill matches (without ARKit overlap).
            var sdkMatched = new Dictionary<int, string>();
            for (int i = 0; i < limit; i++)
            {
                string key = AllKeys[i];
                if (exactSet.Contains(key)) { sdkMatched[i] = key; continue; }
                string auto = SdkAutoMatch(names, i);
                if (auto != null) sdkMatched[i] = auto;
            }
            // Drop ARKit overlaps when another key already matched a non-ARKit shape for the same blendshape.
            foreach (int i in sdkMatched.Keys.ToList())
            {
                string shape = sdkMatched[i];
                if (!ArkitNames.Contains(shape)) continue;
                string key = AllKeys[i];
                if (ExactPrimarySibling.TryGetValue(key, out string sibling) && exactSet.Contains(sibling))
                    sdkMatched.Remove(i);
            }

            // Pass 2: fill every key from Pass 1, else FaceTrackingNames (LipTrack-first for mouth/cheek/jaw/tongue).
            for (int i = 0; i < limit; i++)
            {
                string key = AllKeys[i];
                if (sdkMatched.TryGetValue(i, out string auto))
                {
                    // On a LipTrack_* face (like Rexouium 1.6), prefer LipTrack_CheekPuff_L over manual CheekPuff_L if
                    // SDK AutoFill matched a non-exact alias rather than an exact UE name.
                    if (lipTrackIndex != null && !IsEyeOrBrow(i) && auto != key)
                    {
                        string lipShape = FaceTrackingNames.Resolve(key, lipTrackIndex);
                        if (lipShape != null) auto = lipShape;
                    }
                    // A sided key the auto-fill gave a shape of both sides ("BrowDown" for BrowDownLeft): the face's own
                    // side ("BrowDown_L") when it has one, so each brow follows its own side.
                    if (Sided(key) && Side(auto) == 0)
                    {
                        string sided = FaceTrackingNames.Resolve(key, fullIndex);
                        if (sided != null && Side(sided) == Side(key)) auto = sided;
                    }
                    result[key] = auto;
                    continue;
                }
                if (ExactPrimarySibling.TryGetValue(key, out string sibling) && exactSet.Contains(sibling)) continue;
                string resolved = null;
                if (lipTrackIndex != null && !IsEyeOrBrow(i)) resolved = FaceTrackingNames.Resolve(key, lipTrackIndex);
                if (resolved == null) resolved = FaceTrackingNames.Resolve(key, fullIndex);
                if (resolved != null) result[key] = resolved;
            }

            if (Resolved.Count >= 16) Resolved.Clear();
            Resolved[asked] = new Dictionary<string, string>(result, StringComparer.Ordinal);
            return result;
        }

        private static bool Sided(string key) => Side(key) != 0;

        // Which side a key or shape is of: -1 left, 1 right, 0 both or none ("BrowDownLeft", "BrowDown_L", "Brow_Down.R").
        internal static int Side(string name)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            if (name.EndsWith("Left", StringComparison.OrdinalIgnoreCase)) return -1;
            if (name.EndsWith("Right", StringComparison.OrdinalIgnoreCase)) return 1;
            int n = name.Length;
            if (n >= 2 && (name[n - 2] == '_' || name[n - 2] == '.' || name[n - 2] == ' ' || name[n - 2] == '-'))
            {
                char c = char.ToUpperInvariant(name[n - 1]);
                if (c == 'L') return -1;
                if (c == 'R') return 1;
            }
            return 0;
        }

        /// <summary>
        /// Only the key→blendshape pairs that VRChat SDK's auto-fill would miss or map differently on
        /// <paramref name="blendshapes"/>. Written to <c>PawlygonFaceTracking.keyOverrides</c> so Pawlygon maps
        /// non-standard faces (like Rexouium 1.6) cleanly without cluttering standard Unified Expressions avatars.
        /// </summary>
        internal static List<(string key, string blendshape)> NonAutoFillOverrides(IEnumerable<string> blendshapes, bool useAllKeys = true)
        {
            var names = (blendshapes ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal).ToArray();
            var resolved = ResolveAll(names, useAllKeys);
            var overrides = new List<(string key, string blendshape)>();
            int limit = useAllKeys ? KeyCount : BasicKeyCount;
            for (int i = 0; i < limit; i++)
            {
                string key = AllKeys[i];
                if (!resolved.TryGetValue(key, out string shape)) continue;
                string sdk = SdkAutoMatch(names, i);
                if (!string.Equals(sdk, shape, StringComparison.Ordinal))
                    overrides.Add((key, shape));
            }
            return overrides;
        }

        /// <summary>All distinct blendshape names across <paramref name="meshes"/>, preserving first-seen order.</summary>
        internal static string[] BlendshapesOf(IEnumerable<SkinnedMeshRenderer> meshes)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var smr in meshes ?? Enumerable.Empty<SkinnedMeshRenderer>())
            {
                if (smr == null || smr.sharedMesh == null) continue;
                var mesh = smr.sharedMesh;
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    string name = mesh.GetBlendShapeName(i);
                    if (seen.Add(name)) list.Add(name);
                }
            }
            return list.ToArray();
        }
    }
}
