using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Orbiters.Toolkit.VRChat;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace Orbiters.MyAvatar.Editor.Tests
{
    // A creator's setup scene dropped on My Avatar: read apart from the open scenes, its items offered as prefabs with what
    // the scene changed on them, and what only stages them (boards, lights, cameras, EditorOnly objects, demo avatars) left
    // out. Scenes, prefabs and meshes live in a temporary folder removed afterwards.
    public sealed class AccessorySceneTests
    {
        private string folder;
        private Scene preview;
        private readonly List<GameObject> owned = new List<GameObject>();

        [SetUp] public void SetUp()
        {
            folder = "Assets/MyAvatarSceneTest-" + System.Guid.NewGuid().ToString("N").Substring(0, 8);
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            preview = EditorSceneManager.NewPreviewScene();
            hadDropFolder = AssetDatabase.IsValidFolder(AccessoryImport.Folder);
            dropFolders = hadDropFolder ? new HashSet<string>(AssetDatabase.GetSubFolders(AccessoryImport.Folder)) : new HashSet<string>();
        }

        [TearDown] public void TearDown()
        {
            foreach (var go in owned) if (go) { Undo.ClearUndo(go); UnityEngine.Object.DestroyImmediate(go); }
            owned.Clear();
            foreach (var scene in scenes) EditorSceneManager.ClosePreviewScene(scene);
            scenes.Clear();
            EditorSceneManager.ClosePreviewScene(preview);
            // Only the folder this test created.
            if (folder.StartsWith("Assets/MyAvatarSceneTest-", StringComparison.Ordinal) && AssetDatabase.IsValidFolder(folder)) AssetDatabase.DeleteAsset(folder);
        }

        private Material Material(string name)
        {
            var material = new Material(Shader.Find("Standard")) { name = name };
            AssetDatabase.CreateAsset(material, folder + "/" + name + ".mat");
            return material;
        }

        private Mesh Mesh(string name)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(new List<Vector3> { Vector3.zero, Vector3.up, Vector3.right });
            mesh.SetUVs(0, new List<Vector2> { Vector2.zero, Vector2.up, Vector2.right });
            mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
            AssetDatabase.CreateAsset(mesh, folder + "/" + name + ".asset");
            return mesh;
        }

        // An item as creators ship it: a root holding a mesh ("Strands") drawn with the given material.
        private GameObject Prefab(string name, Material material = null)
        {
            var root = new GameObject(name);
            SceneManager.MoveGameObjectToScene(root, preview);
            var strands = new GameObject("Strands"); strands.transform.SetParent(root.transform, false);
            strands.AddComponent<MeshFilter>().sharedMesh = Mesh(name + " mesh");
            strands.AddComponent<MeshRenderer>().sharedMaterial = material ?? Material(name + " default");
            var asset = PrefabUtility.SaveAsPrefabAsset(root, folder + "/" + name + ".prefab");
            UnityEngine.Object.DestroyImmediate(root);
            return asset;
        }

        // A scene as read from its file: built in a preview scene of its own, closed after the test.
        private readonly List<Scene> scenes = new List<Scene>();
        private Scene Scene(Action<Scene> build)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            scenes.Add(scene);
            build(scene);
            return scene;
        }

        // A scene file as Unity writes it (preview scenes cannot be saved, and the Test Runner's untitled scene allows no
        // other): instances of prefabs, each with the material of its renderer changed in the scene to the material of that
        // GUID, and, when asked, the scene's own lighting (red fog, magenta ambient light).
        private string SceneFile(string name, bool lighting, params (GameObject prefab, string material)[] instances)
        {
            var yaml = new System.Text.StringBuilder("%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n");
            if (lighting)
                yaml.Append("--- !u!104 &2\nRenderSettings:\n  m_ObjectHideFlags: 0\n  serializedVersion: 9\n  m_Fog: 1\n  m_FogColor: {r: 1, g: 0, b: 0, a: 1}\n" +
                            "  m_AmbientSkyColor: {r: 1, g: 0, b: 1, a: 1}\n  m_AmbientMode: 3\n");
            for (int i = 0; i < instances.Length; i++)
            {
                Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(instances[i].prefab.GetComponentInChildren<MeshRenderer>(), out string guid, out long renderer), Is.True);
                yaml.Append($"--- !u!1001 &{1000 + i}\nPrefabInstance:\n  m_ObjectHideFlags: 0\n  serializedVersion: 2\n" +
                            "  m_Modification:\n    serializedVersion: 3\n    m_TransformParent: {fileID: 0}\n    m_Modifications:\n" +
                            $"    - target: {{fileID: {renderer}, guid: {guid}, type: 3}}\n      propertyPath: m_Materials.Array.data[0]\n      value: \n" +
                            $"      objectReference: {{fileID: 2100000, guid: {instances[i].material}, type: 2}}\n" +
                            "    m_RemovedComponents: []\n    m_RemovedGameObjects: []\n    m_AddedGameObjects: []\n    m_AddedComponents: []\n" +
                            $"  m_SourcePrefab: {{fileID: 100100000, guid: {guid}, type: 3}}\n");
            }
            string path = folder + "/" + name + ".unity";
            System.IO.File.WriteAllText(System.IO.Path.Combine(AccessoryImport.ProjectRoot, path), yaml.ToString());
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            return path;
        }

        private string SceneFile(string name, GameObject prefab, Material material) => SceneFile(name, false, (prefab, Guid(material)));

        private static string Guid(UnityEngine.Object asset) => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset));

        private static GameObject Place(GameObject prefab, Scene scene, Transform parent = null)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            if (parent) instance.transform.SetParent(parent, false);
            return instance;
        }

        private static GameObject Add(string name, Scene scene)
        {
            var go = new GameObject(name);
            SceneManager.MoveGameObjectToScene(go, scene);
            return go;
        }

        private string Out => folder + "/Items";

        // An avatar of its own name in the preview scene: its menu icons go to a folder of that name, removed afterwards.
        private string avatarName;
        private GameObject Avatar()
        {
            avatarName = "SceneTestAvatar-" + folder.Substring(folder.Length - 8);
            var root = new GameObject(avatarName); owned.Add(root);
            SceneManager.MoveGameObjectToScene(root, preview);
            root.AddComponent<MyAvatar>();
            return root;
        }

        // The drop folders this test made and the avatar's menu icons: only those that were not there before it.
        private HashSet<string> dropFolders;
        private void RemoveDropFolders()
        {
            if (AssetDatabase.IsValidFolder(AccessoryImport.Folder))
                foreach (var made in AssetDatabase.GetSubFolders(AccessoryImport.Folder).Where(f => dropFolders == null || !dropFolders.Contains(f)).ToList())
                    AssetDatabase.DeleteAsset(made);
            if (AssetDatabase.IsValidFolder(AccessoryImport.Folder) && AssetDatabase.FindAssets("", new[] { AccessoryImport.Folder }).Length == 0 && !hadDropFolder)
                AssetDatabase.DeleteAsset(AccessoryImport.Folder);
            string icons = "Assets/Orbiters/Accessory Icons/" + avatarName;
            if (avatarName != null && AssetDatabase.IsValidFolder(icons)) AssetDatabase.DeleteAsset(icons);
        }
        private bool hadDropFolder;

        // The Spiky hair's scene in small: the hair with a material and a PhysBone added in the scene, a second hair left as
        // it is, a guide board (a built-in plane), a light, a camera, an EditorOnly copy, and a demo avatar wearing a hat.
        private Scene SetupScene(GameObject hair, GameObject shortHair, GameObject hat, Material configured)
        {
            return Scene(scene =>
            {
                var placed = Place(hair, scene);
                var strands = placed.transform.Find("Strands");
                strands.GetComponent<MeshRenderer>().sharedMaterial = configured;
                strands.gameObject.AddComponent<VRCPhysBone>().rootTransform = strands;
                Place(shortHair, scene);
                var board = GameObject.CreatePrimitive(PrimitiveType.Plane); board.name = "Guide and credits";
                SceneManager.MoveGameObjectToScene(board, scene);
                Add("Directional Light", scene).AddComponent<Light>();
                Add("Main Camera", scene).AddComponent<Camera>();
                var editorOnly = Place(hair, scene); editorOnly.tag = "EditorOnly";
                var demo = Add("Demo avatar", scene);
                demo.AddComponent<VRCAvatarDescriptor>();
                var body = Add("Body", scene); body.transform.SetParent(demo.transform, false);
                body.AddComponent<MeshFilter>().sharedMesh = Mesh("Demo body");
                body.AddComponent<MeshRenderer>().sharedMaterial = Material("Demo skin");
                var head = Add("Head", scene); head.transform.SetParent(demo.transform, false);
                Place(hat, scene, head.transform);
            });
        }

        [Test] public void ASetupSceneOffersItsItemsWithWhatTheSceneChanged()
        {
            var configured = Material("Hair configured");
            GameObject hair = Prefab("Hair"), shortHair = Prefab("Hair Short"), hat = Prefab("Hat");
            var scene = SetupScene(hair, shortHair, hat, configured);
            var notes = new List<string>();

            var items = AccessoryScenes.Items(scene, "Setup.unity", Out, new List<string>(), notes);

            Assert.That(notes, Is.Empty, string.Join("\n", notes));
            Assert.That(items.Count, Is.EqualTo(3), string.Join("\n", items));
            // Left as it is in the scene: the prefab itself, and the hat the demo avatar wears.
            Assert.That(items, Does.Contain(AssetDatabase.GetAssetPath(shortHair)));
            Assert.That(items, Does.Contain(AssetDatabase.GetAssetPath(hat)));
            // Changed in the scene: a variant of the hair keeping the scene's material and PhysBone.
            string variant = items.Single(p => p.StartsWith(Out + "/", StringComparison.Ordinal));
            var saved = AssetDatabase.LoadAssetAtPath<GameObject>(variant);
            Assert.That(PrefabUtility.GetPrefabAssetType(saved), Is.EqualTo(PrefabAssetType.Variant));
            Assert.That(AccessoryCandidates.Origin(saved), Is.EqualTo(AssetDatabase.GetAssetPath(hair)));
            var strands = saved.transform.Find("Strands");
            Assert.That(strands.GetComponent<MeshRenderer>().sharedMaterial, Is.EqualTo(configured));
            Assert.That(strands.GetComponent<VRCPhysBone>().rootTransform, Is.EqualTo(strands), "the PhysBone keeps its bones");
        }

        // The hair's prefab and a scene that configures it: the scene's item, and no duplicate of the prefab it is made of.
        [Test] public void TheItemsMadeOfAPrefabHideThatPrefab()
        {
            var configured = Material("Hair configured");
            GameObject hair = Prefab("Hair"), shortHair = Prefab("Hair Short"), hat = Prefab("Hat");
            var items = AccessoryScenes.Items(SetupScene(hair, shortHair, hat, configured), "Setup.unity", Out, new List<string>(), new List<string>());
            var choice = AccessoryCandidates.Choose(items.Concat(new[] { AssetDatabase.GetAssetPath(hair), AssetDatabase.GetAssetPath(shortHair) }));
            Assert.That(choice.all.Select(c => c.path), Does.Not.Contain(AssetDatabase.GetAssetPath(hair)));
            Assert.That(choice.all.Count, Is.EqualTo(3), string.Join("\n", choice.all.Select(c => c.path)));
            Assert.That(choice.rivals.Count, Is.EqualTo(2), "several different items: the user picks");
        }

        // A copy of the avatar's own base in the scene is left out, said in a note; what it wears is still offered.
        [Test] public void TheAvatarsOwnModelInASceneIsLeftOutButNotWhatItWears()
        {
            GameObject body = Prefab("Base body"), hat = Prefab("Hat");
            var scene = Scene(s =>
            {
                var copy = Place(body, s);
                Place(hat, s, copy.transform.Find("Strands"));
            });
            var notes = new List<string>();
            var items = AccessoryScenes.Items(scene, "Base.unity", Out, new List<string> { AssetDatabase.GetAssetPath(body) }, notes);
            Assert.That(items, Is.EqualTo(new[] { AssetDatabase.GetAssetPath(hat) }));
            Assert.That(notes.Single(), Does.Contain("own model"));
        }

        // A scene holding only staging says it holds nothing to put on.
        [Test] public void ASceneOfOnlyGuidesHoldsNothing()
        {
            var scene = Scene(s =>
            {
                var board = GameObject.CreatePrimitive(PrimitiveType.Quad); SceneManager.MoveGameObjectToScene(board, s);
                Add("Light", s).AddComponent<Light>();
            });
            var notes = new List<string>();
            Assert.That(AccessoryScenes.Items(scene, "Guides.unity", Out, new List<string>(), notes), Is.Empty);
            Assert.That(notes.Single(), Does.EndWith(AccessoryScenes.Nothing));
        }

        // A scene file is read apart from the open scenes, which stay as they were; the material the scene gives its item
        // comes with it.
        [Test] public void ASceneFileIsReadWithoutTouchingTheOpenScenes()
        {
            var configured = Material("Hair configured");
            var hair = Prefab("Hair");
            string path = SceneFile("Setup", hair, configured);
            int open = SceneManager.sceneCount;
            bool dirty = SceneManager.GetActiveScene().isDirty;
            var notes = new List<string>();
            var items = AccessoryScenes.Items(path, Out, new List<string>(), notes);
            Assert.That(SceneManager.sceneCount, Is.EqualTo(open), "not opened in the Hierarchy");
            Assert.That(SceneManager.GetActiveScene().isDirty, Is.EqualTo(dirty), "the open scene is not changed");
            Assert.That(notes, Is.Empty, string.Join("\n", notes));
            var saved = AssetDatabase.LoadAssetAtPath<GameObject>(items.Single());
            Assert.That(saved.GetComponentInChildren<MeshRenderer>().sharedMaterial, Is.EqualTo(configured));
        }

        // A scene made of files the project does not have offers nothing of them and says what to do.
        [Test] public void ObjectsMadeOfMissingFilesAreSaid()
        {
            var gone = Prefab("Gone");
            string path = SceneFile("Missing", gone, Material("Any"));
            AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(gone));
            // Unity says what is missing in the Console as it reads the scene.
            LogAssert.ignoreFailingMessages = true;
            var notes = new List<string>();
            Assert.That(AccessoryScenes.Items(path, Out, new List<string>(), notes), Is.Empty);
            Assert.That(notes.Single(), Does.Contain("does not have"));
        }

        // A scene is an accessory drop (not "not supported"), and its drop event says it came from a setup scene.
        [Test] public void ASceneRoutesAsAnAccessory()
        {
            string scene = SceneFile("Alone", Prefab("Hat"), Material("Any"));
            string root = AccessoryImport.ProjectRoot;
            Assert.That(AccessoryImport.HoldsAccessory(new[] { scene }, root), Is.True);
            Assert.That(AccessoryImport.HoldsAccessory(new[] { folder }, root), Is.True, "in a folder too");
            var drop = AccessoryImport.Expand(new[] { scene }, root, System.IO.Path.Combine(AccessoryImport.Staging, "scene-test"));
            Assert.That(drop.assets, Does.Contain(scene));
            Assert.That(drop.refused, Is.Empty);
            Assert.That(DropLog.Write(new DropRecord { census = "1 file", route = AccessoryScenes.Route }), Does.Contain("route: " + AccessoryScenes.Route));
        }

        // A root that only organises the scene ("Setup" holding everything): looked into, so its demo avatar, guide board
        // and EditorOnly copy stay out and the product and what the avatar wears are the items.
        [Test] public void AnOrganizingRootIsLookedInto()
        {
            var configured = Material("Hair configured");
            GameObject hair = Prefab("Hair"), hat = Prefab("Hat");
            var scene = Scene(s =>
            {
                var setup = Add("Setup", s);
                var placed = Place(hair, s, setup.transform);
                var renderer = placed.transform.Find("Strands").GetComponent<MeshRenderer>();
                renderer.sharedMaterial = configured;
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                var board = GameObject.CreatePrimitive(PrimitiveType.Plane); SceneManager.MoveGameObjectToScene(board, s); board.transform.SetParent(setup.transform);
                var editorOnly = Place(hair, s, setup.transform); editorOnly.tag = "EditorOnly";
                var demo = Add("Demo avatar", s); demo.transform.SetParent(setup.transform);
                demo.AddComponent<VRCAvatarDescriptor>();
                var body = Add("Body", s); body.transform.SetParent(demo.transform, false);
                body.AddComponent<MeshFilter>().sharedMesh = Mesh("Demo body");
                body.AddComponent<MeshRenderer>().sharedMaterial = Material("Demo skin");
                Place(hat, s, demo.transform);
            });
            var notes = new List<string>();
            var items = AccessoryScenes.Items(scene, "Setup.unity", Out, new List<string>(), notes);
            Assert.That(notes, Is.Empty, string.Join("\n", notes));
            Assert.That(items.Count, Is.EqualTo(2), string.Join("\n", items));
            Assert.That(items, Does.Contain(AssetDatabase.GetAssetPath(hat)));
            var saved = AssetDatabase.LoadAssetAtPath<GameObject>(items.Single(p => p.StartsWith(Out + "/", StringComparison.Ordinal)));
            Assert.That(AccessoryCandidates.Origin(saved), Is.EqualTo(AssetDatabase.GetAssetPath(hair)), "the product, not the Setup root");
            Assert.That(saved.GetComponentsInChildren<Renderer>(true).Length, Is.EqualTo(1), "nothing of the staging came along");
        }

        // The hair's PhysBone refers to a collider under another root that draws nothing: the collider comes with it and is
        // still its collider once put on. One on the demo avatar cannot come, and the outcome says so.
        [Test] public void AnItemKeepsTheSceneObjectsItRefersTo()
        {
            var hair = Prefab("Hair");
            var scene = Scene(s =>
            {
                var placed = Place(hair, s);
                var strands = placed.transform.Find("Strands");
                var colliders = Add("Colliders", s);
                var head = Add("Head collider", s); head.transform.SetParent(colliders.transform, false); head.transform.position = new Vector3(0, 1.5f, 0);
                var demo = Add("Demo avatar", s); demo.AddComponent<VRCAvatarDescriptor>();
                var neck = Add("Neck collider", s); neck.transform.SetParent(demo.transform, false);
                var bone = strands.gameObject.AddComponent<VRCPhysBone>();
                bone.rootTransform = strands;
                bone.colliders = new List<VRC.Dynamics.VRCPhysBoneColliderBase> { head.AddComponent<VRCPhysBoneCollider>(), neck.AddComponent<VRCPhysBoneCollider>() };
            });
            var notes = new List<string>();
            string path = AccessoryScenes.Items(scene, "Setup.unity", Out, new List<string>(), notes).Single();
            Assert.That(notes.Single(), Does.Contain("refers to 1 object of Setup.unity that could not come with it"));

            var root = Avatar();
            var task = AccessoryService.InstallPathAsync(root.GetComponent<MyAvatar>(), path);
            Assert.That(task.IsCompleted && !task.IsFaulted, Is.True, task.Exception?.ToString());
            var installed = root.GetComponentsInChildren<OrbitersAttachment>(true).Single();
            var physBone = installed.GetComponentInChildren<VRCPhysBone>(true);
            Assert.That(physBone.colliders[0], Is.Not.Null);
            Assert.That(physBone.colliders[0].transform.IsChildOf(installed.transform), Is.True, "the collider came with the hair");
            Assert.That(installed.transform.InverseTransformPoint(physBone.colliders[0].transform.position).y, Is.EqualTo(1.5f).Within(.001f), "where it was in the scene");
            RemoveDropFolders();
        }

        // An item whose material is a file the project does not have is not offered as whole: it is said missing.
        [Test] public void AnItemWithAMissingMaterialIsSaid()
        {
            var hair = Prefab("Hair");
            string path = SceneFile("Missing material", false, (hair, "0123456789abcdef0123456789abcdef"));
            LogAssert.ignoreFailingMessages = true;
            var notes = new List<string>();
            Assert.That(AccessoryScenes.Items(path, Out, new List<string>(), notes), Is.Empty);
            Assert.That(notes.Single(), Does.Contain("does not have"));
        }

        // A scene from outside the project whose files the project does not have (a ZIP or folder holding the scene and the
        // prefab it uses, never imported): nothing is put on from it, and the field says to import its package.
        [UnityTest] public IEnumerator AnOutsideSceneWithoutItsFilesIsRefusedTruthfully()
        {
            var hair = Prefab("Hair");
            string inProject = SceneFile("Outside", hair, Material("Any"));
            string outside = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MyAvatarSceneDrop-" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(outside);
            var yaml = System.IO.File.ReadAllText(System.IO.Path.Combine(AccessoryImport.ProjectRoot, inProject)).Replace(Guid(hair), "fedcba9876543210fedcba9876543210");
            System.IO.File.WriteAllText(System.IO.Path.Combine(outside, "Setup.unity"), yaml);
            var root = Avatar();
            var avatar = root.GetComponent<MyAvatar>();
            LogAssert.ignoreFailingMessages = true;
            try
            {
                yield return Wait(AccessoryService.DropAsync(avatar, new[] { outside }, (_, __) => { }, CancellationToken.None));
                Assert.That(root.GetComponentsInChildren<OrbitersAttachment>(true), Is.Empty);
                Assert.That(avatar.accessoryNotes.Any(n => n.text.Contains("does not have") && n.text.Contains("Import the package")), Is.True,
                    string.Join("\n", avatar.accessoryNotes.Select(n => n.text)));
            }
            finally
            {
                System.IO.Directory.Delete(outside, true);
                UnityEngine.Object.DestroyImmediate(root);
                RemoveDropFolders();
            }
        }

        // A .unitypackage goes through Unity's import, which keeps its files' GUIDs: its review brings the scene and what the
        // scene uses together.
        [UnityTest] public IEnumerator APackageBringsItsSceneWithWhatItUses()
        {
            var configured = Material("Hair configured");
            var hair = Prefab("Hair");
            string scene = SceneFile("Packaged", hair, configured);
            string package = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MyAvatarScenePackage-" + System.Guid.NewGuid().ToString("N") + ".unitypackage");
            string staging = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MyAvatarScenePackageReview-" + System.Guid.NewGuid().ToString("N"));
            AssetDatabase.ExportPackage(new[] { scene, AssetDatabase.GetAssetPath(hair), AssetDatabase.GetAssetPath(configured) }, package, ExportPackageOptions.Default);
            try
            {
                var review = AccessoryImport.ReviewAsync(package, staging, CancellationToken.None);
                yield return Wait(review);
                Assert.That(review.Result.refused, Is.Null);
                Assert.That(review.Result.guids, Does.Contain(Guid(AssetDatabase.LoadAssetAtPath<SceneAsset>(scene))));
                Assert.That(review.Result.guids, Does.Contain(Guid(hair)));
                Assert.That(review.Result.package, Is.Not.Null, "the scene and its prefab are imported together, with their GUIDs");
            }
            finally
            {
                System.IO.File.Delete(package);
                if (System.IO.Directory.Exists(staging)) System.IO.Directory.Delete(staging, true);
            }
        }

        // A loose scene too large for a setup is not read; a drop reads a bounded number of scenes.
        [Test] public void ScenesAreBounded()
        {
            string outside = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MyAvatarSceneBounds-" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(outside);
            try
            {
                using (var big = System.IO.File.Create(System.IO.Path.Combine(outside, "Big.unity"))) big.SetLength(AccessoryScenes.MaxSceneBytes + 1);
                var drop = AccessoryImport.Expand(new[] { System.IO.Path.Combine(outside, "Big.unity") }, AccessoryImport.ProjectRoot, System.IO.Path.Combine(outside, "staging"));
                Assert.That(drop.scenes, Is.Empty);
                Assert.That(drop.refused.Single(), Does.Contain("too large"));
                System.IO.File.Delete(System.IO.Path.Combine(outside, "Big.unity"));
                for (int i = 0; i <= AccessoryScenes.MaxScenes; i++) System.IO.File.WriteAllText(System.IO.Path.Combine(outside, "Setup " + i + ".unity"), "%YAML 1.1\n");
                drop = AccessoryImport.Expand(new[] { outside }, AccessoryImport.ProjectRoot, System.IO.Path.Combine(outside, "staging"));
                Assert.That(drop.scenes.Count, Is.EqualTo(AccessoryScenes.MaxScenes));
                Assert.That(drop.refused.Single(), Does.Contain("setup scenes at most"));
            }
            finally { System.IO.Directory.Delete(outside, true); }
        }

        // An item Unity could not save is said as such, not as an empty scene; item names are bounded to fit Windows paths.
        [Test] public void ASaveThatFailsIsSaidAndNamesAreBounded()
        {
            var configured = Material("Hair configured");
            var hair = Prefab("Hair");
            Scene Changed() => Scene(s =>
            {
                var placed = Place(hair, s);
                placed.name = new string('h', 300);
                var renderer = placed.transform.Find("Strands").GetComponent<MeshRenderer>();
                renderer.sharedMaterial = configured;
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            });
            var notes = new List<string>();
            var saved = AccessoryScenes.Items(Changed(), "Setup.unity", Out, new List<string>(), notes).Single();
            Assert.That(System.IO.Path.GetFileNameWithoutExtension(saved).Length, Is.LessThanOrEqualTo(64));
            // A folder so deep that no item file fits a Windows path.
            int room = 246 - System.IO.Path.GetFullPath(folder).Length - 1;
            string deep = folder + "/" + new string('d', room);
            notes.Clear();
            Assert.That(AccessoryScenes.Items(Changed(), "Setup.unity", deep, new List<string>(), notes), Is.Empty);
            Assert.That(notes.Single(), Does.Contain("could not be saved as a prefab"));
            Assert.That(notes.Single(), Does.Not.Contain(AccessoryScenes.Nothing));
        }

        // A choice ends with only what was put on: the items not chosen go, and a second drop of the same scene leaves no
        // copy of what the avatar already wears.
        [UnityTest] public IEnumerator ItemsNotChosenGoWhenTheChoiceEnds()
        {
            GameObject hair = Prefab("Hair"), shortHair = Prefab("Hair Short");
            Material red = Material("Red"), blue = Material("Blue");
            string scene = SceneFile("Two", false, (hair, Guid(red)), (shortHair, Guid(blue)));
            var root = Avatar();
            var avatar = root.GetComponent<MyAvatar>();
            try
            {
                yield return Wait(AccessoryService.DropAsync(avatar, new[] { scene }, (_, __) => { }, CancellationToken.None));
                var options = AccessoryService.PendingOptions(avatar, out _).Select(o => o.value).ToList();
                Assert.That(options.Count, Is.EqualTo(2));
                string chosen = options.Single(o => System.IO.Path.GetFileNameWithoutExtension(o) == "Hair"), other = options.Single(o => o != chosen);
                yield return Wait(AccessoryService.ChooseAsync(avatar, chosen, (_, __) => { }, CancellationToken.None));
                AccessoryService.DismissChoice(avatar);
                Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(chosen), Is.Not.Null, "what was put on stays");
                Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(other), Is.Null, "what was not chosen is gone");

                yield return Wait(AccessoryService.DropAsync(avatar, new[] { scene }, (_, __) => { }, CancellationToken.None));
                var again = AccessoryService.PendingOptions(avatar, out _).Select(o => o.value).Single(o => System.IO.Path.GetFileNameWithoutExtension(o) == "Hair");
                yield return Wait(AccessoryService.ChooseAsync(avatar, again, (_, __) => { }, CancellationToken.None));
                AccessoryService.DismissChoice(avatar);
                Assert.That(root.GetComponentsInChildren<OrbitersAttachment>(true).Length, Is.EqualTo(1));
                Assert.That(avatar.accessoryNotes.Single(n => !string.IsNullOrEmpty(n.duplicate)).duplicate, Is.EqualTo(chosen), "Replace or Add another uses the copy already worn");
                string second = again.Substring(0, again.LastIndexOf('/'));
                Assert.That(!AssetDatabase.IsValidFolder(second) || AssetDatabase.FindAssets("t:Prefab", new[] { second }).Length == 0, Is.True, "no second copy left");
            }
            finally { UnityEngine.Object.DestroyImmediate(root); RemoveDropFolders(); }
        }

        // Reading a scene file leaves the open scenes as they are: their lighting, the active scene, the selection.
        [Test] public void ReadingASceneLeavesTheEditorAsItWas()
        {
            var hair = Prefab("Hair");
            string path = SceneFile("Lit", true, (hair, Guid(Material("Any"))));
            var active = SceneManager.GetActiveScene();
            bool fog = RenderSettings.fog;
            Color fogColor = RenderSettings.fogColor, ambient = RenderSettings.ambientSkyColor;
            var mode = RenderSettings.ambientMode;
            var selection = Selection.objects;
            int open = SceneManager.sceneCount;
            bool dirty = active.isDirty;
            AccessoryScenes.Items(path, Out, new List<string>(), new List<string>());
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(active));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(open));
            Assert.That(active.isDirty, Is.EqualTo(dirty));
            Assert.That(RenderSettings.fog, Is.EqualTo(fog));
            Assert.That(RenderSettings.fogColor, Is.EqualTo(fogColor));
            Assert.That(RenderSettings.ambientSkyColor, Is.EqualTo(ambient));
            Assert.That(RenderSettings.ambientMode, Is.EqualTo(mode));
            Assert.That(Selection.objects, Is.EqualTo(selection));
        }

        // A scene that is also open in the Hierarchy, with unsaved edits there: what is read is the file, and the open scene
        // keeps its edits and stays dirty.
        [Test] public void ASceneOpenInTheHierarchyIsReadFromItsFile()
        {
            var configured = Material("Hair configured");
            var hair = Prefab("Hair");
            string path = SceneFile("Open", hair, configured);
            Scene open;
            try { open = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive); }
            catch (InvalidOperationException ex) { Assert.Inconclusive("The Test Runner's scene allows no other open scene here: " + ex.Message); return; }
            try
            {
                var edited = open.GetRootGameObjects().Single();
                edited.name = "Edited in the Hierarchy";
                EditorSceneManager.MarkSceneDirty(open);
                var notes = new List<string>();
                var items = AccessoryScenes.Items(path, Out, new List<string>(), notes);
                Assert.That(notes, Is.Empty, string.Join("\n", notes));
                Assert.That(System.IO.Path.GetFileNameWithoutExtension(items.Single()), Is.EqualTo("Hair"), "read from the file");
                Assert.That(open.isLoaded && open.isDirty, Is.True);
                Assert.That(open.GetRootGameObjects().Single().name, Is.EqualTo("Edited in the Hierarchy"));
            }
            finally { EditorSceneManager.CloseScene(open, true); }
        }

        private static IEnumerator Wait(Task task)
        {
            double deadline = EditorApplication.timeSinceStartup + 30;
            while (!task.IsCompleted && EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.That(task.IsCompleted, Is.True, "Task did not finish.");
            if (task.IsFaulted) throw task.Exception.GetBaseException();
        }

        // Dropped on the avatar, the scene's one item is put on with the scene's material, one drop event saying it came
        // from a setup scene; the item's prefab copy stays in the drop's folder while it is worn.
        [UnityTest] public IEnumerator DroppingASetupScenePutsOnItsItem()
        {
            var configured = Material("Hair configured");
            var hair = Prefab("Hair");
            string scene = SceneFile("One item", hair, configured);
            var root = Avatar();
            var avatar = root.GetComponent<MyAvatar>();
            var lines = new List<string>();
            Action<string> listen = lines.Add;
            DropLog.Written += listen;
            string item = null;
            try
            {
                var drop = AccessoryService.DropAsync(avatar, new[] { scene }, (_, __) => { }, CancellationToken.None, new DropRecord { census = "1 file", route = "accessory" });
                yield return Wait(drop);
                var installed = avatar.GetComponentsInChildren<OrbitersAttachment>(true).Single();
                var strands = installed.transform.Find("Strands");
                Assert.That(strands.GetComponent<MeshRenderer>().sharedMaterial, Is.EqualTo(configured));
                item = AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(installed.gameObject));
                StringAssert.StartsWith(AccessoryImport.Folder + "/", item);
                Assert.That(avatar.accessoryStatus, Does.StartWith("Hair "));
                Assert.That(lines.Count, Is.EqualTo(1), string.Join("\n", lines));
                StringAssert.Contains("route: " + AccessoryScenes.Route + " · 1 applied", lines[0]);
                StringAssert.EndsWith("reason: none", lines[0]);
                // One Undo takes the item off; its prefab stays for Redo (unused generated files go later, set aside).
                Undo.PerformUndo();
                Assert.That(avatar.GetComponentsInChildren<OrbitersAttachment>(true), Is.Empty);
                Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(item), Is.Not.Null);
            }
            finally
            {
                DropLog.Written -= listen;
                foreach (var job in AccessoryService.Saved()) AccessoryService.Forget(job);
                // The drop's own folder (a prefab copy), removed with the avatar.
                UnityEngine.Object.DestroyImmediate(root);
                RemoveDropFolders();
            }
        }
    }
}
