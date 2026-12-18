using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Orbiters.MyAvatar.Editor.FaceTracking;
using Orbiters.Toolkit.Editor.VRChat;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;

namespace Orbiters.MyAvatar.Editor.Tests
{
    public sealed class FaceTrackingTests
    {
        // Rexouium names its face tracking shapes its own way: SRanipal's lip set as "LipTrack_*", eyes as "Eye_LookUp_L".
        private static readonly string[] Rexouium =
        {
            "Blink_L", "Blink_R", "EyesWide_L", "EyesWide_R", "Eye_Squeeze_L", "Eye_Squeeze_R", "Eye_LookUp_L", "Eye_LookUp_R",
            "Eye_LookDown_L", "Eye_LookDown_R", "Eye_LookLeft_L", "Eye_LookLeft_R", "Eye_LookRight_L", "Eye_LookRight_R",
            "LipTrack_JawOpen", "LipTrack_JawFoward", "LipTrack_JawLeft", "LipTrack_JawRight", "LipTrack_UpperLipLeft", "LipTrack_UpperLipRight",
            "LipTrack_LowerLipLeft", "LipTrack_LowerLipRight", "LipTrack_UpperLipRollOut", "LipTrack_LowerLipRollOut", "LipTrack_Pout_Pucker",
            "LipTrack_LipSmileLeft", "LipTrack_LipSmileRight", "LipTrack_LipFrownLeft", "LipTrack_LipFrownRight", "LipTrack_CheekPuff_L",
            "LipTrack_CheekPuff_R", "LipTrack_CheeksIn", "LipTrack_LipCornerTopUp_L", "LipTrack_LipCornerTopUp_R", "LipTrack_LipCornerLowDown_L",
            "LipTrack_LipCornerLowDown_R", "LipTrack_UpperLipIn", "LipTrack_LowerLipIn", "LipTrack_LowerLipUp", "LipTrack_TongueExtend",
            "LipTrack_TongueUp", "LipTrack_TongueDown", "LipTrack_TongueLeft", "LipTrack_TongueRight", "LipTrack_Tongue_Roll",
            "Smile_L", "Smile_R", "Blink", "Angry",
        };

        private readonly List<Object> owned = new List<Object>();

        [TearDown]
        public void Clean()
        {
            foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
            owned.Clear();
        }

        [Test]
        public void AFaceNamedItsOwnWayFitsTheStandardWhoseShapesItHas()
        {
            var root = new GameObject("Avatar"); owned.Add(root);
            var body = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            body.transform.SetParent(root.transform, false);
            body.sharedMesh = Mesh(Rexouium);

            var report = FaceTrackingDetection.Inspect(root.transform);

            Assert.AreSame(body, report.Face);
            Assert.AreEqual(FaceTrackingStandard.SRanipal, report.Standard);
            Assert.True(report.Ready);
            Assert.False(report.SetUp);
            CollectionAssert.AreEqual(new[] { "Mouth_Ape_Shape" }, report.Missing);
            var index = FaceTrackingNames.Index(Rexouium);
            Assert.AreEqual("LipTrack_JawFoward", FaceTrackingNames.Resolve("Jaw_Forward", index));
            Assert.AreEqual("Eye_LookRight_L", FaceTrackingNames.Resolve("Eye_Left_Right", index), "the left eye looking right looks in");
            Assert.AreEqual("LipTrack_LipSmileLeft", FaceTrackingNames.Resolve("Mouth_Smile_Left", index), "the lip tracking smile, not the expression");
            Assert.AreEqual("Blink_L", FaceTrackingNames.Resolve("EyeClosedLeft", index));
            Assert.IsNull(FaceTrackingNames.Resolve("MouthStretchLeft", index));
        }

        // Ultinova's face on Novabeast: SRanipal's lip set as "LipTrack_*", a grin, and no eye or brow shapes yet.
        private static readonly string[] LipsOnly =
        {
            "blink", "lookUp", "lookDown", "smile", "squint", "vrc.v_aa", "LipTrack_CheekPuff", "LipTrack_CheeksIn", "LipTrack_JawFoward",
            "LipTrack_JawOpen", "LipTrack_LipCornerLowDown", "LipTrack_LipCornerTopUp", "LipTrack_LipFrown", "LipTrack_LipSmile",
            "LipTrack_LowerLipRollOut", "LipTrack_LowerLipUp", "LipTrack_MouthDown", "LipTrack_Pout_Pucker", "LipTrack_TongueLeft",
            "LipTrack_TongueRight", "LipTrack_TongueRaise", "LipTrack_TongueUp", "LipTrack_TongueUpLeft", "LipTrack_TongueUpRight",
            "LipTrack_UpperLipDown", "LipTrack_UpperLipIn", "LipTrack_UpperLipLeft", "LipTrack_UpperLipRight", "LipTrack_UpperLipRollOut",
            "LipTrack_CheekPuff_L", "LipTrack_CheekPuff_R", "LipTrack_CheeksIn_L", "LipTrack_CheeksIn_R", "LipTrack_LipCornerLowDown_L",
            "LipTrack_LipCornerLowDown_R", "LipTrack_LipCornerTopUp_L", "LipTrack_LipCornerTopUp_R", "LipTrack_LipFrownLeft",
            "LipTrack_LipFrownRight", "LipTrack_LipSmileLeft", "LipTrack_LipSmileRight", "LipTrack_TongueExtend", "Grin_L", "Grin_R",
        };

        [Test]
        public void AFaceWithOnlyLipShapesIsOfferedLipTracking()
        {
            var root = new GameObject("Avatar"); owned.Add(root);
            var body = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            body.transform.SetParent(root.transform, false);
            body.sharedMesh = Mesh(LipsOnly);

            var report = FaceTrackingDetection.Inspect(root.transform);

            Assert.AreEqual(FaceTrackingStandard.SRanipal, report.Standard, "the standard whose mouth it has");
            Assert.True(report.Ready, "most of the mouth's shapes are enough");
            Assert.True(report.Mouth.Ready);
            Assert.False(report.Eyes.Ready);
            Assert.AreEqual(0, report.Eyes.Found);
            Assert.AreEqual(14, report.Eyes.Needed);
            Assert.AreEqual(24, report.Mouth.Found);
            Assert.AreEqual(32, report.Mouth.Needed);
            CollectionAssert.Contains(report.Eyes.Missing, "Eye_Left_Blink");
            CollectionAssert.DoesNotContain(report.Mouth.Missing, "Jaw_Open");
            Assert.AreEqual(FaceTrackingDetection.Features(false, true), report.Trackable);
            Assert.AreEqual(0, (int)(report.Trackable & (FaceTrackingFeatures.Eyes | FaceTrackingFeatures.Pupils | FaceTrackingFeatures.Brows)));
            Assert.AreEqual(report.Trackable, FaceTrackingDetection.Trackable(FaceTrackingStandard.SRanipal, body.sharedMesh));

            // The upload leaves the eyes' parameters out until the face has eye shapes; the mouth's and the state stay.
            var removed = FaceTrackingFeatureSet.Removed(new[] { "FT/v2/EyeLidLeft", "FT/v2/BrowExpressionLeft", "FT/v2/PupilDilation", "EyeTrackingActive",
                "FT/v2/JawOpen", "FT/v2/TongueOut", "LipTrackingActive", "FT/v2/EyeTrackingActive" }, FaceTrackingFeatures.All & report.Trackable);
            CollectionAssert.AreEquivalent(new[] { "FT/v2/EyeLidLeft", "FT/v2/BrowExpressionLeft", "FT/v2/PupilDilation", "EyeTrackingActive", "FT/v2/EyeTrackingActive" }, removed);
            var marker = root.AddComponent<MyAvatarFaceTracking>();
            marker.standard = FaceTrackingStandard.SRanipal.Id; marker.face = body;
            Assert.AreEqual(report.Trackable, FaceTrackingFeatureSet.Built(marker), "everything chosen, the eyes left out");
            marker.synced &= ~FaceTrackingFeatures.Cheeks;
            Assert.AreEqual(report.Trackable & ~FaceTrackingFeatures.Cheeks, FaceTrackingFeatureSet.Built(marker));
        }

        [Test]
        public void AFaceWithOnlyEyeShapesIsOfferedEyeTracking()
        {
            var root = new GameObject("Avatar"); owned.Add(root);
            var body = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            body.transform.SetParent(root.transform, false);
            body.sharedMesh = Mesh(new[] { "EyeClosedLeft", "EyeClosedRight", "EyeWideLeft", "EyeWideRight", "EyeSquintLeft", "EyeSquintRight",
                "BrowDownLeft", "BrowDownRight", "BrowInnerUp", "BrowOuterUpLeft", "BrowOuterUpRight", "vrc.v_aa" });

            var report = FaceTrackingDetection.Inspect(root.transform);

            Assert.AreEqual(FaceTrackingStandard.UnifiedExpressions, report.Standard);
            Assert.True(report.Ready);
            Assert.True(report.Eyes.Ready);
            Assert.AreEqual(11, report.Eyes.Found);
            Assert.AreEqual(0, report.Mouth.Found);
            Assert.AreEqual(FaceTrackingDetection.Features(true, false), report.Trackable);
        }

        [Test]
        public void AFaceWithoutTrackingShapesIsNotOffered()
        {
            var root = new GameObject("Avatar"); owned.Add(root);
            var body = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            body.transform.SetParent(root.transform, false);
            body.sharedMesh = Mesh(new[] { "Smile", "Angry", "Blink", "vrc.v_aa" });
            Assert.False(FaceTrackingDetection.Inspect(root.transform).Ready);
        }

        [Test]
        public void TheBuildAnimatesTheFacesOwnShapesAndHoldsGesturesWhileTracking()
        {
            var face = Mesh(Rexouium);
            var fx = new AnimatorController(); owned.Add(fx);
            foreach (var name in new[] { "GestureLeft", "FT/v2/JawOpen" }) fx.AddParameter(name, name == "GestureLeft" ? AnimatorControllerParameterType.Int : AnimatorControllerParameterType.Float);

            // The template's layer: a direct blend tree on VRCFaceTracking's parameter, animating SRanipal's names.
            var template = Layer(fx, "Face Tracking");
            var tree = new BlendTree { blendType = BlendTreeType.Direct }; owned.Add(tree);
            var jaw = Clip(("Jaw_Open", 100f), ("LipTrack_JawOpen", 30f));
            var smiling = Clip(("Mouth_Smile_Left", 100f));
            tree.children = new[]
            {
                new ChildMotion { motion = jaw, directBlendParameter = "FT/v2/JawOpen", timeScale = 1 },
                new ChildMotion { motion = smiling, directBlendParameter = "FT/v2/JawOpen", timeScale = 1 },
            };
            template.AddState("Tracking").motion = tree;

            // The avatar's own expressions on hand gestures, and the drawing pen's gesture layer that never touches the face.
            var expressions = Layer(fx, "Expressions");
            var rest = expressions.AddState("Rest"); rest.motion = Clip(("LipTrack_LipSmileLeft", 0f));
            var smile = expressions.AddState("Smile"); smile.motion = Clip(("LipTrack_LipSmileLeft", 100f));
            var toSmile = rest.AddTransition(smile); toSmile.AddCondition(AnimatorConditionMode.Equals, 3, "GestureLeft");
            expressions.defaultState = rest;
            // Ear poses on gestures move the face mesh too, but no shape face tracking drives.
            var ears = Layer(fx, "Ears");
            var earsRest = ears.AddState("Rest"); earsRest.motion = Clip(("EarsBack", 0f));
            var earsBack = ears.AddState("Back"); earsBack.motion = Clip(("EarsBack", 100f));
            earsRest.AddTransition(earsBack).AddCondition(AnimatorConditionMode.Equals, 2, "GestureLeft");
            ears.defaultState = earsRest;
            var pen = Layer(fx, "Pen");
            var idle = pen.AddState("Idle"); var draw = pen.AddState("Draw");
            idle.AddTransition(draw).AddCondition(AnimatorConditionMode.Equals, 1, "GestureLeft");

            var (renamed, gated, _) = FaceTrackingBuild.Finish(fx, FaceTrackingStandard.SRanipal, "Body", face);

            Assert.AreEqual(2, renamed);
            Assert.AreEqual(1, gated, "only the expressions moving shapes face tracking drives");
            var shapes = AnimationUtility.GetCurveBindings(jaw).Select(b => b.propertyName).ToList();
            CollectionAssert.AreEquivalent(new[] { "blendShape.LipTrack_JawOpen" }, shapes, "the template's curve moves onto the face's own shape");
            Assert.AreEqual(30f, AnimationUtility.GetEditorCurve(jaw, EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.LipTrack_JawOpen")).keys[0].value,
                "the face's own animation of that shape wins");
            Assert.True(toSmile.conditions.Any(c => c.parameter == FaceTrackingBuild.ExpressionsDisabled && c.mode == AnimatorConditionMode.IfNot));
            var back = expressions.anyStateTransitions.Single();
            Assert.AreSame(rest, back.destinationState);
            Assert.True(back.conditions.Any(c => c.parameter == FaceTrackingBuild.ExpressionsDisabled && c.mode == AnimatorConditionMode.If));
            Assert.False(idle.transitions[0].conditions.Any(c => c.parameter == FaceTrackingBuild.ExpressionsDisabled), "hand gestures that do not touch the face keep working");
            Assert.False(earsRest.transitions[0].conditions.Any(c => c.parameter == FaceTrackingBuild.ExpressionsDisabled), "ear poses keep working while the face is tracked");
            Assert.AreEqual(0, ears.anyStateTransitions.Length);
            Assert.True(fx.parameters.Any(p => p.name == FaceTrackingBuild.ExpressionsDisabled && p.type == AnimatorControllerParameterType.Bool));
        }

        [Test]
        public void OnlyVrcFurysCopiesAndObjectsInMemoryAreEdited()
        {
            var memory = new AnimatorController(); owned.Add(memory);
            Assert.True(FaceTrackingBuild.Editable(memory), "the face tracking test's controllers are in memory");
            string guid = AssetDatabase.FindAssets("t:AnimatorController", new[] { "Packages/com.vrchat.avatars" }).FirstOrDefault();
            if (guid == null) Assert.Ignore("No controller asset to try.");
            var asset = AssetDatabase.LoadAssetAtPath<AnimatorController>(AssetDatabase.GUIDToAssetPath(guid));
            Assert.False(FaceTrackingBuild.Editable(asset), "an avatar's own controller (an asset VRCFury did not copy) is never edited");
        }

        [Test]
        public void TheUploadAnimatesTheFaceWhereItIsNow()
        {
            if (!VrcFury.Installed) Assert.Ignore("VRCFury is not installed.");
            var avatar = new GameObject("Avatar"); owned.Add(avatar);
            var head = new GameObject("Head"); head.transform.SetParent(avatar.transform, false);
            var face = new GameObject("Face").AddComponent<SkinnedMeshRenderer>();
            face.transform.SetParent(head.transform, false);
            face.sharedMesh = Mesh(Rexouium);
            var template = new GameObject("Template"); template.transform.SetParent(avatar.transform, false);
            var component = template.AddComponent(VrcFury.Component);
            VrcFury.Component.GetField("content").SetValue(component, System.Activator.CreateInstance(VrcFury.Find("VF.Model.Feature.FullController"), true));
            var marker = template.AddComponent<MyAvatarFaceTracking>();
            marker.standard = FaceTrackingStandard.SRanipal.Id; marker.face = face;
            Assert.AreEqual("Body", FaceTrackingSetup.BodyTarget(template), "the template as it comes");
            Assert.True(FaceTrackingSetup.PointBody(template, "Old/Face", undo: false));
            Assert.AreEqual("Old/Face", FaceTrackingSetup.BodyTarget(template), "set up while the face was elsewhere");

            new FaceTrackingBuild.Capture().OnPreprocessAvatar(avatar);
            Assert.AreEqual("Head/Face", FaceTrackingSetup.BodyTarget(template), "the upload copy follows the face");
            Assert.AreEqual(1, Rules(component).Count, "the rewrite changes, none is added");

            face.transform.SetParent(avatar.transform, false); face.name = "Body";
            new FaceTrackingBuild.Capture().OnPreprocessAvatar(avatar);
            Assert.AreEqual(0, Rules(component).Count, "a face named Body at the root needs no rewrite");

            face.name = "Face"; marker.face = null;
            new FaceTrackingBuild.Capture().OnPreprocessAvatar(avatar);
            Assert.AreSame(face, marker.face, "a missing face is found again on the upload copy");
            Assert.AreEqual("Face", FaceTrackingSetup.BodyTarget(template));
        }

        // VRCFury's Blendshape Optimizer runs inside VRCFury's build and removes the shapes nothing animates: the template's
        // curves must already name the face's own shapes when it runs, or the shapes they drive are gone at upload.
        [Test]
        public void TheFacesOwnShapesSurviveVrcFurysBlendshapeOptimizer()
        {
            if (!VrcFury.Installed || VrcFury.Find("VF.Model.Feature.BlendshapeOptimizer") == null) Assert.Ignore("VRCFury is not installed.");
            if (!AssetDatabase.IsValidFolder(FaceTrackingDetection.PackageFolder)) Assert.Ignore("Adjerry91's templates are not installed.");
            // In a preview scene of its own: nothing touches the open scenes.
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            var avatar = new GameObject("Avatar"); owned.Add(avatar);
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, scene);
            var descriptor = avatar.AddComponent<VRCAvatarDescriptor>();
            descriptor.customizeAnimationLayers = true;
            descriptor.baseAnimationLayers = new[] { VRCAvatarDescriptor.AnimLayerType.Base, VRCAvatarDescriptor.AnimLayerType.Additive, VRCAvatarDescriptor.AnimLayerType.Gesture,
                    VRCAvatarDescriptor.AnimLayerType.Action, VRCAvatarDescriptor.AnimLayerType.FX }
                .Select(t => new VRCAvatarDescriptor.CustomAnimLayer { type = t, isDefault = true }).ToArray();
            descriptor.specialAnimationLayers = new[] { VRCAvatarDescriptor.AnimLayerType.Sitting, VRCAvatarDescriptor.AnimLayerType.TPose, VRCAvatarDescriptor.AnimLayerType.IKPose }
                .Select(t => new VRCAvatarDescriptor.CustomAnimLayer { type = t, isDefault = true }).ToArray();
            var face = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            face.transform.SetParent(avatar.transform, false);
            // A shape nothing animates, the optimizer's to remove.
            face.sharedMesh = Mesh(Rexouium.Concat(new[] { "Unused", "MouthNarrow", "BrowUp", "LookUp_L", "LookUp_R", "LookDown_L", "LookDown_R" }));
            var optimizer = avatar.AddComponent(VrcFury.Component);
            VrcFury.Component.GetField("content").SetValue(optimizer, System.Activator.CreateInstance(VrcFury.Find("VF.Model.Feature.BlendshapeOptimizer"), true));
            var report = FaceTrackingDetection.Inspect(avatar.transform);
            Assume.That(report.Standard, Is.SameAs(FaceTrackingStandard.SRanipal), "Rexouium's names fit SRanipal");
            Assert.IsNull(FaceTrackingSetup.Apply(avatar.transform, report));
            var marker = avatar.GetComponentInChildren<MyAvatarFaceTracking>();
            var templateControllers = VrcFury.Features(marker.gameObject).Where(f => f.kind == "FullController")
                .SelectMany(f => ((System.Collections.IEnumerable)VrcFury.Field(f.feature, "controllers")).Cast<object>())
                .Select(e => VrcFury.ObjectReference(e.GetType().GetField("controller").GetValue(e))).ToList();

            var copy = Object.Instantiate(avatar);
            try
            {
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(copy, scene);
                // The template's debug display links to a head bone this avatar has not got.
                foreach (Transform child in copy.GetComponentInChildren<MyAvatarFaceTracking>().transform.Cast<Transform>().ToList()) Object.DestroyImmediate(child.gameObject);
                Assert.True(new FaceTrackingBuild.Capture().OnPreprocessAvatar(copy));
                VrcFury.RunMain(copy);
                Assert.True(new FaceTrackingBuild.Apply().OnPreprocessAvatar(copy));

                var built = copy.transform.Find("Body").GetComponent<SkinnedMeshRenderer>().sharedMesh;
                var kept = new HashSet<string>(Enumerable.Range(0, built.blendShapeCount).Select(built.GetBlendShapeName));
                Assert.False(kept.Contains("Unused"), "the optimizer ran");
                var fx = (AnimatorController)copy.GetComponent<VRCAvatarDescriptor>().baseAnimationLayers.First(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController;
                var animated = new HashSet<string>(fx.animationClips.SelectMany(AnimationUtility.GetCurveBindings)
                    .Where(b => b.path == "Body" && b.propertyName.StartsWith("blendShape.")).Select(b => b.propertyName.Substring(11)));
                foreach (var shape in new[] { "LipTrack_JawOpen", "Eye_LookUp_L", "Eye_Squeeze_R", "LipTrack_LipSmileLeft", "LipTrack_TongueExtend", "LookUp_L", "MouthNarrow" })
                {
                    Assert.True(animated.Contains(shape), shape + " is animated by the built face tracking");
                    Assert.True(kept.Contains(shape), shape + " is still on the built face");
                }
                CollectionAssert.IsEmpty(animated.Where(a => !kept.Contains(a) && Rexouium.Contains(a)), "no face tracking curve points at a removed shape");

                // Test live builds the template's FX the same way without VRCFury: every face shape it moves is one the
                // upload keeps, so it never shows a face the upload would not move.
                var faceShapes = new HashSet<string>(Enumerable.Range(0, face.sharedMesh.blendShapeCount).Select(face.sharedMesh.GetBlendShapeName));
                int testMoved = 0;
                // A template's controller alone names parameters its other controllers bring (Unity says so as it reads it).
                UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
                foreach (var source in templateControllers.OfType<AnimatorController>())
                {
                    var test = Orbiters.Toolkit.Editor.Animations.AnimatorControllerCopy.Of(source, Object.Instantiate);
                    try
                    {
                        FaceTrackingBuild.Build(test.Controller, report.Standard, "Body", face.sharedMesh, avatar.transform, marker.expressiveMouth, marker.smoothing);
                        var moved = test.Controller.animationClips.SelectMany(AnimationUtility.GetCurveBindings)
                            .Where(b => b.propertyName.StartsWith("blendShape.")).Select(b => b.propertyName.Substring(11)).Where(faceShapes.Contains).Distinct().ToList();
                        testMoved += moved.Count;
                        CollectionAssert.IsEmpty(moved.Where(m => !kept.Contains(m)), "Test live moves only shapes the upload keeps (" + source.name + ")");
                    }
                    finally { test.Destroy(); }
                }
                Assert.Greater(testMoved, 20, "Test live moves the face");
            }
            finally
            {
                Object.DestroyImmediate(copy);
                EditorUtility.ClearProgressBar();
            }
            CollectionAssert.AreEqual(templateControllers, VrcFury.Features(marker.gameObject).Where(f => f.kind == "FullController")
                .SelectMany(f => ((System.Collections.IEnumerable)VrcFury.Field(f.feature, "controllers")).Cast<object>())
                .Select(e => VrcFury.ObjectReference(e.GetType().GetField("controller").GetValue(e))).ToList(), "the avatar's own template is left as it was");
            Object.DestroyImmediate(avatar);
            UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
        }

        private static System.Collections.IList Rules(Component vrcFury) => (System.Collections.IList)VrcFury.Field(VrcFury.Content(vrcFury), "rewriteBindings");

        // An eye prop shown while the eyes are not tracked moves no face shape: its Bool conditions still read the Float.
        [Test]
        public void EyeTrackingConditionsReadTheTemplatesFloatInEveryLayer()
        {
            var face = Mesh(Rexouium);
            var fx = new AnimatorController(); owned.Add(fx);
            Layer(fx, "Face Tracking").AddState("Tracking").motion = Direct("Eyes", (Clip(("Blink_L", 100f)), "FT/v2/EyeLidLeft"));
            var props = Layer(fx, "Eye props");
            var hidden = props.AddState("Hidden"); props.defaultState = hidden;
            var shown = props.AddState("Shown"); shown.motion = Clip();
            var show = hidden.AddTransition(shown); show.AddCondition(AnimatorConditionMode.IfNot, 0, FaceTrackingBuild.EyeTracking);
            var hide = shown.AddTransition(hidden); hide.AddCondition(AnimatorConditionMode.If, 0, FaceTrackingBuild.EyeTracking);

            FaceTrackingBuild.Finish(fx, FaceTrackingStandard.SRanipal, "Body", face);

            var off = show.conditions.Single(c => c.parameter == FaceTrackingBuild.EyeTracking);
            var on = hide.conditions.Single(c => c.parameter == FaceTrackingBuild.EyeTracking);
            Assert.AreEqual(AnimatorConditionMode.Less, off.mode); Assert.AreEqual(.5f, off.threshold);
            Assert.AreEqual(AnimatorConditionMode.Greater, on.mode); Assert.AreEqual(.5f, on.threshold);
        }

        // A hand-gesture tree moving the tongue shape and the jaw: before the face tracking layers it leaves both to tracking;
        // after them, a quiet tree would hold the tracked shape at rest over the tracking, so only the jaw rests there.
        [Test]
        public void ALayerAfterTheTrackingKeepsItsTrackedShapesAndRestsTheJaw()
        {
            var face = Mesh(Rexouium);
            var fx = new AnimatorController(); owned.Add(fx);
            fx.AddParameter("GestureRightWeight", AnimatorControllerParameterType.Float);
            fx.AddParameter(FaceTrackingBuild.LipTracking, AnimatorControllerParameterType.Float);
            var avatar = new GameObject("Avatar"); owned.Add(avatar);
            var jaw = new GameObject("Jaw").transform; jaw.SetParent(new GameObject("Head").transform); jaw.parent.SetParent(avatar.transform);
            AnimatorState Gesture(string layer)
            {
                var pull = Clip(("LipTrack_TongueExtend", 100f));
                AnimationUtility.SetEditorCurve(pull, EditorCurveBinding.FloatCurve("Head/Jaw", typeof(Transform), "m_LocalPosition.y"), AnimationCurve.Constant(0, 1, .1f));
                var state = Layer(fx, layer).AddState("Pull");
                state.motion = Tree(layer + " Tree", "GestureRightWeight", (0f, Clip()), (1f, pull));
                return state;
            }
            var before = Gesture("Before");
            Layer(fx, "Face Tracking").AddState("Tracking").motion = Direct("Mouth", (Clip(("LipTrack_TongueExtend", 100f)), "FT/v2/TongueOut"));
            var after = Gesture("After");

            FaceTrackingBuild.Finish(fx, FaceTrackingStandard.SRanipal, "Body", face, avatar.transform);

            IEnumerable<EditorCurveBinding> Tracked(AnimatorState state)
            {
                var quiet = (BlendTree)state.motion;
                Assert.AreEqual(FaceTrackingBuild.LipTracking, quiet.blendParameter);
                return ((BlendTree)quiet.children[1].motion).children.SelectMany(c => AnimationUtility.GetCurveBindings((AnimationClip)c.motion));
            }
            var early = Tracked(before).ToList();
            Assert.False(early.Any(b => b.propertyName == "blendShape.LipTrack_TongueExtend"), "before the tracking: tracking's alone");
            Assert.False(early.Any(b => b.path == "Head/Jaw"));
            var late = Tracked(after).ToList();
            Assert.True(late.Any(b => b.propertyName == "blendShape.LipTrack_TongueExtend"), "after it: not held at rest over the tracking");
            Assert.False(late.Any(b => b.path == "Head/Jaw"), "the jaw rests while tracked");
        }

        [Test]
        public void BlinksWaitWhileTrackedOnlyOnTheWayToClosedEyes()
        {
            var face = Mesh(Rexouium);
            var fx = new AnimatorController(); owned.Add(fx);
            Layer(fx, "Face Tracking").AddState("Tracking").motion = Direct("Eyes", (Clip(("Blink_L", 100f)), "FT/v2/EyeLidLeft"));
            var blink = Layer(fx, "Blink");
            var open = blink.AddState("Open"); open.motion = Clip(("Blink_L", 0f), ("Blink_R", 0f));
            var closed = blink.AddState("Closed"); closed.motion = Clip(("Blink_L", 100f), ("Blink_R", 100f));
            blink.defaultState = open;
            var close = open.AddTransition(closed); close.hasExitTime = true;
            var reopen = closed.AddTransition(open); reopen.hasExitTime = true;

            FaceTrackingBuild.Finish(fx, FaceTrackingStandard.SRanipal, "Body", face);

            Assert.True(close.conditions.Any(c => c.parameter == FaceTrackingBuild.EyeTracking && c.mode == AnimatorConditionMode.Less), "no blink while the eyes are tracked");
            Assert.False(reopen.conditions.Any(c => c.parameter == FaceTrackingBuild.EyeTracking), "a blink under way still opens the eyes again");
        }

        [Test]
        public void WhileTrackedTheExpressionLayerStaysAtRest()
        {
            var face = Mesh(Rexouium);
            var fx = new AnimatorController(); owned.Add(fx);
            fx.AddParameter("GestureLeft", AnimatorControllerParameterType.Int);
            fx.AddParameter("Blush", AnimatorControllerParameterType.Bool);
            Layer(fx, "Face Tracking").AddState("Tracking").motion = Direct("Mouth", (Clip(("LipTrack_LipSmileLeft", 100f)), "FT/v2/SmileSadLeft"));
            var expressions = Layer(fx, "Expressions");
            var rest = expressions.AddState("Rest"); rest.motion = Clip(("LipTrack_LipSmileLeft", 0f));
            expressions.defaultState = rest;
            var smile = expressions.AddState("Smile"); smile.motion = Clip(("LipTrack_LipSmileLeft", 100f));
            var blush = expressions.AddState("Blush"); blush.motion = Clip(("LipTrack_LipSmileLeft", 40f));
            var hands = expressions.AddStateMachine("Hands");
            var fist = hands.AddState("Fist"); fist.motion = Clip(("LipTrack_LipSmileLeft", 80f));
            var toSmile = rest.AddTransition(smile); toSmile.AddCondition(AnimatorConditionMode.Equals, 3, "GestureLeft");
            var toBlush = rest.AddTransition(blush); toBlush.AddCondition(AnimatorConditionMode.If, 0, "Blush");
            var unblush = blush.AddTransition(rest); unblush.AddCondition(AnimatorConditionMode.IfNot, 0, "Blush");
            var leave = rest.AddExitTransition(); leave.AddCondition(AnimatorConditionMode.NotEqual, 0, "GestureLeft");
            var enter = expressions.AddEntryTransition(smile); enter.AddCondition(AnimatorConditionMode.Equals, 3, "GestureLeft");
            var toHands = rest.AddTransition(hands); toHands.AddCondition(AnimatorConditionMode.Equals, 1, "GestureLeft");
            var toFist = hands.AddEntryTransition(fist); toFist.AddCondition(AnimatorConditionMode.Equals, 1, "GestureLeft");
            var back = expressions.AddStateMachineTransition(hands, rest);

            FaceTrackingBuild.Finish(fx, FaceTrackingStandard.SRanipal, "Body", face);

            bool Gated(AnimatorTransitionBase t) => t.conditions.Any(c => c.parameter == FaceTrackingBuild.ExpressionsDisabled && c.mode == AnimatorConditionMode.IfNot);
            foreach (var (transition, what) in new (AnimatorTransitionBase, string)[]
                     { (toSmile, "a gesture"), (toBlush, "a menu toggle"), (leave, "Exit"), (enter, "Entry"), (toHands, "a sub-state machine"), (toFist, "its Entry") })
                Assert.True(Gated(transition), what + " leaves the rest state only while the face is not tracked");
            Assert.False(Gated(unblush) || Gated(back), "the way back to rest stays open");
            var any = expressions.anyStateTransitions.Single();
            Assert.AreSame(rest, any.destinationState);
            Assert.True(any.conditions.Single().parameter == FaceTrackingBuild.ExpressionsDisabled && any.conditions.Single().mode == AnimatorConditionMode.If);
            Assert.False(any.canTransitionToSelf, "at rest nothing restarts");
        }

        // Novabeast: its hand expressions use their own shapes ("smile", "furrow"), none of those tracking drives. They still
        // follow "Disable Facial Expressions"; an arm flex and a blink layer of the same mesh are no expressions.
        [Test]
        public void ExpressionsWithTheirOwnShapesFollowDisableFacialExpressions()
        {
            var face = Mesh(Rexouium.Concat(new[] { "smile", "furrow", "ultra arm flex right", "blink" }));
            var fx = new AnimatorController(); owned.Add(fx);
            fx.AddParameter("GestureRight", AnimatorControllerParameterType.Int);
            fx.AddParameter(FaceTrackingBuild.EyeTracking, AnimatorControllerParameterType.Float);
            Layer(fx, "Face Tracking").AddState("Tracking").motion = Direct("Mouth", (Clip(("LipTrack_TongueExtend", 100f)), "FT/v2/TongueOut"));
            AnimatorStateTransition Gesture(string layer, string shape)
            {
                var machine = Layer(fx, layer);
                var idle = machine.AddState("Idle"); machine.defaultState = idle;
                var shown = machine.AddState(shape); shown.motion = Clip((shape, 100f));
                var to = machine.AddAnyStateTransition(shown); to.AddCondition(AnimatorConditionMode.Equals, 1, "GestureRight");
                return to;
            }
            var smile = Gesture("Right Hand", "smile");
            var flex = Gesture("Flex", "ultra arm flex right");
            var blink = Gesture("Blink", "blink");
            blink.AddCondition(AnimatorConditionMode.IfNot, 0, FaceTrackingBuild.EyeTracking);

            FaceTrackingBuild.Finish(fx, FaceTrackingStandard.SRanipal, "Body", face);

            Assert.True(smile.conditions.Any(c => c.parameter == FaceTrackingBuild.ExpressionsDisabled && c.mode == AnimatorConditionMode.IfNot), "the toggle (and tracking) rests the expressions");
            Assert.False(flex.conditions.Any(c => c.parameter == FaceTrackingBuild.ExpressionsDisabled), "an arm flex is no expression");
            Assert.False(blink.conditions.Any(c => c.parameter == FaceTrackingBuild.ExpressionsDisabled), "blinks only wait for eye tracking");
            var eye = blink.conditions.Single(c => c.parameter == FaceTrackingBuild.EyeTracking);
            Assert.AreEqual(AnimatorConditionMode.Less, eye.mode, "the avatar's Bool condition reads the template's Float");
        }

        [Test]
        public void TheHandsLeaveATrackedMouthAloneAndKeepMovingTheEars()
        {
            var face = Mesh(Rexouium.Concat(new[] { "EarsUp" }));
            var fx = new AnimatorController(); owned.Add(fx);
            fx.AddParameter("GestureRight", AnimatorControllerParameterType.Int);
            fx.AddParameter("GestureRightWeight", AnimatorControllerParameterType.Float);
            fx.AddParameter(FaceTrackingBuild.LipTracking, AnimatorControllerParameterType.Float);
            Layer(fx, "Face Tracking").AddState("Tracking").motion = Direct("Mouth", (Clip(("LipTrack_TongueExtend", 100f)), "FT/v2/TongueOut"));
            // Rexouium's ear layer: a right fist raises the ears and, with the trigger pulled, sticks the tongue out (its bones
            // and its PhysBone).
            var avatar = new GameObject("Avatar"); owned.Add(avatar);
            var jaw = new GameObject("Jaw").transform; jaw.SetParent(new GameObject("Head").transform); jaw.parent.SetParent(avatar.transform);
            var tongue = new GameObject("Tongue1").transform; tongue.SetParent(jaw);
            var dynamics = new GameObject("Tongue_Dyn"); dynamics.transform.SetParent(avatar.transform);
            // The test assembly doesn't reference VRChat's dynamics: the PhysBone by its type name.
            var physBoneType = System.Type.GetType("VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone, VRC.SDK3.Dynamics.PhysBone");
            var physBone = new SerializedObject(dynamics.AddComponent(physBoneType));
            physBone.FindProperty("rootTransform").objectReferenceValue = tongue;
            physBone.ApplyModifiedPropertiesWithoutUndo();
            AnimationClip Pose(float ears, float tongueOut, float immobile)
            {
                var clip = Clip(("EarsUp", ears));
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Head/Jaw/Tongue1", typeof(Transform), "m_LocalPosition.y"), AnimationCurve.Constant(0, 1, tongueOut));
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Tongue_Dyn", physBoneType, "immobile"), AnimationCurve.Constant(0, 1, immobile));
                return clip;
            }
            var ears = Layer(fx, "EarGesture_Right");
            var idle = ears.AddState("Idle"); ears.defaultState = idle;
            var fist = ears.AddState("Fist");
            fist.motion = Tree("Fist Blend Tree", "GestureRightWeight", (0f, Pose(100f, .03f, 1f)), (1f, Pose(100f, .12f, 0f)));
            var toFist = ears.AddAnyStateTransition(fist); toFist.AddCondition(AnimatorConditionMode.Equals, 1, "GestureRight");

            FaceTrackingBuild.Finish(fx, FaceTrackingStandard.SRanipal, "Body", face, avatar.transform);

            Assert.False(toFist.conditions.Any(c => c.parameter == FaceTrackingBuild.ExpressionsDisabled), "the ears keep following the hands");
            var quiet = (BlendTree)fist.motion;
            Assert.AreEqual(FaceTrackingBuild.LipTracking, quiet.blendParameter);
            Assert.AreEqual("Fist Blend Tree", quiet.children[0].motion.name, "without lip tracking the gesture is as it was");
            var tracked = (BlendTree)quiet.children[1].motion;
            foreach (var clip in tracked.children.Select(c => (AnimationClip)c.motion))
            {
                var bindings = AnimationUtility.GetCurveBindings(clip);
                Assert.True(bindings.Any(b => b.propertyName == "blendShape.EarsUp"), "the ears still move");
                Assert.False(bindings.Any(b => b.path == "Head/Jaw/Tongue1" || b.path == "Tongue_Dyn"), "the tongue is face tracking's alone");
            }
        }

        [Test]
        public void OthersSeeTheFaceGlideAndSmoothingStaysOnAtLowFrameRates()
        {
            var fx = new AnimatorController(); owned.Add(fx);
            foreach (var (name, value) in new[] { ("OSCm/Remote/FloatScaler", 15f), ("OSCm/Remote/FloatMod", .05f), ("OSCm/Remote/BinaryScaler", 15f), ("OSCm/Remote/BinaryMod", .05f), ("OSCm/Remote/EyeLidMod", .2f) })
                fx.AddParameter(new AnimatorControllerParameter { name = name, type = AnimatorControllerParameterType.Float, defaultFloat = value });
            var cutoff = Tree("Smoothing Cutoff", "OSCm/FrameTime", (.04f, Clip()), (.041f, Clip()));
            Layer(fx, "Face Tracking").AddState("Tracking").motion = Direct("Remote", (cutoff, "FT/DirectBlend"), (Clip(("LipTrack_JawOpen", 100f)), "FT/v2/JawOpen"));
            float Default(string name) => fx.parameters.Single(p => p.name == name).defaultFloat;

            FaceTrackingBuild.Pace(fx, FaceTrackingSmoothing.Balanced);

            Assert.AreEqual(9f, Default("OSCm/Remote/FloatScaler")); Assert.AreEqual(9f, Default("OSCm/Remote/BinaryScaler"));
            Assert.AreEqual(0f, Default("OSCm/Remote/FloatMod")); Assert.AreEqual(0f, Default("OSCm/Remote/BinaryMod"));
            Assert.AreEqual(.2f, Default("OSCm/Remote/EyeLidMod"), "blinks keep the template's pace");
            CollectionAssert.AreEqual(new[] { .1f, .101f }, cutoff.children.Select(c => c.threshold), "smoothing stays on down to 10 fps");

            FaceTrackingBuild.Pace(fx, FaceTrackingSmoothing.Responsive);
            Assert.AreEqual(15f, Default("OSCm/Remote/BinaryScaler"), "responsive: the template's own pace");
            Assert.AreEqual(.05f, Default("OSCm/Remote/BinaryMod"), 1e-6f);
            CollectionAssert.AreEqual(new[] { .1f, .101f }, cutoff.children.Select(c => c.threshold));
        }

        [Test]
        public void TheTemplatesMouthIsTunedLikeTheUltirex()
        {
            var face = Mesh(Rexouium.Concat(new[] { "Grin_L", "Grin_R", "MouthNarrow" }));
            var fx = new AnimatorController(); owned.Add(fx);
            // The template's shape in VRCFury's copy, after its curves were renamed to the face's shapes.
            var up = Tree("Copied from FX - Face Tracking - SRanipal Blendshapes/Mouth Upper Up Left Blend", "OSCm/Proxy/FT/v2/MouthUpperUpLeft", (0f, Clip(("LipTrack_LipCornerTopUp_L", 0f))), (1f, Clip(("LipTrack_LipCornerTopUp_L", 100f))));
            var smile = Tree("Copied from FX - Face Tracking - SRanipal Blendshapes/Mouth Smile Left Blend", "OSCm/Proxy/FT/v2/SmileSadLeft", (0f, Clip(("LipTrack_LipSmileLeft", 0f))), (1f, Clip(("LipTrack_LipSmileLeft", 100f))));
            var sad = Tree("Mouth Sad Left Blend", "OSCm/Proxy/FT/v2/SmileSadLeft", (-1f, Clip(("LipTrack_LipFrownLeft", 100f))), (0f, Clip(("LipTrack_LipFrownLeft", 0f))));
            var lower = Clip(("LipTrack_LipCornerLowDown_L", 100f), ("LipTrack_LipCornerLowDown_R", 100f));
            var pout = Clip(("LipTrack_Pout_Pucker", 100f));
            var expressions = Direct("Expressions", (smile, "LipTrackingActive"), (up, "LipTrackingActive"), (sad, "LipTrackingActive"),
                (lower, "OSCm/Proxy/FT/v2/MouthLowerDown"), (pout, "OSCm/Proxy/FT/v2/LipPucker"));
            var smileDriver = Tree("Smile Sad Left Driver", "OSCm/Smooth/FT/v2/SmileSadLeft", (-1f, Clip()), (1f, Clip()));
            var smileInput = Tree("Smile Sad Left Input", "FT/v2/SmileSadLeft", (-1f, Clip()), (1f, Clip()));
            var jawDriver = Clip(); var jawInput = Clip();
            var drivers = Direct("Drivers", (smileDriver, "FT/DirectBlend"), (jawDriver, "OSCm/Smooth/FT/v2/JawOpen"));
            var inputs = Direct("Inputs", (smileInput, "FT/DirectBlend"), (jawInput, "FT/v2/JawOpen"));
            var smoothing = Tree("Lip Tracking Smoothing", FaceTrackingBuild.LocalSmoothing, (0f, drivers), (1f, inputs));
            var root = Direct("Face Tracking", (expressions, "FT/DirectBlend"), (smoothing, "LipTrackingActive"));
            Layer(fx, "Face Tracking").AddState("Tracking").motion = root;

            var tuning = FaceTrackingBuild.Tune(fx, "Body", face);

            Assert.AreEqual(1, tuning.Grins);
            Assert.False(expressions.children.Any(c => c.motion == up), "raising the upper lip is part of the grin");
            var grin = (BlendTree)expressions.children.Select(c => c.motion).Single(m => m.name.Contains("Grin"));
            Assert.AreEqual(smile.blendParameter, grin.blendParameter);
            CollectionAssert.AreEqual(new[] { 0f, FaceTrackingBuild.FullSmile }, grin.children.Select(c => c.threshold));
            var grinning = (AnimationClip)((BlendTree)grin.children[1].motion).children[1].motion;
            Assert.AreEqual(100f, Value(grinning, "Grin_L"));
            Assert.AreEqual(61.4f, Value(grinning, "LipTrack_LipSmileLeft"), .01f);
            Assert.AreEqual(0f, Value(grinning, "LipTrack_LipCornerTopUp_L"), "the grin lifts the corners itself");
            var lipUp = (AnimationClip)((BlendTree)grin.children[0].motion).children[1].motion;
            Assert.AreEqual(50f, Value(lipUp, "LipTrack_LipCornerTopUp_L"));
            CollectionAssert.AreEquivalent(new[] { -FaceTrackingBuild.FullSmile, 0f }, sad.children.Select(c => c.threshold), "a frown is full at -0.8");
            Assert.AreEqual(20f, Value(lower, "LipTrack_LipCornerLowDown_L"), .01f);
            Assert.AreEqual(20f, Value(pout, "LipTrack_Pout_Pucker"), .01f);
            Assert.AreEqual(60f, Value(pout, "MouthNarrow"), .01f, "a pout narrows the mouth");

            Assert.AreEqual(1, tuning.Slowed);
            CollectionAssert.AreEqual(new Motion[] { jawDriver }, drivers.children.Select(c => c.motion), "the jaw keeps the template's smoothing");
            CollectionAssert.AreEqual(new Motion[] { jawInput }, inputs.children.Select(c => c.motion));
            var slow = root.children.Last();
            Assert.AreEqual("LipTrackingActive", slow.directBlendParameter);
            var slowTree = (BlendTree)slow.motion;
            Assert.AreEqual(FaceTrackingBuild.LocalSmoothing, slowTree.blendParameter);
            CollectionAssert.AreEqual(new[] { 0f, FaceTrackingBuild.SlowSmoothing }, slowTree.children.Select(c => c.threshold));
            Assert.AreSame(smileDriver, ((BlendTree)slowTree.children[0].motion).children.Single().motion);
            Assert.AreSame(smileInput, ((BlendTree)slowTree.children[1].motion).children.Single().motion);

            Assert.AreEqual(1, FaceTrackingBuild.SetMouthSlowdown(fx, 1f), "the test switches smoothing without building again");
            Assert.AreEqual(1f, slowTree.children[1].threshold);
        }

        [Test]
        public void WithoutTheExpressiveMouthOnlyTheSmoothingIsTuned()
        {
            var face = Mesh(Rexouium.Concat(new[] { "Grin_L", "Grin_R" }));
            var fx = new AnimatorController(); owned.Add(fx);
            var smile = Tree("Mouth Smile Left Blend", "OSCm/Proxy/FT/v2/SmileSadLeft", (0f, Clip(("LipTrack_LipSmileLeft", 0f))), (1f, Clip(("LipTrack_LipSmileLeft", 100f))));
            var expressions = Direct("Expressions", (smile, "LipTrackingActive"));
            var drivers = Direct("Drivers", (Tree("Driver", "OSCm/Smooth/FT/v2/SmileSadLeft", (-1f, Clip()), (1f, Clip())), "FT/DirectBlend"));
            var inputs = Direct("Inputs", (Tree("Input", "FT/v2/SmileSadLeft", (-1f, Clip()), (1f, Clip())), "FT/DirectBlend"));
            var root = Direct("Face Tracking", (expressions, "FT/DirectBlend"), (Tree("Smoothing", FaceTrackingBuild.LocalSmoothing, (0f, drivers), (1f, inputs)), "LipTrackingActive"));
            Layer(fx, "Face Tracking").AddState("Tracking").motion = root;

            var tuning = FaceTrackingBuild.Tune(fx, "Body", face, expressive: false, slowdown: FaceTrackingBuild.MouthSlowdown(FaceTrackingSmoothing.Responsive));

            Assert.AreEqual(0, tuning.Grins + tuning.Gains + tuning.Shapes);
            CollectionAssert.AreEqual(new[] { 0f, 1f }, smile.children.Select(c => c.threshold), "the smile keeps the template's range");
            Assert.AreEqual(1, tuning.Slowed);
            Assert.AreEqual(1f, ((BlendTree)root.children.Last().motion).children[1].threshold, "responsive: the mouth follows as fast as the eyes");
        }

        // ---- VRCFaceTracking ----

        [Test]
        public void TheLiveLinkModuleMapsArKitToTheParametersTheTemplatesRead()
        {
            var frame = new FaceFrame { App = FaceApp.LiveLink };
            frame[ArKit.MouthSmileLeft] = .9f;
            frame[ArKit.MouthFrownRight] = .5f; frame[ArKit.MouthStretchRight] = .7f;
            frame[ArKit.JawOpen] = .6f; frame[ArKit.MouthClose] = .8f;
            frame[ArKit.EyeBlinkLeft] = 1f; frame[ArKit.EyeSquintLeft] = .5f; frame[ArKit.EyeWideRight] = .4f;
            frame[ArKit.CheekPuff] = .7f; frame[ArKit.MouthRollUpper] = .9f; frame[ArKit.MouthRight] = .4f; frame[ArKit.JawLeft] = .3f;
            frame[ArKit.TongueOut] = .75f;
            frame.LeftEye = new Vector3(-.1f, .2f, 0f);
            var face = new UnifiedFace();

            Vrcft.From(frame, face);

            Assert.AreEqual(.9f, Value("SmileSadLeft", face), 1e-5f, "smile: corner pull 0.8 + slant 0.2, both the phone's smile");
            Assert.AreEqual(-.7f, Value("SmileSadRight", face), 1e-5f, "sad: the larger of frown and stretch");
            Assert.AreEqual(.6f, Value("MouthClosed", face), 1e-5f, "a closed mouth never exceeds the open jaw (correctors)");
            Assert.AreEqual(0f, Value("EyeLidLeft", face), 1e-5f, "a blink with a squint closes the lid");
            Assert.AreEqual(.85f, Value("EyeLidRight", face), 1e-5f, "open 0.75, plus a quarter of the wide eye");
            Assert.AreEqual(.7f, Value("CheekPuffSuckLeft", face), 1e-5f);
            Assert.AreEqual(.9f, Value("LipSuckUpper", face), 1e-5f, "the lip rolls in while not raised");
            Assert.AreEqual(.4f, Value("MouthX", face), 1e-5f);
            Assert.AreEqual(-.3f, Value("JawX", face), 1e-5f);
            Assert.AreEqual(.75f, Value("TongueOut", face), 1e-5f);
            Assert.AreEqual(.2f, Value("EyeLeftX", face), 1e-5f, "Live Link's eye yaw as sent");
            Assert.AreEqual(.1f, Value("EyeLeftY", face), 1e-5f, "pitch inverted");
            Assert.AreEqual(.5f, Value("PupilDilation", face), 1e-5f, "iPhones report a fixed pupil");
        }

        [Test]
        public void TheIFacialMocapModuleSwapsTheAppsSides()
        {
            var frame = new FaceFrame { App = FaceApp.IFacialMocap };
            frame[ArKit.MouthSmileRight] = .9f;
            frame[ArKit.EyeBlinkRight] = 1f;
            frame[ArKit.JawLeft] = .5f;
            frame.LeftEye = new Vector3(0f, 45f, 0f);
            var face = new UnifiedFace();

            Vrcft.From(frame, face);

            Assert.AreEqual(.72f, Value("SmileSadLeft", face), 1e-5f, "the app's right smile is the left one, as the corner pull only (0.8)");
            Assert.AreEqual(0f, Value("SmileSadRight", face), 1e-5f);
            Assert.AreEqual(0f, face.LeftOpenness, 1e-5f, "the app's right blink closes the left eye");
            Assert.AreEqual(.5f, Value("JawX", face), 1e-5f, "the app's jaw left moves the jaw right");
            Assert.AreEqual(Mathf.Tan(.5f), Value("EyeLeftX", face), 1e-5f, "gaze: tan of the angle over 90");
        }

        [Test]
        public void TheAvatarsParametersAreDrivenLikeVrcftFindsThem()
        {
            var parameters = new VrcftAvatarParameters(new[]
            {
                ("FT/v2/JawX", VRCExpressionParameters.ValueType.Float),
                ("FT/v2/JawX1", VRCExpressionParameters.ValueType.Bool), ("FT/v2/JawX2", VRCExpressionParameters.ValueType.Bool),
                ("FT/v2/JawX4", VRCExpressionParameters.ValueType.Bool), ("FT/v2/JawXNegative", VRCExpressionParameters.ValueType.Bool),
                ("v2/JawOpen", VRCExpressionParameters.ValueType.Float),
                ("EyeTrackingActive", VRCExpressionParameters.ValueType.Bool), ("LipTrackingActive", VRCExpressionParameters.ValueType.Bool),
                ("FT/v2/NotAThing", VRCExpressionParameters.ValueType.Float), ("Toggle/Hat", VRCExpressionParameters.ValueType.Bool),
            });
            var face = new UnifiedFace();
            face[Ue.JawRight] = .6f; face[Ue.JawOpen] = .4f;
            var sent = new Dictionary<string, float>();

            parameters.Compute(face, true, false, (name, value) => sent[name] = value);

            Assert.AreEqual(8, parameters.Count, "VRCFaceTracking drives only the names it knows");
            Assert.AreEqual(.6f, sent["FT/v2/JawX"], 1e-5f);
            Assert.AreEqual(.4f, sent["v2/JawOpen"], 1e-5f, "any prefix before v2/");
            // 0.6 on 3 bits: (int)(0.6 * 7) = 4.
            Assert.AreEqual(new[] { 0f, 0f, 1f, 0f }, new[] { sent["FT/v2/JawX1"], sent["FT/v2/JawX2"], sent["FT/v2/JawX4"], sent["FT/v2/JawXNegative"] });
            Assert.AreEqual(1f, sent["EyeTrackingActive"]);
            Assert.AreEqual(0f, sent["LipTrackingActive"]);

            face[Ue.JawRight] = 0f; face[Ue.JawLeft] = .3f;
            parameters.Compute(face, true, true, (name, value) => sent[name] = value, name => name != "v2/JawOpen");
            // -0.3: (int)(0.3 * 7) = 2, negative.
            Assert.AreEqual(new[] { 0f, 1f, 0f, 1f }, new[] { sent["FT/v2/JawX1"], sent["FT/v2/JawX2"], sent["FT/v2/JawX4"], sent["FT/v2/JawXNegative"] });
            Assert.AreEqual(.4f, sent["v2/JawOpen"], 1e-5f, "a parameter left out keeps its value");
            Assert.False(Vrcft.Bit(-.5f, 0, 3, false), "without a Negative bool, negative values send nothing");
        }

        // ---- The phone apps' packets ----

        [Test]
        public void IFacialMocapFramesAreParsed()
        {
            var frame = new FaceFrame();
            Assert.True(FaceTrackingProtocols.TryParseIFacialMocap(
                "mouthSmile_R-35|eyeBlink_L-100|jawOpen-12|mouthLeft-7|=head#-21.488958,-6.038993,-6.6019735,-0.030653415,-0.10287084,-0.6584072|" +
                "rightEye#6.0297494,2.4403017,0.25649446|leftEye#6.034903,-1.6660284,-0.17520553|", frame));
            Assert.AreEqual(FaceApp.IFacialMocap, frame.App);
            Assert.AreEqual(.35f, frame[ArKit.MouthSmileRight], 1e-5f);
            Assert.AreEqual(1f, frame[ArKit.EyeBlinkLeft], 1e-5f);
            Assert.AreEqual(.12f, frame[ArKit.JawOpen], 1e-5f);
            Assert.AreEqual(.07f, frame[ArKit.MouthLeft], 1e-5f, "the mouth's own left has no side suffix");
            Assert.AreEqual(-21.488958f, frame.Head.x, 1e-4f);
            Assert.AreEqual(-1.6660284f, frame.LeftEye.y, 1e-4f);
            Assert.AreEqual(2.4403017f, frame.RightEye.y, 1e-4f);

            Assert.True(FaceTrackingProtocols.TryParseIFacialMocap("mouthSmile_L&80|tongueOut&55|", frame), "the v2 format separates with &");
            Assert.AreEqual(.8f, frame[ArKit.MouthSmileLeft], 1e-5f);
            Assert.AreEqual(.55f, frame[ArKit.TongueOut], 1e-5f);
            Assert.False(FaceTrackingProtocols.TryParseIFacialMocap("iFacialMocap_sahuasouryya9218sauhuiayeta91555dy3719", frame));

            var sent = new FaceFrame();
            sent[ArKit.CheekPuff] = .42f; sent[ArKit.EyeLookInRight] = .3f; sent.LeftEye = new Vector3(3f, -4f, 0f);
            Assert.True(FaceTrackingProtocols.TryParseIFacialMocap(FaceTrackingProtocols.IFacialMocapPacket(sent), frame));
            Assert.AreEqual(.42f, frame[ArKit.CheekPuff], 1e-5f);
            Assert.AreEqual(.3f, frame[ArKit.EyeLookInRight], 1e-5f);
            Assert.AreEqual(-4f, frame.LeftEye.y, 1e-4f);
        }

        [Test]
        public void LiveLinkFacePacketsAreParsed()
        {
            var sent = new FaceFrame();
            sent[ArKit.EyeBlinkRight] = .8f; sent[ArKit.MouthPucker] = .55f; sent[ArKit.TongueOut] = 1f;
            sent.Head = new Vector3(.01f, -.05f, .02f); sent.LeftEye = new Vector3(.03f, .12f, 0f); sent.RightEye = new Vector3(-.02f, .1f, 0f);
            var packet = FaceTrackingProtocols.LiveLinkPacket(sent, "6B5A0D43-0000-4000-8000-000000000000", "iPhone");
            Assert.AreEqual(270 + 36 + 6, packet.Length, "Unreal's layout: 270 bytes plus the device id and subject name");
            var frame = new FaceFrame();

            Assert.True(FaceTrackingProtocols.TryParseLiveLink(packet, packet.Length, frame, out string device));

            Assert.AreEqual(FaceApp.LiveLink, frame.App);
            Assert.AreEqual("6B5A0D43-0000-4000-8000-000000000000", device);
            Assert.AreEqual(.8f, frame[ArKit.EyeBlinkRight], 1e-6f);
            Assert.AreEqual(.55f, frame[ArKit.MouthPucker], 1e-6f);
            Assert.AreEqual(1f, frame[ArKit.TongueOut], 1e-6f);
            Assert.AreEqual(-.05f, frame.Head.y, 1e-6f, "head yaw");
            Assert.AreEqual(.12f, frame.LeftEye.y, 1e-6f, "left eye yaw");
            Assert.AreEqual(-.02f, frame.RightEye.x, 1e-6f, "right eye pitch");
            Assert.False(FaceTrackingProtocols.TryParseLiveLink(new byte[200], 200, frame, out _), "too short for 61 values");
            var noise = Encoding.ASCII.GetBytes(new string('x', 300));
            Assert.False(FaceTrackingProtocols.TryParseLiveLink(noise, noise.Length, frame, out _), "not a face");
        }

        [Test]
        public void TheSimulatorPerformsThroughTheSamePipeline()
        {
            var frame = new FaceFrame();
            var face = new UnifiedFace();
            FaceTrackingSimulator.Fill(1.6 + 1.2, frame);
            Assert.AreEqual("Smile", FaceTrackingSimulator.Name(1.6 + 1.2));
            Vrcft.From(frame, face);
            Assert.Greater(Value("SmileSadLeft", face), .8f);
            FaceTrackingSimulator.Fill(.08, frame);
            Vrcft.From(frame, face);
            Assert.Less(Value("EyeLidLeft", face), .1f, "it blinks");
            FaceTrackingSimulator.Fill(FaceTrackingSimulator.Length + 1.6 + 1.2, frame);
            Assert.Greater(frame[ArKit.MouthSmileLeft], .8f, "it loops");
        }

        // ---- Quick settings ----

        [Test]
        public void FeaturesOthersDontSeeAreLeftOutOfTheBuild()
        {
            Assert.AreEqual(FaceTrackingFeatures.Eyes, FaceTrackingFeatureSet.FeatureOf("FT/v2/EyeLidLeft"));
            Assert.AreEqual(FaceTrackingFeatures.Pupils, FaceTrackingFeatureSet.FeatureOf("FT/v2/PupilDilation4"));
            Assert.AreEqual(FaceTrackingFeatures.Mouth, FaceTrackingFeatureSet.FeatureOf("FT/v2/SmileSadLeftNegative"));
            Assert.AreEqual(FaceTrackingFeatures.Tongue, FaceTrackingFeatureSet.FeatureOf("FT/v2/TongueOut2"));
            Assert.AreEqual(FaceTrackingFeatures.TongueDirections, FaceTrackingFeatureSet.FeatureOf("FT/v2/TongueX1"));
            Assert.AreEqual(FaceTrackingFeatures.TongueDirections, FaceTrackingFeatureSet.FeatureOf("FT/v2/TongueRoll4"));
            Assert.AreEqual(FaceTrackingFeatures.Nose, FaceTrackingFeatureSet.FeatureOf("FT/v2/NoseSneer2"));
            Assert.AreEqual(FaceTrackingFeatures.LipPress, FaceTrackingFeatureSet.FeatureOf("FT/v2/MouthPress1"));
            Assert.AreEqual(FaceTrackingFeatures.LipPress, FaceTrackingFeatureSet.FeatureOf("FT/v2/MouthRaiserUpper4"));
            Assert.AreEqual(FaceTrackingFeatures.Mouth, FaceTrackingFeatureSet.FeatureOf("FT/v2/MouthRaiserLower1"), "the lower lip is on every tracker");
            Assert.AreEqual(FaceTrackingFeatures.LipTighteners, FaceTrackingFeatureSet.FeatureOf("FT/v2/MouthTightenerLeft2"));
            Assert.AreEqual(FaceTrackingFeatures.Cheeks, FaceTrackingFeatureSet.FeatureOf("FT/v2/CheekPuffSuckLeft"));
            Assert.AreEqual(FaceTrackingFeatures.Mouth, FaceTrackingFeatureSet.FeatureOf("LipTrackingActive"));
            Assert.AreEqual(FaceTrackingFeatures.None, FaceTrackingFeatureSet.FeatureOf("FacialExpressionsDisabled"));
            Assert.AreEqual(FaceTrackingFeatures.Eyes, FaceTrackingFeatureSet.Effective(FaceTrackingFeatures.Eyes | FaceTrackingFeatures.Tongue), "no tongue without the mouth");

            var parameters = ScriptableObject.CreateInstance<VRCExpressionParameters>(); owned.Add(parameters);
            VRCExpressionParameters.Parameter P(string name, VRCExpressionParameters.ValueType type, float value = 0f) =>
                new VRCExpressionParameters.Parameter { name = name, valueType = type, defaultValue = value, networkSynced = true };
            parameters.parameters = new[]
            {
                P("EyeTrackingActive", VRCExpressionParameters.ValueType.Bool), P("LipTrackingActive", VRCExpressionParameters.ValueType.Bool),
                P("FT/v2/EyeLidLeft", VRCExpressionParameters.ValueType.Float, .75f), P("FT/v2/JawOpen", VRCExpressionParameters.ValueType.Float),
                P("FT/v2/TongueOut1", VRCExpressionParameters.ValueType.Bool), P("FT/v2/TongueOut2", VRCExpressionParameters.ValueType.Bool),
                P(FaceTrackingBuild.LocalSmoothingParameter, VRCExpressionParameters.ValueType.Float, .25f), P("Hat", VRCExpressionParameters.ValueType.Bool),
            };
            var menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>(); owned.Add(menu);
            VRCExpressionsMenu.Control Toggle(string parameter) => new VRCExpressionsMenu.Control
            { name = parameter, type = VRCExpressionsMenu.Control.ControlType.Toggle, parameter = new VRCExpressionsMenu.Control.Parameter { name = parameter } };
            menu.controls = new List<VRCExpressionsMenu.Control> { Toggle("LipTrackingActive"), Toggle("Hat") };
            var avatar = new GameObject("Avatar"); owned.Add(avatar);
            var descriptor = avatar.AddComponent<VRCAvatarDescriptor>();
            descriptor.expressionParameters = parameters; descriptor.expressionsMenu = menu;
            var template = parameters.parameters.Select(p => p.name).Where(n => n != "Hat").ToList();

            var removed = FaceTrackingFeatureSet.Removed(template, FaceTrackingFeatures.Eyes | FaceTrackingFeatures.Tongue);
            FaceTrackingBuild.Configure(descriptor, FaceTrackingBuild.StartingSmoothing(FaceTrackingSmoothing.Smooth), removed);

            CollectionAssert.AreEquivalent(new[] { "EyeTrackingActive", "FT/v2/EyeLidLeft", FaceTrackingBuild.LocalSmoothingParameter, "Hat" }, parameters.parameters.Select(p => p.name),
                "the mouth and the tongue (which needs it) are left out; the avatar's own parameters stay");
            Assert.AreEqual(.85f, parameters.parameters.Single(p => p.name == FaceTrackingBuild.LocalSmoothingParameter).defaultValue, 1e-5f);
            CollectionAssert.AreEqual(new[] { "Hat" }, menu.controls.Select(c => c.name), "the menu toggle of a removed parameter goes");
        }

        // VRCFaceTracking's compatibility table (docs.vrcft.io): what each tracker sends.
        [Test]
        public void TrackerPresetsKeepOnlyWhatTheTrackerSends()
        {
            FaceTrackingFeatures Preset(FaceTrackingPreset preset) => FaceTrackingFeature.Trackers.Single(p => p.preset == preset).features;
            foreach (var tracker in FaceTrackingFeature.Trackers)
                Assert.AreEqual(tracker.features, FaceTrackingFeatureSet.Effective(tracker.features), tracker.label + " has no feature without the one it needs");

            var arkit = Preset(FaceTrackingPreset.ARKit);
            Assert.AreEqual(FaceTrackingFeatures.None, arkit & (FaceTrackingFeatures.Pupils | FaceTrackingFeatures.TongueDirections | FaceTrackingFeatures.LipTighteners), "an iPhone has no pupils, tongue directions or lip tighteners");
            Assert.AreEqual(FaceTrackingFeatures.Tongue | FaceTrackingFeatures.Nose | FaceTrackingFeatures.Brows, arkit & (FaceTrackingFeatures.Tongue | FaceTrackingFeatures.Nose | FaceTrackingFeatures.Brows));

            var sranipal = Preset(FaceTrackingPreset.Vive);
            Assert.AreEqual(FaceTrackingFeatures.None, sranipal & (FaceTrackingFeatures.Brows | FaceTrackingFeatures.Nose | FaceTrackingFeatures.LipPress | FaceTrackingFeatures.LipTighteners), "Vive has no brows, nose, lip press or tighteners");
            Assert.AreEqual(FaceTrackingFeatures.Pupils | FaceTrackingFeatures.TongueDirections, sranipal & (FaceTrackingFeatures.Pupils | FaceTrackingFeatures.TongueDirections), "but pupils and the tongue's directions");

            var quest = Preset(FaceTrackingPreset.MetaQuest);
            Assert.AreEqual(FaceTrackingFeatures.None, quest & (FaceTrackingFeatures.Pupils | FaceTrackingFeatures.TongueDirections), "Quest Pro has no pupils and its tongue only sticks out");
            Assert.AreEqual(FaceTrackingFeatures.LipTighteners, quest & FaceTrackingFeatures.LipTighteners, "and it is the only one with lip tighteners");
        }

        [Test]
        public void ChoosingATrackerKeepsItsFeaturesWithTheRecommendedMouth()
        {
            var marker = new GameObject("Template").AddComponent<MyAvatarFaceTracking>(); owned.Add(marker.gameObject);
            marker.smoothing = FaceTrackingSmoothing.Smooth; marker.expressiveMouth = false;
            FaceTrackingFeature.Choose(marker, FaceTrackingPreset.Vive);
            Assert.AreEqual(FaceTrackingFeature.Trackers.Single(t => t.preset == FaceTrackingPreset.Vive).features, marker.synced);
            Assert.AreEqual(FaceTrackingSmoothing.Balanced, marker.smoothing);
            Assert.True(marker.expressiveMouth, "the expressive mouth is on with every tracker");
            marker.synced &= ~FaceTrackingFeatures.Cheeks;
            FaceTrackingFeature.Choose(marker, FaceTrackingPreset.Custom);
            Assert.AreEqual(FaceTrackingPreset.Custom, marker.preset);
            Assert.AreEqual(0, (int)(marker.synced & FaceTrackingFeatures.Cheeks), "custom starts from what was chosen");
        }

        [Test]
        public void AFaceWithoutItsOwnGrinGrinsWithItsSquints()
        {
            var face = Mesh(new[] { "MouthSmileLeft", "MouthUpperUpLeft", "CheekSquintLeft", "EyeSquintLeft" });
            var fx = new AnimatorController(); owned.Add(fx);
            var up = Tree("Mouth Upper Up Left Blend", "OSCm/Proxy/FT/v2/MouthUpperUpLeft", (0f, Clip(("MouthUpperUpLeft", 0f))), (1f, Clip(("MouthUpperUpLeft", 100f))));
            var smile = Tree("Mouth Smile Left Blend", "OSCm/Proxy/FT/v2/SmileSadLeft", (0f, Clip(("MouthSmileLeft", 0f))), (1f, Clip(("MouthSmileLeft", 100f))));
            var expressions = Direct("Expressions", (smile, "LipTrackingActive"), (up, "LipTrackingActive"));
            Layer(fx, "Face Tracking").AddState("Tracking").motion = Direct("Face Tracking", (expressions, "FT/DirectBlend"), (Tree("Smoothing", "OSCm/Proxy/FT/v2/JawOpen", (0f, Clip()), (1f, Clip())), "LipTrackingActive"));

            var tuning = FaceTrackingBuild.Tune(fx, "Body", face);

            Assert.AreEqual(1, tuning.Grins, "every face grins, not only the Rexouium's");
            var grin = (BlendTree)expressions.children.Select(c => c.motion).Single(m => m.name.Contains("Grin"));
            var grinning = (AnimationClip)((BlendTree)grin.children[1].motion).children[1].motion;
            Assert.AreEqual(100f, Value(grinning, "MouthSmileLeft"));
            Assert.AreEqual(50f, Value(grinning, "CheekSquintLeft"), .01f, "the cheeks lift");
            Assert.AreEqual(20f, Value(grinning, "EyeSquintLeft"), .01f, "and the lower lids");
        }

        // An iris that shrinks while the eyes open wide shows far too much eye white: tracking keeps the iris and eases the
        // wide eyes; a face whose tracking doesn't shrink the iris keeps its wide eyes.
        [Test]
        public void TrackingNeverStacksAShrinkingIrisOnWideEyes()
        {
            foreach (bool iris in new[] { true, false })
            {
                var shapes = iris ? new[] { "EyeIrisSmall", "EyeWideLeft" } : new[] { "Iris Shrink", "EyeWideLeft" };
                var face = Mesh(shapes);
                var fx = new AnimatorController(); owned.Add(fx);
                var wideOpen = Clip(("EyeWideLeft", 100f));
                var shrunk = Clip(iris ? ("EyeIrisSmall", 100f) : ("EyeConstrictLeft", 100f));
                var wide = Tree("Eye Wide Left Blend", "OSCm/Proxy/FT/v2/EyeWideLeft", (0f, Clip(("EyeWideLeft", 0f))), (1f, wideOpen));
                var pupil = Tree("Pupil Blend", "OSCm/Proxy/FT/v2/PupilDilation", (0f, shrunk), (1f, Clip()));
                Layer(fx, "Face Tracking").AddState("Tracking").motion = Direct("Face Tracking", (Direct("Eyes", (wide, "EyeTrackingActive"), (pupil, "EyeTrackingActive")), "FT/DirectBlend"));

                var tuning = FaceTrackingBuild.Tune(fx, "Body", face, expressive: false);

                if (iris)
                {
                    Assert.AreEqual(3, tuning.EyeWhite, "the iris curve and both wide-eye curves");
                    Assert.AreEqual(0f, Value(shrunk, "EyeIrisSmall"), "the iris keeps its size");
                    Assert.AreEqual(25f, Value(wideOpen, "EyeWideLeft"), .01f, "wide eyes open a quarter as far");
                }
                else
                {
                    Assert.AreEqual(0, tuning.EyeWhite, "only a shrinking iris stacks with wide eyes");
                    Assert.AreEqual(100f, Value(wideOpen, "EyeWideLeft"));
                }
            }
        }

        // The phone's frames play a moment late, between the two around that moment: every frame shows, evenly.
        [Test]
        public void PhoneFramesPlayBackBetweenTheFramesAroundTheMoment()
        {
            var frames = new FaceFrame[FaceTrackingPlayback.History];
            var times = new double[FaceTrackingPlayback.History];
            for (int i = 0; i < 3; i++)
            {
                frames[i] = new FaceFrame();
                frames[i][ArKit.JawOpen] = i * .5f;
                frames[i].Head = new Vector3(i * 10f, 0f, 0f);
                times[i] = 1.0 + i * .02;
            }
            var into = new FaceFrame();
            FaceTrackingPlayback.Sample(frames, times, 2, 3, 1.01, into);
            Assert.AreEqual(.25f, into[ArKit.JawOpen], 1e-4f, "halfway between the first two frames");
            Assert.AreEqual(5f, into.Head.x, 1e-4f);
            FaceTrackingPlayback.Sample(frames, times, 2, 3, 2.0, into);
            Assert.AreEqual(1f, into[ArKit.JawOpen], 1e-4f, "after the newest frame it holds");
            FaceTrackingPlayback.Sample(frames, times, 2, 3, .5, into);
            Assert.AreEqual(0f, into[ArKit.JawOpen], 1e-4f, "before the oldest it shows the oldest");
        }

        [Test]
        public void TheTongueDirectionsNeedTheTongue()
        {
            Assert.AreEqual(FaceTrackingFeatures.Mouth, FaceTrackingFeatureSet.Effective(FaceTrackingFeatures.Mouth | FaceTrackingFeatures.TongueDirections));
            Assert.AreEqual(FaceTrackingFeatures.Eyes, FaceTrackingFeatureSet.Effective(FaceTrackingFeatures.Eyes | FaceTrackingFeatures.Tongue | FaceTrackingFeatures.TongueDirections), "no mouth, no tongue at all");
        }

        [Test]
        public void TheTestPlaysTheBuiltLayersAndTheirParameterDrivers()
        {
            var avatar = new GameObject("Avatar"); owned.Add(avatar);
            avatar.AddComponent<Animator>();
            var descriptor = avatar.AddComponent<VRCAvatarDescriptor>();
            var body = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
            body.transform.SetParent(avatar.transform, false);
            body.sharedMesh = Mesh(new[] { "Smile" });
            var fx = new AnimatorController(); owned.Add(fx);
            fx.AddParameter("FT/v2/SmileSadLeft", AnimatorControllerParameterType.Float);
            fx.AddParameter("EyeTrackingActive", AnimatorControllerParameterType.Float);
            fx.AddParameter("FacialExpressionsDisabled", AnimatorControllerParameterType.Bool);
            // The template's state layer, renamed by VRCFury (its state machine keeps the template's name): tracking turns the
            // hand-gesture expressions off through a parameter driver.
            var state = new AnimatorStateMachine { name = "Tracking_State" };
            fx.AddLayer(new AnimatorControllerLayer { name = "[VF106] Tracking_State", stateMachine = state, defaultWeight = 0 });
            var idle = state.AddState("Idle"); state.defaultState = idle;
            var on = state.AddState("Tracking");
            var driver = on.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
            driver.parameters = new List<VRC_AvatarParameterDriver.Parameter> { new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Set, name = "FacialExpressionsDisabled", value = 1f } };
            var toOn = state.AddAnyStateTransition(on); toOn.AddCondition(AnimatorConditionMode.Greater, .992f, "EyeTrackingActive"); toOn.duration = 0f; toOn.canTransitionToSelf = false;
            // The face layer: the smile parameter drives the blendshape.
            var smile = Tree("Smile", "FT/v2/SmileSadLeft", (0f, Clip(("Smile", 0f))), (1f, Clip(("Smile", 100f))));
            Layer(fx, "Face").AddState("Face").motion = smile;

            using (var rig = new FaceTrackingTestRig(avatar, descriptor, null, fx))
            {
                rig.Evaluate(.02f);
                Assert.AreEqual(0f, rig.Get("FacialExpressionsDisabled"));
                rig.Set("EyeTrackingActive", 1f);
                rig.Set("FT/v2/SmileSadLeft", .5f);
                for (int i = 0; i < 4; i++) rig.Evaluate(.02f);
                Assert.AreEqual(1f, rig.Get("FacialExpressionsDisabled"), "the driver ran when its state was entered");
                Assert.AreEqual(50f, body.GetBlendShapeWeight(0), .5f, "the layers animate the copy outside Play Mode");
                Assert.AreEqual(1f, rig.Get("IsLocal"), "VRChat's built-in parameters, as the wearer");
            }
        }

        // The upload makes all its changes to VRCFury's FX copy in one ControllerEdits batch (the controller's layers show a
        // stand-in meanwhile): the result is the one the steps give one by one, and every layer gets its state machine back.
        [Test]
        public void TheBatchedBuildChangesTheControllerAsTheStepsDoOneByOne()
        {
            var (alone, aloneRoot) = SmallFx();
            var (batched, batchedRoot) = SmallFx();
            var machines = batched.layers.Select(l => l.stateMachine).ToList();
            var face = Mesh(Rexouium.Concat(new[] { "Grin_L", "Grin_R", "MouthNarrow", "EarsUp" }));

            var steps = FaceTrackingBuild.Finish(alone, FaceTrackingStandard.SRanipal, "Body", face, aloneRoot.transform);
            var tuned = FaceTrackingBuild.Tune(alone, "Body", face, true, FaceTrackingBuild.MouthSlowdown(FaceTrackingSmoothing.Balanced));
            string paced = FaceTrackingBuild.Pace(alone, FaceTrackingSmoothing.Balanced);
            var built = FaceTrackingBuild.Build(batched, FaceTrackingStandard.SRanipal, "Body", face, batchedRoot.transform, true, FaceTrackingSmoothing.Balanced);

            Assert.AreEqual(steps, (built.renamed, built.gated, built.quieted));
            Assert.AreEqual(tuned.ToString(), built.tuning.ToString());
            Assert.AreEqual(paced, built.paced);
            Assert.Greater(steps.renamed * steps.gated * steps.quieted * tuned.Grins * tuned.Slowed, 0, "every step changed something");
            CollectionAssert.AreEqual(machines, batched.layers.Select(l => l.stateMachine), "each layer has its state machine back");
            Assert.False(Resources.FindObjectsOfTypeAll<AnimatorStateMachine>().Any(m => m.name == "Orbiters edits"), "the stand-in is gone");
            Assert.AreEqual(ControllerText.Describe(alone), ControllerText.Describe(batched));
            foreach (var fx in new[] { alone, batched }) owned.AddRange(Reached(fx));
        }

        // A merged FX controller with something for every step: the template's layer (renamed shapes, the mouth's tuning, the
        // smoothing others see), the avatar's expressions, blinks, an eye prop on the Bool, and an ear gesture moving the jaw.
        private (AnimatorController, GameObject) SmallFx()
        {
            var avatar = new GameObject("Avatar"); owned.Add(avatar);
            var jaw = new GameObject("Jaw").transform; jaw.SetParent(new GameObject("Head").transform); jaw.parent.SetParent(avatar.transform);
            var fx = new AnimatorController { name = "FX" }; owned.Add(fx);
            fx.AddParameter("GestureLeft", AnimatorControllerParameterType.Int);
            fx.AddParameter("GestureRightWeight", AnimatorControllerParameterType.Float);
            fx.AddParameter(FaceTrackingBuild.LipTracking, AnimatorControllerParameterType.Float);
            fx.AddParameter(FaceTrackingBuild.EyeTracking, AnimatorControllerParameterType.Float);
            foreach (var (name, value) in new[] { ("OSCm/Remote/FloatScaler", 15f), ("OSCm/Remote/FloatMod", .05f) })
                fx.AddParameter(new AnimatorControllerParameter { name = name, type = AnimatorControllerParameterType.Float, defaultFloat = value });

            var up = Tree("Copied from FX/Mouth Upper Up Left Blend", "OSCm/Proxy/FT/v2/MouthUpperUpLeft", (0f, Clip(("LipTrack_LipCornerTopUp_L", 0f))), (1f, Clip(("LipTrack_LipCornerTopUp_L", 100f))));
            var smile = Tree("Copied from FX/Mouth Smile Left Blend", "OSCm/Proxy/FT/v2/SmileSadLeft", (0f, Clip(("Mouth_Smile_Left", 0f))), (1f, Clip(("Mouth_Smile_Left", 100f))));
            var sad = Tree("Mouth Sad Left Blend", "OSCm/Proxy/FT/v2/SmileSadLeft", (-1f, Clip(("LipTrack_LipFrownLeft", 100f))), (0f, Clip(("LipTrack_LipFrownLeft", 0f))));
            var expressions = Direct("Expressions", (smile, "LipTrackingActive"), (up, "LipTrackingActive"), (sad, "LipTrackingActive"),
                (Clip(("Jaw_Open", 100f), ("LipTrack_JawOpen", 30f)), "FT/v2/JawOpen"), (Clip(("LipTrack_Pout_Pucker", 100f), ("LipTrack_TongueExtend", 100f)), "OSCm/Proxy/FT/v2/LipPucker"),
                (Clip(("Blink_L", 100f)), "FT/v2/EyeLidLeft"), (Shaped("Mouth_Smile_Right"), "OSCm/Proxy/FT/v2/SmileSadRight"));
            var drivers = Direct("Drivers", (Tree("Smile Sad Left Driver", "OSCm/Smooth/FT/v2/SmileSadLeft", (-1f, Clip()), (1f, Clip())), "FT/DirectBlend"), (Clip(), "OSCm/Smooth/FT/v2/JawOpen"));
            var inputs = Direct("Inputs", (Tree("Smile Sad Left Input", "FT/v2/SmileSadLeft", (-1f, Clip()), (1f, Clip())), "FT/DirectBlend"), (Clip(), "FT/v2/JawOpen"));
            var cutoff = Tree("Smoothing Cutoff", "OSCm/FrameTime", (.04f, Clip()), (.041f, Clip()));
            Layer(fx, "Face Tracking").AddState("Tracking").motion = Direct("Face Tracking", (expressions, "FT/DirectBlend"),
                (Tree("Lip Tracking Smoothing", FaceTrackingBuild.LocalSmoothing, (0f, drivers), (1f, inputs)), "LipTrackingActive"), (cutoff, "FT/DirectBlend"));

            var hands = Layer(fx, "Expressions");
            var rest = hands.AddState("Rest"); rest.motion = Clip(("LipTrack_LipSmileLeft", 0f)); hands.defaultState = rest;
            var smiling = hands.AddState("Smile"); smiling.motion = Clip(("LipTrack_LipSmileLeft", 100f));
            // A state with a speed and its parameter, reached through a transition other transitions interrupt.
            smiling.speed = 1.5f; smiling.speedParameterActive = true; smiling.speedParameter = "GestureRightWeight"; smiling.writeDefaultValues = false;
            var toSmiling = rest.AddTransition(smiling); toSmiling.AddCondition(AnimatorConditionMode.Equals, 3, "GestureLeft");
            toSmiling.hasExitTime = true; toSmiling.exitTime = .7f; toSmiling.duration = .2f; toSmiling.offset = .1f;
            toSmiling.interruptionSource = TransitionInterruptionSource.Destination; toSmiling.orderedInterruption = false;
            hands.AddStateMachine("Hands").AddState("Fist").motion = Clip(("LipTrack_LipSmileLeft", 80f));

            var blink = Layer(fx, "Blink");
            // A masked layer.
            var mask = new AvatarMask { name = "Face only", transformCount = 1 }; owned.Add(mask);
            mask.SetTransformPath(0, "Body"); mask.SetTransformActive(0, true);
            var withMask = fx.layers; withMask[withMask.Length - 1].avatarMask = mask; fx.layers = withMask;
            var open = blink.AddState("Open"); open.motion = Clip(("Blink_L", 0f)); blink.defaultState = open;
            var closed = blink.AddState("Closed"); closed.motion = Clip(("Blink_L", 100f));
            open.AddTransition(closed).hasExitTime = true;
            closed.AddTransition(open).hasExitTime = true;

            var props = Layer(fx, "Eye props");
            var hidden = props.AddState("Hidden"); props.defaultState = hidden;
            var shown = props.AddState("Shown"); shown.motion = Clip();
            hidden.AddTransition(shown).AddCondition(AnimatorConditionMode.IfNot, 0, FaceTrackingBuild.EyeTracking);
            shown.AddTransition(hidden).AddCondition(AnimatorConditionMode.If, 0, FaceTrackingBuild.EyeTracking);

            var pull = Clip(("EarsUp", 100f), ("LipTrack_TongueExtend", 100f));
            AnimationUtility.SetEditorCurve(pull, EditorCurveBinding.FloatCurve("Head/Jaw", typeof(Transform), "m_LocalPosition.y"), AnimationCurve.Constant(0, 1, .1f));
            // A 2D tree: the quiet copy keeps its second parameter and its children's positions.
            var ears = Tree("Ears Tree", "GestureRightWeight", (0f, Clip(("EarsUp", 0f))), (1f, pull));
            ears.blendType = BlendTreeType.FreeformCartesian2D; ears.blendParameterY = "GestureRightWeight";
            var placed = ears.children; placed[0].position = new Vector2(-1, 0); placed[1].position = new Vector2(1, .5f); placed[1].timeScale = .5f; ears.children = placed;
            Layer(fx, "Ears").AddState("Pull").motion = ears;
            return (fx, avatar);
        }

        // A clip whose curve has tangents and wrap modes of its own: renamed, it keeps them.
        private AnimationClip Shaped(string shape)
        {
            var clip = new AnimationClip { name = "Shaped " + shape }; owned.Add(clip);
            var curve = new AnimationCurve(new Keyframe(0, 0, 2f, 3f), new Keyframe(1, 100, -1f, .5f) { weightedMode = WeightedMode.Both, inWeight = .2f, outWeight = .6f })
                { preWrapMode = WrapMode.Loop, postWrapMode = WrapMode.PingPong };
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape." + shape), curve);
            return clip;
        }

        // The objects the build made in a controller (trees, clips, transitions), to destroy them after the test.
        private static IEnumerable<Object> Reached(AnimatorController fx)
        {
            var reached = new HashSet<Object>();
            void Add(Motion motion)
            {
                if (motion == null || !reached.Add(motion)) return;
                if (motion is BlendTree tree) foreach (var child in tree.children) Add(child.motion);
            }
            void Machine(AnimatorStateMachine machine)
            {
                if (machine == null || !reached.Add(machine)) return;
                reached.UnionWith(machine.anyStateTransitions);
                foreach (var child in machine.states) { reached.UnionWith(child.state.transitions); Add(child.state.motion); }
                foreach (var sub in machine.stateMachines) Machine(sub.stateMachine);
            }
            foreach (var layer in fx.layers) Machine(layer.stateMachine);
            return reached;
        }

        private BlendTree Tree(string name, string parameter, params (float threshold, Motion motion)[] children)
        {
            var tree = new BlendTree { name = name, blendType = BlendTreeType.Simple1D, blendParameter = parameter, useAutomaticThresholds = false }; owned.Add(tree);
            tree.children = children.Select(c => new ChildMotion { motion = c.motion, threshold = c.threshold, timeScale = 1 }).ToArray();
            return tree;
        }

        private BlendTree Direct(string name, params (Motion motion, string weight)[] children)
        {
            var tree = new BlendTree { name = name, blendType = BlendTreeType.Direct }; owned.Add(tree);
            tree.children = children.Select(c => new ChildMotion { motion = c.motion, directBlendParameter = c.weight, timeScale = 1 }).ToArray();
            return tree;
        }

        private static float Value(string v2, UnifiedFace face) => Vrcft.Parameter(v2, out _)(face);

        private static float Value(AnimationClip clip, string shape) =>
            AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape." + shape)).Evaluate(0);

        private Mesh Mesh(IEnumerable<string> shapes)
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.up, Vector3.right }, triangles = new[] { 0, 1, 2 } };
            owned.Add(mesh);
            var delta = new Vector3[3];
            foreach (var shape in shapes) mesh.AddBlendShapeFrame(shape, 100, delta, null, null);
            return mesh;
        }

        private AnimationClip Clip(params (string shape, float value)[] curves)
        {
            var clip = new AnimationClip(); owned.Add(clip);
            foreach (var (shape, value) in curves)
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape." + shape), AnimationCurve.Constant(0, 1, value));
            return clip;
        }

        private static AnimatorStateMachine Layer(AnimatorController fx, string name)
        {
            var machine = new AnimatorStateMachine { name = name };
            fx.AddLayer(new AnimatorControllerLayer { name = name, stateMachine = machine, defaultWeight = 1 });
            return machine;
        }
    }
}
