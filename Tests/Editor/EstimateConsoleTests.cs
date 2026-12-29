using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using Orbiters.MyAvatar.Editor.Optimization;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

namespace Orbiters.MyAvatar.Editor.Tests
{
    // Production reports (My Avatar 0.11.1 and 0.11.3): the upload estimate built every controller a VRCFury component names to
    // list its animations, and Unity printed that controller's own faults into the person's console ("Controller '…':
    // Transition '…' … uses parameter '…' which is not compatible with condition type") as My Avatar's errors, which were
    // reported. And a copy planned at a size its format cannot hold warned "uploads as it is (BC7 can't be 256 x 2)".
    public sealed class EstimateConsoleTests
    {
        private string folder;

        [SetUp] public void SetUp()
        {
            folder = "Assets/MyAvatarEstimateConsoleTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
        }

        [TearDown] public void TearDown() => AssetDatabase.DeleteAsset(folder);

        [Test]
        public void TheEstimateReadsAControllersAnimationsWithoutUnityCheckingItsTransitions()
        {
            var api = Orbiters.Toolkit.Editor.VRChat.VrcFury.Find("com.vrcfury.api.FuryComponents");
            if (api == null) Assert.Ignore("VRCFury's API is not in this project.");

            // The person's controller: a float parameter used by a bool condition, which Unity reports when it builds it.
            var controller = AnimatorController.CreateAnimatorControllerAtPath(folder + "/Hat.controller");
            controller.AddParameter("Hat", AnimatorControllerParameterType.Float);
            var clip = new AnimationClip { name = "Hat on" };
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Body", typeof(SkinnedMeshRenderer), "blendShape.Hat_Squash"),
                AnimationCurve.Constant(0f, 1f, 100f));
            AssetDatabase.CreateAsset(clip, folder + "/Hat on.anim");
            var machine = controller.layers[0].stateMachine;
            var on = machine.AddState("On");
            on.motion = clip;
            machine.AddAnyStateTransition(on).AddCondition(AnimatorConditionMode.If, 0f, "Hat");
            AssetDatabase.SaveAssets();

            var scene = EditorSceneManager.NewPreviewScene();
            var said = new List<string>();
            void Listen(string message, string stack, LogType type) { if (type != LogType.Log) said.Add(type + ": " + message); }
            try
            {
                var avatar = new GameObject("Avatar");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(avatar, scene);
                avatar.AddComponent<VRCAvatarDescriptor>();
                var body = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
                body.transform.SetParent(avatar.transform, false);
                var mesh = new Mesh { name = "Body", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
                mesh.AddBlendShapeFrame("Hat_Squash", 100f, new[] { Vector3.up, Vector3.up, Vector3.up }, null, null);
                mesh.AddBlendShapeFrame("Unused", 100f, new[] { Vector3.up, Vector3.up, Vector3.up }, null, null);
                body.sharedMesh = mesh;
                var carrier = new GameObject("Hat toggle");
                carrier.transform.SetParent(avatar.transform, false);
                var full = api.GetMethod("CreateFullController").Invoke(null, new object[] { carrier });
                full.GetType().GetMethod("AddController").Invoke(full, new object[] { controller, VRCAvatarDescriptor.AnimLayerType.FX });

                var kept = typeof(OptimizationEstimate).GetMethod("Kept", BindingFlags.NonPublic | BindingFlags.Static);
                Assert.NotNull(kept, "the estimate's kept-blendshapes reader");
                Application.logMessageReceived += Listen;
                ICollection<string> shapes;
                try
                {
                    var reader = (Func<SkinnedMeshRenderer, ICollection<string>>)kept.Invoke(null,
                        new object[] { avatar, (Func<SkinnedMeshRenderer, bool>)(_ => true), false });
                    shapes = reader(body);
                }
                finally { Application.logMessageReceived -= Listen; }

                CollectionAssert.IsEmpty(said, "the estimate printed the person's own controller faults");
                CollectionAssert.Contains(shapes, "Hat_Squash", "the toggle's animation still keeps the shape it animates");
                Object.DestroyImmediate(mesh);
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        // 512 x 4 halved for a surface map would be 256 x 2: no BC7 copy can have that size, so the plan keeps the texture's.
        [Test]
        public void ACopyIsNeverPlannedAtASizeItsFormatCantHave()
        {
            Assert.False(TextureOptimization.WholeBlocks(TextureFormat.BC7, 256, 2));
            Assert.True(TextureOptimization.WholeBlocks(TextureFormat.BC7, 512, 4));
            Assert.True(TextureOptimization.WholeBlocks(TextureFormat.ASTC_6x6, 256, 2), "ASTC pads its blocks");
            Assert.True(TextureOptimization.WholeBlocks(TextureFormat.RGBA32, 3, 1));

            var strip = new TextureOptimization.TextureState
            {
                Changeable = true, Surface = true, Width = 512, Height = 4, Format = TextureFormat.BC7, Before = 1L << 30,
            };
            var copy = TextureOptimization.Copy(strip, OptimizationPasses.HalfSurfaceMaps, 1f, false);
            Assert.True(!copy.Change || TextureOptimization.WholeBlocks(copy.Format, copy.Width, copy.Height),
                $"planned {copy.Width} x {copy.Height} {copy.Format}");

            var odd = new TextureOptimization.TextureState
            {
                Changeable = true, Surface = true, Width = 256, Height = 6, Format = TextureFormat.BC7, Before = 1L << 30,
            };
            Assert.False(TextureOptimization.Copy(odd, OptimizationPasses.HalfSurfaceMaps, 1f, false).Change, "no BC7 size of it can be made");
        }

        // A copy that cannot be made leaves the texture as it is: handled, said as a note, never a warning (which is reported).
        [Test]
        public void ASizeTheFormatCantHaveIsANoteNotAWarning()
        {
            string path = folder + "/Strip.png";
            var image = new Texture2D(160, 22, TextureFormat.RGBA32, false);
            File.WriteAllBytes(path, image.EncodeToPNG());
            Object.DestroyImmediate(image);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            var change = new TextureOptimization.TexturePlan
            {
                texture = texture, path = path, format = TextureFormat.BC7, width = 80, height = 11, linear = true,
            };
            var said = new List<string>();
            void Listen(string message, string stack, LogType type) { if (type != LogType.Log) said.Add(type + ": " + message); }
            Application.logMessageReceived += Listen;
            try { Assert.Null(UploadTextures.Copy(change)); }
            finally { Application.logMessageReceived -= Listen; }
            CollectionAssert.IsEmpty(said);
        }

        // Production report (My Avatar 0.11.17): "uploads as it is (the editor holds it at 256 x 64, smaller than its 256 x 128 copy)".
        [Test]
        public void ATextureSmallerThanItsCopyIsANoteNotAWarning()
        {
            string path = folder + "/Small.png";
            var image = new Texture2D(256, 64, TextureFormat.RGBA32, false);
            File.WriteAllBytes(path, image.EncodeToPNG());
            Object.DestroyImmediate(image);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            // A normal map is read as imported, never from its file.
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = TextureImporterType.NormalMap;
            importer.SaveAndReimport();
            var change = new TextureOptimization.TexturePlan
            {
                texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path), path = path, format = TextureFormat.BC7, width = 256, height = 128, linear = true,
            };
            var said = new List<string>();
            void Listen(string message, string stack, LogType type) { if (message.Contains("uploads as it is")) said.Add(type + ": " + message); }
            Application.logMessageReceived += Listen;
            try { Assert.Null(UploadTextures.Copy(change)); }
            finally { Application.logMessageReceived -= Listen; }
            Assert.AreEqual(1, said.Count, "said once");
            StringAssert.StartsWith("Log: ", said[0]);
            StringAssert.Contains("256 × 64", said[0]);
        }
    }
}
