using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.VRChat;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor.Tests
{
    public sealed class AccessoryRowLayoutTests
    {
        private Scene scene;
        private readonly List<GameObject> owned = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            scene = EditorSceneManager.NewPreviewScene();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var go in owned)
                if (go) UnityEngine.Object.DestroyImmediate(go);
            owned.Clear();
            EditorSceneManager.ClosePreviewScene(scene);
        }

        private (MyAvatar avatar, OrbitersAttachment item) MakeGalleryItem(
            string name,
            string version,
            OrbitersAttachment.AttachMode mode = OrbitersAttachment.AttachMode.Configured)
        {
            var root = new GameObject("Avatar");
            owned.Add(root);
            SceneManager.MoveGameObjectToScene(root, scene);
            var avatar = root.AddComponent<MyAvatar>();

            var child = new GameObject(name);
            child.transform.SetParent(root.transform, false);
            var attachment = child.AddComponent<OrbitersAttachment>();
            attachment.mode = mode;
            attachment.gallery = new OrbitersAttachment.GalleryReceipt
            {
                assetId = 30,
                assetName = name,
                version = version,
                installId = "install-" + Guid.NewGuid().ToString("N"),
                creatorName = "Orbiters",
            };
            return (avatar, attachment);
        }

        private static AccessoriesSection BuildSection(MyAvatar avatar, OrbitersAttachment item, out VisualElement root)
        {
            var shell = new OrbitersInspectorShell();
            shell.AddToClassList("myavatar");
            shell.styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>("Packages/orbiters.myavatar/Editor/UI/myavatar.uss"));
            var section = new AccessoriesSection(avatar, new AccessoriesSection.Host
            {
                Run = work => work(),
                AiOn = () => false,
                SetAi = _ => { },
                ApplyTextures = (_, __, ___) => Task.FromResult<TextureDrops.Result>(null),
                Background = _ => { },
            });
            var content = new VisualElement();
            content.AddToClassList("content");
            shell.Add(content);
            section.style.display = DisplayStyle.Flex;
            content.Add(section);
            section.RefreshList(new List<OrbitersAttachment> { item });
            root = shell;
            return section;
        }

        private static void AssertFitsWithoutClippingOrOverlap(VisualElement entry, IReadOnlyList<VisualElement> controls, string context)
        {
            var card = entry.worldBound;
            Assert.That(card.width, Is.GreaterThan(0f), context + ": entry must have measured width.");
            foreach (var control in controls)
            {
                var r = control.worldBound;
                Assert.That(r.width, Is.GreaterThan(0f), $"{context}: '{control.name}/{string.Join(".", control.GetClasses())}' has zero width.");
                Assert.That(r.height, Is.GreaterThan(0f), $"{context}: '{control.name}/{string.Join(".", control.GetClasses())}' has zero height.");
                Assert.That(r.xMin, Is.GreaterThanOrEqualTo(card.xMin - 0.5f),
                    $"{context}: control left {r.xMin:F1} overflows card left {card.xMin:F1}.");
                Assert.That(r.xMax, Is.LessThanOrEqualTo(card.xMax + 0.5f),
                    $"{context}: control right {r.xMax:F1} clips past card right {card.xMax:F1}.");
                Assert.That(r.yMin, Is.GreaterThanOrEqualTo(card.yMin - 0.5f),
                    $"{context}: control top {r.yMin:F1} overflows card top {card.yMin:F1}.");
                Assert.That(r.yMax, Is.LessThanOrEqualTo(card.yMax + 0.5f),
                    $"{context}: control bottom {r.yMax:F1} overflows card bottom {card.yMax:F1}.");
            }
            for (int i = 0; i < controls.Count; i++)
            {
                for (int j = i + 1; j < controls.Count; j++)
                {
                    var a = controls[i].worldBound;
                    var b = controls[j].worldBound;
                    // Inset by 1 px so touching edges do not count as overlap.
                    var aInner = new Rect(a.xMin + 1f, a.yMin + 1f, Mathf.Max(0f, a.width - 2f), Mathf.Max(0f, a.height - 2f));
                    var bInner = new Rect(b.xMin + 1f, b.yMin + 1f, Mathf.Max(0f, b.width - 2f), Mathf.Max(0f, b.height - 2f));
                    Assert.That(aInner.Overlaps(bInner), Is.False,
                        $"{context}: controls {i} ({a}) and {j} ({b}) overlap.");
                }
            }
        }

        [Test]
        public void NarrowCardWithVersionTransitionAndUpdatingButtonNeverClipsOrOverlaps()
        {
            var (avatar, item) = MakeGalleryItem("N4N0", "1.0.35");
            var section = BuildSection(avatar, item, out var root);
            try
            {
                var entry = section.Q(className: "accessory-entry");
                Assert.That(entry, Is.Not.Null);
                var nameLabel = entry.Q<Label>(className: "accessory-item__name");
                var pill = entry.Q<Label>(className: "accessory-item__gallery");
                var updateBtn = entry.Q<Button>(className: "accessory-button--update");
                Assert.That(nameLabel, Is.Not.Null);
                Assert.That(pill, Is.Not.Null);
                Assert.That(updateBtn, Is.Not.Null);

                // Reproduce the exact screenshot state: version transition pill + visible "Updating…" + Select + Remove.
                pill.text = "1.0.35 → 1.0.38";
                pill.AddToClassList("accessory-item__gallery--update");
                updateBtn.text = "Updating…";
                updateBtn.SetEnabled(false);
                updateBtn.style.display = DisplayStyle.Flex;

                var buttons = entry.Query<Button>(className: "accessory-button").ToList();
                Assert.That(buttons.Select(b => b.text), Is.EqualTo(new[] { "Updating…", "Select", "Remove" }));

                foreach (float width in new[] { 380f, 420f, 480f, 600f })
                {
                    using var panel = new TestPanel(root, width, 900);
                    // AttachToPanelEvent resets button visibility from the empty journal; apply the updating state after attach.
                    pill.text = "1.0.35 → 1.0.38";
                    pill.AddToClassList("accessory-item__gallery--update");
                    updateBtn.text = "Updating…";
                    updateBtn.SetEnabled(false);
                    updateBtn.style.display = DisplayStyle.Flex;
                    panel.Layout();
                    var controls = new List<VisualElement> { nameLabel, pill };
                    controls.AddRange(buttons);
                    AssertFitsWithoutClippingOrOverlap(entry, controls, $"N4N0 updating at {width}px");
                    Assert.That(nameLabel.worldBound.width, Is.GreaterThanOrEqualTo(25f),
                        $"N4N0 title must not be crushed at {width}px.");
                }
            }
            finally { section.Detach(); }
        }

        [Test]
        public void LongAccessoryNameAndExtraParentBoneButtonFitNarrowCardsCleanly()
        {
            var (avatar, item) = MakeGalleryItem(
                "Cyberpunk Holographic Wings Deluxe Edition",
                "1.0.35",
                OrbitersAttachment.AttachMode.Parent);
            var section = BuildSection(avatar, item, out var root);
            try
            {
                var entry = section.Q(className: "accessory-entry");
                var nameLabel = entry.Q<Label>(className: "accessory-item__name");
                var pill = entry.Q<Label>(className: "accessory-item__gallery");
                var updateBtn = entry.Q<Button>(className: "accessory-button--update");
                var buttons = entry.Query<Button>(className: "accessory-button").ToList();
                Assert.That(buttons.Select(b => b.text), Is.EqualTo(new[] { "Update", "Bone ▾", "Select", "Remove" }));

                foreach (float width in new[] { 380f, 420f, 520f })
                {
                    using var panel = new TestPanel(root, width, 900);
                    pill.text = "1.0.35 → 1.0.38";
                    pill.AddToClassList("accessory-item__gallery--update");
                    updateBtn.text = "Update";
                    updateBtn.style.display = DisplayStyle.Flex;
                    panel.Layout();
                    var controls = new List<VisualElement> { nameLabel, pill };
                    controls.AddRange(buttons);
                    AssertFitsWithoutClippingOrOverlap(entry, controls, $"Long name + Bone at {width}px");
                    Assert.That(nameLabel.resolvedStyle.textOverflow, Is.EqualTo(TextOverflow.Ellipsis));
                }
            }
            finally { section.Detach(); }
        }
    }
}
