using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Orbiters.Toolkit.Editor.Photoshoot;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Orbiters.MyAvatar.Editor.Tests
{
    // The thumbnail photoshoot's Save, Cancel and Browse, and its arrangement kept in the project: Save takes and applies
    // the thumbnail and keeps the arrangement; Cancel leaves both as they were unless the person keeps the arrangement;
    // a new Inspector (a new session) opens on what was saved.
    public sealed class ThumbnailArrangementTests
    {
        private Scene scene;
        private GameObject owner;
        private MyAvatar avatar;
        private string thumbnails, blueprint;
        private readonly List<PhotoshootState> states = new List<PhotoshootState>();
        private Func<int> ask;
        private Func<string, string> legacyText;
        private Action<string> forgetLegacyText;

        [SetUp]
        public void SetUp()
        {
            scene = EditorSceneManager.NewPreviewScene();
            owner = new GameObject("ThumbnailArrangement-" + Guid.NewGuid().ToString("N"));
            SceneManager.MoveGameObjectToScene(owner, scene);
            owner.AddComponent<Animator>();
            GameObject.CreatePrimitive(PrimitiveType.Cube).transform.SetParent(owner.transform, false);
            avatar = owner.AddComponent<MyAvatar>();
            // An avatar in no saved scene is found by its blueprint id.
            blueprint = "avtr_" + Guid.NewGuid().ToString("D");
            // (The tests' assembly does not reference VRChat's core DLL: the component is added by its name.)
            var pipelineType = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("VRC.Core.PipelineManager")).First(t => t != null);
            var pipeline = owner.AddComponent(pipelineType);
            pipelineType.GetField("blueprintId").SetValue(pipeline, blueprint);
            thumbnails = AvatarThumbnail.Folder(avatar);
            ask = ThumbnailSection.AskKeepArrangement;
            legacyText = ThumbnailSection.LegacyText;
            forgetLegacyText = ThumbnailSection.ForgetLegacyText;
            ThumbnailSection.AskKeepArrangement = () => throw new AssertionException("Nothing to ask about.");
            ThumbnailSection.LegacyText = _ => "";
            ThumbnailSection.ForgetLegacyText = _ => { };
        }

        [TearDown]
        public void TearDown()
        {
            ThumbnailSection.AskKeepArrangement = ask;
            ThumbnailSection.LegacyText = legacyText;
            ThumbnailSection.ForgetLegacyText = forgetLegacyText;
            foreach (var state in states) state.Dispose();
            states.Clear();
            if (owner) UnityEngine.Object.DestroyImmediate(owner);
            if (AssetDatabase.IsValidFolder(thumbnails)) AssetDatabase.DeleteAsset(thumbnails);
            EditorSceneManager.ClosePreviewScene(scene);
        }

        // A new Inspector: its own photoshoot state, as after a reselect, a restart or months later.
        private (ThumbnailSection section, PhotoshootState state) Inspector()
        {
            var state = new PhotoshootState();
            states.Add(state);
            return (new ThumbnailSection(avatar, state), state);
        }

        private string Stored => PhotoshootSetupStore.Find(ThumbnailSection.SetupRoot, blueprint, "");

        [Test]
        public void SaveTakesAppliesAndKeepsTheArrangementForTheNextInspector()
        {
            var (section, state) = Inspector();
            section.Edit();
            Assert.That(section.IsOpen, Is.True);
            state.Zoom = 3f;
            state.RotationDegrees = 40f;
            state.Text = new PhotoshootText { value = "Hi" };

            section.Save();

            Assert.That(section.IsOpen, Is.False, "Save closes the photoshoot");
            Assert.That(avatar.thumbnail, Is.Not.Null, "Save applies the thumbnail it took");
            Assert.That(File.Exists(AvatarThumbnail.FullPath(avatar.thumbnail)), Is.True);
            Assert.That(Stored, Is.EqualTo(thumbnails + "/photoshoot.json"), "the arrangement is kept beside the thumbnails");
            var setup = PhotoshootSetupStore.Load(Stored);
            Assert.That((setup.blueprintId, setup.subject, setup.text.value), Is.EqualTo((blueprint, owner.name, "Hi")));

            var (again, fresh) = Inspector();
            again.Edit();
            Assert.That(fresh.Zoom, Is.EqualTo(3f).Within(1e-5f), "a new Inspector opens on the saved arrangement");
            Assert.That(fresh.RotationDegrees, Is.EqualTo(40f).Within(1e-4f));
            Assert.That(fresh.Text.value, Is.EqualTo("Hi"));
            again.Cancel();
            Assert.That(again.IsOpen, Is.False, "nothing changed: Cancel closes without asking");
        }

        [Test]
        public void CancelLeavesTheThumbnailAndKeepsOrDropsTheArrangementAsAsked()
        {
            var (section, state) = Inspector();
            section.Edit();
            state.Zoom = 2f;
            section.Save();
            var thumbnail = avatar.thumbnail;
            string savedJson = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Application.dataPath), Stored));

            // Changed, then Cancel and "Back to editing": still open, nothing written.
            section.Edit();
            state.Zoom = 4f;
            int asked = 0;
            ThumbnailSection.AskKeepArrangement = () => { asked++; return 1; };
            section.Cancel();
            Assert.That((section.IsOpen, asked), Is.EqualTo((true, 1)));

            // Discard: closed, thumbnail and arrangement as they were.
            ThumbnailSection.AskKeepArrangement = () => { asked++; return 2; };
            section.Cancel();
            Assert.That((section.IsOpen, asked), Is.EqualTo((false, 2)));
            Assert.That(avatar.thumbnail, Is.SameAs(thumbnail), "Cancel never changes the thumbnail");
            Assert.That(File.ReadAllText(Path.Combine(Path.GetDirectoryName(Application.dataPath), Stored)), Is.EqualTo(savedJson));
            var (reopened, fresh) = Inspector();
            reopened.Edit();
            Assert.That(fresh.Zoom, Is.EqualTo(2f).Within(1e-5f), "a discarded change is gone");
            reopened.Cancel();

            // Keep for next time: the thumbnail stays, the arrangement is kept.
            section.Edit();
            state.Zoom = 5f;
            ThumbnailSection.AskKeepArrangement = () => { asked++; return 0; };
            section.Cancel();
            Assert.That((section.IsOpen, asked), Is.EqualTo((false, 3)));
            Assert.That(avatar.thumbnail, Is.SameAs(thumbnail));
            Assert.That(PhotoshootSetupStore.Load(Stored).zoom, Is.EqualTo(5f).Within(1e-5f));
        }

        [Test]
        public void AnArrangementLeftOpenWaitsForTheNextInspectorOfTheSession()
        {
            var (section, state) = Inspector();
            section.Edit();
            state.TiltDegrees = 25f;
            section.RemoveFromHierarchy();
            // Not attached to a panel in a test: the Inspector closing is what DetachFromPanelEvent does.
            typeof(ThumbnailSection).GetMethod("Close", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(section, null);
            Assert.That(Stored, Is.Null, "nothing written to the project without Save");

            var (again, fresh) = Inspector();
            again.Edit();
            Assert.That(fresh.TiltDegrees, Is.EqualTo(25f).Within(1e-4f), "the draft is back");
            ThumbnailSection.AskKeepArrangement = () => 2;
            again.Cancel();
            var (third, last) = Inspector();
            third.Edit();
            Assert.That(last.TiltDegrees, Is.EqualTo(0f), "Cancel's Discard drops the draft too");
            third.Cancel();
        }

        [Test]
        public void TheOldLineOfTextMovesIntoTheProjectOnce()
        {
            string asked = null, forgotten = null;
            ThumbnailSection.LegacyText = key => { asked = key; return new PhotoshootText { value = "Old line" }.ToJson(); };
            ThumbnailSection.ForgetLegacyText = key => forgotten = key;
            var (section, state) = Inspector();

            section.Edit();

            Assert.That(asked, Is.EqualTo(section.TextKey));
            Assert.That(state.Text.value, Is.EqualTo("Old line"));
            Assert.That(PhotoshootSetupStore.Load(Stored).text.value, Is.EqualTo("Old line"), "moved into the project");
            Assert.That(forgotten, Is.EqualTo(section.TextKey), "and gone from the preferences");
            section.Cancel();
        }
    }
}
