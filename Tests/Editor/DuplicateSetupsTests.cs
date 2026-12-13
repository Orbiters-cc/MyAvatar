using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Orbiters.MyAvatar.Editor.FaceTracking;
using Orbiters.MyAvatar.Editor.Locomotion;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;

namespace Orbiters.MyAvatar.Editor.Tests
{
    /// <summary>
    /// GoGoLoco and face tracking already on an avatar another way than My Avatar's: each signal on its own (merged layers,
    /// expression parameters, menu controls, VRCFury / Modular Avatar parts), what must not count (My Avatar's own, a face
    /// that only has the blendshapes, Play Mode's generated controllers, EditorOnly objects), and what the frames show.
    /// Every fixture is made here: GoGoLoco's and the templates' names, never their files.
    /// </summary>
    public sealed class DuplicateSetupsTests
    {
        private string folder;
        private Scene scene;
        private readonly List<Object> owned = new List<Object>();

        // GoGoLoco 1.8.6's own names (its Base controller has 33 of them, its menu syncs 17).
        private static readonly string[] GoParameters =
        {
            "Go/Float", "Go/Stationary", "Go/Locomotion", "Go/Jump&Fall", "Go/Height", "Go/PoseRadial", "Go/StandIdle", "Go/CrouchIdle",
            "Go/ProneIdle", "Go/Swimming", "Go/PuppetX", "Go/PuppetY",
        };
        // The first VRCFaceTracking templates' SRanipal parameters, as a creator merged them into an avatar's controllers.
        private static readonly string[] LegacyFaceParameters =
        {
            "EyeTrackingActive", "LipTrackingActive", "EyesY", "LeftEyeX", "RightEyeX", "LeftEyeLidExpandedSqueeze", "RightEyeLidExpandedSqueeze",
            "JawOpenSuck", "SmileSadRight1", "SmileSadRight2", "SmileSadRight4", "SmileSadRightNegative", "TongueY1", "TongueYNegative",
        };
        // Adjerry91's Unified Expressions template.
        private static readonly string[] UnifiedFaceParameters =
            { "FT/v2/EyeLeftX", "FT/v2/EyeRightX", "FT/v2/EyeY", "FT/v2/JawOpen", "FT/v2/SmileSadLeft", "FT/v2/SmileSadRight", "FT/v2/TongueOut" };
        // A face able to do face tracking: Unified Expressions shapes.
        private static readonly string[] FaceShapes =
        {
            "EyeClosedLeft", "EyeClosedRight", "EyeLookUpLeft", "EyeLookUpRight", "EyeLookDownLeft", "EyeLookDownRight", "EyeLookInLeft", "EyeLookInRight",
            "EyeLookOutLeft", "EyeLookOutRight", "JawOpen", "MouthClosed", "MouthSmileLeft", "MouthSmileRight", "MouthFrownLeft", "MouthFrownRight",
            "TongueOut", "CheekPuffLeft", "CheekPuffRight", "BrowDownLeft", "BrowDownRight",
        };

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/__MyAvatarDuplicateSetups-" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            scene = EditorSceneManager.NewPreviewScene();
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.ClosePreviewScene(scene);
            foreach (var o in owned) if (o != null) Object.DestroyImmediate(o, true);
            owned.Clear();
            AssetDatabase.DeleteAsset(folder);
        }

        // ---- Signals ----------------------------------------------------------------------------------------------

        [Test]
        public void GoGoLocoLayersMergedIntoTheAvatarsOwnControllersAreFound()
        {
            var root = Avatar();
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.Base, Controller("Creator Base", GoParameters.Concat(new[] { "Go/Weight", "VRCEmote" })));
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.Action, Controller("Creator Action", GoParameters));
            var found = GoGoLoco.Inspect(root.transform).Foreign;
            CollectionAssert.AreEqual(new[] { "GoGoLoco layers in the Base and Action controllers" }, found.Signals);
            Assert.IsNull(found.Object, "nothing to select: it lives in the avatar's own controllers");
            Assert.IsNull(GoGoLoco.Inspect(root.transform).Existing, "not one of GoGoLoco's files: only a warning, adding stays possible");
        }

        [Test]
        public void GoParametersInTheExpressionParametersAreFound()
        {
            var root = Avatar();
            Descriptor(root).expressionParameters = Parameters("Creator Params", GoParameters.Concat(new[] { "VRCEmote", "Hat" }));
            CollectionAssert.AreEqual(new[] { "12 Go/ parameters in “Creator Params”" }, GoGoLoco.Inspect(root.transform).Foreign.Signals);
        }

        [Test]
        public void GoGoLocoControlsInTheMenuAreFound()
        {
            var root = Avatar();
            var sub = Menu("GoLoco", GoParameters.Take(3));
            var main = Menu("Creator Menu", new[] { "Hat" });
            main.controls.Add(new VRCExpressionsMenu.Control { name = "GoGo Loco", type = VRCExpressionsMenu.Control.ControlType.SubMenu, subMenu = sub });
            EditorUtility.SetDirty(main);
            Descriptor(root).expressionsMenu = main;
            CollectionAssert.AreEqual(new[] { "3 GoGoLoco controls in the menu “Creator Menu”" }, GoGoLoco.Inspect(root.transform).Foreign.Signals);
        }

        [Test]
        public void AModularAvatarPartMergingACopiedGoGoLocoControllerIsFound()
        {
            var root = Avatar();
            var part = MergeAnimator(root, "Locomotion (copied)", Controller("Copied GoLocoBase", GoParameters));
            var found = GoGoLoco.Inspect(root.transform).Foreign;
            CollectionAssert.AreEqual(new[] { "GoGoLoco on “Locomotion (copied)”" }, found.Signals);
            Assert.AreEqual(part, found.Object, "Select the other picks the part");
        }

        [Test]
        public void EverySignalIsSaidAtOnce()
        {
            var root = Avatar();
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.Sitting, Controller("Creator Sitting", GoParameters), special: true);
            Descriptor(root).expressionParameters = Parameters("Creator Params", GoParameters);
            Descriptor(root).expressionsMenu = Menu("Creator Menu", GoParameters.Take(4));
            var found = GoGoLoco.Inspect(root.transform).Foreign;
            Assert.AreEqual(3, found.Signals.Count);
            Assert.AreEqual("GoGoLoco layers in the Sitting controller, 12 Go/ parameters in “Creator Params” and 4 GoGoLoco controls in the menu “Creator Menu”", found.Summary);
            StringAssert.Contains("Adding it again from My Avatar may leave both broken.", DuplicateSetups.Warning(DuplicateSetups.GoGoLoco, found, installed: false));
        }

        [Test]
        public void GoGoLocosOwnPrefabBesideMyAvatarsIsFound()
        {
            if (!GoGoLoco.Installed) Assert.Ignore("GoGoLoco is not installed.");
            var root = Avatar();
            var ours = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(GoGoLoco.VrcFuryPrefab), root.transform);
            Assert.IsEmpty(GoGoLoco.Inspect(root.transform).Foreign.Signals, "My Avatar's own GoGoLoco is not another setup");
            var second = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(GoGoLoco.ModularAvatarPrefab), root.transform);
            second.name = "GoGoLoco from its window";
            var report = GoGoLoco.Inspect(root.transform);
            Assert.AreEqual(ours, report.Prefab);
            CollectionAssert.AreEqual(new[] { "GoGoLoco on “GoGoLoco from its window”" }, report.Foreign.Signals);
        }

        [Test]
        public void FaceTrackingParametersInTheExpressionParametersAreFound()
        {
            var root = Avatar();
            Descriptor(root).expressionParameters = Parameters("Creator Params", UnifiedFaceParameters.Concat(new[] { "Hat" }));
            var found = FaceTrackingDetection.Inspect(root.transform).Foreign;
            CollectionAssert.AreEqual(new[] { "7 face tracking parameters in “Creator Params”" }, found.Signals);
        }

        [Test]
        public void LegacyFaceTrackingLayersMergedIntoTheFxAndGestureControllersAreFound()
        {
            var root = Avatar();
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Controller("Creator FX", LegacyFaceParameters.Concat(new[] { "Hat" })));
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.Gesture, Controller("Creator Gesture", LegacyFaceParameters.Skip(2)));
            var report = FaceTrackingDetection.Inspect(root.transform);
            CollectionAssert.AreEqual(new[] { "face tracking layers in the Gesture and FX controllers" }, report.Foreign.Signals);
            Assert.IsNull(report.Existing, "the old names were not seen before: now a warning, adding stays possible");
        }

        [Test]
        public void FaceTrackingParametersAControllerOnlyDeclaresAreSaidAsParameters()
        {
            var root = Avatar();
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Controller("Creator FX", UnifiedFaceParameters, layerReads: false));
            CollectionAssert.AreEqual(new[] { "face tracking parameters in the FX controller" }, FaceTrackingDetection.Inspect(root.transform).Foreign.Signals);
        }

        [Test]
        public void FaceTrackingControlsInTheMenuAreFound()
        {
            var root = Avatar();
            Descriptor(root).expressionsMenu = Menu("Creator Menu", new[] { "EyeTrackingActive", "LipTrackingActive", "Hat" });
            CollectionAssert.AreEqual(new[] { "2 face tracking controls in the menu “Creator Menu”" }, FaceTrackingDetection.Inspect(root.transform).Foreign.Signals);
        }

        [Test]
        public void ACreatorShippedFaceTrackingPrefabIsFound()
        {
            var root = Avatar();
            MergeAnimator(root, "Rex Face Tracking", Controller("Rex FT FX", LegacyFaceParameters));
            CollectionAssert.AreEqual(new[] { "face tracking on “Rex Face Tracking”" }, FaceTrackingDetection.Inspect(root.transform).Foreign.Signals);
        }

        [TestCase("FT/v2/JawOpen", true)]
        [TestCase("v2/EyeLidLeft", true)]
        [TestCase("OSCm/Proxy/FT/v2/JawOpen", true)]
        [TestCase("LipTrackingActive", true)]
        [TestCase("LeftEyeLidExpandedSqueeze", true)]
        [TestCase("SmileSadRightNegative", true)]
        [TestCase("MouthUpperUpRightPuffRight", true)]
        [TestCase("TongueSteps4", true)]
        [TestCase("Go/Stationary", false)]
        [TestCase("VRCEmote", false)]
        [TestCase("Hat", false)]
        [TestCase("FT/Hat", false)]
        [TestCase("FT/JawOpen", true)]
        [TestCase("FT/EyeTrackingActive", true)]
        [TestCase("EyeSlit", false)]
        [TestCase("Mouth", false)]
        [TestCase("", false)]
        public void FaceTrackingParametersAreKnownByTheirNames(string name, bool expected) =>
            Assert.AreEqual(expected, DuplicateSetups.IsFaceTrackingParameter(name));

        // ---- What must not count ----------------------------------------------------------------------------------

        [Test]
        public void ACleanAvatarHasNoOtherSetup()
        {
            var root = Avatar();
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Controller("Creator FX", new[] { "Hat", "Glasses", "EyeSlit" }));
            Descriptor(root).expressionParameters = Parameters("Creator Params", new[] { "Hat", "Glasses", "VRCEmote" });
            Assert.IsEmpty(GoGoLoco.Inspect(root.transform).Foreign.Signals);
            Assert.IsEmpty(FaceTrackingDetection.Inspect(root.transform).Foreign.Signals);
        }

        [Test]
        public void AFaceWithTheBlendshapesButNoSetupIsNotFaceTracking()
        {
            var root = Avatar();
            var report = FaceTrackingDetection.Inspect(root.transform);
            Assert.Greater(report.NativeMappedKeys, 0, "the face can do face tracking");
            Assert.IsEmpty(report.Foreign.Signals);
            // A creator's FX animating those shapes from gestures, with a couple of words in common.
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Controller("Creator FX", new[] { "GestureLeft", "JawOpen", "TongueOut", "Hat" }));
            Assert.IsEmpty(FaceTrackingDetection.Inspect(root.transform).Foreign.Signals, "three common words are not a face tracking setup");
        }

        [Test]
        public void AFewGoParametersOfTheAvatarsOwnFxAreNotGoGoLoco()
        {
            // Ultirex's FX reads two of GoGoLoco's parameters to hide things while flying.
            var root = Avatar();
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Controller("Creator FX", new[] { "Go/Float", "Go/Stationary", "Hat" }));
            Descriptor(root).expressionParameters = Parameters("Creator Params", new[] { "Go/Float", "Hat" });
            Assert.IsEmpty(GoGoLoco.Inspect(root.transform).Foreign.Signals);
        }

        [Test]
        public void MyAvatarsOwnFaceTrackingIsNotAnotherSetup()
        {
            var root = Avatar();
            var ours = Ours(root);
            MergeAnimator(ours.gameObject, "Template", Controller("Template FX", UnifiedFaceParameters));
            var report = FaceTrackingDetection.Inspect(root.transform);
            Assert.AreEqual(ours, report.Ours);
            Assert.IsEmpty(report.Foreign.Signals, "everything under My Avatar's face tracking is its own");
#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
            Descriptor(root).enableFaceTracking = true;
            Assert.IsEmpty(FaceTrackingDetection.Inspect(root.transform).Foreign.Signals, "native face tracking on the descriptor is My Avatar's own once it is on");
#endif
            Descriptor(root).expressionParameters = Parameters("Creator Params", UnifiedFaceParameters);
            CollectionAssert.AreEqual(new[] { "7 face tracking parameters in “Creator Params”" }, FaceTrackingDetection.Inspect(root.transform).Foreign.Signals,
                "the avatar's own parameters beside it are another setup: the situation of two setups at once");
        }

        [Test]
        public void ControllersGeneratedInPlayModeAreNotASetup()
        {
            // VRCFury and Modular Avatar merge every setup into new controllers in Play Mode: those are not saved in the project.
            var root = Avatar();
            var generated = new AnimatorController { name = "FX (generated)" }; owned.Add(generated);
            generated.AddLayer("Base Layer");
            foreach (var name in GoParameters.Concat(UnifiedFaceParameters)) generated.AddParameter(name, AnimatorControllerParameterType.Float);
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, generated);
            var parameters = ScriptableObject.CreateInstance<VRCExpressionParameters>(); owned.Add(parameters);
            parameters.parameters = GoParameters.Select(n => new VRCExpressionParameters.Parameter { name = n, valueType = VRCExpressionParameters.ValueType.Float }).ToArray();
            Descriptor(root).expressionParameters = parameters;
            Assert.True(DuplicateSetups.Generated(generated));
            Assert.IsEmpty(GoGoLoco.Inspect(root.transform).Foreign.Signals);
            Assert.IsEmpty(FaceTrackingDetection.Inspect(root.transform).Foreign.Signals);
        }

        [Test]
        public void EditorOnlyPartsAreNotUploadedSoTheyDontCount()
        {
            var root = Avatar();
            var part = MergeAnimator(root, "Old GoGoLoco", Controller("Copied GoLocoBase", GoParameters));
            part.tag = "EditorOnly";
            Assert.IsEmpty(GoGoLoco.Inspect(root.transform).Foreign.Signals);
        }

        [Test]
        public void TheKeyMovesWhenWhatIsReadChanges()
        {
            var root = Avatar();
            long before = DuplicateSetups.Key(root.transform);
            Assert.AreEqual(before, DuplicateSetups.Key(root.transform), "nothing changed");
            var controller = Controller("Creator FX", new[] { "Hat" });
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, controller);
            long assigned = DuplicateSetups.Key(root.transform);
            Assert.AreNotEqual(before, assigned, "a controller assigned");
            controller.AddParameter("Go/Stationary", AnimatorControllerParameterType.Bool);
            EditorUtility.SetDirty(controller);
            Assert.AreNotEqual(assigned, DuplicateSetups.Key(root.transform), "a controller edited");
        }

        [Test]
        public void ACreatorsFtFolderIsNotFaceTracking()
        {
            // "FT/" is also a creator's own folder for outfit toggles: one such parameter, read by no layer, is no setup.
            var root = Avatar();
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Controller("Creator FX", new[] { "FT/Hat", "FT/Glasses", "FT/Shoes", "FT/Coat" }));
            Descriptor(root).expressionParameters = Parameters("Creator Params", new[] { "FT/Hat", "FT/Glasses", "FT/Shoes", "FT/Coat" });
            Assert.IsEmpty(FaceTrackingDetection.Inspect(root.transform).Foreign.Signals);
        }

        [Test]
        public void TheKeyMovesWhenASubmenuChanges()
        {
            var root = Avatar();
            var sub = Menu("Creator Sub", new[] { "Hat" });
            var menu = Menu("Creator Menu", new string[0]);
            menu.controls.Add(new VRCExpressionsMenu.Control { name = "More", type = VRCExpressionsMenu.Control.ControlType.SubMenu, subMenu = sub });
            Descriptor(root).expressionsMenu = menu;
            long before = DuplicateSetups.Key(root.transform);
            sub.controls.Add(new VRCExpressionsMenu.Control { name = "Jaw", type = VRCExpressionsMenu.Control.ControlType.Toggle, parameter = new VRCExpressionsMenu.Control.Parameter { name = "FT/v2/JawOpen" } });
            EditorUtility.SetDirty(sub);
            Assert.AreNotEqual(before, DuplicateSetups.Key(root.transform), "a submenu edited");
        }

        // ---- The frames -------------------------------------------------------------------------------------------

        [Test]
        public void TheGoGoLocoFrameWarnsBeforeAddingAndStillLetsYouAdd()
        {
            var root = Avatar();
            var clean = new GoGoLocoSection(root.GetComponent<MyAvatar>());
            Assert.IsNull(clean.Q(className: "ft-banner--duplicate"), "no warning on a clean avatar");
            Assert.AreEqual("READY FOR GOGOLOCO", Eyebrow(clean));
            Assert.NotNull(Button(clean, "Add"));

            Descriptor(root).expressionParameters = Parameters("Creator Params", GoParameters);
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.Action, Controller("Creator Action", GoParameters));
            var section = new GoGoLocoSection(root.GetComponent<MyAvatar>());
            var banner = section.Q(className: "ft-banner--duplicate");
            Assert.NotNull(banner);
            Assert.False(banner.ClassListContains("ft-banner--strong"), "calm before adding");
            Assert.AreEqual("GoGoLoco seems to be already set up on this avatar: GoGoLoco layers in the Action controller and 12 Go/ parameters in “Creator Params”. " +
                            "Adding it again from My Avatar may leave both broken.", banner.Q<Label>().text);
            Assert.AreEqual("GOGOLOCO SEEMS ALREADY SET UP", Eyebrow(section));
            var add = Button(section, "Add anyway");
            Assert.NotNull(add, "it does not block");
            Assert.True(add.enabledSelf);
        }

        [Test]
        public void TheGoGoLocoFrameWarnsStronglyWhenMyAvatarsIsOnBesideAnother()
        {
            if (!GoGoLoco.Installed) Assert.Ignore("GoGoLoco is not installed.");
            var root = Avatar();
            PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(GoGoLoco.VrcFuryPrefab), root.transform);
            var alone = new GoGoLocoSection(root.GetComponent<MyAvatar>());
            Assert.IsNull(alone.Q(className: "ft-banner--duplicate"), "My Avatar's own GoGoLoco alone: installed, no warning");
            Assert.AreEqual("GOGOLOCO ON", Eyebrow(alone));

            Descriptor(root).expressionParameters = Parameters("Creator Params", GoParameters);
            var section = new GoGoLocoSection(root.GetComponent<MyAvatar>());
            var banner = section.Q(className: "ft-banner--duplicate");
            Assert.NotNull(banner);
            Assert.True(banner.ClassListContains("ft-banner--strong"));
            StringAssert.StartsWith("This avatar also has GoGoLoco set up another way: 12 Go/ parameters in “Creator Params”.", banner.Q<Label>().text);
            Assert.AreEqual("GOGOLOCO SET UP TWICE", Eyebrow(section));
        }

        [Test]
        public void TheFaceTrackingFrameWarnsBeforeAddingAndStillLetsYouAdd()
        {
            var root = Avatar();
            var clean = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            Assert.AreEqual(DisplayStyle.Flex, clean.style.display.value, "the face is offered face tracking");
            Assert.IsNull(clean.Q(className: "ft-banner--duplicate"));

            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Controller("Creator FX", LegacyFaceParameters));
            var section = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            var banner = section.Q(className: "ft-banner--duplicate");
            Assert.NotNull(banner);
            Assert.False(banner.ClassListContains("ft-banner--strong"));
            Assert.AreEqual("Face tracking seems to be already set up on this avatar: face tracking layers in the FX controller. Adding it again from My Avatar may leave both broken.",
                banner.Q<Label>().text);
            Assert.AreEqual("FACE TRACKING SEEMS ALREADY SET UP", Eyebrow(section));
            var add = section.Query<Button>().ToList().FirstOrDefault(b => b.text == "Add native anyway" || b.text == "Update SDK & add native");
            Assert.NotNull(add, "it does not block");
        }

        [Test]
        public void TheFaceTrackingFrameWarnsStronglyWhenMyAvatarsIsOnBesideAnother()
        {
            var root = Avatar();
            Ours(root, FaceTrackingMode.Native);
            var alone = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            Assert.IsNull(alone.Q(className: "ft-banner--duplicate"), "My Avatar's own alone: no warning");

            Descriptor(root).expressionParameters = Parameters("Creator Params", UnifiedFaceParameters);
            var section = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            var banner = section.Q(className: "ft-banner--duplicate");
            Assert.NotNull(banner);
            Assert.True(banner.ClassListContains("ft-banner--strong"));
            StringAssert.StartsWith("This avatar also has face tracking set up another way: 7 face tracking parameters in “Creator Params”.", banner.Q<Label>().text);
            Assert.AreEqual("FACE TRACKING SET UP TWICE", Eyebrow(section));
        }

        // ---- Fixtures ---------------------------------------------------------------------------------------------

        // A humanoid avatar with a descriptor (every playable layer default), a face with face tracking shapes and My Avatar.
        private GameObject Avatar()
        {
            var root = new GameObject("Avatar");
            SceneManager.MoveGameObjectToScene(root, scene);
            var human = new Dictionary<string, Transform>();
            void Add(string name, string parent, Vector3 position)
            {
                var bone = new GameObject(name).transform;
                bone.SetParent(parent == null ? root.transform : human[parent], false);
                bone.localPosition = position;
                human[name] = bone;
            }
            Add("Hips", null, new Vector3(0, 1, 0)); Add("Spine", "Hips", new Vector3(0, .1f, 0)); Add("Chest", "Spine", new Vector3(0, .15f, 0));
            Add("Neck", "Chest", new Vector3(0, .24f, 0)); Add("Head", "Neck", new Vector3(0, .08f, 0));
            foreach (var side in new[] { "L", "R" })
            {
                float x = side == "L" ? -1 : 1;
                Add("UpperArm" + side, "Chest", new Vector3(.15f * x, .15f, 0)); Add("LowerArm" + side, "UpperArm" + side, new Vector3(.25f * x, 0, 0));
                Add("Hand" + side, "LowerArm" + side, new Vector3(.25f * x, 0, 0));
                Add("UpperLeg" + side, "Hips", new Vector3(.1f * x, -.05f, 0)); Add("LowerLeg" + side, "UpperLeg" + side, new Vector3(0, -.45f, 0));
                Add("Foot" + side, "LowerLeg" + side, new Vector3(0, -.45f, 0));
            }
            var map = new Dictionary<string, string>
            {
                ["Hips"] = "Hips", ["Spine"] = "Spine", ["Chest"] = "Chest", ["Neck"] = "Neck", ["Head"] = "Head",
                ["LeftUpperArm"] = "UpperArmL", ["LeftLowerArm"] = "LowerArmL", ["LeftHand"] = "HandL",
                ["RightUpperArm"] = "UpperArmR", ["RightLowerArm"] = "LowerArmR", ["RightHand"] = "HandR",
                ["LeftUpperLeg"] = "UpperLegL", ["LeftLowerLeg"] = "LowerLegL", ["LeftFoot"] = "FootL",
                ["RightUpperLeg"] = "UpperLegR", ["RightLowerLeg"] = "LowerLegR", ["RightFoot"] = "FootR",
            };
            var description = new HumanDescription
            {
                human = map.Select(pair => new HumanBone { humanName = pair.Key, boneName = pair.Value, limit = new HumanLimit { useDefaultValues = true } }).ToArray(),
                skeleton = root.GetComponentsInChildren<Transform>(true).Select(t => new SkeletonBone { name = t.name, position = t.localPosition, rotation = t.localRotation, scale = t.localScale }).ToArray(),
                upperArmTwist = .5f, lowerArmTwist = .5f, upperLegTwist = .5f, lowerLegTwist = .5f, armStretch = .05f, legStretch = .05f,
            };
            var avatar = AvatarBuilder.BuildHumanAvatar(root, description); owned.Add(avatar);
            root.AddComponent<Animator>().avatar = avatar;

            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.up, Vector3.right }, triangles = new[] { 0, 1, 2 } }; owned.Add(mesh);
            foreach (var shape in FaceShapes) mesh.AddBlendShapeFrame(shape, 100, new Vector3[3], null, null);
            var body = new GameObject("Body"); body.transform.SetParent(root.transform, false);
            body.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;

            var descriptor = root.AddComponent<VRCAvatarDescriptor>();
            descriptor.customizeAnimationLayers = true;
            descriptor.customExpressions = true;
            descriptor.baseAnimationLayers = new[]
            {
                VRCAvatarDescriptor.AnimLayerType.Base, VRCAvatarDescriptor.AnimLayerType.Additive, VRCAvatarDescriptor.AnimLayerType.Gesture,
                VRCAvatarDescriptor.AnimLayerType.Action, VRCAvatarDescriptor.AnimLayerType.FX,
            }.Select(t => new VRCAvatarDescriptor.CustomAnimLayer { type = t, isDefault = true }).ToArray();
            descriptor.specialAnimationLayers = new[] { VRCAvatarDescriptor.AnimLayerType.Sitting, VRCAvatarDescriptor.AnimLayerType.TPose, VRCAvatarDescriptor.AnimLayerType.IKPose }
                .Select(t => new VRCAvatarDescriptor.CustomAnimLayer { type = t, isDefault = true }).ToArray();
            root.AddComponent<MyAvatar>();
            return root;
        }

        private static VRCAvatarDescriptor Descriptor(GameObject root) => root.GetComponent<VRCAvatarDescriptor>();

        private static void SetLayer(GameObject root, VRCAvatarDescriptor.AnimLayerType type, RuntimeAnimatorController controller, bool special = false)
        {
            var descriptor = Descriptor(root);
            var layers = special ? descriptor.specialAnimationLayers : descriptor.baseAnimationLayers;
            int index = Array.FindIndex(layers, l => l.type == type);
            layers[index].isDefault = false;
            layers[index].animatorController = controller;
        }

        // A controller saved in the test folder, with a layer whose transitions read each of its parameters (or none).
        private AnimatorController Controller(string name, IEnumerable<string> parameters, bool layerReads = true)
        {
            var controller = AnimatorController.CreateAnimatorControllerAtPath(folder + "/" + name + ".controller");
            var machine = controller.layers[0].stateMachine;
            var idle = machine.AddState("Idle");
            foreach (var parameter in parameters.Distinct())
            {
                controller.AddParameter(parameter, AnimatorControllerParameterType.Float);
                if (!layerReads) continue;
                var state = machine.AddState(parameter.Replace('/', '_'));
                state.AddTransition(idle).AddCondition(AnimatorConditionMode.Greater, .5f, parameter);
            }
            EditorUtility.SetDirty(controller);
            return controller;
        }

        private VRCExpressionParameters Parameters(string name, IEnumerable<string> names)
        {
            var asset = ScriptableObject.CreateInstance<VRCExpressionParameters>();
            asset.parameters = names.Select(n => new VRCExpressionParameters.Parameter { name = n, valueType = VRCExpressionParameters.ValueType.Bool, networkSynced = true }).ToArray();
            AssetDatabase.CreateAsset(asset, folder + "/" + name + ".asset");
            return asset;
        }

        private VRCExpressionsMenu Menu(string name, IEnumerable<string> parameters)
        {
            var menu = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            menu.controls = parameters.Select(p => new VRCExpressionsMenu.Control
            {
                name = p, type = VRCExpressionsMenu.Control.ControlType.Toggle, parameter = new VRCExpressionsMenu.Control.Parameter { name = p },
            }).ToList();
            AssetDatabase.CreateAsset(menu, folder + "/" + name + ".asset");
            return menu;
        }

        // A Modular Avatar Merge Animator part, as a creator's prefab or a template copy ships it.
        private static GameObject MergeAnimator(GameObject parent, string name, AnimatorController controller)
        {
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("nadena.dev.modular_avatar.core.ModularAvatarMergeAnimator")).FirstOrDefault(t => t != null);
            if (type == null) Assert.Ignore("Modular Avatar is not installed.");
            var part = new GameObject(name);
            part.transform.SetParent(parent.transform, false);
            var component = part.AddComponent(type);
            using (var serialized = new SerializedObject(component))
            {
                serialized.FindProperty("animator").objectReferenceValue = controller;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            return part;
        }

        private static MyAvatarFaceTracking Ours(GameObject root, FaceTrackingMode mode = FaceTrackingMode.Legacy)
        {
            var holder = new GameObject("Face Tracking (My Avatar)");
            holder.transform.SetParent(root.transform, false);
            var marker = holder.AddComponent<MyAvatarFaceTracking>();
            marker.mode = mode;
            marker.face = root.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
            marker.standard = FaceTrackingStandard.All.First().Id;
            return marker;
        }

        private static string Eyebrow(VisualElement section) => section.Q<Label>(className: "ft-hero__eyebrow")?.text;

        private static Button Button(VisualElement section, string text) => section.Query<Button>().ToList().FirstOrDefault(b => b.text == text);
    }
}
