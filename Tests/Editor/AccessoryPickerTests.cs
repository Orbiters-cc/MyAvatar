using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.VRChat.Attachments;
using UnityEngine;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor.Tests
{
    // The choice of several things an item carries (N4N0's hand player designs): what it has, every one with its cost, the
    // running total, and nothing changed before Apply.
    public sealed class AccessoryPickerTests
    {
        private static AttachmentPicker Three(params int[] chosen) => new AttachmentPicker
        {
            Label = "Designs", None = "Plain frame", Chosen = chosen,
            Items = Enumerable.Range(0, 5).Select(i => new AttachmentPicker.Item { Name = "Design " + i, Details = new[] { i + " triangles" } }).ToList(),
            Cost = picked => picked.Count + " KB", Says = picked => picked.Count > 1 ? "Switched from the player." : "",
            Choose = _ => { },
        };

        private static Label Named(VisualElement root, string style) => root.Q<Label>(className: style);

        [Test]
        public void TheRowSaysWhatItCarries()
        {
            var row = new AccessoryPicker(Three(0, 2, 3, 4), _ => { });
            Assert.That(Named(row, "accessory-picker__names").text, Is.EqualTo("Design 0, Design 2, Design 3, Design 4"));
            Assert.That(Named(row, "accessory-picker__more").text, Is.EqualTo("+3"), "beside the first one's picture");
            Assert.That(row.Query(className: "accessory-picker__tile").ToList(), Is.Empty, "the grid is made when it opens");
            Assert.That(Named(new AccessoryPicker(Three(), _ => { }), "accessory-picker__names").text, Is.EqualTo("Plain frame"));
        }

        [Test]
        public void TicksAddUpAndOnlyApplyChangesTheItem()
        {
            var applied = new List<IReadOnlyList<int>>();
            var row = new AccessoryPicker(Three(0), applied.Add);
            row.Open(true);
            var tiles = row.Query(className: "accessory-picker__tile").ToList();
            var apply = row.Q<Button>("picker-apply");
            List<int> On() => tiles.Select((t, i) => (t, i)).Where(p => p.t.ClassListContains("accessory-picker__tile--on")).Select(p => p.i).ToList();
            Assert.That(tiles, Has.Count.EqualTo(5));
            Assert.That(On(), Is.EqualTo(new[] { 0 }));
            Assert.That(apply.enabledSelf, Is.False, "nothing changed yet");
            row.Flip(3);
            Assert.That(On(), Is.EqualTo(new[] { 0, 3 }));
            Assert.That(Named(row, "accessory-picker__says").text, Is.EqualTo("2 chosen. Switched from the player."));
            Assert.That(apply.enabledSelf, Is.True);
            row.Flip(0); row.Flip(3);
            Assert.That(apply.enabledSelf, Is.False, "one at least");
            Assert.That(Named(row, "accessory-picker__says").text, Is.EqualTo("Choose at least one."));
            // Closing drops what was not applied.
            row.Open(false); row.Open(true);
            Assert.That(On(), Is.EqualTo(new[] { 0 }));
            Assert.That(applied, Is.Empty);
        }

        // As pressed: a tile ticks at once, Apply says it is at work, then gives the whole choice in the items' order.
        [Test]
        public void ApplyGivesTheChoiceInOrder()
        {
            var applied = new List<IReadOnlyList<int>>();
            var row = new AccessoryPicker(Three(2), applied.Add);
            using var panel = new TestPanel(row, 420, 900);
            panel.Press(row.Q<Button>("picker-open")); panel.Layout(); panel.Layout();
            panel.Press(row.Q("picker-item-1"));
            var apply = row.Q<Button>("picker-apply");
            panel.Press(apply);
            Assert.That(apply.text, Is.EqualTo("Applying…"));
            panel.Wait(80);
            Assert.That(applied.Single(), Is.EqualTo(new[] { 1, 2 }));
            row.Failed();
            Assert.That((apply.text, apply.enabledSelf), Is.EqualTo(("Apply", true)), "to try again");
        }

        // Every tile and the Apply row fit the narrow and the wide Inspector.
        [TestCase(320)] [TestCase(420)] [TestCase(640)]
        public void TheGridFitsTheInspector(int width)
        {
            var root = new VisualElement(); root.AddToClassList("myavatar");
            var row = new AccessoryPicker(Three(0, 1), _ => { }); root.Add(row);
            row.Open(true);
            using var panel = new TestPanel(root, width, 900);
            panel.Layout(); panel.Layout();
            foreach (var part in row.Query(className: "accessory-picker__tile").ToList().Append(row.Q("picker-apply")).Append(row.Q("picker-open")))
            {
                Assert.That(part.worldBound.width, Is.GreaterThan(40), part.name);
                Assert.That(part.worldBound.xMax, Is.LessThanOrEqualTo(width + .5f), part.name);
                Assert.That(part.worldBound.xMin, Is.GreaterThanOrEqualTo(-.5f), part.name);
            }
        }
    }
}
