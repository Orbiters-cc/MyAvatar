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
using Orbiters.Toolkit.Editor.VRChat;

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
        public void TheAvatarsOwnParametersReadByItsControllersAreASetup()
        {
            var root = Avatar();
            Descriptor(root).expressionParameters = Parameters("Creator Params", UnifiedFaceParameters.Concat(new[] { "Hat" }));
            Assert.IsFalse(FaceTrackingDetection.Inspect(root.transform).Foreign.Found, "declared, read by no controller of the avatar");
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Driving("Creator FX", UnifiedFaceParameters));
            var report = FaceTrackingDetection.Inspect(root.transform);
            CollectionAssert.AreEqual(new[] { "7 tracked values in “Creator Params” read by “Creator FX”" }, report.Foreign.Signals);
            Assert.IsNull(report.Foreign.Object, "nothing to select: the avatar brings it itself");
            Assert.AreEqual("VRCFaceTracking parameters in “Creator Params”", report.Existing);
            Assert.IsTrue(report.ExistingIsLegacy);
        }

        [Test]
        public void SranipalNamesDeclaredAndReadByTheAvatarsControllersAreASetup()
        {
            var root = Avatar();
            Descriptor(root).expressionParameters = Parameters("Creator Params", LegacyFaceParameters);
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Driving("Creator FX", LegacyFaceParameters.Concat(new[] { "Hat" })));
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.Gesture, Driving("Creator Gesture", LegacyFaceParameters.Skip(2)));
            CollectionAssert.AreEqual(new[] { "8 tracked values in “Creator Params” read by “Creator Gesture” and “Creator FX” controllers" },
                FaceTrackingDetection.Inspect(root.transform).Foreign.Signals);
        }

        // Point 5: a controller that declares or reads face tracking parameters (Rexouium's cheek, ear and tail controllers,
        // MCB's logic turning facial expressions off) brings no face tracking: only one that drives face shapes from them does.
        [Test]
        public void AControllerThatOnlyDeclaresOrReadsFaceTrackingIsNotASetup()
        {
            var root = Avatar();
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Controller("Creator FX", UnifiedFaceParameters, layerReads: false));
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.Gesture, Controller("Creator Gesture", LegacyFaceParameters));
            var report = FaceTrackingDetection.Inspect(root.transform);
            CollectionAssert.IsEmpty(report.Foreign.Signals);
            Assert.IsNull(report.Existing);
        }

        [Test]
        public void FaceTrackingControlsInTheMenuBringNothing()
        {
            var root = Avatar();
            Descriptor(root).expressionsMenu = Menu("Creator Menu", new[] { "EyeTrackingActive", "LipTrackingActive", "FT/v2/JawOpen", "Hat" });
            CollectionAssert.IsEmpty(FaceTrackingDetection.Inspect(root.transform).Foreign.Signals, "a menu only shows what something else brings");
        }

        [Test]
        public void ACreatorShippedFaceTrackingPrefabIsFound()
        {
            var root = Avatar();
            var part = MergeAnimator(root, "Rex Face Tracking", Driving("Rex FT FX", LegacyFaceParameters));
            Assert.IsEmpty(FaceTrackingDetection.Inspect(root.transform).Foreign.Signals, "merged, its values declared by nothing");
            MaParameters(part, LegacyFaceParameters);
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
            Bringing(ours.gameObject, "Template", UnifiedFaceParameters, Driving("Template FX", UnifiedFaceParameters));
            var report = FaceTrackingDetection.Inspect(root.transform);
            Assert.AreEqual(ours, report.Ours);
            Assert.IsEmpty(report.Foreign.Signals, "everything under My Avatar's face tracking is its own");
#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
            Descriptor(root).enableFaceTracking = true;
            Assert.IsEmpty(FaceTrackingDetection.Inspect(root.transform).Foreign.Signals, "native face tracking on the descriptor is My Avatar's own once it is on");
#endif
            Descriptor(root).expressionParameters = Parameters("Creator Params", UnifiedFaceParameters);
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Driving("Creator FX", UnifiedFaceParameters));
            CollectionAssert.AreEqual(new[] { "7 tracked values in “Creator Params” read by “Creator FX”" }, FaceTrackingDetection.Inspect(root.transform).Foreign.Signals,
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

        // Another setup that fits the face: the frame says what it is and offers the switch to native.
        [Test]
        public void TheFaceTrackingFrameShowsAnotherSetupAndOffersTheSwitch()
        {
            var root = Avatar();
            var clean = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            Assert.AreEqual(DisplayStyle.Flex, clean.style.display.value, "the face is offered face tracking");
            Assert.IsNull(clean.Q(className: "ft-banner--duplicate"));

            Descriptor(root).expressionParameters = Parameters("Creator Params", LegacyFaceParameters);
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Driving("Creator FX", LegacyFaceParameters));
            var section = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            Assert.AreEqual("FACE TRACKING", Eyebrow(section));
            Assert.That(section.Query<Label>().ToList().Select(l => l.text), Has.Some.StartsWith("Set up by VRCFaceTracking parameters in “Creator Params”."));
            Assert.NotNull(Button(section, "Switch to VRChat face tracking"));
        }

        // Point 4: "Replace with face tracking for this body" leaves the old setup in the scene, out of uploads, and adds
        // native in one Undo step; Remove brings the old one back as it was.
        [Test]
        public void ReplaceLeavesTheOldSetupOutAndRemoveBringsItBack()
        {
            if (!FaceTrackingNative.PawlygonInstalled || !FaceTrackingNative.SdkSupported) Assert.Ignore("Pawlygon VRC Facetracking is not installed.");
            var root = Avatar();
            var old = Bringing(root, "Old face tracking", UnifiedFaceParameters, Driving("Old FT", UnifiedFaceParameters));
            Assert.IsNotNull(FaceTrackingReplace.AlsoCarried(root, root.transform), "the avatar itself can't be left out");

            Undo.IncrementCurrentGroup();
            Assert.IsNull(FaceTrackingReplace.Replace(root.transform, new[] { old }));
            Assert.AreEqual("EditorOnly", old.tag);
            Assert.IsNotNull(old.GetComponent<MyAvatarLeftOut>());
            var marker = root.GetComponentInChildren<MyAvatarFaceTracking>(true);
            Assert.IsNotNull(marker);
            Assert.AreEqual(FaceTrackingMode.Native, marker.mode);
            CollectionAssert.AreEqual(new[] { old }, FaceTrackingReplace.LeftOut(root.transform));

            Undo.PerformUndo();
            Assert.AreEqual("Untagged", old.tag, "one Undo step takes the whole replace back");
            Assert.IsNull(old.GetComponent<MyAvatarLeftOut>());
            Assert.IsNull(root.GetComponentInChildren<MyAvatarFaceTracking>(true));

            Undo.PerformRedo();
            marker = root.GetComponentInChildren<MyAvatarFaceTracking>(true);
            Assert.IsNotNull(marker);
            FaceTrackingSetup.Remove(marker);
            Assert.AreEqual("Untagged", old.tag, "Remove brings the old one back");
            Assert.IsNull(old.GetComponent<MyAvatarLeftOut>());
        }

        // An avatar with no face tracking left (MCB took an older release's out with the rest of its setup and offers to set
        // it up): the same call adds native for this body, once; asked again, nothing changes.
        [Test]
        public void ReplaceWithoutAskingSetsUpNativeWhereNoFaceTrackingIs()
        {
            if (!FaceTrackingNative.PawlygonInstalled || !FaceTrackingNative.SdkSupported) Assert.Ignore("Pawlygon VRC Facetracking is not installed.");
            var root = Avatar();
            Assert.IsEmpty(Orbiters.Toolkit.Editor.VRChat.FaceTrackingSetups.Find(root.transform));
            Undo.IncrementCurrentGroup();
            Assert.IsNull(FaceTrackingReplace.ReplaceWithoutAsking(root.transform, out var old));
            CollectionAssert.IsEmpty(old, "nothing to leave out");
            var marker = root.GetComponentInChildren<MyAvatarFaceTracking>(true);
            Assert.IsNotNull(marker);
            Assert.AreEqual(FaceTrackingMode.Native, marker.mode);
            Assert.IsTrue(FaceTrackingDetection.Inspect(root.transform).IsNative);
            Assert.AreEqual("This avatar's face tracking already fits its body.", FaceTrackingReplace.ReplaceWithoutAsking(root.transform, out _));
            Assert.AreEqual(1, root.GetComponentsInChildren<MyAvatarFaceTracking>(true).Length);
        }

        [Test]
        public void TheFaceTrackingFrameWarnsStronglyWhenMyAvatarsIsOnBesideAnother()
        {
            var root = Avatar();
            Ours(root, FaceTrackingMode.Native);
            var alone = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            Assert.IsNull(alone.Q(className: "ft-banner--duplicate"), "My Avatar's own alone: no warning");

            Descriptor(root).expressionParameters = Parameters("Creator Params", UnifiedFaceParameters);
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Driving("Creator FX", UnifiedFaceParameters));
            var section = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            var banner = section.Q(className: "ft-banner--duplicate");
            Assert.NotNull(banner);
            Assert.True(banner.ClassListContains("ft-banner--strong"));
            StringAssert.StartsWith("This avatar also has face tracking set up another way: 7 tracked values in “Creator Params” read by “Creator FX”.", banner.Q<Label>().text);
            Assert.AreEqual("FACE TRACKING SET UP TWICE", Eyebrow(section));
        }

        // ---- What can be left out (the old setup's object) ------------------------------------------------------------

        // Leaving the old setup out tags its whole object EditorOnly: a Toggle, a hat under it, an Animator of something else
        // or another controller in its Full Controller would leave uploads with it. Each refuses, saying what else it carries;
        // the setup's own debug display (animated by it) goes with it.
        [Test]
        public void AnOldSetupCarryingAnythingElseIsNeverLeftOut()
        {
            if (!Orbiters.Toolkit.Editor.VRChat.VrcFury.Installed) Assert.Ignore("VRCFury is not installed.");
            var api = Orbiters.Toolkit.Editor.VRChat.VrcFury.Find("com.vrcfury.api.FuryComponents");
            var root = Avatar();
            var old = new GameObject("Old face tracking"); old.transform.SetParent(root.transform, false);
            var debug = new GameObject("Debug display"); debug.transform.SetParent(old.transform, false);
            var screen = new GameObject("Screen"); screen.transform.SetParent(debug.transform, false);
            screen.AddComponent<SkinnedMeshRenderer>();
            var tracking = Driving("Old FT", UnifiedFaceParameters);
            var display = Driving("Old FT debug", UnifiedFaceParameters.Take(2), new[] { "Mouth", "Eyes" }, "Debug display/Screen");
            var full = api.GetMethod("CreateFullController").Invoke(null, new object[] { old });
            full.GetType().GetMethod("AddController").Invoke(full, new object[] { tracking, VRCAvatarDescriptor.AnimLayerType.FX });
            full.GetType().GetMethod("AddController").Invoke(full, new object[] { display, VRCAvatarDescriptor.AnimLayerType.FX });
            full.GetType().GetMethod("AddParams").Invoke(full, new object[] { Parameters("Old FT Params", UnifiedFaceParameters) });
            full.GetType().GetMethod("AddGlobalParam").Invoke(full, new object[] { "*" });
            Assert.IsNull(FaceTrackingReplace.AlsoCarried(old, root.transform), "the setup and its debug display alone can be left out");

            void Refuses(string what, params string[] said)
            {
                string why = FaceTrackingReplace.AlsoCarried(old, root.transform);
                Assert.IsNotNull(why, what);
                foreach (string words in said) StringAssert.Contains(words, why, what);
                StringAssert.EndsWith("Move what isn't face tracking out of it first.", why, what + ": no replace is promised");
                StringAssert.DoesNotContain("” in “", why, "the object is named once");
                Undo.IncrementCurrentGroup();
                Assert.AreEqual(why, FaceTrackingReplace.Replace(root.transform, new[] { old }), what + ": Replace refuses the same way");
                Assert.AreEqual("Untagged", old.tag, what + ": nothing left out");
            }

            var toggle = api.GetMethod("CreateToggle").Invoke(null, new object[] { old });
            Refuses("a Toggle on it", "“Old face tracking” carries face tracking but also its VRCFury Toggle");
            foreach (var component in old.GetComponents<Component>().Where(c => c != null && c.GetType().Name == "VRCFury").Skip(1)) Object.DestroyImmediate(component);

            var hat = GameObject.CreatePrimitive(PrimitiveType.Cube); hat.name = "Hat"; hat.transform.SetParent(old.transform, false);
            Refuses("a hat under it", "“Hat” under it", "Mesh Renderer");
            Object.DestroyImmediate(hat);

            var hatAnimator = new GameObject("Hat animator"); hatAnimator.transform.SetParent(old.transform, false);
            hatAnimator.AddComponent<Animator>().runtimeAnimatorController = Controller("Hat", new[] { "HatOn" });
            Refuses("an Animator of something else under it", "“Hat animator” under it (Animator)");
            Object.DestroyImmediate(hatAnimator);

            // The debug display is the mesh the setup animates, nothing added beside it.
            var light = screen.AddComponent<Light>();
            Refuses("a light added on its debug display", "“Screen” under it (Light)");
            Object.DestroyImmediate(light);
            Assert.IsNull(FaceTrackingReplace.AlsoCarried(old, root.transform));

            full.GetType().GetMethod("AddController").Invoke(full, new object[] { Controller("Clothing toggles", new[] { "Jacket" }), VRCAvatarDescriptor.AnimLayerType.FX });
            Refuses("another controller in its Full Controller", "the “Clothing toggles” controller in its VRCFury Full Controller, which isn't face tracking");
        }

        // A creator's Modular Avatar face tracking (not a template's prefab): its merge, its parameters and menu items naming
        // what its controller uses, and what places its parts (a Bone Proxy) are face tracking and go out with it; a menu item
        // of something else under it is not.
        [Test]
        public void ACreatorsModularAvatarSetupIsLeftOutWithItsMenusButNotWithAnythingElse()
        {
            var root = Avatar();
            var used = UnifiedFaceParameters.Concat(new[] { "FT/EyeSync" }).ToList();
            var old = MergeAnimator(root, "Old face tracking", Driving("Old MA FT", used));
            MaParameters(old, used);
            MaComponent(old, "ModularAvatarMenuInstaller");
            MaMenuItem(old, "Settings", "FT/EyeSync");
            MaMenuItem(old, "Eye tracking", "EyeTrackingActive");
            var head = new GameObject("Head"); head.transform.SetParent(old.transform, false);
            MaComponent(head, "ModularAvatarBoneProxy");
            Assert.IsNull(FaceTrackingReplace.AlsoCarried(old, root.transform), "its parameters, menu items and Bone Proxy are face tracking");

            MaMenuItem(old, "Hat", "HatOn");
            string why = FaceTrackingReplace.AlsoCarried(old, root.transform);
            Assert.IsNotNull(why, "a menu item of something else stays in uploads");
            StringAssert.StartsWith("“Old face tracking” carries face tracking but also “Hat” under it (Modular Avatar Menu Item).", why, "only that item is named");
            Undo.IncrementCurrentGroup();
            Assert.AreEqual(why, FaceTrackingReplace.Replace(root.transform, new[] { old }), "Replace refuses the same way");
            Assert.AreEqual("Untagged", old.tag, "nothing left out");
        }

        // A creator's face tracking prefab with Adjerry91's debug display nested in it, unpacked (outermost, or completely), or
        // the tracking put straight on an object of the avatar: the setup is the object bringing the tracking, never the
        // template part under it, so Replace leaves all of it out and nothing is set up twice.
        [Test]
        public void TheSetupIsTheObjectBringingTheTrackingNotTheTemplatePartUnderIt()
        {
            if (!FaceTrackingNative.PawlygonInstalled || !FaceTrackingNative.SdkSupported) Assert.Ignore("Pawlygon VRC Facetracking is not installed.");
            var template = AssetDatabase.LoadAssetAtPath<GameObject>(FaceTrackingDetection.PackageFolder + "/Face Tracking Debug/VF_UE_Debug.prefab");
            var oldShapes = FaceShapes.Select(s => "OldBody_" + s).ToList();
            foreach (var unpack in new[] { "nested template", "completely unpacked", "no template" })
            {
                if (unpack != "no template" && template == null) continue;
                var root = Avatar();
                var old = Bringing(root, "Creator face tracking", UnifiedFaceParameters, Driving("Creator FT " + unpack, UnifiedFaceParameters, oldShapes));
                if (unpack != "no template")
                {
                    var debug = (GameObject)PrefabUtility.InstantiatePrefab(template, old.transform);
                    if (unpack == "completely unpacked") PrefabUtility.UnpackPrefabInstance(debug, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                    Assert.AreEqual(old, FaceTrackingReplace.Carrier(debug, root.transform), unpack + ": the template part says its carrier");
                }
                var report = FaceTrackingDetection.Inspect(root.transform);
                Assert.IsNotNull(report.Fit, unpack + ": the setup fits (or not) the face");
                Assert.AreEqual(old, report.Fit.Setup, unpack);
                Assert.IsTrue(report.Fit.ForAnotherBody, unpack);
                Assert.IsNull(FaceTrackingReplace.AlsoCarried(old, root.transform), unpack + ": its debug display goes with it");

                Undo.IncrementCurrentGroup();
                Assert.IsNull(FaceTrackingReplace.Replace(root.transform, new[] { report.Fit.Setup }), unpack);
                var after = FaceTrackingDetection.Inspect(root.transform);
                Assert.AreEqual("EditorOnly", old.tag, unpack);
                Assert.IsTrue(after.IsNative, unpack);
                Assert.IsFalse(after.Foreign.Found, unpack + ": not set up twice (" + after.Foreign.Summary + ")");
                Assert.IsNull(after.Existing, unpack);
            }
        }

        // What reads tracked values without bringing them can never receive tracking (an OSC app drives only declared
        // parameters): Druffle's eye moods, cheek squish and eye flare, an Animator below the avatar or the avatar's FX moving
        // the face with values nothing declares. However many shapes they move, they react.
        [Test]
        public void WhatReadsTrackedValuesWithoutBringingThemIsNotASetup()
        {
            var root = Avatar();
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Driving("Creator FX", UnifiedFaceParameters));
            var own = new GameObject("Own FT"); own.transform.SetParent(root.transform, false);
            own.AddComponent<Animator>().runtimeAnimatorController = Driving("Own FT", UnifiedFaceParameters, FaceShapes.Select(s => "OldBody_" + s).ToList());
            Bringing(root, "Cheek Squish", new[] { "CheekSquish" }, Driving("T_CheekSquish_FX", new[] { "OSCm/Proxy/FT/v2/EyeLidLeft", "OSCm/Proxy/FT/v2/EyeLidRight", "FT/v2/CheekPuffLeft" }));
            Bringing(root, "Gestures", new[] { "EyeTrackingActive", "LipTrackingActive", "FacialExpressionsDisabled", "GestureLeft" },
                Driving("G_Gestures_FX", new[] { "EyeTrackingActive", "LipTrackingActive", "FacialExpressionsDisabled", "GestureLeft" }));
            Bringing(root, "Brows", new[] { "FT/v2/BrowExpressionLeft", "FT/v2/BrowExpressionRight" }, Driving("Brows FX", new[] { "FT/v2/BrowExpressionLeft", "FT/v2/BrowExpressionRight" }));
            var report = FaceTrackingDetection.Inspect(root.transform);
            CollectionAssert.IsEmpty(report.Foreign.Signals);
            Assert.IsNull(report.Existing);
            Assert.IsNull(report.Fit);
        }

        // A stock Druffle: its template (Adjerry91's, with its eye rotation under it) brings the tracking, once; its eye moods,
        // cheek squish, eye flare and tracking helpers beside it only react, and "Leave the old one out" acts on the template.
        [Test]
        public void DrufflesTemplateCountsOnceAndItsReactionsNever()
        {
            var root = Avatar();
            var wrapper = new GameObject("VRCFT - Jerry's Template"); wrapper.transform.SetParent(root.transform, false);
            var template = Bringing(wrapper, "VF_UE_VRCFT", UnifiedFaceParameters, Driving("FX - Face Tracking - UE Blendshapes", UnifiedFaceParameters));
            Bringing(template, "VF_EyeRotation", UnifiedFaceParameters.Take(3), Driving("Additive - Eye Tracking - Eye Rotation", UnifiedFaceParameters.Take(3)));
            Bringing(wrapper, "FT Helper", new string[0], Driving("X_VRCFT_Helper_FX", new[] { "OSCm/Proxy/FT/v2/EyeLidLeft", "OSCm/Proxy/FT/v2/EyeLidRight", "FT/v2/CheekSquintLeft", "FT/v2/CheekSquintRight" }));
            Bringing(root, "Bedroom Lid", new[] { "EyeMood" }, Driving("EM_BedroomLid_FX", new[] { "FT/v2/EyeLidLeft", "FT/v2/EyeLidRight", "EyeMood" }));
            Bringing(root, "Idle Eye Flare", new[] { "EyeFlare" }, Driving("I_IdleEyeFlare_FX", new[] { "FT/v2/EyeSquintLeft", "FT/v2/EyeSquintRight", "FT/v2/SmileFrownLeft", "FT/v2/SmileFrownRight" }));
            var report = FaceTrackingDetection.Inspect(root.transform);
            CollectionAssert.AreEqual(new[] { "face tracking on “VF_UE_VRCFT”" }, report.Foreign.Signals);
            Assert.AreEqual(template, report.ExistingObject);
            Assert.AreEqual(template, FaceTrackingReplace.Carrier(report.Foreign.Object, root.transform), "what is left out is what brings the values");
            Assert.IsNull(FaceTrackingReplace.AlsoCarried(template, root.transform), "its eye rotation goes with it");

            Ours(root, FaceTrackingMode.Native);
            var section = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            Assert.AreEqual("FACE TRACKING SET UP TWICE", Eyebrow(section));
            StringAssert.Contains("face tracking on “VF_UE_VRCFT”.", section.Q(className: "ft-banner--duplicate").Q<Label>().text);
        }

        // Face tracking merged into the avatar's own FX (Ultinova, Rexouium 1.6): the switch offers its layers and tracked
        // values ticked, and never adds native beside what it did not take out.
        [Test]
        public void TheSwitchTakesOutTheAvatarsOwnFaceTrackingOrChangesNothing()
        {
            var root = Avatar();
            Descriptor(root).expressionParameters = Parameters("Creator Params", LegacyFaceParameters.Concat(new[] { "Hat" }));
            var fx = Driving("Creator FX", LegacyFaceParameters);
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, fx);
            var report = FaceTrackingDetection.Inspect(root.transform);
            Assert.AreEqual("VRCFaceTracking parameters in “Creator Params”", report.Existing);

            var candidates = FaceTrackingMigration.Inspect(root.transform, includeCustom: true);
            Assert.That(candidates.Layers.Select(l => l.Controller), Has.Member(fx), "the FX layer moving the face with tracked values");
            Assert.That(candidates.Parameters.Select(p => p.Name).ToList(), Is.SupersetOf(new[] { "EyesY", "SmileSadRight1", "TongueYNegative" }));
            Assert.That(candidates.Parameters.Select(p => p.Name), Has.No.Member("Hat"));

            var section = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            typeof(FaceTrackingSection).GetMethod("ShowMigrationPrompt", Private).Invoke(section, null);
            var ticked = section.Query<Toggle>().ToList().Where(t => t.value).Select(t => t.text).ToList();
            Assert.That(ticked, Has.Some.Contains("layer"), "its layers start ticked");
            Assert.That(ticked, Has.Some.Contains("“SmileSadRight1”"), "its tracked values start ticked");
            Assert.That(ticked, Has.None.Contains("“Hat”"));

            // Nothing ticked: switching would add native beside it, so nothing changes and the card says why.
            if (!FaceTrackingNative.PawlygonInstalled || !FaceTrackingNative.SdkSupported) return;
            string problem = FaceTrackingMigration.Execute(root.transform, FaceTrackingMigration.Inspect(root.transform), addNative: true);
            StringAssert.StartsWith("The avatar's own parameters “Creator Params” still declare 8 tracked values that “Creator FX” read", problem);
            StringAssert.EndsWith("Nothing changed: tick its layers and parameters in the list, then switch.", problem);
            Assert.IsNull(root.GetComponentInChildren<MyAvatarFaceTracking>(true), "native was not added");
            Assert.AreEqual(fx, Descriptor(root).baseAnimationLayers.First(l => l.type == VRCAvatarDescriptor.AnimLayerType.FX).animatorController);
        }

        // Face tracking brought by a component on the avatar's root object: nothing My Avatar can take out, so the switch says
        // so and offers no button that would set it up twice.
        [Test]
        public void TheSwitchFindingNothingToTakeOutSaysSoAndOffersNothing()
        {
            var root = Avatar();
            Bring(root, UnifiedFaceParameters, Driving("Root FT", UnifiedFaceParameters));
            var section = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            Assert.NotNull(Button(section, "Switch to VRChat face tracking"));
            typeof(FaceTrackingSection).GetMethod("ShowMigrationPrompt", Private).Invoke(section, null);
            Assert.That(section.Query<Label>().ToList().Select(l => l.text), Has.Some.StartsWith("My Avatar found nothing it can take out of this face tracking"));
            Assert.NotNull(Button(section, "Close"));
            Assert.IsNull(Button(section, "Remove selected & switch"));
            Assert.IsNull(Button(section, "Update SDK & switch"));
            Assert.IsNull(Button(section, "Download & switch"));
        }

        // R3-5: the card looks again once the root's own component is removed, when the same face tracking is also in the FX.
        [Test]
        public void TheCardLooksAgainOnceTheRootsComponentIsRemoved()
        {
            var oldShapes = FaceShapes.Select(s => "OldBody_" + s).ToList();
            var root = Avatar();
            Bring(root, UnifiedFaceParameters, Driving("Root FT", UnifiedFaceParameters, oldShapes));
            Descriptor(root).expressionParameters = Parameters("Creator Params", UnifiedFaceParameters);
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Driving("Creator FX", UnifiedFaceParameters, oldShapes));
            var section = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            Assert.AreEqual("SET UP FOR ANOTHER BODY", Eyebrow(section));
            Assert.NotNull(Button(section, "Select “Avatar”"), "the component on the root is said first");
            Assert.IsNull(Button(section, "Review & switch to VRChat face tracking"));

            foreach (var component in root.GetComponents<Component>().Where(c => c != null && c.GetType().Name == "VRCFury")) Object.DestroyImmediate(component);
            typeof(FaceTrackingSection).GetMethod("Refresh", Private).Invoke(section, null);
            Assert.NotNull(Button(section, "Review & switch to VRChat face tracking"), "only the FX is left: its layers can be taken out");
        }

        // Face tracking for another body brought by the avatar itself: merged into its FX, or a VRCFury Full Controller on its
        // root object. It is said to be made for another body; nothing can be left out on its own, so the card says exactly
        // what to do instead, and Replace changes nothing.
        [Test]
        public void FaceTrackingOnTheAvatarItselfForAnotherBodyIsSaidWithWhatToDo()
        {
            var oldShapes = FaceShapes.Select(s => "OldBody_" + s).ToList();
            var root = Avatar();
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Driving("RootCreatorFX", UnifiedFaceParameters, oldShapes));
            Descriptor(root).expressionParameters = Parameters("Root Params", UnifiedFaceParameters);
            var report = FaceTrackingDetection.Inspect(root.transform);
            Assert.IsNotNull(report.Fit, "merged into the FX");
            Assert.AreEqual(root, report.Fit.Setup);
            Assert.IsTrue(report.Fit.ForAnotherBody);
            string why = FaceTrackingReplace.AlsoCarried(root, root.transform);
            StringAssert.Contains("avatar's own “RootCreatorFX” controller", why);
            StringAssert.Contains("Review & switch to VRChat face tracking takes its layers out of a copy", why);
            Undo.IncrementCurrentGroup();
            Assert.AreEqual(why, FaceTrackingReplace.Replace(root.transform, new[] { root }));
            Assert.AreEqual("Untagged", root.tag);

            if (!Orbiters.Toolkit.Editor.VRChat.VrcFury.Installed) return;
            var other = Avatar();
            Bring(other, UnifiedFaceParameters, Driving("RootFullController", UnifiedFaceParameters, oldShapes));
            report = FaceTrackingDetection.Inspect(other.transform);
            Assert.IsNotNull(report.Fit, "a Full Controller on the avatar's root object");
            Assert.AreEqual(other, report.Fit.Setup);
            Assert.IsTrue(report.Fit.ForAnotherBody);
            why = FaceTrackingReplace.AlsoCarried(other, other.transform);
            StringAssert.Contains("brought by the VRCFury Full Controller with “RootFullController” on “Avatar” itself", why);
            StringAssert.Contains("Remove that component from “Avatar”", why);
            Assert.AreEqual(why, FaceTrackingReplace.Replace(other.transform, new[] { other }));
        }

        // My Avatar's legacy template carrying something else beside a clean creator setup: the switch says every blocker,
        // and the leave-out-and-switch it would refuse is not offered.
        [Test]
        public void EveryBlockerOfTheSwitchIsSaid()
        {
            if (!FaceTrackingNative.PawlygonInstalled) Assert.Ignore("Pawlygon VRC Facetracking is not installed.");
            var root = Avatar();
            var legacy = new GameObject("MyLegacyFT"); legacy.transform.SetParent(root.transform, false);
            legacy.AddComponent<MyAvatarFaceTracking>().mode = FaceTrackingMode.Legacy;
            new GameObject("Hat").transform.SetParent(legacy.transform, false);
            var creator = Bringing(root, "CreatorFT", UnifiedFaceParameters, Driving("CreatorFT", UnifiedFaceParameters));
            Assert.IsNull(FaceTrackingReplace.AlsoCarried(creator, root.transform), "the creator's setup alone can be left out");

            var still = FaceTrackingMigration.Inspect(root.transform, leaving: new[] { creator }).Blockers;
            Assert.That(still, Has.Some.Contains("MyLegacyFT"), "My Avatar's own template still stops the switch once the other is out");
            Undo.IncrementCurrentGroup();
            Assert.IsNotNull(FaceTrackingReplace.Replace(root.transform, new[] { creator }), "so the replace refuses");
            Assert.AreEqual("Untagged", creator.tag);
        }

        // Another avatar placed under this one (its own descriptor) has its own face tracking and its own left-out setups:
        // not this avatar's.
        [Test]
        public void AnAvatarUnderTheAvatarIsNotPartOfIt()
        {
            var root = Avatar();
            var inner = new GameObject("Inner avatar"); inner.transform.SetParent(root.transform, false);
            inner.AddComponent<VRCAvatarDescriptor>();
            Bringing(inner, "Inner FT", UnifiedFaceParameters, Driving("Inner FT", UnifiedFaceParameters));
            Assert.IsFalse(FaceTrackingDetection.Inspect(root.transform).Foreign.Found);
            Assert.IsNull(FaceTrackingDetection.Inspect(root.transform).Existing);
            CollectionAssert.AreEqual(new[] { "face tracking on “Inner FT”" }, FaceTrackingDetection.Inspect(inner.transform).Foreign.Signals, "it is the inner avatar's");

            var pawlygon = FaceTrackingNative.FindType(FaceTrackingNative.TypeFaceTracking);
            if (pawlygon != null)
            {
                new GameObject("!Pawlygon - Face Tracking", pawlygon).transform.SetParent(inner.transform, false);
                Assert.IsNull(FaceTrackingNative.FindExternalPawlygon(root.transform), "the inner avatar's native face tracking");
                Assert.IsNull(FaceTrackingDetection.Inspect(root.transform).Existing);
            }

            var innerOld = new GameObject("Inner old FT"); innerOld.transform.SetParent(inner.transform, false);
            AvatarLeftOut.Mark(innerOld, FaceTrackingReplace.MadeWayFor, "Test");
            Assert.IsEmpty(FaceTrackingReplace.LeftOut(root.transform), "the inner avatar's left-out setup");
            AvatarLeftOut.BringBack(root.transform, FaceTrackingReplace.MadeWayFor, "Test");
            Assert.AreEqual("EditorOnly", innerOld.tag, "the outer avatar's Remove leaves it as it is");
            Assert.IsNotNull(innerOld.GetComponent<MyAvatarLeftOut>());
        }

        // The card offered no Replace while the old object carried something else; once the person moves that out, the card
        // looks again and offers it.
        [Test]
        public void TheReplaceIsOfferedOnceWhatElseTheOldObjectCarriedIsMovedOut()
        {
            if (!FaceTrackingNative.PawlygonInstalled || !FaceTrackingNative.SdkSupported) Assert.Ignore("Pawlygon VRC Facetracking is not installed.");
            var root = Avatar();
            var old = Bringing(root, "Old face tracking", UnifiedFaceParameters, Driving("Old FT", UnifiedFaceParameters, FaceShapes.Select(s => "OldBody_" + s).ToList()));
            var hat = GameObject.CreatePrimitive(PrimitiveType.Cube); hat.name = "Hat"; hat.transform.SetParent(old.transform, false);
            var section = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            Assert.AreEqual("SET UP FOR ANOTHER BODY", Eyebrow(section));
            Assert.IsFalse(section.Query<Button>().ToList().Any(b => b.text == "Replace with face tracking for this body"), "refused while the hat is in it");

            Object.DestroyImmediate(hat);
            typeof(FaceTrackingSection).GetMethod("Refresh", Private).Invoke(section, null);
            Assert.IsTrue(section.Query<Button>().ToList().Any(b => b.text == "Replace with face tracking for this body"), "offered once it is moved out");
        }

        // My Avatar's legacy template beside a creator's setup it can't take apart: "Leave it out & switch to native" leaves
        // the creator's out and switches ours to native, in one Undo step, and the card says what happened.
        [Test]
        public void LeavingTheOldOneOutBesideMyAvatarsLegacySwitchesOursToNative()
        {
            if (!FaceTrackingNative.PawlygonInstalled || !FaceTrackingNative.SdkSupported) Assert.Ignore("Pawlygon VRC Facetracking is not installed.");
            var root = Avatar();
            var legacy = Ours(root, FaceTrackingMode.Legacy);
            var old = Bringing(root, "Creator face tracking", UnifiedFaceParameters, Driving("Creator FT", UnifiedFaceParameters));
            Assert.IsTrue(FaceTrackingDetection.Inspect(root.transform).IsLegacy);

            Undo.IncrementCurrentGroup();
            Assert.IsNull(FaceTrackingReplace.Replace(root.transform, new[] { old }));
            var report = FaceTrackingDetection.Inspect(root.transform);
            Assert.AreEqual("EditorOnly", old.tag, "the creator's left out");
            Assert.IsTrue(report.IsNative, "ours switched to native");
            Assert.IsTrue(legacy == null || AvatarScope.LeftOut(legacy.transform, root.transform), "the legacy template is off");
            Assert.IsFalse(report.Foreign.Found);

            Undo.PerformUndo();
            report = FaceTrackingDetection.Inspect(root.transform);
            Assert.AreEqual("Untagged", old.tag, "one Undo step takes it all back");
            Assert.IsTrue(report.IsLegacy, "ours is legacy again");
            Assert.AreEqual(1, root.GetComponentsInChildren<MyAvatarFaceTracking>(true).Length);

            // "Leave the old one out" from the set-up-twice frame leaves only the old one out.
            Undo.IncrementCurrentGroup();
            Assert.IsNull(FaceTrackingReplace.Replace(root.transform, new[] { old }, native: false));
            Assert.IsTrue(FaceTrackingDetection.Inspect(root.transform).IsLegacy, "ours stays as it is");
            Assert.AreEqual("EditorOnly", old.tag);
        }

        // R4-1: OSCmooth's SRanipal copies (Ultinova V1): the layers moving the face with "…OSCm_Proxy" values go, and so do
        // OSCmooth's smoothing and binary layers serving them (even with their generated clips gone); a toggle stays.
        [Test]
        public void TheSwitchTakesOutOscmoothsLayersWithTheFace()
        {
            var root = Avatar();
            var proxied = new[] { "LeftEyeXOSCm_Proxy", "RightEyeXOSCm_Proxy", "EyesYOSCm_Proxy", "SmileSadLeftOSCm_Proxy" };
            Descriptor(root).expressionParameters = Parameters("Creator Params", new[] { "LeftEyeX", "RightEyeX", "EyesY", "SmileSadLeft", "OSCm_Local", "JawX1", "JawX2", "JawXNegative", "Hat" });
            var fx = Driving("Creator FX", proxied);
            // OSCmooth's smoothing: a Direct tree whose clips set the proxies from the values.
            var smoothing = new AnimatorControllerLayer { name = "_OSCmooth_Smoothing_Gen_", defaultWeight = 1, stateMachine = new AnimatorStateMachine { name = "Smoothing" } };
            AssetDatabase.AddObjectToAsset(smoothing.stateMachine, fx);
            var tree = new BlendTree { name = "OSCm_Local", blendType = BlendTreeType.Direct }; AssetDatabase.AddObjectToAsset(tree, fx);
            foreach (string value in new[] { "LeftEyeX", "RightEyeX", "EyesY", "SmileSadLeft" })
            {
                fx.AddParameter(value, AnimatorControllerParameterType.Float);
                var clip = new AnimationClip { name = value + " proxy" }; AssetDatabase.AddObjectToAsset(clip, fx);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), value + "OSCm_Proxy"), AnimationCurve.Constant(0, 1, 1));
                tree.AddChild(clip);
                var children = tree.children; children[children.Length - 1].directBlendParameter = value; tree.children = children;
            }
            smoothing.stateMachine.AddState("OSCmooth_Local").motion = tree;
            fx.AddLayer(smoothing);
            // A binary layer whose generated clips are gone: it reads tracked values and moves nothing.
            var binary = new AnimatorControllerLayer { name = "JawX Binary", defaultWeight = 1, stateMachine = new AnimatorStateMachine { name = "JawX Binary" } };
            AssetDatabase.AddObjectToAsset(binary.stateMachine, fx);
            var idle = binary.stateMachine.AddState("JawX0");
            foreach (string part in new[] { "JawX1", "JawX2", "JawXNegative" })
            {
                fx.AddParameter(part, AnimatorControllerParameterType.Bool);
                binary.stateMachine.AddAnyStateTransition(binary.stateMachine.AddState(part)).AddCondition(AnimatorConditionMode.If, 0, part);
            }
            binary.stateMachine.AddAnyStateTransition(idle).AddCondition(AnimatorConditionMode.IfNot, 0, "JawX1");
            fx.AddLayer(binary);
            // The avatar's toggle beside them.
            var toggle = new AnimatorControllerLayer { name = "Hat", defaultWeight = 1, stateMachine = new AnimatorStateMachine { name = "Hat" } };
            AssetDatabase.AddObjectToAsset(toggle.stateMachine, fx);
            fx.AddParameter("Hat", AnimatorControllerParameterType.Bool);
            var hatClip = new AnimationClip { name = "Hat on" }; AssetDatabase.AddObjectToAsset(hatClip, fx);
            AnimationUtility.SetEditorCurve(hatClip, EditorCurveBinding.FloatCurve("Hat", typeof(GameObject), "m_IsActive"), AnimationCurve.Constant(0, 1, 1));
            var on = toggle.stateMachine.AddState("On"); on.motion = hatClip;
            toggle.stateMachine.AddAnyStateTransition(on).AddCondition(AnimatorConditionMode.If, 0, "Hat");
            fx.AddLayer(toggle);
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, fx);

            var setup = Orbiters.Toolkit.Editor.VRChat.FaceTrackingSetups.Find(root.transform).Single();
            Assert.AreEqual(new[] { "EyesY", "JawX", "LeftEyeX", "RightEyeX", "SmileSadLeft" }, setup.Values.OrderBy(v => v).ToArray());
            var layers = FaceTrackingMigration.Inspect(root.transform, includeCustom: true).Layers.Select(l => l.LayerName).ToList();
            CollectionAssert.AreEquivalent(new[] { "Base Layer", "_OSCmooth_Smoothing_Gen_", "JawX Binary" }, layers, "the face, the smoothing and the binary decoding; never the hat");

            var section = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            typeof(FaceTrackingSection).GetMethod("ShowMigrationPrompt", Private).Invoke(section, null);
            var ticked = section.Query<Toggle>().ToList().Where(t => t.value).Select(t => t.text).ToList();
            Assert.That(ticked, Has.Some.Contains("“OSCm_Local”"), "OSCmooth's own parameters start ticked");
            Assert.That(ticked, Has.Some.Contains("“JawXNegative”"));
            Assert.That(ticked, Has.None.Contains("“Hat”"));
            Assert.That(ticked, Has.Some.Contains("“_OSCmooth_Smoothing_Gen_”"));
            Assert.That(ticked, Has.None.Contains("layer “Hat”"));
        }

        // R4-2: a template made of parts (Adjerry91's "UE Advance": eyes and lips side by side under one object) is left out
        // as that object, in one Undo step; with something else beside the parts each part is left out; one part refusing
        // changes nothing and names it; Remove brings them all back.
        [Test]
        public void EveryOtherSetupIsLeftOutTogetherOrNone()
        {
            if (!FaceTrackingNative.PawlygonInstalled || !FaceTrackingNative.SdkSupported) Assert.Ignore("Pawlygon VRC Facetracking is not installed.");
            var root = Avatar();
            var oldShapes = FaceShapes.Select(s => "OldBody_" + s).ToList();
            var template = new GameObject("UE Advance"); template.transform.SetParent(root.transform, false);
            var eyes = Bringing(template, "Eyes", UnifiedFaceParameters.Take(3), Driving("Eyes FT", UnifiedFaceParameters.Take(3), oldShapes));
            var lips = Bringing(template, "Lips", UnifiedFaceParameters.Skip(3), Driving("Lips FT", UnifiedFaceParameters.Skip(3), oldShapes.Skip(10).ToList()));
            Assert.AreEqual(2, Orbiters.Toolkit.Editor.VRChat.FaceTrackingSetups.Find(root.transform).Count, "two setups side by side");
            CollectionAssert.AreEqual(new[] { template }, FaceTrackingReplace.Others(root.transform), "named as one: their parent carries nothing else");

            var section = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            Assert.AreEqual("SET UP FOR ANOTHER BODY", Eyebrow(section));
            Assert.That(section.Query<Label>().ToList().Select(l => l.text), Has.Some.StartsWith("“UE Advance” was made for another body"));

            // Something else beside the parts: each part goes, listed.
            var hat = GameObject.CreatePrimitive(PrimitiveType.Cube); hat.name = "Hat"; hat.transform.SetParent(template.transform, false);
            CollectionAssert.AreEquivalent(new[] { eyes, lips }, FaceTrackingReplace.Others(root.transform));
            section = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            Assert.That(section.Query<Label>().ToList().Select(l => l.text), Has.Some.StartsWith("Face tracking on “Eyes” and “Lips” was made for another body"));

            Undo.IncrementCurrentGroup();
            Assert.IsNull(FaceTrackingReplace.Replace(root.transform, FaceTrackingReplace.Others(root.transform)));
            Assert.AreEqual("EditorOnly", eyes.tag);
            Assert.AreEqual("EditorOnly", lips.tag);
            Assert.AreEqual("Untagged", template.tag, "the hat stays");
            Assert.IsEmpty(Orbiters.Toolkit.Editor.VRChat.FaceTrackingSetups.Find(root.transform).Where(s => !s.Native), "no face tracking twice");
            Undo.PerformUndo();
            Assert.AreEqual("Untagged", eyes.tag, "one Undo step");
            Assert.AreEqual("Untagged", lips.tag);
            Assert.IsNull(root.GetComponentInChildren<MyAvatarFaceTracking>(true));

            // One part refusing: nothing changes, and the message names it.
            var glasses = GameObject.CreatePrimitive(PrimitiveType.Cube); glasses.name = "Glasses"; glasses.transform.SetParent(lips.transform, false);
            string why = FaceTrackingReplace.Replace(root.transform, FaceTrackingReplace.Others(root.transform));
            StringAssert.StartsWith("“Lips” carries face tracking but also", why);
            Assert.AreEqual("Untagged", eyes.tag, "nothing changed");
            Assert.IsNull(root.GetComponentInChildren<MyAvatarFaceTracking>(true));
            Object.DestroyImmediate(glasses);

            // Remove brings every one back.
            Assert.IsNull(FaceTrackingReplace.Replace(root.transform, FaceTrackingReplace.Others(root.transform)));
            FaceTrackingSetup.Remove(root.GetComponentInChildren<MyAvatarFaceTracking>(true));
            Assert.AreEqual("Untagged", eyes.tag);
            Assert.AreEqual("Untagged", lips.tag);
        }

        // R4-2 on Adjerry91's own "UE Advance": its eyes, lips and eye rotation are three setups side by side, with its menu,
        // state control and debug display beside them; untouched, the whole prefab is face tracking and goes as one.
        [Test]
        public void AdjerrysUeAdvanceIsLeftOutAsOne()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FaceTrackingDetection.PackageFolder + "/Legacy/Advance/VRCFury - Face Tracking - UE Advance.prefab");
            if (prefab == null || !Orbiters.Toolkit.Editor.VRChat.VrcFury.Installed) Assert.Ignore("Adjerry91's templates are not installed.");
            var root = Avatar();
            var template = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root.transform);
            Assert.That(Orbiters.Toolkit.Editor.VRChat.FaceTrackingSetups.Find(root.transform).Count, Is.GreaterThan(1), "several setups side by side");
            CollectionAssert.AreEqual(new[] { template }, FaceTrackingReplace.Others(root.transform));
            Assert.IsNull(FaceTrackingReplace.AlsoCarried(template, root.transform));
            var hat = GameObject.CreatePrimitive(PrimitiveType.Cube); hat.name = "Hat"; hat.transform.SetParent(template.transform, false);
            Assert.That(FaceTrackingReplace.Others(root.transform), Has.No.Member(template), "something added to it: its parts are listed instead");
        }

        // L1: the footer credits Adjerry91's templates only when one is there.
        [Test]
        public void TheCreditNamesOnlyWhatIsThere()
        {
            var root = Avatar();
            Descriptor(root).expressionParameters = Parameters("Creator Params", LegacyFaceParameters);
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Driving("Creator FX", LegacyFaceParameters));
            var report = FaceTrackingDetection.Inspect(root.transform);
            Assert.IsTrue(report.ExistingIsLegacy);
            Assert.IsFalse(report.ExistingIsAdjerry, "a creator's own face tracking");
            var section = new FaceTrackingSection(root.GetComponent<MyAvatar>());
            Assert.That(section.Query<Button>().ToList().Select(b => b.text), Has.None.Contains("Adjerry91"));
        }

        // ---- Fixtures ---------------------------------------------------------------------------------------------

        // A humanoid avatar with a descriptor (every playable layer default), a face with face tracking shapes and My Avatar.
        // D1: My Avatar's legacy template moves the standard shape names, renamed to this body's at upload: it matches the
        // body however its controller names them, so MCB's warning and the card (one shared verdict) both say nothing.
        [Test]
        public void MyAvatarsLegacyTemplateIsNeverMadeForAnotherBody()
        {
            var oldShapes = FaceShapes.Select(s => "OldBody_" + s).ToList();
            var root = Avatar();
            var ours = Ours(root, FaceTrackingMode.Legacy);
            var template = Bringing(ours.gameObject, "Template", UnifiedFaceParameters, Driving("Template FX", UnifiedFaceParameters, oldShapes));
            Assert.IsTrue(Orbiters.Toolkit.Editor.AvatarFaceTracking.MatchesAtUpload(template, root.transform), "My Avatar renames its template's shapes at upload");
            Assert.IsNull(FaceTrackingFit.Of(root.transform), "the shared verdict MCB and the card read");
            Assert.IsNull(FaceTrackingDetection.Inspect(root.transform).Fit);

            var creator = Bringing(root, "Creator FT", UnifiedFaceParameters, Driving("Creator FT", UnifiedFaceParameters, oldShapes));
            Assert.IsFalse(Orbiters.Toolkit.Editor.AvatarFaceTracking.MatchesAtUpload(creator, root.transform));
            var fit = FaceTrackingFit.Of(root.transform);
            Assert.IsNotNull(fit, "a creator's setup beside it still is");
            Assert.AreEqual(creator, fit.Setup);
            Assert.IsTrue(fit.ForAnotherBody);
        }

        // D2: the parameters a left-out (EditorOnly) Full Controller would bring are not counted for the switch's numbers.
        [Test]
        public void ALeftOutFullControllerBringsNoParameterToTheTemplate()
        {
            var root = Avatar();
            var holder = new GameObject("Template"); holder.transform.SetParent(root.transform, false);
            var part = Bringing(holder, "Old part", UnifiedFaceParameters, Driving("Old part FT", UnifiedFaceParameters));
            Assert.AreEqual(1, FaceTrackingFeatureSet.ControllerAssets(holder).Count());
            part.tag = "EditorOnly";
            Assert.IsEmpty(FaceTrackingFeatureSet.ControllerAssets(holder), "uploads leave it out");
        }

        // D3: a Modular Avatar submenu item taking its controls from a menu asset names what that menu's controls drive.
        [Test]
        public void AModularAvatarSubmenuItemNamesWhatItsMenuDrives()
        {
            var root = Avatar();
            var item = new GameObject("Face menu"); item.transform.SetParent(root.transform, false);
            var component = MaComponent(item, "ModularAvatarMenuItem");
            var menu = Menu("FT Menu", new[] { "FT/v2/JawOpen" });
            using (var serialized = new SerializedObject(component))
            {
                serialized.FindProperty("Control.type").intValue = (int)VRCExpressionsMenu.Control.ControlType.SubMenu;
                serialized.FindProperty("Control.subMenu").objectReferenceValue = menu;
                var source = serialized.FindProperty("MenuSource");
                if (source != null) source.intValue = 0;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            CollectionAssert.Contains(ModularAvatar.NamedParameters(component), "FT/v2/JawOpen");
        }

        // D4: a switch confirmed before Pawlygon downloaded is taken once, item for item, and never when the avatar changed.
        [Test]
        public void AConfirmedSwitchIsTakenOnceAndOnlyAsConfirmed()
        {
            var root = Avatar();
            Descriptor(root).expressionParameters = Parameters("Creator Params", UnifiedFaceParameters);
            SetLayer(root, VRCAvatarDescriptor.AnimLayerType.FX, Driving("Creator FX", UnifiedFaceParameters));
            var plan = FaceTrackingMigration.Inspect(root.transform, includeCustom: true);
            Assert.IsNotEmpty(plan.Parameters);
            try
            {
                FaceTrackingMigration.TakeConfirmed(root.transform, out bool confirmed);
                Assert.IsFalse(confirmed, "nothing confirmed yet");

                FaceTrackingMigration.Confirm(root.transform, plan);
                var taken = FaceTrackingMigration.TakeConfirmed(root.transform, out confirmed);
                Assert.IsTrue(confirmed);
                Assert.IsNotNull(taken, "the avatar still has exactly what was confirmed");
                CollectionAssert.AreEquivalent(plan.Parameters.Select(p => p.Name), taken.Parameters.Select(p => p.Name));
                Assert.AreEqual(plan.Layers.Count, taken.Layers.Count);
                FaceTrackingMigration.TakeConfirmed(root.transform, out confirmed);
                Assert.IsFalse(confirmed, "taken once");

                FaceTrackingMigration.Confirm(root.transform, plan);
                Descriptor(root).expressionParameters = Parameters("Other Params", UnifiedFaceParameters.Take(2));
                Assert.IsNull(FaceTrackingMigration.TakeConfirmed(root.transform, out confirmed), "the avatar changed: asked again");
                Assert.IsTrue(confirmed);

                FaceTrackingMigration.Confirm(root.transform, plan);
                FaceTrackingMigration.Forget(root.transform);
                FaceTrackingMigration.TakeConfirmed(root.transform, out confirmed);
                Assert.IsFalse(confirmed, "turned down: forgotten");
            }
            finally { FaceTrackingMigration.Forget(root.transform); }
        }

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

        // A controller saved in the test folder whose Direct blend tree drives one face shape per face tracking parameter, as a
        // face tracking template does (on <paramref name="shapes"/>, the face's own by default; <paramref name="path"/> the
        // object they are on).
        private AnimatorController Driving(string name, IEnumerable<string> parameters, IReadOnlyList<string> shapes = null, string path = "Body")
        {
            shapes = shapes ?? FaceShapes;
            var controller = AnimatorController.CreateAnimatorControllerAtPath(folder + "/" + name + ".controller");
            var tree = new BlendTree { name = "Face", blendType = BlendTreeType.Direct }; owned.Add(tree);
            int i = 0;
            foreach (var parameter in parameters.Distinct())
            {
                controller.AddParameter(parameter, AnimatorControllerParameterType.Float);
                var clip = new AnimationClip { name = parameter }; owned.Add(clip);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(SkinnedMeshRenderer), "blendShape." + shapes[i++ % shapes.Count]), AnimationCurve.Constant(0, 1, 100));
                tree.AddChild(clip);
                var children = tree.children;
                children[children.Length - 1].directBlendParameter = parameter;
                tree.children = children;
            }
            controller.layers[0].stateMachine.AddState("Face").motion = tree;
            EditorUtility.SetDirty(controller);
            return controller;
        }

        private static readonly System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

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

        // A VRCFury Full Controller on a new object under <paramref name="parent"/>, declaring <paramref name="declared"/> (kept
        // global, as templates do) and merging <paramref name="controller"/>: how templates and creators bring face tracking.
        private GameObject Bringing(GameObject parent, string name, IEnumerable<string> declared, AnimatorController controller)
        {
            var host = new GameObject(name); host.transform.SetParent(parent.transform, false);
            Bring(host, declared, controller);
            return host;
        }

        // The same Full Controller on <paramref name="host"/> itself; returns it.
        private object Bring(GameObject host, IEnumerable<string> declared, AnimatorController controller)
        {
            var api = Orbiters.Toolkit.Editor.VRChat.VrcFury.Find("com.vrcfury.api.FuryComponents");
            if (!Orbiters.Toolkit.Editor.VRChat.VrcFury.Installed || api == null) Assert.Ignore("VRCFury is not installed.");
            var full = api.GetMethod("CreateFullController").Invoke(null, new object[] { host });
            full.GetType().GetMethod("AddController").Invoke(full, new object[] { controller, VRCAvatarDescriptor.AnimLayerType.FX });
            full.GetType().GetMethod("AddParams").Invoke(full, new object[] { Parameters(controller.name + " Params", declared) });
            full.GetType().GetMethod("AddGlobalParam").Invoke(full, new object[] { "*" });
            return full;
        }

        // A Modular Avatar component of type <paramref name="type"/> on <paramref name="host"/>.
        private static Component MaComponent(GameObject host, string type)
        {
            var found = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("nadena.dev.modular_avatar.core." + type)).FirstOrDefault(t => t != null);
            if (found == null) Assert.Ignore("Modular Avatar is not installed.");
            return host.AddComponent(found);
        }

        // A Modular Avatar Menu Item on a new object <paramref name="name"/> under <paramref name="parent"/>, a toggle of <paramref name="parameter"/>.
        private static void MaMenuItem(GameObject parent, string name, string parameter)
        {
            var item = new GameObject(name); item.transform.SetParent(parent.transform, false);
            using (var serialized = new SerializedObject(MaComponent(item, "ModularAvatarMenuItem")))
            {
                serialized.FindProperty("Control.parameter.name").stringValue = parameter;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        // Modular Avatar's parameters on <paramref name="part"/>, declaring <paramref name="names"/>.
        private static void MaParameters(GameObject part, IEnumerable<string> names)
        {
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("nadena.dev.modular_avatar.core.ModularAvatarParameters")).FirstOrDefault(t => t != null);
            if (type == null) Assert.Ignore("Modular Avatar is not installed.");
            var component = part.AddComponent(type);
            using (var serialized = new SerializedObject(component))
            {
                var list = serialized.FindProperty("parameters");
                foreach (string name in names)
                {
                    list.InsertArrayElementAtIndex(list.arraySize);
                    list.GetArrayElementAtIndex(list.arraySize - 1).FindPropertyRelative("nameOrPrefix").stringValue = name;
                }
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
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
