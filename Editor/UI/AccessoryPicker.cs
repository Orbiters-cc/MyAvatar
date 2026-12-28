using System;
using System.Collections.Generic;
using System.Linq;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.VRChat.Attachments;
using UnityEngine;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor
{
    /// <summary>
    /// A choice of several things a placed item can carry (<see cref="AttachmentPicker"/>: N4N0's hand player designs) on its card:
    /// a row with those it has, which opens a grid of all of them, each with its picture (its other side under the pointer) and its
    /// cost. Ticks show at once with what the choice costs in all; Apply makes the change, once for all of them.
    /// </summary>
    internal sealed class AccessoryPicker : VisualElement
    {
        private const string StylePath = "Packages/orbiters.myavatar/Editor/UI/accessory-picker.uss";

        private readonly AttachmentPicker picker;
        private readonly List<int> picked;
        private readonly VisualElement drawer = new VisualElement();
        private readonly List<VisualElement> tiles = new List<VisualElement>();
        private readonly Label cost = new Label(), says = new Label();
        private readonly Button open, apply;
        private bool built;

        /// <param name="applied">The new choice, once Apply was pressed.</param>
        public AccessoryPicker(AttachmentPicker picker, Action<IReadOnlyList<int>> applied)
        {
            this.picker = picker;
            picked = picker.Chosen.ToList();
            UiStyles.Attach(this, StylePath);
            AddToClassList("accessory-picker");

            var row = new VisualElement { tooltip = picker.Tooltip }; row.AddToClassList("accessory-picker__row"); Add(row);
            if (picker.Chosen.Count > 0)
            {
                // The one shown first, and how many others come with it.
                var first = Picture(picker.Items[picker.Chosen[0]].Picture, "accessory-picker__first"); row.Add(first);
                if (picker.Chosen.Count > 1)
                {
                    var more = new Label("+" + (picker.Chosen.Count - 1)) { pickingMode = PickingMode.Ignore }; more.AddToClassList("accessory-picker__more"); first.Add(more);
                }
            }
            var texts = new VisualElement(); texts.AddToClassList("accessory-picker__texts"); row.Add(texts);
            var label = new Label(picker.Label); label.AddToClassList("accessory-picker__label"); texts.Add(label);
            var names = new Label(picker.Chosen.Count == 0 ? picker.None : string.Join(", ", picker.Chosen.Select(i => picker.Items[i].Name))); names.AddToClassList("accessory-picker__names"); texts.Add(names);
            open = Button("Choose", () => Open(drawer.resolvedStyle.display == DisplayStyle.None));
            open.name = "picker-open"; open.AddToClassList("accessory-picker__open"); row.Add(open);
            if (picker.Chosen.Count > 0)
            {
                var now = new Label(picker.Cost(picker.Chosen)); now.AddToClassList("accessory-picker__cost"); now.AddToClassList("accessory-picker__cost--now"); Add(now);
            }

            drawer.AddToClassList("accessory-picker__drawer"); drawer.style.display = DisplayStyle.None; Add(drawer);
            apply = Button("Apply", () =>
            {
                // The button says so first: a new number of designs builds N4N0's animator again.
                apply.text = "Applying…"; apply.SetEnabled(false);
                schedule.Execute(() => applied(picked.OrderBy(i => i).ToList())).StartingIn(30);
            });
            apply.name = "picker-apply"; apply.AddToClassList("mcb-button--primary");
        }

        /// <summary>The change could not be made: the choice stays as it was picked, to try again.</summary>
        public void Failed() { apply.text = "Apply"; Refresh(); }

        internal void Open(bool on)
        {
            if (on && !built) Build();
            drawer.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
            open.text = on ? "Close" : "Choose";
            if (on) return;
            picked.Clear(); picked.AddRange(picker.Chosen);
            Refresh();
        }

        private void Build()
        {
            built = true;
            var scroll = new ScrollView(ScrollViewMode.Vertical); scroll.AddToClassList("accessory-picker__scroll"); scroll.AddToClassList("orbiters-slim-scroll"); drawer.Add(scroll);
            var grid = new VisualElement(); scroll.Add(grid);
            for (int i = 0; i < picker.Items.Count; i++) { var tile = Tile(i); tiles.Add(tile); grid.Add(tile); }
            CardGrid.Attach(grid, 124f, 8f, (tile, width) => tile[0].style.height = Mathf.Round((width - 10f) / 1.6f));

            var foot = new VisualElement(); foot.AddToClassList("accessory-picker__foot"); drawer.Add(foot);
            var sum = new VisualElement(); sum.AddToClassList("accessory-picker__sum"); foot.Add(sum);
            says.AddToClassList("accessory-picker__says"); sum.Add(says);
            cost.AddToClassList("accessory-picker__cost"); sum.Add(cost);
            foot.Add(apply);
            Refresh();
        }

        private VisualElement Tile(int index)
        {
            var item = picker.Items[index];
            var tile = new VisualElement { tooltip = item.Tooltip, focusable = true, name = "picker-item-" + index }; tile.AddToClassList("accessory-picker__tile");
            var frame = new VisualElement { pickingMode = PickingMode.Ignore }; frame.AddToClassList("accessory-picker__frame"); tile.Add(frame);
            frame.Add(Picture(item.Picture, "accessory-picker__picture"));
            if (item.OtherPicture != null)
            {
                var other = Picture(item.OtherPicture, "accessory-picker__picture"); other.AddToClassList("accessory-picker__picture--other"); frame.Add(other);
            }
            var tick = new VisualElement { pickingMode = PickingMode.Ignore }; tick.AddToClassList("accessory-picker__tick"); tick.Add(new VectorIcon(IconGlyph.Check)); frame.Add(tick);
            var name = new Label(item.Name) { pickingMode = PickingMode.Ignore }; name.AddToClassList("accessory-picker__name"); tile.Add(name);
            foreach (var detail in item.Details)
            {
                var line = new Label(detail) { pickingMode = PickingMode.Ignore }; line.AddToClassList("accessory-picker__detail"); tile.Add(line);
            }
            tile.RegisterCallback<PointerDownEvent>(evt => { if (evt.button == 0) Flip(index); });
            tile.RegisterCallback<KeyDownEvent>(evt => { if (evt.keyCode == KeyCode.Space || evt.keyCode == KeyCode.Return) Flip(index); });
            return tile;
        }

        internal void Flip(int index)
        {
            if (!picked.Remove(index)) picked.Add(index);
            Refresh();
        }

        private void Refresh()
        {
            if (!built) return;
            for (int i = 0; i < tiles.Count; i++) tiles[i].EnableInClassList("accessory-picker__tile--on", picked.Contains(i));
            var sorted = picked.OrderBy(i => i).ToList();
            says.text = sorted.Count == 0 ? "Choose at least one." : sorted.Count + " chosen. " + picker.Says(sorted);
            cost.text = sorted.Count == 0 ? "" : picker.Cost(sorted);
            apply.SetEnabled(sorted.Count > 0 && !sorted.SequenceEqual(picker.Chosen.OrderBy(i => i)));
        }

        private static Image Picture(Func<Texture> picture, string style)
        {
            var image = new Image { scaleMode = ScaleMode.ScaleAndCrop, pickingMode = PickingMode.Ignore, image = picture?.Invoke() };
            image.AddToClassList(style);
            return image;
        }

        private static Button Button(string text, Action action)
        {
            var button = MyAvatarEditor.Button(text, () => { });
            button.AddToClassList("accessory-button");
            ButtonInteraction.RegisterImmediateClick(button, action);
            return button;
        }
    }
}
