using System.Collections;
using NUnit.Framework;
using Orbiters.MyAvatar.Editor.Gallery;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor.Tests
{
    public sealed class GallerySheetTests
    {
        [UnityTest]
        public IEnumerator OpeningFollowsTheInspectorWhenTheIncomingGalleryScrolls()
        {
            var inspector = new ScrollView(ScrollViewMode.Vertical);
            inspector.styleSheets.Add(GalleryUI.Sheet);
            using var panel = new TestPanel(inspector, 340, 800);
            var gallery = new VisualElement();
            gallery.style.height = 3200;
            gallery.transform.position = new Vector3(28, 0, 0);
            inspector.Add(gallery);
            var host = GalleryUI.Box("gallery-sheet-host", gallery);
            panel.Layout();
            var sheet = GallerySheet.Open(host, null, 480f);
            var cancel = GalleryUI.Button("Cancel", sheet.Close);
            sheet.Content.Add(cancel);
            panel.Layout();
            // The page transition scrolls the Inspector after the sheet has its first target.
            inspector.scrollOffset = new Vector2(0, 1800);
            var until = EditorApplication.timeSinceStartup + 5;
            while (EditorApplication.timeSinceStartup < until && Mathf.Abs(sheet.worldBound.yMin - inspector.contentViewport.worldBound.yMin - 20f) > .5f)
            {
                yield return null;
                panel.Layout();
            }
            gallery.transform.position = Vector3.zero;
            panel.Layout();
            Assert.That(sheet.layout.width, Is.EqualTo(inspector.contentViewport.layout.width - 24f).Within(.5f));
            Assert.That(inspector.scrollOffset.y, Is.GreaterThan(1000));
            Assert.That(sheet.worldBound.yMin, Is.GreaterThanOrEqualTo(inspector.contentViewport.worldBound.yMin));
            Assert.That(sheet.worldBound.yMax, Is.LessThanOrEqualTo(inspector.contentViewport.worldBound.yMax));
            Assert.That(cancel.panel.Pick(cancel.worldBound.center), Is.SameAs(cancel));
        }

        [UnityTest]
        public IEnumerator OpeningFromTheHierarchyBeforeTheCardHasGeometryKeepsTheActionsInView()
        {
            foreach (var (width, requested) in new[] { (800f, 480f), (340f, 480f), (800f, 420f), (340f, 420f) })
            {
                var root = new VisualElement();
                root.style.flexGrow = 1;
                root.styleSheets.Add(GalleryUI.Sheet);
                using var panel = new TestPanel(root, width, 800);
                // The hierarchy opens the gallery and asks for the job in the same event.
                var card = new VisualElement();
                var host = GalleryUI.Box("gallery-sheet-host", root);
                root.Add(card);
                Assert.That(card.panel, Is.Not.Null);
                Assert.That(card.layout.width > 0 && card.layout.height > 0, Is.False);
                var sheet = GallerySheet.Open(host, requested == 480f ? card : null, requested);
                GalleryUI.Text(new string('x', 240), "gallery-sheet__text", sheet.Content);
                var actions = GalleryUI.Box("gallery-sheet__actions", sheet.Content);
                var cancel = GalleryUI.Button("Cancel", sheet.Close);
                actions.Add(cancel);
                Assert.That(sheet.style.width.value.value, Is.GreaterThan(0), "the opening animation needs a measured start");
                panel.Layout();
                panel.Wait(0);
                var until = EditorApplication.timeSinceStartup + 5;
                float expected = Mathf.Min(width - 24, requested);
                while (EditorApplication.timeSinceStartup < until && Mathf.Abs(sheet.layout.width - expected) > .5f)
                {
                    yield return null;
                    panel.Layout();
                }
                Assert.That(sheet.layout.width, Is.EqualTo(expected).Within(.5f));
                Assert.That(sheet.worldBound.xMin, Is.GreaterThanOrEqualTo(0));
                Assert.That(sheet.worldBound.xMax, Is.LessThanOrEqualTo(width));
                Assert.That(cancel.panel.Pick(cancel.worldBound.center), Is.SameAs(cancel));
                panel.Press(cancel);
                Assert.That(sheet.ClassListContains("gallery-sheet--closing"), Is.True);
            }
        }
    }
}
