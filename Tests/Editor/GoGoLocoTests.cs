using System;
using System.Linq;
using NUnit.Framework;
using Orbiters.MyAvatar.Editor.Locomotion;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;

namespace Orbiters.MyAvatar.Editor.Tests
{
    public sealed class GoGoLocoTests
    {
        [TestCase("Packages/gogoloco/Runtime/GoGo/GoLoco/Prefabs/VRCFury/GogoLoco All (VRCFury).prefab", true)]
        [TestCase("Packages/gogoloco/Runtime/GoGo/GoLoco/Controllers/GoLocoBase.controller", true)]
        [TestCase("Assets/GoGo/GoLoco/Controllers/GoLocoBase.controller", true)]
        [TestCase("Packages/gogolocoextra/thing.asset", false)]
        [TestCase("Assets/MyGoGo/GoLocoBase.controller", false)]
        [TestCase("", false)]
        public void GoGoLocosFilesAreThoseOfItsPackageOrItsOlderUnitypackage(string path, bool expected) =>
            Assert.AreEqual(expected, GoGoLoco.IsGoGoLocoAsset(path));

        // A package's prefab on the avatar is found by the prefab it comes from, wherever it sits; a part of the avatar can be
        // left out (face tracking leaves out the template it set up itself).
        [Test]
        public void APackagesPrefabOnTheAvatarIsFound()
        {
            string folder = "Assets/__OrbitersPackageUseTest-" + Guid.NewGuid().ToString("N");
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
                var source = new GameObject("Locomotion");
                var prefab = PrefabUtility.SaveAsPrefabAsset(source, folder + "/Locomotion.prefab");
                Object.DestroyImmediate(source);
                var avatar = new GameObject("Avatar");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, scene);
                var armature = new GameObject("Armature").transform; armature.SetParent(avatar.transform, false);
                Assert.IsNull(PackageUse.Prefab(avatar.transform, p => p.StartsWith(folder + "/", StringComparison.Ordinal)));
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, armature);
                Assert.AreEqual(instance, PackageUse.Prefab(avatar.transform, p => p.StartsWith(folder + "/", StringComparison.Ordinal)));
                Assert.IsNull(PackageUse.Prefab(avatar.transform, p => p.StartsWith(folder + "/", StringComparison.Ordinal), skip: armature));
                Assert.IsNull(PackageUse.Prefab(avatar.transform, p => p.StartsWith("Packages/gogoloco/", StringComparison.Ordinal)), "Another package's prefab is not this one's");
                Assert.IsNull(PackageUse.Component(avatar.transform, p => p.StartsWith(folder + "/", StringComparison.Ordinal)), "No VRCFury or Modular Avatar component refers to it");
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        // GoGoLoco 1.8.6 ships All (Base, Action and Sitting layers) and Beyond (with an FX layer and seats for flying), for
        // VRCFury and for Modular Avatar.
        [Test]
        public void TheInstalledVersionsAreReadFromTheirPrefabs()
        {
            if (!GoGoLoco.Installed) Assert.Ignore("GoGoLoco is not installed.");
            var variants = GoGoLoco.Variants(modularAvatar: false);
            Assert.GreaterOrEqual(variants.Count, 2);
            Assert.AreEqual("All", variants[0].Name);
            Assert.AreEqual("Beyond", variants[1].Name);
            var all = variants[0]; var beyond = variants[1];
            Assert.AreEqual(GoGoLoco.VrcFuryPrefab, all.Path);
            Assert.False(all.ModularAvatar);
            if (Orbiters.Toolkit.Editor.VRChat.VrcFury.Installed)
            {
                CollectionAssert.AreEquivalent(new[] { "Base", "Action", "Sitting" }, all.Layers);
                CollectionAssert.Contains(beyond.Layers, "FX", "Beyond adds an FX layer");
            }
            Assert.NotNull(all.Parameters);
            Assert.Greater(all.Bits, 0);
            Assert.Greater(beyond.Bits, all.Bits, "Beyond syncs its seat too");
            Assert.True(beyond.Parameters.parameters.Select(p => p.name).Contains("Go/Station/Chair"));
            Assert.That(beyond.Tagline, Does.Contain("flying"));

            var withModularAvatar = GoGoLoco.Variants(modularAvatar: true);
            CollectionAssert.AreEqual(new[] { "All", "Beyond" }, withModularAvatar.Take(2).Select(v => v.Name));
            Assert.True(withModularAvatar.All(v => v.ModularAvatar && v.Parameters != null), "Modular Avatar's prefabs share the menu's parameters");
            Assert.IsNull(GoGoLocoVariant.Read(GoGoLoco.PackageFolder + "/Runtime/GoGo/GoLoco/Prefabs/Beyond Prefab.prefab"), "a part of a version is not one");

            // Parameters the avatar already syncs are shared: most avatars sync VRCEmote.
            var scene = EditorSceneManager.NewPreviewScene();
            var parameters = ScriptableObject.CreateInstance<VRCExpressionParameters>();
            try
            {
                var avatar = new GameObject("Avatar");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, scene);
                Assert.AreEqual(all.Bits, all.BitsOn(avatar.transform));
                parameters.parameters = new[] { new VRCExpressionParameters.Parameter { name = "VRCEmote", valueType = VRCExpressionParameters.ValueType.Int, networkSynced = true } };
                avatar.AddComponent<VRCAvatarDescriptor>().expressionParameters = parameters;
                Assert.AreEqual(all.Bits - 8, all.BitsOn(avatar.transform));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); Object.DestroyImmediate(parameters); }
        }

        [Test]
        public void SwitchingVersionsSwapsThePrefabInOneUndoStep()
        {
            if (!GoGoLoco.Installed) Assert.Ignore("GoGoLoco is not installed.");
            var variants = GoGoLoco.Variants(modularAvatar: false);
            var all = variants.Single(v => v.Name == "All"); var beyond = variants.Single(v => v.Name == "Beyond");
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var avatar = new GameObject("Avatar");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, scene);
                new GameObject("Armature").transform.SetParent(avatar.transform, false);
                var original = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(all.Path), avatar.transform);
                new GameObject("Hat").transform.SetParent(avatar.transform, false);
                original.name = "Locomotion";
                original.SetActive(false);
                Assert.AreEqual("All", GoGoLoco.Inspect(avatar.transform).Variant.Name);

                Assert.True(GoGoLoco.Switch(original, beyond, out string note), note);

                Assert.IsNull(note, "nothing was changed on the old prefab");
                Assert.True(original == null, "the old prefab goes");
                var report = GoGoLoco.Inspect(avatar.transform);
                Assert.AreEqual("Beyond", report.Variant.Name);
                var swapped = report.Prefab;
                Assert.AreEqual(1, swapped.transform.GetSiblingIndex(), "where the old one was");
                Assert.AreEqual("Locomotion", swapped.name, "a name you gave it stays");
                Assert.False(swapped.activeSelf);
                Assert.AreEqual(3, avatar.transform.childCount, "nothing left behind");
                Assert.AreEqual("Switch GoGoLoco to Beyond", Undo.GetCurrentGroupName());

                Undo.PerformUndo();
                report = GoGoLoco.Inspect(avatar.transform);
                Assert.AreEqual("All", report.Variant.Name, "one Undo step puts the old version back");
                Assert.AreEqual(3, avatar.transform.childCount);
                Assert.AreEqual("Locomotion", report.Prefab.name);

                Assert.True(GoGoLoco.Switch(report.Prefab, all, out note), "the version already on is kept");
                Assert.AreEqual("All", GoGoLoco.Inspect(avatar.transform).Variant.Name);
                foreach (var t in avatar.GetComponentsInChildren<Transform>(true)) Undo.ClearUndo(t.gameObject);
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        // Rexouium 1.7 ships “LocomotionReplace”: a VRCFury Full Controller replacing the Base layer with its own locomotion.
        // It has no Go/ parameter, so it was not seen, and VRCFury stopped every upload with GoGoLoco beside it ("multiple
        // locomotion implementations").
        private static GameObject FullController(Transform parent, string name, VRCAvatarDescriptor.AnimLayerType type, bool append = false)
        {
            var api = Orbiters.Toolkit.Editor.VRChat.VrcFury.Find("com.vrcfury.api.FuryComponents");
            if (api == null) Assert.Ignore("VRCFury's API is not in this project.");
            var carrier = new GameObject(name); carrier.transform.SetParent(parent, false);
            var full = api.GetMethod("CreateFullController").Invoke(null, new object[] { carrier });
            var controller = new UnityEditor.Animations.AnimatorController { name = name };
            full.GetType().GetMethod("AddController").Invoke(full, new object[] { controller, type });
            if (append) full.GetType().GetMethod("AppendLocomotion").Invoke(full, null);
            return carrier;
        }

        [Test]
        public void AnotherVrcFuryLocomotionIsFound()
        {
            if (!Orbiters.Toolkit.Editor.VRChat.VrcFury.Installed) Assert.Ignore("VRCFury is not installed.");
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var avatar = new GameObject("Avatar");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, scene);
                avatar.AddComponent<VRCAvatarDescriptor>();
                var replace = FullController(avatar.transform, "LocomotionReplace", VRCAvatarDescriptor.AnimLayerType.Base);
                FullController(avatar.transform, "Toggles", VRCAvatarDescriptor.AnimLayerType.FX);
                FullController(avatar.transform, "Extra idle", VRCAvatarDescriptor.AnimLayerType.Base, append: true);

                CollectionAssert.AreEqual(new[] { replace }, GoGoLoco.OtherLocomotion(avatar.transform, null), "an FX controller, or one adding to the locomotion, builds beside GoGoLoco");
                CollectionAssert.AreEqual(new[] { replace }, GoGoLoco.Inspect(avatar.transform).OtherLocomotion);
                Assert.False(GoGoLoco.Inspect(avatar.transform).Foreign.Found, "not GoGoLoco: the frame says what it is instead");
                string warning = GoGoLoco.OtherLocomotionWarning(new[] { replace }, installed: false);
                StringAssert.Contains("“LocomotionReplace”", warning);
                StringAssert.Contains("VRCFury builds only one", warning);
                StringAssert.Contains("left out of uploads", warning);

                replace.tag = "EditorOnly";
                CollectionAssert.IsEmpty(GoGoLoco.OtherLocomotion(avatar.transform, null), "left out of uploads: no conflict");
                CollectionAssert.AreEqual(new[] { replace }, GoGoLoco.OtherLocomotion(avatar.transform, null, leftOut: true));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        // Adding GoGoLoco puts it in the other locomotion's place in one Undo step; removing it brings that one back.
        [Test]
        public void GoGoLocoGoesOnInTheOtherLocomotionsPlaceAndRemovingItBringsItBack()
        {
            if (!GoGoLoco.Installed || !Orbiters.Toolkit.Editor.VRChat.VrcFury.Installed) Assert.Ignore("GoGoLoco or VRCFury is not installed.");
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var avatar = new GameObject("Avatar");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, scene);
                avatar.AddComponent<VRCAvatarDescriptor>();
                var replace = FullController(avatar.transform, "LocomotionReplace", VRCAvatarDescriptor.AnimLayerType.Base);

                Undo.IncrementCurrentGroup();
                Assert.IsNull(GoGoLoco.Apply(avatar.transform));

                var report = GoGoLoco.Inspect(avatar.transform);
                Assert.IsNotNull(report.Prefab);
                Assert.AreEqual("EditorOnly", replace.tag, "left out of uploads: VRCFury builds GoGoLoco alone");
                CollectionAssert.IsEmpty(report.OtherLocomotion);

                GoGoLoco.Remove(report.Prefab);
                Assert.IsNull(GoGoLoco.Inspect(avatar.transform).Prefab);
                Assert.AreEqual("Untagged", replace.tag, "back in uploads");
                Assert.IsNull(replace.GetComponent<Orbiters.MyAvatar.MyAvatarLeftOut>(), "no mark left behind");
                foreach (var t in avatar.GetComponentsInChildren<Transform>(true)) Undo.ClearUndo(t.gameObject);
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        // Removing GoGoLoco gives back only what adding it left out, with the tag it had: a locomotion the person had tagged
        // EditorOnly themselves stays out of uploads (removal untagged every left-out locomotion).
        [Test]
        public void RemovingGoGoLocoLeavesAPersonsOwnEditorOnlyTagAlone()
        {
            if (!GoGoLoco.Installed || !Orbiters.Toolkit.Editor.VRChat.VrcFury.Installed) Assert.Ignore("GoGoLoco or VRCFury is not installed.");
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var avatar = new GameObject("Avatar");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, scene);
                avatar.AddComponent<VRCAvatarDescriptor>();
                var replace = FullController(avatar.transform, "LocomotionReplace", VRCAvatarDescriptor.AnimLayerType.Base);
                replace.tag = "Player";
                var mine = FullController(avatar.transform, "My old walk", VRCAvatarDescriptor.AnimLayerType.Sitting);
                mine.tag = "EditorOnly";

                Undo.IncrementCurrentGroup();
                Assert.IsNull(GoGoLoco.Apply(avatar.transform));
                Assert.AreEqual("EditorOnly", replace.tag);
                GoGoLoco.Remove(GoGoLoco.Inspect(avatar.transform).Prefab);

                Assert.AreEqual("Player", replace.tag, "its own tag back");
                Assert.AreEqual("EditorOnly", mine.tag, "the person's own choice stays");
                foreach (var t in avatar.GetComponentsInChildren<Transform>(true)) Undo.ClearUndo(t.gameObject);
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        // A Full Controller replacing Base on an object that carries other features or has objects under it: tagging that
        // object EditorOnly took them all out of uploads with it, the scene still showing them. My Avatar now leaves out an
        // object of its own only; otherwise nothing changes, and it says what the object also carries and what to do.
        [Test]
        public void ALocomotionSharingItsObjectIsNeverLeftOutAndNothingChanges()
        {
            if (!GoGoLoco.Installed || !Orbiters.Toolkit.Editor.VRChat.VrcFury.Installed) Assert.Ignore("GoGoLoco or VRCFury is not installed.");
            var api = Orbiters.Toolkit.Editor.VRChat.VrcFury.Find("com.vrcfury.api.FuryComponents");
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var avatar = new GameObject("Avatar");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, scene);
                avatar.AddComponent<VRCAvatarDescriptor>();

                // A host with an FX toggle of its own beside the locomotion.
                var body = FullController(avatar.transform, "Body", VRCAvatarDescriptor.AnimLayerType.Base);
                var toggles = api.GetMethod("CreateFullController").Invoke(null, new object[] { body });
                toggles.GetType().GetMethod("AddController").Invoke(toggles, new object[] { new UnityEditor.Animations.AnimatorController { name = "Toggles" }, VRCAvatarDescriptor.AnimLayerType.FX });
                AssertNothingChanges(avatar, body, "“Body”", "Full Controller for Base", "another VRCFury Full Controller");

                // A dedicated object with an accessory under it.
                Object.DestroyImmediate(body);
                var walk = FullController(avatar.transform, "Walk", VRCAvatarDescriptor.AnimLayerType.Base);
                new GameObject("Hat").transform.SetParent(walk.transform, false);
                AssertNothingChanges(avatar, walk, "“Walk”", "the object “Hat” under it");

                // One Full Controller mixing the locomotion with an FX controller.
                Object.DestroyImmediate(walk);
                var mixed = new GameObject("Mixed"); mixed.transform.SetParent(avatar.transform, false);
                var both = api.GetMethod("CreateFullController").Invoke(null, new object[] { mixed });
                both.GetType().GetMethod("AddController").Invoke(both, new object[] { new UnityEditor.Animations.AnimatorController { name = "Mixed sit" }, VRCAvatarDescriptor.AnimLayerType.Sitting });
                both.GetType().GetMethod("AddController").Invoke(both, new object[] { new UnityEditor.Animations.AnimatorController { name = "Mixed FX" }, VRCAvatarDescriptor.AnimLayerType.FX });
                AssertNothingChanges(avatar, mixed, "“Mixed”", "the FX controller in that same Full Controller");

                // On the avatar itself.
                Object.DestroyImmediate(mixed);
                var own = api.GetMethod("CreateFullController").Invoke(null, new object[] { avatar });
                own.GetType().GetMethod("AddController").Invoke(own, new object[] { new UnityEditor.Animations.AnimatorController { name = "Root walk" }, VRCAvatarDescriptor.AnimLayerType.Base });
                AssertNothingChanges(avatar, avatar, "“Avatar”", "since it is on the avatar itself");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        private static void AssertNothingChanges(GameObject avatar, GameObject host, params string[] said)
        {
            var report = GoGoLoco.Inspect(avatar.transform);
            CollectionAssert.AreEqual(new[] { host }, report.OtherLocomotion);
            Assert.NotNull(report.Shared, "the frame says why it cannot be left out");
            int children = avatar.transform.childCount;
            Undo.IncrementCurrentGroup();
            string problem = GoGoLoco.Apply(avatar.transform);
            Assert.NotNull(problem, "GoGoLoco does not go on");
            foreach (string words in said) StringAssert.Contains(words, problem);
            StringAssert.Contains("onto an object of its own", problem, "what to do");
            Assert.AreEqual("Untagged", host.tag, "nothing left out");
            Assert.IsNull(host.GetComponent<Orbiters.MyAvatar.MyAvatarLeftOut>());
            Assert.AreEqual(children, avatar.transform.childCount, "no GoGoLoco added");
            Assert.NotNull(GoGoLoco.LeaveOut(avatar.transform, report.OtherLocomotion), "“Leave it out of uploads” refuses too");
            Assert.AreEqual("Untagged", host.tag);
        }

        // Added in its place, GoGoLoco says what it left out; deleted in the Hierarchy instead of removed, what it left out
        // is still out of uploads: the frame says so and brings it back.
        [Test]
        public void WhatGoGoLocoLeftOutIsSaidAndALeftoverIsBroughtBack()
        {
            if (!GoGoLoco.Installed || !Orbiters.Toolkit.Editor.VRChat.VrcFury.Installed) Assert.Ignore("GoGoLoco or VRCFury is not installed.");
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var avatar = new GameObject("Avatar");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, scene);
                avatar.AddComponent<VRCAvatarDescriptor>();
                var replace = FullController(avatar.transform, "LocomotionReplace", VRCAvatarDescriptor.AnimLayerType.Base);
                StringAssert.Contains("“LocomotionReplace” (its VRCFury Full Controller for Base)", GoGoLoco.OtherLocomotionWarning(new[] { replace }, installed: false));

                Undo.IncrementCurrentGroup();
                Assert.IsNull(GoGoLoco.Apply(avatar.transform, new[] { replace }));
                var report = GoGoLoco.Inspect(avatar.transform);
                CollectionAssert.AreEqual(new[] { replace }, report.LeftOut, "what it left out, for the frame to say");
                Assert.IsNull(report.Shared);

                Undo.DestroyObjectImmediate(report.Prefab);
                report = GoGoLoco.Inspect(avatar.transform);
                Assert.False(report.SetUp);
                CollectionAssert.AreEqual(new[] { replace }, report.LeftOut, "still out of uploads without GoGoLoco");
                GoGoLoco.BringBack(avatar.transform);
                Assert.AreEqual("Untagged", replace.tag);
                CollectionAssert.IsEmpty(GoGoLoco.Inspect(avatar.transform).LeftOut);
                foreach (var t in avatar.GetComponentsInChildren<Transform>(true)) Undo.ClearUndo(t.gameObject);
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        // What the frame showed would be left out is what is left out, or nothing changes.
        [Test]
        public void AddingLeavesOutOnlyWhatTheFrameShowed()
        {
            if (!GoGoLoco.Installed || !Orbiters.Toolkit.Editor.VRChat.VrcFury.Installed) Assert.Ignore("GoGoLoco or VRCFury is not installed.");
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var avatar = new GameObject("Avatar");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, scene);
                avatar.AddComponent<VRCAvatarDescriptor>();
                int children = avatar.transform.childCount;
                // The frame showed a clean Add; a replacement controller came meanwhile.
                var replace = FullController(avatar.transform, "LocomotionReplace", VRCAvatarDescriptor.AnimLayerType.Base);
                string problem = GoGoLoco.Apply(avatar.transform, Array.Empty<GameObject>());
                StringAssert.Contains("changed since this was shown", problem);
                Assert.AreEqual("Untagged", replace.tag);
                Assert.AreEqual(children + 1, avatar.transform.childCount, "no GoGoLoco added");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        // An old GoGoLoco prefab under an EditorOnly parent is not uploaded: it is not GoGoLoco being on, and an active one
        // after it is the one on the avatar.
        [Test]
        public void APackagesPrefabLeftOutOfUploadsIsNotTheOneOn()
        {
            string folder = "Assets/__OrbitersPackageUseTest-" + Guid.NewGuid().ToString("N");
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
                var source = new GameObject("Locomotion");
                var prefab = PrefabUtility.SaveAsPrefabAsset(source, folder + "/Locomotion.prefab");
                Object.DestroyImmediate(source);
                var avatar = new GameObject("Avatar");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, scene);
                var shelf = new GameObject("Old"); shelf.transform.SetParent(avatar.transform, false); shelf.tag = "EditorOnly";
                var old = (GameObject)PrefabUtility.InstantiatePrefab(prefab, shelf.transform);
                Func<string, bool> ours = p => p.StartsWith(folder + "/", StringComparison.Ordinal);
                Assert.IsNull(PackageUse.Prefab(avatar.transform, ours), "left out of uploads: not on the avatar");
                var active = (GameObject)PrefabUtility.InstantiatePrefab(prefab, avatar.transform);
                Assert.AreEqual(active, PackageUse.Prefab(avatar.transform, ours), "the one uploads take");
                Assert.AreNotEqual(old, PackageUse.Prefab(avatar.transform, ours));
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void GoGoLocoIsOfferedOnHumanoidAvatarsOnly()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var prop = new GameObject("Prop");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(prop, scene);
                Assert.IsFalse(GoGoLoco.Fits(prop.transform), "Not an avatar");
                prop.AddComponent<VRCAvatarDescriptor>();
                Assert.IsFalse(GoGoLoco.Fits(prop.transform), "No humanoid rig");
                Assert.IsFalse(GoGoLoco.Fits(null));
                Assert.IsFalse(GoGoLoco.Inspect(prop.transform).SetUp);
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }
    }
}
