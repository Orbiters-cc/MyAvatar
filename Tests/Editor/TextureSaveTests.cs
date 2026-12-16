using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Orbiters.MyAvatar.Editor.Tests
{
    public sealed class TextureSaveTests
    {
        private Func<string, string, string> origPrompt;
        private Func<Scene, string, bool> origSaveScene;
        private Action origSaveAssets;
        private Func<HashSet<string>, string, string, Task<TextureChanges.SaveResult>> origCommit;
        private string tempFolder;

        [SetUp]
        public void SetUp()
        {
            origPrompt = TextureChanges.PromptSaveScenePath;
            origSaveScene = TextureChanges.SaveSceneToPath;
            origSaveAssets = TextureChanges.SaveProjectAssets;
            origCommit = TextureChanges.CommitCheckpoint;
            tempFolder = "Assets/Orbiters/MyAvatar/TestTemp_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Directory.CreateDirectory(tempFolder);
            AssetDatabase.Refresh();
        }

        [TearDown]
        public void TearDown()
        {
            TextureChanges.PromptSaveScenePath = origPrompt;
            TextureChanges.SaveSceneToPath = origSaveScene;
            TextureChanges.SaveProjectAssets = origSaveAssets;
            TextureChanges.CommitCheckpoint = origCommit;
            if (!string.IsNullOrEmpty(tempFolder) && AssetDatabase.IsValidFolder(tempFolder))
                AssetDatabase.DeleteAsset(tempFolder);
        }

        [Test]
        public void UnsavedSceneSaveAsSucceedsWithoutThrowing()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var go = new GameObject("TestAvatar");
            var avatar = go.AddComponent<MyAvatar>();
            EditorSceneManager.MarkSceneDirty(scene);
            string targetPath = tempFolder + "/SavedFromPrompt.unity";

            bool prompted = false;
            TextureChanges.PromptSaveScenePath = (_, __) => { prompted = true; return targetPath; };
            TextureChanges.CommitCheckpoint = null;

            var result = TextureChanges.SaveAsync(avatar).GetAwaiter().GetResult();

            Assert.IsTrue(prompted, "Unsaved scene should prompt Save As.");
            Assert.IsTrue(result.Saved);
            Assert.IsFalse(result.Warning);
            Assert.AreEqual(TextureChanges.SaveStage.Saved, result.Kind);
            Assert.AreEqual("saved", result.Stage);
            Assert.IsTrue(File.Exists(targetPath), "Scene should be saved to the chosen Assets path.");
            Assert.IsFalse(avatar.gameObject.scene.isDirty);
        }

        [Test]
        public void UnsavedSceneCancelKeepsEditsDirtyWithoutException()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var go = new GameObject("TestAvatar");
            var avatar = go.AddComponent<MyAvatar>();
            EditorSceneManager.MarkSceneDirty(scene);

            bool saveAssetsCalled = false;
            bool saveSceneCalled = false;
            TextureChanges.PromptSaveScenePath = (_, __) => string.Empty;
            TextureChanges.SaveProjectAssets = () => saveAssetsCalled = true;
            TextureChanges.SaveSceneToPath = (_, __) => { saveSceneCalled = true; return true; };

            TextureChanges.SaveResult result = null;
            Assert.DoesNotThrow(() => result = TextureChanges.SaveAsync(avatar).GetAwaiter().GetResult());
            Assert.IsNotNull(result);
            Assert.IsFalse(result.Saved);
            Assert.IsFalse(result.Warning);
            Assert.AreEqual(TextureChanges.SaveStage.UnsavedSceneCancelled, result.Kind);
            Assert.AreEqual("unsaved_scene_cancelled", result.Stage);
            Assert.IsFalse(saveAssetsCalled);
            Assert.IsFalse(saveSceneCalled);
            Assert.IsTrue(avatar.gameObject.scene.isDirty, "Edits must remain dirty when Save As is cancelled.");
        }

        [Test]
        public void SaveSceneRefusalReturnsCleanStatusWithoutException()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var go = new GameObject("TestAvatar");
            var avatar = go.AddComponent<MyAvatar>();
            string scenePath = tempFolder + "/Existing.unity";
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));
            EditorSceneManager.MarkSceneDirty(avatar.gameObject.scene);

            TextureChanges.SaveProjectAssets = () => { };
            TextureChanges.SaveSceneToPath = (_, __) => false;

            TextureChanges.SaveResult result = null;
            Assert.DoesNotThrow(() => result = TextureChanges.SaveAsync(avatar).GetAwaiter().GetResult());
            Assert.IsNotNull(result);
            Assert.IsFalse(result.Saved);
            Assert.IsTrue(result.Warning);
            Assert.AreEqual(TextureChanges.SaveStage.SaveSceneFailed, result.Kind);
            Assert.AreEqual("save_scene_failed", result.Stage);
            Assert.IsTrue(avatar.gameObject.scene.isDirty, "Scene stays dirty when SaveScene refuses.");
        }

        [Test]
        public void NormalSaveWorksWithoutAndWithGitCheckpoint()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var go = new GameObject("TestAvatar");
            var avatar = go.AddComponent<MyAvatar>();
            string scenePath = tempFolder + "/Normal.unity";
            Assert.IsTrue(EditorSceneManager.SaveScene(scene, scenePath));
            EditorSceneManager.MarkSceneDirty(avatar.gameObject.scene);

            // Without Git checkpoint hook
            TextureChanges.CommitCheckpoint = null;
            var plain = TextureChanges.SaveAsync(avatar).GetAwaiter().GetResult();
            Assert.IsTrue(plain.Saved);
            Assert.IsFalse(plain.Warning);
            Assert.AreEqual("saved", plain.Stage);
            Assert.IsFalse(avatar.gameObject.scene.isDirty);

            // With Git checkpoint hook (success)
            EditorSceneManager.MarkSceneDirty(avatar.gameObject.scene);
            HashSet<string> capturedPaths = null;
            string capturedCheckpoint = null;
            TextureChanges.CommitCheckpoint = (paths, root, checkpoint) =>
            {
                capturedPaths = paths;
                capturedCheckpoint = checkpoint;
                return Task.FromResult(new TextureChanges.SaveResult
                {
                    Saved = true, Warning = false, Kind = TextureChanges.SaveStage.Saved, Stage = "saved",
                    Message = "Saved · commit 12345678",
                });
            };
            var withGit = TextureChanges.SaveAsync(avatar).GetAwaiter().GetResult();
            Assert.IsTrue(withGit.Saved);
            Assert.IsFalse(withGit.Warning);
            Assert.AreEqual("Saved · commit 12345678", withGit.Message);
            Assert.AreEqual("texture change", capturedCheckpoint);
            Assert.IsNotNull(capturedPaths);
            Assert.IsTrue(capturedPaths.Contains(scenePath));

            // With Git checkpoint hook (failure still returns clean result without throwing)
            TextureChanges.CommitCheckpoint = (_, __, ___) => Task.FromResult(new TextureChanges.SaveResult
            {
                Saved = true, Warning = true, Kind = TextureChanges.SaveStage.GitCheckpointFailed, Stage = "git_checkpoint_failed",
                Message = "Scene and assets saved, but the Git checkpoint failed: test failure",
            });
            var failedGit = TextureChanges.SaveAsync(avatar).GetAwaiter().GetResult();
            Assert.IsTrue(failedGit.Saved);
            Assert.IsTrue(failedGit.Warning);
            Assert.AreEqual("git_checkpoint_failed", failedGit.Stage);
        }
    }
}
