using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Orbiters.Toolkit.Editor.Photoshoot;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor.Tests
{
    public sealed class MyAvatarAuditRegressionTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private Scene scene;
        private GameObject owner;
        private MyAvatar avatar;
        private MyAvatarEditor editor;
        private string folder, thumbnails;
        private Material material;
        private Texture2D texture;

        [SetUp] public void SetUp()
        {
            scene = EditorSceneManager.NewPreviewScene();
            owner = new GameObject("MyAvatarRegression-" + Guid.NewGuid().ToString("N"));
            SceneManager.MoveGameObjectToScene(owner, scene);
            avatar = owner.AddComponent<MyAvatar>();
            editor = (MyAvatarEditor)UnityEditor.Editor.CreateEditor(avatar);
            folder = "Assets/Orbiters/MyAvatar/Regression-" + Guid.NewGuid().ToString("N");
            thumbnails = AvatarThumbnail.Folder(avatar);
            material = new Material(Shader.Find("Standard")) { name = "Body" };
            owner.AddComponent<MeshRenderer>().sharedMaterial = material;
            texture = new Texture2D(2, 2);
        }

        [TearDown] public void TearDown()
        {
            if (editor) UnityEngine.Object.DestroyImmediate(editor);
            Undo.ClearUndo(avatar); Undo.ClearUndo(owner.GetComponent<MeshRenderer>());
            if (owner) UnityEngine.Object.DestroyImmediate(owner);
            if (material) UnityEngine.Object.DestroyImmediate(material);
            if (texture && !EditorUtility.IsPersistent(texture)) UnityEngine.Object.DestroyImmediate(texture);
            if (AssetDatabase.IsValidFolder(folder)) AssetDatabase.DeleteAsset(folder);
            if (AssetDatabase.IsValidFolder(thumbnails)) AssetDatabase.DeleteAsset(thumbnails);
            EditorSceneManager.ClosePreviewScene(scene);
        }

        private static IEnumerator Wait(Task task)
        {
            double deadline = EditorApplication.timeSinceStartup + 10;
            while (!task.IsCompleted && EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.That(task.IsCompleted, Is.True, "Task did not finish.");
            if (task.IsFaulted) throw task.Exception.GetBaseException();
        }

        // Unity asks the Inspector tabs hidden behind others for their inspectors too, at each selection. Each hidden copy was
        // built whole and kept listening for good: after a while one click refreshed hundreds of them (minutes of "Hold on").
        [Test]
        public void AnInspectorNeverOnScreenBuildsNothingAndListensToNothing()
        {
            for (int i = 0; i < 3; i++)
            {
                var hidden = editor.CreateInspectorGUI();
                Assert.That(hidden.Q<AccessoriesSection>(), Is.Null, "no section is built off screen");
            }
            Assert.That(AvatarChanges.WatcherCount(avatar), Is.Zero);
            // Even built, sections listen on screen only.
            editor.Build(new OrbitersInspectorShell());
            Assert.That(AvatarChanges.WatcherCount(avatar), Is.Zero, "a built page that is on no screen");
        }

        // The cards come over several frames: an avatar removed (or replaced by an import) in between left the next card reading
        // a destroyed component. Any error logged fails the test.
        [Test]
        public void AnAvatarRemovedWhileItsCardsComeBuildsNoMore()
        {
            editor.Build(new OrbitersInspectorShell());
            var cards = (Orbiters.Toolkit.Editor.StepwiseContent)typeof(MyAvatarEditor).GetField("cards", Private).GetValue(editor);
            Assert.That(cards.Done, Is.False, "cards are still to come");
            UnityEngine.Object.DestroyImmediate(avatar);
            cards.Finish();
            Assert.That(cards.Done, Is.True);
        }

        // Checks moved to the Orbiters settings window: the main page has no Checks section, the settings window's
        // "My Avatar · Checks" card shows them for the avatar whose My Avatar opened it, and says which one.
        [Test]
        public void ChecksLiveInTheSettingsWindowNotOnTheMainPage()
        {
            var page = new OrbitersInspectorShell(); editor.Build(page);
            Assert.That(page.Q<ChecksSection>(), Is.Null, "no Checks section on the main page");
            Assert.That(page.Q<VisualElement>(name: "checks-hero"), Is.Null);
            Assert.That(page.Query<Label>(className: "section-title").ToList().Select(l => l.text), Has.No.Member("Checks"), "no Checks header left");

            var build = ChecksCard();
            Assert.That(build, Is.Not.Null, "a card of the settings window");

            string kept = SessionState.GetString(ChecksSettings.TargetKey, "");
            try
            {
                ChecksSettings.Target = avatar;
                var card = build();
                var checks = card.Q<ChecksSection>();
                Assert.That(checks, Is.Not.Null, "the avatar's Checks");
                Assert.That(card.Q<VisualElement>(name: "checks-hero"), Is.Not.Null);
                StringAssert.Contains(owner.name, card.Q<Label>(className: "ft-hero__title").text, "it names the avatar it checks");
                Assert.That(card.Query<Button>().ToList().Select(b => b.text), Has.Member("Check"));

                ChecksSettings.Target = null;
                var none = build();
                Assert.That(none.Q<ChecksSection>(), Is.Null, "no avatar: nothing to check");
                StringAssert.Contains("Settings", none.Q<Label>().text, "it says how to choose one");
            }
            finally
            {
                if (kept.Length > 0) SessionState.SetString(ChecksSettings.TargetKey, kept); else SessionState.EraseString(ChecksSettings.TargetKey);
                typeof(ChecksSettings).GetField("target", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, null);
            }
        }

        // The settings window's "My Avatar · Checks" card, as registered.
        private static Func<VisualElement> ChecksCard()
        {
            var sections = (IEnumerable)typeof(Orbiters.Toolkit.Editor.OrbitersSettingsWindow).GetField("sections", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            foreach (var entry in sections)
                if ((string)entry.GetType().GetField("Item1").GetValue(entry) == ChecksSettings.Title) return (Func<VisualElement>)entry.GetType().GetField("Item2").GetValue(entry);
            return null;
        }

        // The avatar of the shown card destroyed (its scene closed): the card lets go of it and says how to choose one.
        [Test]
        public void TheChecksCardLetsGoOfAnAvatarThatIsGone()
        {
            var other = new GameObject("Checked avatar");
            SceneManager.MoveGameObjectToScene(other, scene);
            var target = other.AddComponent<MyAvatar>();
            string kept = SessionState.GetString(ChecksSettings.TargetKey, "");
            try
            {
                ChecksSettings.Target = target;
                var card = ChecksCard()();
                using (var host = new TestPanel(card))
                {
                    Assert.That(card.Q<ChecksSection>(), Is.Not.Null);
                    UnityEngine.Object.DestroyImmediate(other);
                    host.Wait(600);
                    Assert.That(card.Q<ChecksSection>(), Is.Null, "the card of an avatar that is gone goes");
                    Assert.That(card.Q<Label>(className: "chk-settings__empty"), Is.Not.Null, "it says how to choose one");
                }
            }
            finally
            {
                if (other) UnityEngine.Object.DestroyImmediate(other);
                if (kept.Length > 0) SessionState.SetString(ChecksSettings.TargetKey, kept); else SessionState.EraseString(ChecksSettings.TargetKey);
                typeof(ChecksSettings).GetField("target", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, null);
            }
        }

        [Test]
        public void ThumbnailUndoAndRedoRestoreDifferentPixelFiles()
        {
            using var state = new PhotoshootState();
            var section = new ThumbnailSection(avatar, state);
            Texture2D Image(Color color)
            {
                var image = new Texture2D(2, 2); image.SetPixels(Enumerable.Repeat(color, 4).ToArray()); image.Apply(); return image;
            }
            Undo.IncrementCurrentGroup(); section.Assign(Image(Color.red)); Undo.FlushUndoRecordObjects();
            var first = avatar.thumbnail; string firstPath = AvatarThumbnail.FullPath(first); byte[] firstPixels = File.ReadAllBytes(firstPath);
            Undo.IncrementCurrentGroup(); section.Assign(Image(Color.blue)); Undo.FlushUndoRecordObjects();
            var second = avatar.thumbnail; byte[] secondPixels = File.ReadAllBytes(AvatarThumbnail.FullPath(second));
            Assert.That(second, Is.Not.SameAs(first)); Assert.That(secondPixels, Is.Not.EqualTo(firstPixels));
            Undo.PerformUndo(); Assert.That(avatar.thumbnail, Is.EqualTo(first));
            Assert.That(File.ReadAllBytes(AvatarThumbnail.FullPath(avatar.thumbnail)), Is.EqualTo(firstPixels));
            Undo.PerformRedo(); Assert.That(avatar.thumbnail, Is.EqualTo(second));
            Assert.That(File.ReadAllBytes(AvatarThumbnail.FullPath(avatar.thumbnail)), Is.EqualTo(secondPixels));
        }

        [Test]
        public void SameFilenameFromDifferentFoldersRemembersIndependentChoices()
        {
            var hair = new Material(material) { name = "Hair" };
            try
            {
                var bodyEntry = new TextureEntry { fileName = "Albedo.png", sourceKey = TextureMemory.SourceKey(Path.Combine(Path.GetTempPath(), "Body/Albedo.png")),
                    material = material, property = "_MainTex", applied = true, reason = TextureMatching.ChosenReason };
                var hairEntry = new TextureEntry { fileName = "Albedo.png", sourceKey = TextureMemory.SourceKey(Path.Combine(Path.GetTempPath(), "Hair/Albedo.png")),
                    material = hair, property = "_MainTex", applied = true, reason = TextureMatching.ChosenReason };
                var choices = new Dictionary<string, List<TextureMemory.Slot>>();
                Assert.That(TextureMemory.RecordChoices(choices, new[] { bodyEntry, hairEntry }), Is.True);
                Assert.That(choices.Count, Is.EqualTo(2));
                var slots = new[] { material, hair }.Select(m => new TextureSlot { material = m, materialName = m.name,
                    shader = TextureMatching.ShaderName(m), property = "_MainTex" }).ToList();
                Assert.That(TextureMemory.Find(choices, bodyEntry, slots).Single().material, Is.SameAs(material));
                Assert.That(TextureMemory.Find(choices, hairEntry, slots).Single().material, Is.SameAs(hair));
                bodyEntry.material = hair;
                TextureMemory.RecordChoices(choices, new[] { bodyEntry });
                Assert.That(TextureMemory.Find(choices, hairEntry, slots).Single().material, Is.SameAs(hair));
            }
            finally { UnityEngine.Object.DestroyImmediate(hair); }
        }

        [UnityTest] public IEnumerator AiOffRejectsLateResponse() { yield return LateResponse("off"); }
        [UnityTest] public IEnumerator AiOffThenOnStillRejectsOldResponse() { yield return LateResponse("off-on"); }
        [UnityTest] public IEnumerator ClosingInspectorRejectsLateResponse() { yield return LateResponse("close"); }
        [UnityTest] public IEnumerator CurrentAiResponseStillApplies() { yield return LateResponse("current"); }
        // A texture set by hand in the material's own Inspector while AI was answering stays.
        [UnityTest] public IEnumerator MaterialEditedMeanwhileRejectsLateResponse() { yield return LateResponse("edited"); }

        private IEnumerator LateResponse(string action)
        {
            if (action == "current")
            {
                TextureImport.EnsureFolder(folder);
                AssetDatabase.CreateAsset(texture, folder + "/fixture.asset");
            }
            editor.ApplyAiEnabled(true);
            var entry = new TextureEntry { texture = texture, fileName = "texture.png", sourceKey = "test:source", role = "color" };
            var entries = avatar.textures = new List<TextureEntry> { entry }; avatar.batchFolder = folder;
            var slot = new TextureSlot { material = material, materialName = "Body", property = "_MainTex", role = "color" };
            var response = new TaskCompletionSource<TextureAi.Result>(); CancellationToken requested = default;
            editor.RequestAi = (token, payload, sent, slots, cancellation) => { requested = cancellation; return response.Task; };
            var task = editor.ResolveAsync("fixture", new object(), entries, entries, new List<TextureSlot> { slot }, folder);
            if (action.StartsWith("off")) editor.ApplyAiEnabled(false);
            if (action == "off-on") editor.ApplyAiEnabled(true);
            if (action == "close") UnityEngine.Object.DestroyImmediate(editor);
            var edited = action == "edited" ? new Texture2D(2, 2) { name = "edited" } : null;
            if (edited) material.SetTexture("_MainTex", edited);
            response.SetResult(new TextureAi.Result { changes = new List<TextureChanges.Change> {
                new TextureChanges.Change { entry = entry, slot = slot, confidence = 1, reason = "fixture" } } });
            yield return Wait(task);
            if (action == "current")
            {
                Assert.That(entry.applied, Is.True);
                Assert.That(AssetDatabase.GetAssetPath(owner.GetComponent<MeshRenderer>().sharedMaterial.GetTexture("_MainTex")), Is.EqualTo(folder + "/fixture.asset"));
            }
            else if (action == "edited")
            {
                Assert.That(entry.applied, Is.False); Assert.That(entry.material, Is.Null);
                StringAssert.Contains("changed meanwhile", entry.reason);
                Assert.That(owner.GetComponent<MeshRenderer>().sharedMaterial, Is.SameAs(material));
                Assert.That(material.GetTexture("_MainTex"), Is.SameAs(edited));
                UnityEngine.Object.DestroyImmediate(edited);
            }
            else
            {
                Assert.That(requested.IsCancellationRequested, Is.True);
                Assert.That(entry.material, Is.Null); Assert.That(entry.applied, Is.False);
                Assert.That(owner.GetComponent<MeshRenderer>().sharedMaterial, Is.SameAs(material));
                Assert.That(material.GetTexture("_MainTex"), Is.Null);
            }
        }

        [UnityTest]
        public IEnumerator ClosingDuringFinalDelayCannotQueueAi()
        {
            editor.ApplyAiEnabled(true);
            using var source = new CancellationTokenSource();
            int requests = 0;
            var finish = editor.FinishImportAsync((Func<Task>)(() => { requests++; return Task.CompletedTask; }), source.Token, editor.revision);
            UnityEngine.Object.DestroyImmediate(editor);
            yield return Wait(finish);
            Assert.That(editor.pendingAi, Is.Null); Assert.That(requests, Is.Zero);
        }

        [UnityTest]
        public IEnumerator FinalDelayHonorsCancellation()
        {
            editor.ApplyAiEnabled(true);
            using var source = new CancellationTokenSource();
            var finish = editor.FinishImportAsync((Func<Task>)(() => Task.CompletedTask), source.Token, editor.revision);
            source.Cancel();
            yield return Wait(finish);
            Assert.That(finish.IsCanceled, Is.True); Assert.That(editor.pendingAi, Is.Null);
        }

        [UnityTest]
        public IEnumerator RapidPreferenceWritesStayOrderedAndOnlyLatestResponsePublishes()
        {
            var sent = new List<bool>(); var shown = new List<bool>();
            var replies = new[] { new TaskCompletionSource<bool>(), new TaskCompletionSource<bool>(), new TaskCompletionSource<bool>() };
            var preferences = new TextureAiPreferences((token, enabled) => cancellation => { sent.Add(enabled); return replies[sent.Count - 1].Task; });
            preferences.Changed += (token, enabled) => shown.Add(enabled);
            var first = preferences.SetAsync("fixture", true);
            var second = preferences.SetAsync("fixture", false);
            var third = preferences.SetAsync("fixture", true);
            Assert.That(preferences.TryGetPendingChoice("fixture", out bool pending), Is.True); Assert.That(pending, Is.True);
            Assert.That(sent, Is.EqualTo(new[] { true })); Assert.That(shown, Is.EqualTo(new[] { true, false, true }));
            replies[0].SetException(new IOException("older request failed"));
            while (!first.IsCompleted || sent.Count < 2) yield return null;
            Assert.That(first.IsFaulted, Is.True); _ = first.Exception;
            Assert.That(shown.Last(), Is.True);
            replies[1].SetResult(false); yield return Wait(second);
            while (sent.Count < 3) yield return null;
            Assert.That(shown, Is.EqualTo(new[] { true, false, true }));
            replies[2].SetResult(true); yield return Wait(third);
            Assert.That(sent, Is.EqualTo(new[] { true, false, true }));
            Assert.That(shown, Is.EqualTo(new[] { true, false, true, true }));
        }

        [UnityTest]
        public IEnumerator FailedLatestPreferenceKeepsLocalAiOff()
        {
            var reply = new TaskCompletionSource<bool>(); bool shown = false;
            var preferences = new TextureAiPreferences((token, enabled) => cancellation => reply.Task);
            preferences.Changed += (token, enabled) => shown = enabled;
            var request = preferences.SetAsync("fixture", true); Assert.That(shown, Is.True);
            reply.SetException(new IOException("offline"));
            while (!request.IsCompleted) yield return null;
            Assert.That(request.IsFaulted, Is.True); _ = request.Exception; Assert.That(shown, Is.False);
        }

        [UnityTest]
        public IEnumerator AccountChangeSkipsQueuedOldAccountWrite()
        {
            int sends = 0; var firstReply = new TaskCompletionSource<bool>();
            var preferences = new TextureAiPreferences((token, enabled) => cancellation => { sends++; return firstReply.Task; });
            var first = preferences.SetAsync("old-account", true);
            var second = preferences.SetAsync("old-account", false);
            preferences.InvalidateContext();
            Assert.That(preferences.TryGetPendingChoice("old-account", out _), Is.False);
            firstReply.SetResult(true); yield return Wait(first);
            while (!second.IsCompleted) yield return null;
            Assert.That(second.IsFaulted, Is.True); _ = second.Exception;
            Assert.That(sends, Is.EqualTo(1));
        }
    }
}
