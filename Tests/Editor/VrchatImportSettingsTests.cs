using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Orbiters.Toolkit.Editor.Meshes;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor.Tests
{
    // The import settings VRChat's SDK panel asks for: found as the SDK finds them (EditorOnly objects left out), fixed in
    // the importers, and nothing left for the SDK's own scans afterwards. A real FBX (written by the Toolkit) and real PNGs.
    public sealed class VrchatImportSettingsTests
    {
        private static readonly PropertyInfo Legacy =
            typeof(ModelImporter).GetProperty("legacyComputeAllNormalsFromSmoothingGroupsWhenMeshHasBlendShapes", BindingFlags.Instance | BindingFlags.NonPublic);
        private Scene scene;
        private string folder;
        private readonly List<UnityEngine.Object> owned = new List<UnityEngine.Object>();
        private int[] waiting;
        private Orbiters.Toolkit.Editor.OrbitersFeature feature;
        private string choice;

        [SetUp]
        public void SetUp()
        {
            scene = EditorSceneManager.NewPreviewScene();
            folder = "Assets/Orbiters/MyAvatar/ImportTest-" + Guid.NewGuid().ToString("N");
            TextureImport.EnsureFolder(folder);
            // The project's own avatars wait meanwhile.
            waiting = SessionState.GetIntArray(VrchatImportSettings.WaitingKey, Array.Empty<int>());
            SessionState.SetIntArray(VrchatImportSettings.WaitingKey, Array.Empty<int>());
            // On, as by default, whatever is chosen here: the choice is read from a key nobody has, and stays as it is.
            feature = Orbiters.Toolkit.Editor.OrbitersFeatures.Find(VrchatImportSettings.Feature);
            choice = feature.PrefKey;
            feature.PrefKey = "Orbiters.MyAvatar.Tests.NoChoice";
        }

        [TearDown]
        public void TearDown()
        {
            SessionState.SetIntArray(VrchatImportSettings.WaitingKey, waiting);
            feature.PrefKey = choice;
            foreach (var value in owned) if (value) UnityEngine.Object.DestroyImmediate(value);
            owned.Clear();
            AssetDatabase.DeleteAsset(folder);
            EditorSceneManager.ClosePreviewScene(scene);
        }

        [Test]
        public void WhatTheSdkAsksIsFoundAndFixed()
        {
            Assume.That(Legacy, Is.Not.Null, "this Unity has no legacy blendshape normals setting");
            string model = Model("Body");
            string skin = Texture("Skin", mips: true), flat = Texture("Flat", mips: false), preview = Texture("Preview", mips: true);
            var root = Own(new GameObject("Avatar"));
            SceneManager.MoveGameObjectToScene(root, scene);
            var body = new GameObject("Body"); body.transform.SetParent(root.transform, false);
            var skinned = body.AddComponent<SkinnedMeshRenderer>();
            skinned.sharedMesh = AssetDatabase.LoadAllAssetsAtPath(model).OfType<Mesh>().Single();
            skinned.sharedMaterials = new[] { Material(skin), Material(flat) };
            var hidden = new GameObject("Preview") { tag = "EditorOnly" }; hidden.transform.SetParent(root.transform, false);
            hidden.AddComponent<MeshRenderer>().sharedMaterial = Material(preview);

            var plan = VrchatImportSettings.Inspect(root);
            Assert.That(plan.ReadWrite, Is.EqualTo(new[] { model }));
            Assert.That(plan.BlendShapeNormals, Is.EqualTo(new[] { model }));
            Assert.That(plan.StreamingMips, Is.EqualTo(new[] { skin }), "textures without mip maps and EditorOnly objects' textures are not asked for");
            Assert.That(plan.Count, Is.EqualTo(2));
            Assert.That(plan.Describe(), Is.EqualTo("Read/Write on 1 model, legacy blendshape normals on 1 model, streaming mip maps on 1 texture"));
            Assert.That(SdkScan(root, "ScanMeshesForDisabledMeshReadWriteSetting"), Is.EqualTo(1), "the SDK finds the same model");
            Assert.That(SdkScan(root, "ScanMeshesForIncorrectBlendShapeNormalsSetting"), Is.EqualTo(1));

            var done = VrchatImportSettings.Fix(plan);
            Assert.That(done.Describe(), Is.EqualTo(plan.Describe()));
            var importer = (ModelImporter)AssetImporter.GetAtPath(model);
            Assert.That(importer.isReadable, Is.True);
            Assert.That((bool)Legacy.GetValue(importer), Is.True);
            Assert.That(((TextureImporter)AssetImporter.GetAtPath(skin)).streamingMipmaps, Is.True);
            Assert.That(((TextureImporter)AssetImporter.GetAtPath(preview)).streamingMipmaps, Is.False, "an EditorOnly object's texture is left as it is");
            Assert.That(VrchatImportSettings.Inspect(root).Empty, Is.True);
            Assert.That(SdkScan(root, "ScanMeshesForDisabledMeshReadWriteSetting"), Is.Zero, "the SDK has nothing to report");
            Assert.That(SdkScan(root, "ScanMeshesForIncorrectBlendShapeNormalsSetting"), Is.Zero);
            Assert.That(VrchatImportSettings.Fix(VrchatImportSettings.Inspect(root)).Empty, Is.True, "a second fix changes nothing");
        }

        // The freeze at the first click on a new avatar: the card says what is to be fixed, and nothing is imported.
        [UnityTest]
        public IEnumerator SelectingAnAvatarImportsAndWritesNothing()
        {
            var (root, avatar) = Avatar(EditorSceneManager.GetActiveScene(), Model("Body"), Texture("Skin", mips: true));
            var before = Files();
            Imports.Paths.Clear();
            var selected = Selection.objects;
            try
            {
                Selection.activeGameObject = root;
                // Mount the actual custom inspector on the fixture panel. Creating a second native
                // InspectorWindow can crash Unity 2022.3 during a batch repaint after other tests.
                var editor = UnityEditor.Editor.CreateEditor(avatar);
                try
                {
                    var inspector = editor.CreateInspectorGUI();
                    using var panel = new TestPanel(inspector);
                    // Also past what the card and the watch of VRChat's panel look at a little later.
                    string chip = null;
                    for (double until = EditorApplication.timeSinceStartup + 5; EditorApplication.timeSinceStartup < until;)
                    {
                        chip = inspector.Q<ImportSettingsSection>()?.Q<Label>(className: "optimize-card__chip")?.text ?? chip;
                        yield return null;
                    }
                    Assert.That(Imports.Paths, Is.Empty, "nothing is imported");
                    Assert.That(Files(), Is.EqualTo(before), "no file changes");
                    Assert.That(chip, Is.EqualTo("2 to fix"), "the card found them");
                }
                finally { UnityEngine.Object.DestroyImmediate(editor); }
            }
            finally { Selection.objects = selected; }
        }

        // In the background a few files at a time, the import settings end up as the Fix button's; somebody back at Unity
        // waits for no more than the lot under way.
        [Test]
        public void InTheBackgroundTheFilesAreFixedAFewAtATime()
        {
            string model = Model("Body"), skin = Texture("Skin", mips: true), model2 = Model("Body2"), skin2 = Texture("Skin2", mips: true);
            var (root, avatar) = Avatar(scene, model, skin);
            VrchatImportSettings.Fix(VrchatImportSettings.Inspect(Avatar(scene, model2, skin2).root));
            Assert.That(VrchatImportSettings.Await(avatar, VrchatImportSettings.Inspect(root)), Is.True);

            Assert.That(VrchatImportSettings.FixInBackground(100, active: false), Is.False, "just left");
            Assert.That(VrchatImportSettings.FixInBackground(110, active: false), Is.True);
            var left = VrchatImportSettings.Inspect(root);
            Assert.That(left.ReadWrite.Concat(left.BlendShapeNormals), Is.Empty, "the model first");
            Assert.That(left.StreamingMips, Is.EqualTo(new[] { skin }), "the texture with the next lot");
            Assert.That(VrchatImportSettings.FixInBackground(111, active: true), Is.False);
            Assert.That(VrchatImportSettings.FixInBackground(112, active: false), Is.False, "back at Unity a moment ago");
            Assert.That(VrchatImportSettings.Inspect(root).StreamingMips, Is.EqualTo(new[] { skin }));
            Assert.That(VrchatImportSettings.FixInBackground(120, active: false), Is.True);
            Assert.That(VrchatImportSettings.FixInBackground(121, active: false), Is.False, "nothing left");

            Assert.That(VrchatImportSettings.Inspect(root).Empty, Is.True);
            Assert.That(Settings(model), Is.EqualTo(Settings(model2)));
            Assert.That(Settings(skin), Is.EqualTo(Settings(skin2)));
            Assert.That(VrchatImportSettings.FixedNotes[avatar.GetInstanceID()], Is.EqualTo("VRChat's SDK asked for Read/Write on 1 model, " +
                "legacy blendshape normals on 1 model, streaming mip maps on 1 texture: fixed in their import settings."));
        }

        [Test]
        public void ACancelledFixStopsAndIsLeftToTheButton()
        {
            string model = Model("Body"), skin = Texture("Skin", mips: true);
            var (root, avatar) = Avatar(scene, model, skin);
            var done = VrchatImportSettings.FixShown(avatar, VrchatImportSettings.Inspect(root), (at, of) => at > 0);
            Assert.That(done.ReadWrite, Is.EqualTo(new[] { model }));
            Assert.That(done.StreamingMips, Is.Empty);
            var left = VrchatImportSettings.Inspect(root);
            Assert.That(left.StreamingMips, Is.EqualTo(new[] { skin }));
            Assert.That(VrchatImportSettings.Await(avatar, left), Is.False, "not by itself after a cancel");
            VrchatImportSettings.FixForSdk(root, (at, of) => throw new AssertionException("A cancelled fix reopened."));
            Assert.That(VrchatImportSettings.FixShown(avatar, left, (at, of) => false).StreamingMips, Is.EqualTo(new[] { skin }));
            Assert.That(VrchatImportSettings.Inspect(root).Empty, Is.True);
        }

        [Test]
        public void AChangedAvatarDoesNotFixTheOldTextureAfterTheModel()
        {
            string model = Model("Body"), skin = Texture("Skin", mips: true);
            var (root, avatar) = Avatar(scene, model, skin);
            var renderer = root.GetComponentInChildren<SkinnedMeshRenderer>();
            var plan = VrchatImportSettings.Inspect(root);
            var done = VrchatImportSettings.FixShown(avatar, plan, (at, of) =>
            {
                if (at != 0) renderer.sharedMaterial = null;
                return false;
            });
            Assert.That(done.ReadWrite, Is.EqualTo(new[] { model }));
            Assert.That(((TextureImporter)AssetImporter.GetAtPath(skin)).streamingMipmaps, Is.False);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LockedMetadataIsNotChangedOrRetriedInTheBackground(bool readOnly)
        {
            string skin = Texture("Locked", mips: true);
            var (root, avatar) = Avatar(scene, Model("Body"), skin);
            var meta = new FileInfo(skin + ".meta");
            var before = File.ReadAllText(meta.FullName);
            try
            {
                var plan = VrchatImportSettings.Inspect(root);
                if (readOnly) meta.IsReadOnly = true;
                using (readOnly ? null : meta.Open(FileMode.Open, FileAccess.Read, FileShare.Read))
                    Assert.That(VrchatImportSettings.Fix(plan).StreamingMips, Is.Empty);
                Assert.That(File.ReadAllText(meta.FullName), Is.EqualTo(before));
                Assert.That(((TextureImporter)AssetImporter.GetAtPath(skin)).streamingMipmaps, Is.False);
                Assert.That(VrchatImportSettings.Await(avatar, VrchatImportSettings.Inspect(root)), Is.False);
            }
            finally { if (readOnly) meta.IsReadOnly = false; }
            Assert.That(VrchatImportSettings.Fix(VrchatImportSettings.Inspect(root)).StreamingMips, Is.EqualTo(new[] { skin }));
        }

        [Test]
        public void TheSdkCanBuildBeforeTheFirstCardOrPanelPoll()
        {
            var (root, _) = Avatar(scene, Model("Body"), Texture("Skin", mips: true));
            bool enabled = feature.Default;
            try
            {
                feature.Default = false;
                VrchatImportSettings.FixForSdk(root, (at, of) => throw new AssertionException("Fixing is disabled."));
                Assert.That(VrchatImportSettings.Inspect(root).Count, Is.EqualTo(2));
            }
            finally { feature.Default = enabled; }
            VrchatImportSettings.FixForSdk(root, (at, of) => false);
            Assert.That(VrchatImportSettings.Inspect(root).Empty, Is.True);
            Imports.Paths.Clear();
            VrchatImportSettings.FixForSdk(root, (at, of) => throw new AssertionException("Nothing needs fixing."));
            Assert.That(Imports.Paths, Is.Empty);
        }

        private sealed class Imports : AssetPostprocessor
        {
            internal static readonly List<string> Paths = new List<string>();
            private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom) => Paths.AddRange(imported);
        }

        private Dictionary<string, string> Files() => Directory.GetFiles(folder).ToDictionary(f => f, f => File.GetLastWriteTimeUtc(f).Ticks + ":" + Hash128.Compute(File.ReadAllBytes(f)));

        // A file's import settings, its own GUID aside.
        private static string Settings(string path) => string.Join("\n", File.ReadAllLines(path + ".meta").Where(l => !l.StartsWith("guid:")));

        private (GameObject root, MyAvatar avatar) Avatar(Scene place, string model, string texture)
        {
            var root = Own(new GameObject("Avatar"));
            SceneManager.MoveGameObjectToScene(root, place);
            var skinned = new GameObject("Body").AddComponent<SkinnedMeshRenderer>(); skinned.transform.SetParent(root.transform, false);
            skinned.sharedMesh = AssetDatabase.LoadAllAssetsAtPath(model).OfType<Mesh>().Single();
            skinned.sharedMaterial = Material(texture);
            return (root, root.AddComponent<MyAvatar>());
        }

        // How many meshes under root one of the SDK's own scans finds (they are private: read through reflection).
        private static int SdkScan(GameObject root, string scan)
        {
            var builder = Type.GetType("VRC.SDK3A.Editor.VRCSdkControlPanelAvatarBuilder, VRC.SDK3A.Editor");
            Assume.That(builder, Is.Not.Null, "VRChat's avatar builder is not here");
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var meshes = builder.GetMethod("GetAllMeshesInGameObjectHierarchy", flags).Invoke(null, new object[] { root });
            return ((HashSet<Mesh>)builder.GetMethod(scan, flags).Invoke(null, new[] { meshes })).Count;
        }

        // A model with a blendshape, imported as many are: Read/Write off, blendshape normals calculated the new way.
        private string Model(string name)
        {
            var mesh = Own(new Mesh { name = name });
            mesh.vertices = new[] { new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector3(1f, 1f, 0f) };
            mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.one };
            mesh.SetTriangles(new[] { 0, 2, 1, 1, 2, 3 }, 0);
            mesh.RecalculateNormals();
            mesh.AddBlendShapeFrame("Smile", 100f, mesh.vertices.Select(v => new Vector3(0f, 0f, v.y * 0.2f)).ToArray(), null, null);
            var holder = Own(new GameObject(name));
            SceneManager.MoveGameObjectToScene(holder, scene);
            string path = folder + "/" + name + ".fbx";
            var written = FbxExport.Write(path, new[] { new FbxExportMesh { Transform = holder.transform, Mesh = mesh } });
            Assert.That(written.Error, Is.Null);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(path);
            importer.isReadable = false;
            importer.importBlendShapes = true;
            importer.importBlendShapeNormals = ModelImporterNormals.Calculate;
            Legacy.SetValue(importer, false);
            importer.SaveAndReimport();
            return path;
        }

        private string Texture(string name, bool mips)
        {
            var texture = Own(new Texture2D(16, 16));
            string path = folder + "/" + name + ".png";
            File.WriteAllBytes(path, texture.EncodeToPNG());
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.mipmapEnabled = mips;
            importer.streamingMipmaps = false;
            importer.SaveAndReimport();
            return path;
        }

        private Material Material(string texture)
        {
            var material = Own(new Material(Shader.Find("Standard")));
            material.mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(texture);
            return material;
        }

        private T Own<T>(T value) where T : UnityEngine.Object { owned.Add(value); return value; }
    }
}
