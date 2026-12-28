using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Orbiters.MyAvatar.Editor.FaceTracking;
using Orbiters.Toolkit.Editor.VRChat.Parameters;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;

namespace Orbiters.MyAvatar.Editor.Tests
{
    public sealed class FaceTrackingNativeTests
    {
        private static readonly string[] Rexouium16 =
        {
            "Blink_L", "Blink_R", "EyesWide_L", "EyesWide_R", "Eye_Squeeze_L", "Eye_Squeeze_R",
            "Eye_LookUp_L", "Eye_LookUp_R", "Eye_LookDown_L", "Eye_LookDown_R",
            "Eye_LookLeft_L", "Eye_LookLeft_R", "Eye_LookRight_L", "Eye_LookRight_R",
            "LookUp_L", "LookUp_R", "LookDown_L", "LookDown_R", "BrowUp", "BrowUp_L", "BrowUp_R", "BrowDown_L", "BrowDown_R",
            "LipTrack_JawOpen", "LipTrack_JawFoward", "LipTrack_JawLeft", "LipTrack_JawRight",
            "LipTrack_UpperLipLeft", "LipTrack_UpperLipRight", "LipTrack_LowerLipLeft", "LipTrack_LowerLipRight",
            "LipTrack_UpperLipRollOut", "LipTrack_LowerLipRollOut", "LipTrack_Pout_Pucker", "MouthNarrow",
            "LipTrack_LipSmileLeft", "LipTrack_LipSmileRight", "LipTrack_LipFrownLeft", "LipTrack_LipFrownRight",
            "LipTrack_CheekPuff_L", "LipTrack_CheekPuff_R", "LipTrack_CheeksIn_L", "LipTrack_CheeksIn_R",
            "LipTrack_LipCornerTopUp_L", "LipTrack_LipCornerTopUp_R", "LipTrack_LipCornerLowDown_L", "LipTrack_LipCornerLowDown_R",
            "LipTrack_UpperLipIn", "LipTrack_LowerLipIn", "LipTrack_LowerLipUp",
            "LipTrack_TongueExtend", "LipTrack_TongueUp", "LipTrack_TongueDown", "LipTrack_TongueLeft", "LipTrack_TongueRight",
            "LipTrack_Tongue_Roll", "LipTrack_TongueUpLeft", "LipTrack_TongueUpRight", "LipTrack_TongueDownLeft", "LipTrack_TongueDownRight",
            "Grin_L", "Grin_R", "CheekPuff_L", "CheekPuff_R", "Smile_L", "Smile_R",
            "vrc.v_sil", "vrc.v_aa", "vrc.v_oh",
        };

        private readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void Clean()
        {
            foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
        }

        private Mesh MakeMesh(params string[] shapes)
        {
            var mesh = new Mesh { name = "TestFace", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            owned.Add(mesh);
            var delta = new[] { Vector3.zero, Vector3.zero, Vector3.forward };
            foreach (string s in shapes) mesh.AddBlendShapeFrame(s, 100f, delta, null, null);
            return mesh;
        }

        [Test]
        public void Rexouium16NonAutoFillKeysResolveCleanlyAndPreferLipTrack()
        {
            var resolved = FaceTrackingNativeKeys.ResolveAll(Rexouium16, useAllKeys: true);

            Assert.AreEqual("Blink_L", resolved["EyeClosedLeft"]);
            Assert.AreEqual("Blink_R", resolved["EyeClosedRight"]);
            Assert.AreEqual("EyesWide_L", resolved["EyeWideLeft"]);
            Assert.AreEqual("Eye_Squeeze_L", resolved["EyeSquintLeft"]);
            Assert.AreEqual("Eye_LookRight_L", resolved["EyeLookInLeft"]);
            Assert.AreEqual("Eye_LookLeft_L", resolved["EyeLookOutLeft"]);
            Assert.AreEqual("LipTrack_LipSmileLeft", resolved["MouthCornerPullLeft"]);
            Assert.AreEqual("LipTrack_LipCornerTopUp_L", resolved["MouthUpperUpLeft"]);
            Assert.AreEqual("LipTrack_LipFrownLeft", resolved["MouthFrownLeft"]);
            Assert.AreEqual("LipTrack_CheekPuff_L", resolved["CheekPuffLeft"], "LipTrack shape beats manual CheekPuff_L");
            Assert.AreEqual("LipTrack_JawOpen", resolved["JawOpen"]);
            Assert.AreEqual("LipTrack_JawFoward", resolved["JawForward"]);
            Assert.AreEqual("LipTrack_TongueExtend", resolved["TongueOut"]);
            Assert.GreaterOrEqual(resolved.Count, 40);

            var overrides = FaceTrackingNativeKeys.NonAutoFillOverrides(Rexouium16, useAllKeys: true);
            Assert.IsTrue(overrides.Any(o => o.key == "MouthCornerPullLeft" && o.blendshape == "LipTrack_LipSmileLeft"));
            Assert.IsTrue(overrides.Any(o => o.key == "EyeClosedLeft" && o.blendshape == "Blink_L"));
        }

        [Test]
        public void Rexouium17PrefersExactUnifiedExpressionsWithoutArkitOverlap()
        {
            var rex17 = new[]
            {
                "EyeClosedLeft", "EyeClosedRight", "EyeWideLeft", "EyeWideRight",
                "MouthCornerPullLeft", "MouthCornerPullRight", "MouthUpperUpLeft", "MouthUpperUpRight",
                "mouthSmileLeft", "mouthSmileRight", "Grin_L", "Grin_R", "JawOpen", "TongueOut",
            };
            var resolved = FaceTrackingNativeKeys.ResolveAll(rex17, useAllKeys: true);

            Assert.AreEqual("MouthCornerPullLeft", resolved["MouthCornerPullLeft"]);
            Assert.IsFalse(resolved.ContainsKey("MouthCornerSlantLeft"), "ARKit mouthSmileLeft must not overlap exact MouthCornerPullLeft");
            Assert.AreEqual("MouthUpperUpLeft", resolved["MouthUpperUpLeft"]);
        }

        // Ultirex V5 has BrowDown and BrowDown_L/_R: each side's keys take that side's shape, not VRChat's unsided match.
        [Test]
        public void SidedShapesWinOverTheUnsidedMatch()
        {
            var resolved = FaceTrackingNativeKeys.ResolveAll(new[] { "BrowDown", "BrowDown_L", "BrowDown_R", "BrowUp", "BrowUp_L", "BrowUp_R", "JawOpen" }, useAllKeys: true);
            Assert.AreEqual("BrowDown_L", resolved["BrowLowererLeft"]);
            Assert.AreEqual("BrowDown_R", resolved["BrowLowererRight"]);
            Assert.AreEqual("BrowUp_L", resolved["BrowInnerUpLeft"]);
            Assert.AreEqual("BrowUp_R", resolved["BrowOuterUpRight"]);
            Assert.AreEqual("JawOpen", resolved["JawOpen"]);
        }

        // Novabeast V1.0 (and Ultinova 1.1 on it) names its pupils dilatePupil / narrowPupil, both eyes in one shape: pupils
        // move together, so both sides' keys take them; its blink and looks stay unmapped (a wink would close both eyes).
        [Test]
        public void BothEyesShapesServeEachSideButTheEyelidsStayTheDescriptors()
        {
            var resolved = FaceTrackingNativeKeys.ResolveAll(new[] { "blink", "lookUp", "lookDown", "EyesClosed", "dilatePupil", "narrowPupil", "EyesWide", "EyeSquint", "BrowUp", "BrowDown",
                "LipTrack_JawOpen" }, useAllKeys: true);
            foreach (var (shape, keys) in new[]
                     {
                         ("dilatePupil", new[] { "EyeDilationLeft", "EyeDilationRight" }), ("narrowPupil", new[] { "EyeConstrictLeft", "EyeConstrictRight" }),
                         ("EyesWide", new[] { "EyeWideLeft", "EyeWideRight" }), ("EyeSquint", new[] { "EyeSquintLeft", "EyeSquintRight" }),
                     })
                foreach (string key in keys) Assert.AreEqual(shape, resolved[key], key);
            Assert.AreEqual("BrowUp", resolved["BrowInnerUpLeft"]);
            Assert.AreEqual("BrowDown", resolved["BrowLowererRight"]);
            // The descriptor's eyelids blink and follow the look from eye tracking: no one eye's key takes them.
            foreach (string key in new[] { "EyeClosedLeft", "EyeClosedRight", "EyeLookUpLeft", "EyeLookDownRight" })
                Assert.IsFalse(resolved.ContainsKey(key), key);
            // A side's own shape comes first.
            Assert.AreEqual("EyesWide_L", FaceTrackingNativeKeys.ResolveAll(new[] { "EyesWide", "EyesWide_L", "EyesWide_R" }, useAllKeys: true)["EyeWideLeft"]);
        }

        // VRChat's E viseme spelled "ee" (Novabeast's vrc.v_ee) is found like the others.
        [Test]
        public void TheEVisemeSpelledEeIsFound()
        {
            Assert.AreEqual("vrc.v_ee", Orbiters.Toolkit.Editor.VRChat.BlendShapes.VisemeShapes.Find(new[] { "vrc.v_aa", "vrc.v_ee", "vrc.v_ih" }, 11));
        }

        // A version swap changes the face: a mapping to a shape the face no longer has goes, the person's own mappings to
        // shapes it has stay, and the new face's shapes are filled in.
        [Test]
        public void MappingsToShapesTheFaceLostArePrunedWhenTheBodyChanges()
        {
            if (!FaceTrackingNative.PawlygonInstalled) Assert.Ignore("Pawlygon VRC Facetracking is not installed.");
            var root = new GameObject("Swapped"); owned.Add(root);
            root.AddComponent<VRCAvatarDescriptor>();
            var smr = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            smr.transform.SetParent(root.transform, false);
            smr.sharedMesh = MakeMesh(Rexouium16);
            var holder = new GameObject("Native"); holder.transform.SetParent(root.transform, false);
            var main = holder.AddComponent(FaceTrackingNative.FindType(FaceTrackingNative.TypeFaceTracking));
            using (var so = new SerializedObject(main))
            {
                var mapped = so.FindProperty("keyOverrides");
                mapped.arraySize = 2;
                mapped.GetArrayElementAtIndex(0).FindPropertyRelative("key").stringValue = "JawOpen";
                mapped.GetArrayElementAtIndex(0).FindPropertyRelative("blendshape").stringValue = "OldBody_JawOpen";
                mapped.GetArrayElementAtIndex(1).FindPropertyRelative("key").stringValue = "TongueOut";
                mapped.GetArrayElementAtIndex(1).FindPropertyRelative("blendshape").stringValue = "LipTrack_TongueExtend";
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            FaceTrackingNative.SyncNonAutoFillOverrides(holder, root.transform, smr, undo: false);

            using (var so = new SerializedObject(main))
            {
                var mapped = so.FindProperty("keyOverrides");
                var pairs = Enumerable.Range(0, mapped.arraySize).Select(i => mapped.GetArrayElementAtIndex(i))
                    .Select(e => (key: e.FindPropertyRelative("key").stringValue, shape: e.FindPropertyRelative("blendshape").stringValue)).ToList();
                Assert.IsFalse(pairs.Any(p => p.shape == "OldBody_JawOpen"), "the previous body's shape is gone");
                Assert.IsTrue(pairs.Contains(("TongueOut", "LipTrack_TongueExtend")), "the person's own mapping stays");
                Assert.IsTrue(pairs.All(p => Rexouium16.Contains(p.shape)), "every mapping names a shape of this face");
                Assert.IsTrue(pairs.Any(p => p.key == "MouthCornerPullLeft" && p.shape == "LipTrack_LipSmileLeft"), "the face's own shapes are filled in");
            }
        }

        // Rexouium 1.7 keeps 1.6's shapes beside its own Unified Expressions ones: going back from Ultirex V5 kept V5's
        // mappings (to 1.6 shapes still there), worse than a fresh setup on 1.7. What My Avatar wrote is worked out again for
        // the face whenever the body changes, giving exactly a fresh setup's mapping; the person's own mapping stays.
        [Test]
        public void TheMappingFollowsTheBodyExactlyAsAFreshSetupGivesIt()
        {
            if (!FaceTrackingNative.PawlygonInstalled) Assert.Ignore("Pawlygon VRC Facetracking is not installed.");
            var v5 = MakeMesh(Rexouium16);
            var rex17 = MakeMesh(Rexouium16.Concat(FaceTrackingNativeKeys.AllKeys).Distinct().ToArray());

            (GameObject root, GameObject holder, SkinnedMeshRenderer face) Avatar(Mesh mesh)
            {
                var root = new GameObject("Avatar"); owned.Add(root);
                root.AddComponent<VRCAvatarDescriptor>();
                var smr = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
                smr.transform.SetParent(root.transform, false);
                smr.sharedMesh = mesh;
                var holder = new GameObject("Native"); holder.transform.SetParent(root.transform, false);
                holder.AddComponent(FaceTrackingNative.FindType(FaceTrackingNative.TypeFaceTracking));
                holder.AddComponent<MyAvatarFaceTracking>().mode = FaceTrackingMode.Native;
                FaceTrackingNative.ApplyDefaults(holder, smr, root.transform, undo: false);
                return (root, holder, smr);
            }
            List<(string, string)> Mapping(GameObject holder) => FaceTrackingNative.ReadSettings(holder).KeyOverrides.OrderBy(p => p.Item1).ToList();

            var freshV5 = Mapping(Avatar(v5).holder);
            var fresh17 = Mapping(Avatar(rex17).holder);
            Assert.Greater(freshV5.Count, 20, "V5's own shapes need mappings");
            Assert.AreEqual(0, fresh17.Count, "1.7's Unified Expressions shapes need none");

            // Set up on 1.7, the person maps one key themselves; V5 installed, then back to 1.7.
            var (avatar, native, body) = Avatar(rex17);
            using (var so = new SerializedObject(native.GetComponent(FaceTrackingNative.FindType(FaceTrackingNative.TypeFaceTracking))))
            {
                FaceTrackingNative.MergeOverrides(so, new[] { ("CheekPuffLeft", "CheekPuff_L") });
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            var own = ("CheekPuffLeft", "CheekPuff_L");
            List<(string, string)> With(List<(string, string)> fresh) => fresh.Where(p => p.Item1 != own.Item1).Append(own).OrderBy(p => p.Item1).ToList();

            body.sharedMesh = v5;
            FaceTrackingNative.SyncNonAutoFillOverrides(native, avatar.transform, body, undo: false);
            CollectionAssert.AreEqual(With(freshV5), Mapping(native), "1.7 → V5: a fresh V5 setup's mapping, with the person's own");
            body.sharedMesh = rex17;
            FaceTrackingNative.SyncNonAutoFillOverrides(native, avatar.transform, body, undo: false);
            CollectionAssert.AreEqual(With(fresh17), Mapping(native), "V5 → 1.7: nothing left of V5's");
            body.sharedMesh = v5;
            FaceTrackingNative.SyncNonAutoFillOverrides(native, avatar.transform, body, undo: false);
            CollectionAssert.AreEqual(With(freshV5), Mapping(native), "and again");
        }

        // On an avatar that is a prefab instance, what My Avatar writes (the mapping, its record of it, an object left out)
        // is an override of the instance: a merge with the prefab (what saving and reopening the scene does) keeps it all.
        [Test]
        public void OnAPrefabInstanceWhatMyAvatarWritesSurvivesAMergeWithThePrefab()
        {
            if (!FaceTrackingNative.PawlygonInstalled) Assert.Ignore("Pawlygon VRC Facetracking is not installed.");
            const string folder = "Assets/__MyAvatarPrefabWritesTest";
            try
            {
                AssetDatabase.CreateFolder("Assets", "__MyAvatarPrefabWritesTest");
                var v5 = MakeMesh(Rexouium16); owned.Remove(v5);
                var rex17 = MakeMesh(Rexouium16.Concat(FaceTrackingNativeKeys.AllKeys).Distinct().ToArray()); owned.Remove(rex17);
                AssetDatabase.CreateAsset(v5, folder + "/v5.asset");
                AssetDatabase.CreateAsset(rex17, folder + "/rex17.asset");
                var made = new GameObject("Avatar"); owned.Add(made);
                made.AddComponent<VRCAvatarDescriptor>();
                var smr = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
                smr.transform.SetParent(made.transform, false);
                smr.sharedMesh = v5;
                var holder = new GameObject("Native"); holder.transform.SetParent(made.transform, false);
                holder.AddComponent(FaceTrackingNative.FindType(FaceTrackingNative.TypeFaceTracking));
                holder.AddComponent<MyAvatarFaceTracking>().mode = FaceTrackingMode.Native;
                FaceTrackingNative.ApplyDefaults(holder, smr, made.transform, undo: false);
                new GameObject("Old face tracking").transform.SetParent(made.transform, false);
                var prefab = PrefabUtility.SaveAsPrefabAsset(made, folder + "/Avatar.prefab");
                Assert.Greater(prefab.GetComponentInChildren<MyAvatarFaceTracking>().mapped.Count, 20);

                var avatar = (GameObject)PrefabUtility.InstantiatePrefab(prefab); owned.Add(avatar);
                var body = avatar.GetComponentInChildren<SkinnedMeshRenderer>();
                var native = avatar.transform.Find("Native").gameObject;
                var old = avatar.transform.Find("Old face tracking").gameObject;
                Undo.RecordObject(body, "Install");
                body.sharedMesh = rex17;
                PrefabUtility.RecordPrefabInstancePropertyModifications(body);
                FaceTrackingNative.SyncNonAutoFillOverrides(native, avatar.transform, body, undo: true);
                AvatarLeftOut.Mark(old, "face tracking", "Replace face tracking");
                Assert.AreEqual(0, FaceTrackingNative.ReadSettings(native).KeyOverrides.Count);

                PrefabUtility.MergeAllPrefabInstances(prefab);

                Assert.AreEqual(0, FaceTrackingNative.ReadSettings(native).KeyOverrides.Count, "1.7 needs no mapping");
                Assert.That(native.GetComponent<MyAvatarFaceTracking>().mapped, Is.Empty, "and My Avatar's record says it wrote none");
                Assert.AreEqual("EditorOnly", old.tag);
                Assert.AreEqual("face tracking", old.GetComponent<MyAvatarLeftOut>().madeWayFor);
                Assert.AreEqual("Untagged", old.GetComponent<MyAvatarLeftOut>().previousTag);
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
            }
        }

        // In an Inspector, Unity sizes a field as an inspector field: the slider kept that width and pushed its value
        // ("100%", "50%") past the card's edge. The slider must give way to its label and value.
        [Test]
        public void QuickSettingsSlidersShrinkSoTheirValueStaysInTheCard()
        {
            string uss = System.IO.File.ReadAllText("Packages/orbiters.myavatar/Editor/UI/face-tracking.uss");
            var rule = System.Text.RegularExpressions.Regex.Match(uss, @"\.ft-slider-row__slider\s*\{([^}]*)\}");
            Assert.IsTrue(rule.Success, "slider rule");
            string body = rule.Groups[1].Value.Replace(" ", "");
            StringAssert.Contains("min-width:0", body);
            StringAssert.Contains("flex-shrink:1", body);
            StringAssert.Contains("flex-basis:0", body);
        }

        [Test]
        public void NativeExpressionEvaluatorHandlesArithmeticAndFunctions()
        {
            var vars = new Dictionary<string, float> { ["a"] = .8f, ["b"] = .5f, ["zero"] = 0f };
            float Eval(string expr) => FaceTrackingNativeEvaluator.Expression.Evaluate(expr, k => vars.TryGetValue(k, out float v) ? v : 0f);

            Assert.AreEqual(1.0f, Eval("clamp(a * 1.25, 0, 1)"), 1e-4f);
            Assert.AreEqual(0.5f, Eval("clamp(a * 1.25, 0, 1) * b"), 1e-4f);
            Assert.AreEqual(0.807f, Eval("clamp(a * 1.25, 0, 1) * (1 - 0.386 * b)"), 1e-4f);
            Assert.AreEqual(0.5f, Eval("min(a, b)"), 1e-4f);
            Assert.AreEqual(0.8f, Eval("max(a, b)"), 1e-4f);
            Assert.AreEqual(0.3f, Eval("abs(b - a)"), 1e-4f);
            Assert.AreEqual(0f, Eval("a / zero"), 1e-4f, "divide by zero returns 0 safely");
        }

#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
        [Test]
        public void RexouiumSculptedGrinMatchesLegacyBilinearAtEveryCornerAndMidpoint()
        {
            var root = new GameObject("Rex16"); owned.Add(root);
            var desc = root.AddComponent<VRCAvatarDescriptor>();
            var smr = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            smr.transform.SetParent(root.transform, false);
            smr.sharedMesh = MakeMesh(Rexouium16);
            desc.VisemeSkinnedMesh = smr;

            var markerGo = new GameObject("PawlygonFT");
            markerGo.transform.SetParent(root.transform, false);
            var marker = markerGo.AddComponent<MyAvatarFaceTracking>();
            marker.mode = FaceTrackingMode.Native;
            marker.face = smr;
            marker.expressiveMouth = true;
            marker.trackingStrength = 1f;

            var tuning = FaceTrackingNativeBuild.BuildPreviewDescriptor(desc, root.transform, marker, new NativeFaceTrackingSettings());
            Assert.AreEqual(2, tuning.Grins);
            Assert.Greater(tuning.WeightedShapes, 0);
            Assert.Greater(tuning.CoupledShapes, 0);
            Assert.AreEqual(4, tuning.DiagonalTongues);

            var warnings = FaceTrackingNativeBuild.CollectExpressionWarnings(desc);
            Assert.AreEqual(0, warnings.Count, "SDK expression validator reported warnings: " + string.Join("; ", warnings));

            var perf = FaceTrackingNative.EstimatePerformance(desc);
            Assert.AreEqual("Excellent", perf.Rank);
            Assert.Less(perf.ExpressionInstructions, 2048);

            var eval = new FaceTrackingNativeEvaluator(desc);
            var keys = new float[FaceTrackingNativeKeys.KeyCount];
            int kSmileL = FaceTrackingNativeKeys.IndexOf("MouthCornerPullLeft");
            int kUpL = FaceTrackingNativeKeys.IndexOf("MouthUpperUpLeft");
            int idxGrin = smr.sharedMesh.GetBlendShapeIndex("Grin_L");
            int idxSmile = smr.sharedMesh.GetBlendShapeIndex("LipTrack_LipSmileLeft");
            int idxUp = smr.sharedMesh.GetBlendShapeIndex("LipTrack_LipCornerTopUp_L");

            void CheckGrin(float smile, float up, float expGrin, float expSmile, float expUp)
            {
                System.Array.Clear(keys, 0, keys.Length);
                keys[kSmileL] = smile;
                keys[kUpL] = up;
                eval.EvaluateKeys(keys);
                Assert.AreEqual(expGrin, smr.GetBlendShapeWeight(idxGrin), 0.1f, $"Grin_L at ({smile},{up})");
                Assert.AreEqual(expSmile, smr.GetBlendShapeWeight(idxSmile), 0.1f, $"LipTrack_LipSmileLeft at ({smile},{up})");
                Assert.AreEqual(expUp, smr.GetBlendShapeWeight(idxUp), 0.1f, $"LipTrack_LipCornerTopUp_L at ({smile},{up})");
            }

            // Exact match to FaceTrackingBuild.Tuning.cs bilinear BlendTree!
            CheckGrin(0f, 0f, 0f, 0f, 0f);
            CheckGrin(0f, 1f, 0f, 0f, 50f);
            CheckGrin(.8f, 0f, 0f, 100f, 0f);
            CheckGrin(.8f, 1f, 100f, 61.4f, 0f);
            CheckGrin(.4f, .5f, 25f, 40.35f, 12.5f);
            CheckGrin(.8f, .85f, 85f, 67.19f, 0f);
            CheckGrin(.64f, .85f, 68f, 53.752f, 8.5f);

            // Check Rexouium weights, coupled shapes, 80% full frown, and diagonal tongue morphs.
            System.Array.Clear(keys, 0, keys.Length);
            keys[FaceTrackingNativeKeys.IndexOf("CheekPuffLeft")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("MouthLowerDownLeft")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("LipPuckerUpperLeft")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("LipPuckerUpperRight")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("LipPuckerLowerLeft")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("LipPuckerLowerRight")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("EyeWideLeft")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("EyeWideRight")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("EyeLookUpLeft")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("MouthFrownLeft")] = .8f;
            keys[FaceTrackingNativeKeys.IndexOf("TongueUp")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("TongueLeft")] = 1f;
            eval.EvaluateKeys(keys);

            Assert.AreEqual(71.4f, smr.GetBlendShapeWeight(smr.sharedMesh.GetBlendShapeIndex("LipTrack_CheekPuff_L")), 0.2f);
            Assert.AreEqual(20f, smr.GetBlendShapeWeight(smr.sharedMesh.GetBlendShapeIndex("LipTrack_LipCornerLowDown_L")), 0.2f);
            Assert.AreEqual(20f, smr.GetBlendShapeWeight(smr.sharedMesh.GetBlendShapeIndex("LipTrack_Pout_Pucker")), 0.2f);
            Assert.AreEqual(60f, smr.GetBlendShapeWeight(smr.sharedMesh.GetBlendShapeIndex("MouthNarrow")), 0.2f);
            Assert.AreEqual(27.6f, smr.GetBlendShapeWeight(smr.sharedMesh.GetBlendShapeIndex("BrowUp")), 0.2f);
            Assert.AreEqual(100f, smr.GetBlendShapeWeight(smr.sharedMesh.GetBlendShapeIndex("LookUp_L")), 0.2f);
            Assert.AreEqual(100f, smr.GetBlendShapeWeight(smr.sharedMesh.GetBlendShapeIndex("LipTrack_LipFrownLeft")), 0.2f);
            Assert.AreEqual(100f, smr.GetBlendShapeWeight(smr.sharedMesh.GetBlendShapeIndex("LipTrack_TongueUpLeft")), 0.2f);

            // Compare against raw native (expressiveMouth = false): Grin_L stays 0, smile is 80, TopUp is 100.
            marker.expressiveMouth = false;
            FaceTrackingNativeBuild.BuildPreviewDescriptor(desc, root.transform, marker, new NativeFaceTrackingSettings());
            eval = new FaceTrackingNativeEvaluator(desc);
            System.Array.Clear(keys, 0, keys.Length);
            keys[kSmileL] = .8f; keys[kUpL] = 1f;
            eval.EvaluateKeys(keys);
            Assert.AreEqual(0f, smr.GetBlendShapeWeight(idxGrin), 0.1f);
            Assert.AreEqual(80f, smr.GetBlendShapeWeight(idxSmile), 0.1f);
            Assert.AreEqual(100f, smr.GetBlendShapeWeight(idxUp), 0.1f);
        }

        [Test]
        public void GenericFaceKeepsItsOwnEyesAndSmileWhileExpressionStrengthStillWorks()
        {
            var root = new GameObject("GenericFace"); owned.Add(root);
            var desc = root.AddComponent<VRCAvatarDescriptor>();
            var smr = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            smr.transform.SetParent(root.transform, false);
            smr.sharedMesh = MakeMesh("EyeClosedLeft", "EyeClosedRight", "EyeWideLeft", "EyeWideRight", "EyeSquintLeft", "EyeSquintRight",
                "CheekSquintLeft", "CheekSquintRight", "MouthCornerPullLeft", "MouthCornerPullRight", "MouthUpperUpLeft", "MouthUpperUpRight",
                "JawOpen", "Iris_Shrink");
            var markerGo = new GameObject("FT"); markerGo.transform.SetParent(root.transform, false);
            var marker = markerGo.AddComponent<MyAvatarFaceTracking>();
            marker.mode = FaceTrackingMode.Native; marker.face = smr; marker.expressiveMouth = true; marker.trackingStrength = .7f;

            var settings = new NativeFaceTrackingSettings();
            settings.KeyOverrides.Add(("EyeConstrictLeft", "Iris_Shrink"));
            var tuning = FaceTrackingNativeBuild.BuildPreviewDescriptor(desc, root.transform, marker, settings);
            Assert.AreEqual(0, tuning.EyeWhite);
            Assert.AreEqual(0, tuning.Grins);
            Assert.AreEqual(0, tuning.DiagonalTongues);

            var eval = new FaceTrackingNativeEvaluator(desc);
            var keys = new float[FaceTrackingNativeKeys.KeyCount];
            keys[FaceTrackingNativeKeys.IndexOf("EyeClosedLeft")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("JawOpen")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("EyeWideLeft")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("EyeConstrictLeft")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("MouthCornerPullLeft")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("MouthUpperUpLeft")] = 1f;
            eval.EvaluateKeys(keys);

            Assert.AreEqual(100f, smr.GetBlendShapeWeight(smr.sharedMesh.GetBlendShapeIndex("EyeClosedLeft")), 0.1f, "blinks stay 100%");
            Assert.AreEqual(70f, smr.GetBlendShapeWeight(smr.sharedMesh.GetBlendShapeIndex("JawOpen")), 0.1f, "expression strength scales jaw");
            Assert.AreEqual(70f, smr.GetBlendShapeWeight(smr.sharedMesh.GetBlendShapeIndex("Iris_Shrink")), .1f);
            Assert.AreEqual(70f, smr.GetBlendShapeWeight(smr.sharedMesh.GetBlendShapeIndex("EyeWideLeft")), .1f);
            Assert.AreEqual(0f, smr.GetBlendShapeWeight(smr.sharedMesh.GetBlendShapeIndex("CheekSquintLeft")), .1f);

        }
        [Test]
        public void ShapesOnlyEyeMovementPutsEyeBonesBackToStraight()
        {
            var root = new GameObject("EyeAvatar"); owned.Add(root);
            var desc = root.AddComponent<VRCAvatarDescriptor>();
            desc.enableFaceTracking = true;
            desc.useAllTrackingKeys = true;
            desc.enableEyeLook = true;
            var left = new GameObject("LeftEye").transform; left.SetParent(root.transform, false);
            var right = new GameObject("RightEye").transform; right.SetParent(root.transform, false);
            var eye = desc.customEyeLookSettings;
            eye.leftEye = left; eye.rightEye = right;
            eye.eyesLookingStraight = new VRCAvatarDescriptor.CustomEyeLookSettings.EyeRotations { left = Quaternion.identity, right = Quaternion.identity };
            var turned = Quaternion.Euler(0f, -30f, 0f);
            eye.eyesLookingLeft = new VRCAvatarDescriptor.CustomEyeLookSettings.EyeRotations { left = turned, right = turned };
            eye.eyesLookingRight = new VRCAvatarDescriptor.CustomEyeLookSettings.EyeRotations { left = Quaternion.Inverse(turned), right = Quaternion.Inverse(turned) };
            eye.eyesLookingUp = eye.eyesLookingDown = eye.eyesLookingStraight;
            eye.eyeGazeMode = VRCAvatarDescriptor.CustomEyeLookSettings.EyeGazeMode.BoneRotation;
            desc.customEyeLookSettings = eye;

            var keys = new float[FaceTrackingNativeKeys.KeyCount];
            keys[FaceTrackingNativeKeys.IndexOf("EyeLookOutLeft")] = 1f;
            keys[FaceTrackingNativeKeys.IndexOf("EyeLookInRight")] = 1f;
            new FaceTrackingNativeEvaluator(desc).EvaluateKeys(keys);
            Assert.Greater(Quaternion.Angle(Quaternion.identity, left.localRotation), 20f, "bones mode turns the eye");

            // The quick setting switched to Shapes only (the preview builds a new evaluator for the same copy).
            eye.eyeGazeMode = VRCAvatarDescriptor.CustomEyeLookSettings.EyeGazeMode.FaceTracking;
            desc.customEyeLookSettings = eye;
            new FaceTrackingNativeEvaluator(desc).EvaluateKeys(keys);
            Assert.Less(Quaternion.Angle(Quaternion.identity, left.localRotation), .01f, "shapes only: the left eye bone looks straight again");
            Assert.Less(Quaternion.Angle(Quaternion.identity, right.localRotation), .01f, "shapes only: the right eye bone looks straight again");
        }

        [Test]
        public void EndToEndPawlygonNativeBuildOnRexouiumUsesZeroBitsAndAppliesGrin()
        {
            if (!FaceTrackingNative.PawlygonInstalled) Assert.Ignore("Pawlygon VRC Facetracking is not installed.");
            var root = new GameObject("Rex16EndToEnd"); owned.Add(root);
            var desc = root.AddComponent<VRCAvatarDescriptor>();
            var smr = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            smr.transform.SetParent(root.transform, false);
            smr.sharedMesh = MakeMesh(Rexouium16);
            desc.VisemeSkinnedMesh = smr;

            var report = FaceTrackingDetection.Inspect(root.transform);
            Assert.IsTrue(report.Ready);
            string err = FaceTrackingSetup.ApplyNative(root.transform, report);
            Assert.IsNull(err);

            var marker = root.GetComponentInChildren<MyAvatarFaceTracking>(true);
            Assert.IsNotNull(marker);
            Assert.AreEqual(FaceTrackingMode.Native, marker.mode);
            Assert.AreEqual(0, FaceTrackingNative.SyncedBits(marker, root.transform), "default native setup uses 0 synced bits");

            // Run the real upload preprocessing sequence on a build copy: -11600 -> -11500 (Pawlygon) -> -11400.
            var copy = Object.Instantiate(root); owned.Add(copy);
            var sourceGuards = FaceTrackingNative.FindComponent(marker.gameObject, FaceTrackingNative.TypeGuards);
            Assert.IsNotNull(sourceGuards);
            var prepare = new FaceTrackingNativeBuild.Prepare();
            Assert.IsTrue(prepare.OnPreprocessAvatar(copy));
            Assert.IsNull(FaceTrackingNative.FindComponent(copy, FaceTrackingNative.TypePupilEmulation), "pupil emulation stripped on copy when off");

            var pawlygonHookType = FaceTrackingNative.FindType("Pawlygon.FaceTracking.Editor.FTDescriptorBuildHook");
            Assert.IsNotNull(pawlygonHookType, "Pawlygon FTDescriptorBuildHook type must exist");
            var pawlygonHook = System.Activator.CreateInstance(pawlygonHookType);
            Assert.IsTrue((bool)pawlygonHookType.GetMethod("OnPreprocessAvatar").Invoke(pawlygonHook, new object[] { copy }), "Pawlygon -11500 hook succeeded on Rexouium 1.6");

            Assert.IsNotNull(sourceGuards, "Preparing the clone must preserve the authored prefab");
            Assert.IsNull(FaceTrackingNative.FindComponent(copy, FaceTrackingNative.TypeGuards), "Legacy readers must not create synced bits by default");
            var tune = new FaceTrackingNativeBuild.TuneDescriptor();
            Assert.IsTrue(tune.OnPreprocessAvatar(copy));

            var copyDesc = copy.GetComponent<VRCAvatarDescriptor>();
            Assert.IsTrue(copyDesc.enableFaceTracking);
            Assert.IsTrue(copyDesc.useAllTrackingKeys);
            Assert.AreEqual(VRCAvatarDescriptor.VisemeDampenMode.DampenVisemes, copyDesc.visemeDampenMode);
            var warnings = FaceTrackingNativeBuild.CollectExpressionWarnings(copyDesc);
            Assert.AreEqual(0, warnings.Count, "SDK expression validator warnings: " + string.Join("; ", warnings));

            var eval = new FaceTrackingNativeEvaluator(copyDesc);
            var keys = new float[FaceTrackingNativeKeys.KeyCount];
            keys[FaceTrackingNativeKeys.IndexOf("MouthCornerPullLeft")] = .8f;
            keys[FaceTrackingNativeKeys.IndexOf("MouthUpperUpLeft")] = 1f;
            eval.EvaluateKeys(keys);

            var copyBody = copy.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
            Assert.AreEqual(100f, copyBody.GetBlendShapeWeight(copyBody.sharedMesh.GetBlendShapeIndex("Grin_L")), 0.2f);
            Assert.AreEqual(61.4f, copyBody.GetBlendShapeWeight(copyBody.sharedMesh.GetBlendShapeIndex("LipTrack_LipSmileLeft")), 0.2f);
            Assert.AreEqual(0f, copyBody.GetBlendShapeWeight(copyBody.sharedMesh.GetBlendShapeIndex("LipTrack_LipCornerTopUp_L")), 0.2f);
            copyDesc.faceTrackingParameterBehaviors.Add(FaceTrackingNativeBuild.CreateBlendshapeBehavior("Grin_L", "MissingTrackingInput", FaceTrackingNative.BaseSetName));
            UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("merged face tracking expressions"));
            Assert.IsFalse(new FaceTrackingNativeBuild.ValidateMergedDescriptor().OnPreprocessAvatar(copy));
        }
#endif

        [Test]
        public void LegacyExtraBitsComputedAccuratelyForThisAvatarAndRemainingBudget()
        {
            var root = new GameObject("BudgetAvatar"); owned.Add(root);
            var desc = root.AddComponent<VRCAvatarDescriptor>();
            desc.customExpressions = true;
            var prms = ScriptableObject.CreateInstance<VRCExpressionParameters>(); owned.Add(prms);
            prms.parameters = Enumerable.Range(0, 15).Select(i => new VRCExpressionParameters.Parameter
            {
                name = "UserFloat" + i, valueType = VRCExpressionParameters.ValueType.Float, networkSynced = true,
            }).ToArray(); // 15 * 8 = 120 synced bits
            desc.expressionParameters = prms;

            var smr = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            smr.transform.SetParent(root.transform, false);
            smr.sharedMesh = MakeMesh(Rexouium16);

            var report = FaceTrackingDetection.Inspect(root.transform);
            Assert.AreEqual(120, report.CurrentSyncedBits);
            Assert.Greater(report.LegacyExtraBits, 100, "full face legacy template adds >100 synced bits");
            Assert.AreEqual(ParameterBudget.MaxSyncedBits - (120 + report.LegacyExtraBits), report.RemainingAfterLegacy);
            Assert.IsTrue(report.OverBudgetWithLegacy, "This avatar and the extra template bits exceed VRChat's 256-bit limit");
            string text = FaceTrackingSection.LegacyBitsWarningText(report);
            // Point 8: said as an estimate before compression, never as bits "over the limit" a build would not show.
            StringAssert.Contains(report.LegacyExtraBits + " synced bits", text);
            StringAssert.Contains("before compression", text);
            StringAssert.DoesNotContain("over", text);

            // Lips-only face costs significantly fewer extra bits than a full face.
            var lipsOnly = Rexouium16.Where(s => s.StartsWith("LipTrack_") || s.StartsWith("Grin_")).ToArray();
            smr.sharedMesh = MakeMesh(lipsOnly);
            var lipsReport = FaceTrackingDetection.Inspect(root.transform);
            Assert.Less(lipsReport.LegacyExtraBits, report.LegacyExtraBits);
        }

        [Test]
        public void TheTemplateIsReadOnceAndGivesTheSameFromDisk()
        {
            if (!FaceTrackingDetection.TemplatesInstalled) Assert.Ignore("Adjerry91's templates are not installed");
            string path = AssetDatabase.FindAssets("t:Prefab", new[] { FaceTrackingDetection.PackageFolder }).Select(AssetDatabase.GUIDToAssetPath)
                .First(p => TemplateParameters.Of(p).Count > 0);
            var first = TemplateParameters.Of(path);
            int reads = TemplateParameters.Reads;
            TemplateParameters.ForgetSession();
            var again = TemplateParameters.Of(path);
            Assert.AreEqual(reads, TemplateParameters.Reads, "kept from the last time, the template itself is not loaded");
            CollectionAssert.AreEqual(first.Select(e => (e.name, e.bits, e.feature, e.global)), again.Select(e => (e.name, e.bits, e.feature, e.global)));
            var synced = FaceTrackingFeatureSet.ControllerAssets(AssetDatabase.LoadAssetAtPath<GameObject>(path))
                .SelectMany(a => a.asset.parameters).Where(p => p != null && !string.IsNullOrEmpty(p.name) && AvatarParameterBudget.IsSynced(p));
            CollectionAssert.AreEquivalent(synced.Select(p => (p.name, FaceTrackingFeatureSet.SyncedCost(p))), again.Select(e => (e.name, e.bits)));
            Assert.IsNull(TemplateParameters.Of("Assets/NoSuchTemplate.prefab"));
        }

        [Test]
        public void LegacyToNativeMigrationListsAndRemovesLegacyPartsCleanlyWithUndo()
        {
            var root = new GameObject("MigratedAvatar"); owned.Add(root);
            var desc = root.AddComponent<VRCAvatarDescriptor>();
            desc.customExpressions = true;

            // Legacy template child object.
            var legacyObj = new GameObject("VF_SRanipal_VRCFT");
            legacyObj.transform.SetParent(root.transform, false);
            var legacyMarker = legacyObj.AddComponent<MyAvatarFaceTracking>();
            legacyMarker.mode = FaceTrackingMode.Legacy;
            legacyMarker.standard = FaceTrackingStandard.SRanipal.Id;

            // Expression parameters: mix of legacy VRCFT + user's own parameter.
            var prms = ScriptableObject.CreateInstance<VRCExpressionParameters>(); owned.Add(prms);
            prms.parameters = new[]
            {
                new VRCExpressionParameters.Parameter { name = "UserOutfit", valueType = VRCExpressionParameters.ValueType.Int, networkSynced = true },
                new VRCExpressionParameters.Parameter { name = "FT/v2/JawOpen", valueType = VRCExpressionParameters.ValueType.Float, networkSynced = true },
                new VRCExpressionParameters.Parameter { name = "EyeTrackingActive", valueType = VRCExpressionParameters.ValueType.Bool, networkSynced = true },
            };
            desc.expressionParameters = prms;

            // FX controller: user layer + legacy tracking layer.
            var fx = new AnimatorController { name = "AvatarFX" }; owned.Add(fx);
            fx.AddParameter("UserOutfit", AnimatorControllerParameterType.Int);
            fx.AddParameter("FT/v2/JawOpen", AnimatorControllerParameterType.Float);
            var userLayer = new AnimatorControllerLayer { name = "Outfit", defaultWeight = 1f, stateMachine = new AnimatorStateMachine { name = "Outfit" } };
            owned.Add(userLayer.stateMachine);
            var ftMachine = new AnimatorStateMachine { name = "FT_Jaw" }; owned.Add(ftMachine);
            var ftState = ftMachine.AddState("Drive");
            var ftTree = new BlendTree { name = "JawTree", blendType = BlendTreeType.Simple1D, blendParameter = "FT/v2/JawOpen" }; owned.Add(ftTree);
            // A face tracking layer moves the face with the tracked value: the jaw opening.
            foreach (float weight in new[] { 0f, 100f })
            {
                var jaw = new AnimationClip { name = "Jaw" + weight }; owned.Add(jaw);
                AnimationUtility.SetEditorCurve(jaw, EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.JawOpen"), AnimationCurve.Constant(0, 1, weight));
                ftTree.AddChild(jaw, weight / 100f);
            }
            ftState.motion = ftTree;
            fx.layers = new[] { userLayer, new AnimatorControllerLayer { name = "FT_Jaw", defaultWeight = 1f, stateMachine = ftMachine } };
            desc.customizeAnimationLayers = true;
            desc.baseAnimationLayers = new[] { new VRCAvatarDescriptor.CustomAnimLayer { type = VRCAvatarDescriptor.AnimLayerType.FX, isDefault = false, animatorController = fx } };

            // Expressions menu: user toggle + legacy FT toggle.
            var menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>(); owned.Add(menu);
            menu.controls = new List<VRCExpressionsMenu.Control>
            {
                new VRCExpressionsMenu.Control { name = "Toggle Outfit", type = VRCExpressionsMenu.Control.ControlType.Toggle, parameter = new VRCExpressionsMenu.Control.Parameter { name = "UserOutfit" } },
                new VRCExpressionsMenu.Control { name = "Local Smoothing", type = VRCExpressionsMenu.Control.ControlType.RadialPuppet, subParameters = new[] { new VRCExpressionsMenu.Control.Parameter { name = "Smoothing/Local" } } },
            };
            desc.expressionsMenu = menu;

            var automatic = FaceTrackingMigration.Inspect(root.transform);
            Assert.AreEqual(0, automatic.Parameters.Count, "Creators can reuse tracking parameters");
            Assert.AreEqual(0, automatic.Layers.Count, "Reading a tracking key is not evidence that the template owns a layer");
            Assert.AreEqual(0, automatic.Menus.Count);
            var plan = FaceTrackingMigration.Inspect(root.transform, includeCustom: true);
            Assert.IsTrue(plan.HasAnything);
            Assert.AreEqual(1, plan.Objects.Count);
            Assert.AreEqual(2, plan.Parameters.Count);
            Assert.AreEqual(9, plan.FreedSyncedBits);
            Assert.AreEqual(1, plan.Layers.Count);
            Assert.AreEqual(1, plan.Menus.Count);
            Assert.GreaterOrEqual(plan.SummaryLines().Count, 4);

            string err = FaceTrackingMigration.Execute(root.transform, plan, addNative: false);
            Assert.IsNull(err);

            Assert.IsNull(root.transform.Find("VF_SRanipal_VRCFT"));
            CollectionAssert.AreEqual(new[] { "UserOutfit" }, desc.expressionParameters.parameters.Select(p => p.name).ToArray());
            CollectionAssert.AreEqual(new[] { "Outfit" }, fx.layers.Select(l => l.name).ToArray());
            CollectionAssert.AreEqual(new[] { "Toggle Outfit" }, menu.controls.Select(c => c.name).ToArray());

            Undo.PerformUndo();
            Assert.IsNotNull(root.transform.Find("VF_SRanipal_VRCFT"), "Undo restores removed legacy object");
            Assert.AreEqual(3, desc.expressionParameters.parameters.Length, "Undo restores expression parameters");
            Assert.AreEqual(2, fx.layers.Length, "Undo restores FX layers");
            Assert.AreEqual(2, menu.controls.Count, "Undo restores menu controls");
            var stale = FaceTrackingMigration.Inspect(root.transform, true);
            var replacement = Object.Instantiate(prms); owned.Add(replacement);
            desc.expressionParameters = replacement;
            Assert.IsNotNull(FaceTrackingMigration.Execute(root.transform, stale, false));
            Assert.AreEqual(3, replacement.parameters.Length);
            Assert.IsNotNull(root.transform.Find("VF_SRanipal_VRCFT"));
        }

        [TestCase("VF_UE_VRCFT", 168)]
        [TestCase("VF_UE_TongueSteps_VRCFT", 168)]
        [TestCase("VF_ARKit_VRCFT", 142)]
        [TestCase("VF_SRanipal_VRCFT", 139)]
        public void ReferenceBitEstimatesMatchTheShippedLegacyParameterAssets(string template, int expected)
        {
            if (!FaceTrackingDetection.TemplatesInstalled) Assert.Ignore("Needs the legacy templates.");
            if (UnityEditor.PackageManager.PackageInfo.FindForAssetPath(FaceTrackingDetection.PackageFolder)?.version != "7.0.5")
                Assert.Ignore("The pre-download estimate uses the 7.0.5 reference assets.");
            var prefab = AssetDatabase.FindAssets(template + " t:Prefab", new[] { FaceTrackingDetection.PackageFolder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .First(path => System.IO.Path.GetFileNameWithoutExtension(path) == template);
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(prefab);
            var costs = FaceTrackingFeatureSet.CostsOf(asset);
            var reference = FaceTrackingStandard.All.First(standard => standard.Prefab == template);
            Assert.AreEqual(6, costs.Base, "The debug prefab contributes a synced boolean.");
            Assert.AreEqual(expected, costs.All);
            Assert.AreEqual(costs.All, reference.BitsFor(true, true));
            Assert.AreEqual(costs.Base, reference.BitsFor(false, false));
        }

        [Test]
        public void NativeDownloadCompletionReviewsLegacyAddedDuringImport()
        {
            var root = new GameObject("Avatar"); owned.Add(root);
            root.AddComponent<VRCAvatarDescriptor>();
            var legacy = new GameObject("Existing setup");
            legacy.transform.SetParent(root.transform, false);
            var marker = legacy.AddComponent<MyAvatarFaceTracking>();
            marker.mode = FaceTrackingMode.Legacy;
            StringAssert.Contains("confirm", FaceTrackingSetup.FinishNative(root));
            Assert.AreSame(marker, root.GetComponentInChildren<MyAvatarFaceTracking>());
        }

        // "Switch to legacy" on a project without the legacy packages: the user confirms the switch, the packages download,
        // and the switch must finish once they are imported, not stop at "Select Switch to legacy" (a second confirmation).
        [Test]
        public void LegacyDownloadConfirmedInTheSwitchPromptFinishesTheSwitch()
        {
            if (!FaceTrackingNative.SdkSupported || !FaceTrackingNative.PawlygonInstalled || !FaceTrackingDetection.TemplatesInstalled || !Orbiters.Toolkit.Editor.VRChat.VrcFury.Installed)
                Assert.Ignore("Needs the native and legacy templates and VRCFury.");
            var root = new GameObject("Avatar"); owned.Add(root);
            var descriptor = root.AddComponent<VRCAvatarDescriptor>();
            var smr = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            smr.transform.SetParent(root.transform, false);
            smr.sharedMesh = MakeMesh(Rexouium16);
            descriptor.VisemeSkinnedMesh = smr;
            Assert.IsNull(FaceTrackingSetup.ApplyNative(root.transform, FaceTrackingDetection.Inspect(root.transform)));
            var native = FaceTrackingDetection.Inspect(root.transform);
            Assert.IsTrue(native.IsNative);

            // Not confirmed in the prompt (a download asked from elsewhere): the native setup stays and the note says what to do.
            StringAssert.Contains("confirm", FaceTrackingSetup.FinishLegacy(root));
            Assert.IsTrue(FaceTrackingDetection.Inspect(root.transform).IsNative);

            FaceTrackingSetup.ConfirmLegacySwitch(root.transform, native.Ours);
            Assert.IsNull(FaceTrackingSetup.FinishLegacy(root));
            var after = FaceTrackingDetection.Inspect(root.transform);
            Assert.IsTrue(after.IsLegacy, "the confirmed switch finished after the download");
            Assert.IsFalse(after.IsNative);

            // The confirmation is used once: another download does not switch anything by itself.
            FaceTrackingSetup.ForgetLegacySwitch(root.transform);
        }

        [Test]
        public void MigrationPreservesAvatarRootAndChildrenAttachedToMarker()
        {
            var root = new GameObject("Avatar"); owned.Add(root);
            root.AddComponent<VRCAvatarDescriptor>();
            var rootMarker = root.AddComponent<MyAvatarFaceTracking>();
            Assert.IsNotEmpty(FaceTrackingMigration.Execute(root.transform, null, false));
            Assert.IsTrue(root.activeSelf);
            Assert.AreEqual("Untagged", root.tag);
            Object.DestroyImmediate(rootMarker);
            var holder = new GameObject("Legacy");
            holder.transform.SetParent(root.transform, false);
            var marker = holder.AddComponent<MyAvatarFaceTracking>();
            var outfit = new GameObject("Clothing");
            outfit.transform.SetParent(holder.transform, false);
            Assert.IsNotEmpty(FaceTrackingMigration.Execute(root.transform, null, false));
            Assert.IsNotEmpty(FaceTrackingSetup.Remove(marker));
            Assert.AreSame(holder.transform, outfit.transform.parent);
        }

        [Test]
        public void MigratingAPrefabInstanceRestoresSharedAssetsAndTheNestedTemplateInOneUndo()
        {
            if (!FaceTrackingNative.SdkSupported || !FaceTrackingNative.PawlygonInstalled || !FaceTrackingDetection.TemplatesInstalled)
                Assert.Ignore("Needs the native and legacy templates.");
            string folder = "Assets/FaceTrackingReview_" + System.Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            var generated = new List<string>();
            try
            {
                var root = new GameObject("Avatar"); owned.Add(root);
                var descriptor = root.AddComponent<VRCAvatarDescriptor>();
                var smr = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
                smr.transform.SetParent(root.transform, false);
                var mesh = MakeMesh(Rexouium16);
                owned.Remove(mesh);
                AssetDatabase.CreateAsset(mesh, folder + "/Body.asset");
                smr.sharedMesh = mesh;
                descriptor.VisemeSkinnedMesh = smr;
                var shared = ScriptableObject.CreateInstance<VRCExpressionParameters>();
                shared.parameters = new[] { new VRCExpressionParameters.Parameter { name = "FT/v2/JawOpen", valueType = VRCExpressionParameters.ValueType.Float, networkSynced = true } };
                AssetDatabase.CreateAsset(shared, folder + "/Shared.asset");
                descriptor.customExpressions = true;
                descriptor.expressionParameters = shared;
                Assert.IsNull(FaceTrackingSetup.Apply(root.transform, FaceTrackingDetection.Inspect(root.transform)));
                var prefab = PrefabUtility.SaveAsPrefabAsset(root, folder + "/Avatar.prefab");
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                owned.Add(instance);
                var variant = PrefabUtility.SaveAsPrefabAsset(instance, folder + "/Variant.prefab");
                var selected = (GameObject)PrefabUtility.InstantiatePrefab(variant);
                owned.Add(selected);
                var chosen = selected.GetComponent<VRCAvatarDescriptor>();
                var plan = FaceTrackingMigration.Inspect(selected.transform, true);
                Assert.IsEmpty(plan.Blockers);
                Assert.AreEqual(1, plan.Objects.Count);
                Assert.IsNull(FaceTrackingMigration.Execute(selected.transform, plan, true));
                Assert.AreNotSame(shared, chosen.expressionParameters);
                generated.Add(AssetDatabase.GetAssetPath(chosen.expressionParameters));
                Assert.AreEqual(0, chosen.expressionParameters.parameters.Length);
                Assert.AreEqual(1, shared.parameters.Length);
                Assert.IsTrue(FaceTrackingDetection.Inspect(selected.transform).IsNative);
                Assert.IsTrue(FaceTrackingDetection.Inspect(instance.transform).IsLegacy);
                Undo.PerformUndo();
                Assert.AreSame(shared, chosen.expressionParameters);
                Assert.IsTrue(FaceTrackingDetection.Inspect(selected.transform).IsLegacy);
                Assert.IsFalse(selected.GetComponentsInChildren<MyAvatarFaceTracking>(true).Any(m => m.mode == FaceTrackingMode.Native));
            }
            finally
            {
                foreach (string path in generated)
                    if (!string.IsNullOrEmpty(path) && AssetDatabase.LoadMainAssetAtPath(path) != null) AssetDatabase.DeleteAsset(path);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void CyclicCreatorMenusArePreserved()
        {
            var root = new GameObject("Avatar"); owned.Add(root);
            var desc = root.AddComponent<VRCAvatarDescriptor>();
            var menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>(); owned.Add(menu);
            menu.controls = new List<VRCExpressionsMenu.Control> { new VRCExpressionsMenu.Control {
                name = "Face tracking", type = VRCExpressionsMenu.Control.ControlType.SubMenu, subMenu = menu
            }};
            desc.expressionsMenu = menu;
            Assert.IsFalse(FaceTrackingMigration.Inspect(root.transform, true).HasAnything);
            Assert.AreSame(menu, menu.controls[0].subMenu);
        }

#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
        [Test]
        public void BudgetUsesSdkWidthsAtAndOverTheLimit()
        {
            var root = new GameObject("Avatar"); owned.Add(root);
            var desc = root.AddComponent<VRCAvatarDescriptor>();
            var body = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            body.transform.SetParent(root.transform, false);
            body.sharedMesh = MakeMesh(Rexouium16);
            desc.customExpressions = true;
            var asset = ScriptableObject.CreateInstance<VRCExpressionParameters>(); owned.Add(asset);
            desc.expressionParameters = asset;
            var parameters = new List<VRCExpressionParameters.Parameter> {
                new VRCExpressionParameters.Parameter { name = "Dial", valueType = VRCExpressionParameters.ValueType.Float, bitWidth = 3, networkSynced = true }
            };
            asset.parameters = parameters.ToArray();
            Assert.AreEqual(3, asset.CalcTotalCost());
            var report = FaceTrackingDetection.Inspect(root.transform);
            Assert.AreEqual(asset.CalcTotalCost(), report.CurrentSyncedBits);
            int room = report.RemainingAfterLegacy;
            for (int i = 0; i <= room; i++)
            {
                if (i == room) Assert.AreEqual(0, FaceTrackingDetection.Inspect(root.transform).RemainingAfterLegacy);
                parameters.Add(new VRCExpressionParameters.Parameter { name = "Toggle" + i, valueType = VRCExpressionParameters.ValueType.Bool, networkSynced = true });
                asset.parameters = parameters.ToArray();
            }
            Assert.AreEqual(-1, FaceTrackingDetection.Inspect(root.transform).RemainingAfterLegacy);
        }

        [Test]
        public void PartialNativeFaceCanStartWithoutACompleteLegacyStandard()
        {
            if (!FaceTrackingNative.PawlygonInstalled) Assert.Ignore("Needs the native template.");
            var root = new GameObject("Partial"); owned.Add(root);
            root.AddComponent<VRCAvatarDescriptor>();
            var body = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            body.transform.SetParent(root.transform, false);
            body.sharedMesh = MakeMesh("JawOpen");
            var report = FaceTrackingDetection.Inspect(root.transform);
            Assert.IsFalse(report.Ready);
            Assert.IsTrue(report.NativeReady);
            Assert.IsNull(FaceTrackingSetup.StartNative(null, root.transform));
            Assert.IsTrue(FaceTrackingDetection.Inspect(root.transform).IsNative);
        }

        [Test]
        public void SetupPreservesTheCreatorsOtherExpressionSets()
        {
            var root = new GameObject("Avatar"); owned.Add(root);
            var d = root.AddComponent<VRCAvatarDescriptor>();
            var smr = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            smr.transform.SetParent(root.transform, false);
            smr.sharedMesh = MakeMesh(Rexouium16);
            d.enableFaceTracking = true;
            d.useAllTrackingKeys = true;
            var extra = new VRCAvatarDescriptor.FaceTrackingBlendshapesSet {
                setName = "Creator smile", setWeight = .4f, faceTrackingBlendshapeNames = new string[102],
                faceTrackingBlendshapeMultipliers = Enumerable.Repeat(1f, 102).ToArray()
            };
            int key = FaceTrackingNativeKeys.IndexOf("MouthCornerPullLeft");
            extra.faceTrackingBlendshapeNames[key] = "Grin_L";
            var behavior = FaceTrackingNativeBuild.CreateBlendshapeBehavior("Grin_L", "JawOpen", extra.setName);
            d.faceTrackingBlendshapesSetList = new List<VRCAvatarDescriptor.FaceTrackingBlendshapesSet> { extra };
            d.faceTrackingParameterBehaviors = new List<VRCAvatarDescriptor.FaceTrackingParameterBehavior> { behavior };
            FaceTrackingNativeBuild.ApplyTuning(d, smr.sharedMesh, true, 1.5f);
            Assert.AreEqual(1f, extra.faceTrackingBlendshapeMultipliers[key]);
            Assert.AreEqual("Grin_L", extra.faceTrackingBlendshapeNames[key]);
            Assert.Contains(behavior, d.faceTrackingParameterBehaviors);
            Assert.AreEqual("JawOpen", behavior.customExpression);
        }

        [Test]
        public void MissingNativePrefabStopsTheBuild()
        {
            var root = new GameObject("Avatar"); owned.Add(root);
            root.AddComponent<VRCAvatarDescriptor>();
            root.AddComponent<MyAvatarFaceTracking>().mode = FaceTrackingMode.Native;
            UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("Pawlygon"));
            Assert.IsFalse(new FaceTrackingNativeBuild.Prepare().OnPreprocessAvatar(root));
        }

        // Pawlygon was accepted in exactly 2.3.0, so everyone whose project had 2.4 could not upload, and was told to change
        // it elsewhere (production reports, 2026-12).
        [Test]
        public void TheTestedPawlygonVersionsAreAcceptedAndSaidInThePackage()
        {
            foreach (string version in new[] { "2.3.0", "2.3.7", "2.4.0", "2.4.1" }) Assert.IsTrue(FaceTrackingNative.Supports(version), version);
            foreach (string version in new[] { null, "", "2.2.9", "2.5.0", "3.0.0", "beta" }) Assert.IsFalse(FaceTrackingNative.Supports(version), version);
            var package = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(System.IO.Path.GetFullPath("Packages/orbiters.myavatar/package.json")));
            var ranges = package.Descendants().OfType<Newtonsoft.Json.Linq.JProperty>().Where(p => p.Name == FaceTrackingNative.PawlygonPackageId)
                .Select(p => (string)(p.Value as Newtonsoft.Json.Linq.JObject)?["version"]).Where(v => v != null).ToList();
            Assert.IsNotEmpty(ranges);
            foreach (string range in ranges) Assert.AreEqual(FaceTrackingNative.PawlygonVersionRange, range);
        }

        [Test]
        public void AnUploadStoppedByThePawlygonVersionOffersTheChange()
        {
            if (!FaceTrackingNative.PawlygonInstalled || !FaceTrackingNative.SdkSupported) Assert.Ignore("Pawlygon VRC Facetracking is not installed.");
            var root = new GameObject("Avatar"); owned.Add(root);
            root.AddComponent<VRCAvatarDescriptor>();
            root.AddComponent<MyAvatarFaceTracking>().mode = FaceTrackingMode.Native;
            var installed = FaceTrackingNative.InstalledPawlygonVersion;
            var offer = FaceTrackingRepairWindow.Offer;
            int offered = 0;
            FaceTrackingRepairWindow.Offer = () => offered++;
            try
            {
                FaceTrackingNative.InstalledPawlygonVersion = () => "2.5.0";
                Assert.IsTrue(FaceTrackingNative.PackagesNeedChange);
                CollectionAssert.Contains(FaceTrackingNative.Missing(), FaceTrackingNative.PawlygonPackageId);
                UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("2\\.3 or 2\\.4.*has 2\\.5\\.0.*installs a version that works", System.Text.RegularExpressions.RegexOptions.Singleline));
                Assert.IsFalse(new FaceTrackingNativeBuild.Prepare().OnPreprocessAvatar(root));
                Assert.AreEqual(1, offered);

                // The packages are fine, the avatar is not: no package change would repair it.
                FaceTrackingNative.InstalledPawlygonVersion = () => "2.4.1";
                Assert.IsFalse(FaceTrackingNative.PackagesNeedChange);
                UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("Restore the Pawlygon"));
                Assert.IsFalse(new FaceTrackingNativeBuild.Prepare().OnPreprocessAvatar(root));
                Assert.AreEqual(1, offered);
            }
            finally { FaceTrackingNative.InstalledPawlygonVersion = installed; FaceTrackingRepairWindow.Offer = offer; }
        }
#endif

        [Test]
        public void NativeFxGuardUsesZeroSyncedBitsAndGatesExpressionsBlinksAndEarMouth()
        {
            var root = new GameObject("GuardAvatar"); owned.Add(root);
            var jaw = new GameObject("Jaw").transform; jaw.SetParent(root.transform, false);
            var body = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            body.transform.SetParent(root.transform, false);
            body.sharedMesh = MakeMesh("Blink_L", "Smile_L", "EarsDown");

            var fx = new AnimatorController { name = "FX" }; owned.Add(fx);
            fx.AddParameter("GestureLeft", AnimatorControllerParameterType.Int);

            // Layer 1: hand-gesture expression layer moving Smile_L.
            var exprMachine = new AnimatorStateMachine { name = "LeftHand" }; owned.Add(exprMachine);
            var exprRest = exprMachine.AddState("Idle");
            var exprSmile = exprMachine.AddState("Victory");
            var smileClip = new AnimationClip { name = "VictorySmile" }; owned.Add(smileClip);
            AnimationUtility.SetEditorCurve(smileClip, EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.Smile_L"), AnimationCurve.Constant(0, 1, 100));
            exprSmile.motion = smileClip;
            var toSmile = exprRest.AddTransition(exprSmile);
            toSmile.AddCondition(AnimatorConditionMode.Equals, 2, "GestureLeft");

            // Layer 2: blink layer.
            var blinkMachine = new AnimatorStateMachine { name = "Blink" }; owned.Add(blinkMachine);
            var open = blinkMachine.AddState("Open");
            var closed = blinkMachine.AddState("Closed");
            var blinkClip = new AnimationClip { name = "Blink" }; owned.Add(blinkClip);
            AnimationUtility.SetEditorCurve(blinkClip, EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.Blink_L"), AnimationCurve.Constant(0, 1, 100));
            closed.motion = blinkClip;
            open.AddTransition(closed);

            // Layer 3: ear-gesture layer that also rotates the Jaw bone (like Rexouium's right fist).
            var earMachine = new AnimatorStateMachine { name = "Ears" }; owned.Add(earMachine);
            var earRest = earMachine.AddState("Neutral");
            var earFist = earMachine.AddState("FistEars");
            var earClip = new AnimationClip { name = "EarAndJaw" }; owned.Add(earClip);
            AnimationUtility.SetEditorCurve(earClip, EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.EarsDown"), AnimationCurve.Constant(0, 1, 100));
            AnimationUtility.SetEditorCurve(earClip, EditorCurveBinding.FloatCurve("Jaw", typeof(Transform), "localEulerAnglesRaw.x"), AnimationCurve.Constant(0, 1, 25));
            earFist.motion = earClip;
            var toFist = earRest.AddTransition(earFist);
            toFist.AddCondition(AnimatorConditionMode.Equals, 1, "GestureLeft");

            fx.layers = new[]
            {
                new AnimatorControllerLayer { name = "LeftHand", defaultWeight = 1f, stateMachine = exprMachine },
                new AnimatorControllerLayer { name = "Blink", defaultWeight = 1f, stateMachine = blinkMachine },
                new AnimatorControllerLayer { name = "Ears", defaultWeight = 1f, stateMachine = earMachine },
            };

            var (gated, quieted) = FaceTrackingNativeBuild.GateNativeFx(fx, "Body", body.sharedMesh, root.transform, new HashSet<string> { "Blink_L" });

            Assert.AreEqual(1, gated, "expression layer gated on UserFaceTracking");
            Assert.IsTrue(toSmile.conditions.Any(c => c.parameter == FaceTrackingNativeBuild.UserFaceTracking && c.mode == AnimatorConditionMode.IfNot));
            Assert.IsTrue(exprMachine.anyStateTransitions.Any(t => t.destinationState == exprRest && t.conditions.Any(c => c.parameter == FaceTrackingNativeBuild.UserFaceTracking && c.mode == AnimatorConditionMode.If)));
            Assert.IsTrue(open.transitions[0].conditions.Any(c => c.parameter == FaceTrackingNativeBuild.UserEyeTracking && c.mode == AnimatorConditionMode.IfNot), "blink gated on UserEyeTracking");
            Assert.AreEqual(1, quieted, "ear gesture state wrapped to quiet jaw while tracking");
            Assert.IsInstanceOf<BlendTree>(earFist.motion);
            Assert.AreEqual(FaceTrackingNativeBuild.NativeLipQuiet, ((BlendTree)earFist.motion).blendParameter);
            Assert.IsTrue(fx.layers.Any(l => l.name == "My Avatar FT - Mouth Quiet"), "local+remote non-synced LipQuiet driver layer added");
        }

        [Test]
        public void PerformanceRankThresholdsMatchVrchatSdkSpec()
        {
            Assert.AreEqual(8, FaceTrackingNative.CountExpressionOps("clamp(JawOpen * 1.25, 0, 1) + Voice"));
            Assert.AreEqual("Excellent", FaceTrackingNative.PerformanceRank(2000, 10));
            Assert.AreEqual("Good", FaceTrackingNative.PerformanceRank(2001, 10));
            Assert.AreEqual("Good", FaceTrackingNative.PerformanceRank(100, 20));
            Assert.AreEqual("Medium", FaceTrackingNative.PerformanceRank(4001, 10));
            Assert.AreEqual("Poor", FaceTrackingNative.PerformanceRank(8001, 10));
            Assert.AreEqual("Very Poor", FaceTrackingNative.PerformanceRank(16001, 10));
            Assert.AreEqual("Very Poor", FaceTrackingNative.PerformanceRank(100, 41));
        }
    }
}
