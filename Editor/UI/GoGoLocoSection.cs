using System.Linq;
using System.Collections.Generic;
using Orbiters.MyAvatar.Editor.Locomotion;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor
{
    // GoGoLoco, Franada's locomotion system, in one click, framed like face tracking: offered on every humanoid avatar,
    // then what is on it (Select, Remove) with a big tile per version of GoGoLoco to switch between them, or the setup made
    // another way.
    internal sealed class GoGoLocoSection : AvatarSection
    {
        private const string LogoPath = "Packages/orbiters.myavatar/Editor/UI/GoGoLocoLogo.png";
        private static readonly Color Glow = new Color(.36f, .55f, 1f, .2f);

        private readonly MyAvatar avatar;
        private readonly VisualElement hero, plan;
        private readonly Label note;
        private IVisualElementScheduledItem pending;
        private string shown;
        private GameObject root;
        private GoGoLocoReport report;

        internal GoGoLocoSection(MyAvatar avatar) : base("Locomotion", card: false)
        {
            this.avatar = avatar;
            ToolHero.Style(this);
            hero = new VisualElement(); Body.Add(hero);
            plan = new VisualElement(); Body.Add(plan);
            note = new Label(); note.AddToClassList("ft-note"); note.style.display = DisplayStyle.None; Body.Add(note);
            ToolHero.Credit(Body, "Locomotion by", "Franada’s GoGoLoco", GoGoLoco.Author,
                GoGoLoco.Author + "\nGoGoLoco is Franada’s: credit it on your store or product page when you sell an avatar that uses it.");
            // The constructor just looked: only a later attach (docked again) catches up on what changed meanwhile.
            RegisterCallback<AttachToPanelEvent>(_ => { Subscribe(); if (attached) Schedule(); attached = true; });
            RegisterCallback<DetachFromPanelEvent>(_ => Unsubscribe());
            Refresh();
        }

        private bool attached;
        private System.IDisposable changes, edits;
        // What the other setups were last read from (DuplicateSetups.Key): a component or asset edit looks again only when it moved.
        private long setupsKey;

        private void Subscribe()
        {
            Unsubscribe();
            changes = AvatarChanges.Watch(avatar, AvatarFacets.Hierarchy | AvatarFacets.Undo, _ => { pending?.Pause(); Refresh(); });
            edits = AvatarChanges.Watch(avatar, AvatarFacets.Components | AvatarFacets.Imports, _ =>
            {
                var current = avatar ? TextureOptimization.AvatarRoot(avatar) : null;
                if (DuplicateSetups.Key(current != null ? current.transform : null) != setupsKey) { pending?.Pause(); Refresh(); }
            });
            PackageSetup.Finished += SetupFinished;
        }

        private void Unsubscribe()
        {
            changes?.Dispose(); changes = null; edits?.Dispose(); edits = null; PackageSetup.Finished -= SetupFinished;
        }

        private void SetupFinished(int id) { if (avatar && id == avatar.GetInstanceID()) Schedule(); }

        private void Schedule()
        {
            pending?.Pause();
            pending = schedule.Execute(Refresh).StartingIn(400);
        }

        private void Refresh()
        {
            // What a download finished meanwhile did (or why it didn't), said once.
            string finished = GoGoLoco.Downloads.TakeNote(avatar);
            if (finished != null) SetNote(finished, !finished.StartsWith("GoGoLoco is on", System.StringComparison.Ordinal), report: false);
            root = avatar ? TextureOptimization.AvatarRoot(avatar) : null;
            bool fits = root != null && GoGoLoco.Fits(root.transform);
            setupsKey = DuplicateSetups.Key(root != null ? root.transform : null);
            report = GoGoLoco.Inspect(fits ? root.transform : null);
            string state = !fits ? "" : (report.Prefab != null ? "ours:" + report.Prefab.GetInstanceID() + ":" + GoGoLoco.Version
                : report.Existing != null ? "other:" + report.Existing : "ready:" + GoGoLoco.Installed + ":" + GoGoLoco.UsesModularAvatar + ":" + GoGoLoco.Downloads.Waiting(avatar)) +
                ":" + string.Join("|", report.Foreign.Signals) +
                // What would be left out, or was: a change there changes what the frame says and does.
                ":" + Ids(report.OtherLocomotion) + ":" + report.Shared + ":" + Ids(report.LeftOut);
            style.display = state.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            if (state == shown) return;
            shown = state;
            hero.Clear(); Actions.Clear();
            if (report.Prefab != null) ShowOurs();
            else if (report.Existing != null) ShowOther();
            else if (fits) ShowSuggestion();
        }

        private static string Ids(IEnumerable<GameObject> objects) =>
            string.Join(",", objects.Where(o => o != null).Select(o => o.GetInstanceID() + "=" + o.name));

        private ToolHero Hero(string eyebrow, string eyebrowClass, string title, string subtitle, string version = null)
        {
            var frame = new ToolHero(hero, Glow, eyebrow, eyebrowClass, title, subtitle, version);
            var logo = AssetDatabase.LoadAssetAtPath<Texture2D>(LogoPath);
            if (logo != null)
            {
                var picture = new Image { image = logo, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
                picture.AddToClassList("ft-hero__picture");
                frame.Badge.Add(picture);
            }
            return frame;
        }

        private void ShowSuggestion()
        {
            string with = GoGoLoco.UsesModularAvatar ? "Modular Avatar" : "VRCFury";
            bool waiting = GoGoLoco.Downloads.Waiting(avatar);
            var foreign = report.Foreign;
            // Another locomotion VRCFury builds instead of the avatar's own (Rexouium 1.7's): GoGoLoco goes on in its place,
            // when it is an object of its own. Said beside a possible duplicate too: adding anyway would still leave it out.
            var others = report.OtherLocomotion.ToList();
            bool replaces = others.Count > 0;
            string shared = report.Shared;
            var frame = Hero(foreign.Found ? "GOGOLOCO SEEMS ALREADY SET UP" : replaces ? "ANOTHER LOCOMOTION ON THIS AVATAR" : "READY FOR GOGOLOCO",
                foreign.Found || replaces || report.LeftOut.Count > 0 ? "warning" : null, "GoGoLoco",
                "Franada’s locomotion system: sit, lie down and pose anywhere, stay in place, and more from the Action Menu in VRChat. It goes on with " + with +
                ", as GoGoLoco All; once it is on, you can switch to another version." +
                (waiting ? " It goes on as soon as Unity has imported what was downloaded."
                    : GoGoLoco.Installed ? "" : " What it downloads first (Creator Companion) is shown before anything changes."));
            Button add = null;
            add = MyAvatarEditor.PressButton(waiting ? "Downloading…" : foreign.Found ? "Add anyway" : replaces ? "Add in its place" : "Add", Press);
            add.AddToClassList(foreign.Found ? "ft-ghost" : "ft-primary");
            add.tooltip = shared != null ? shared
                : (foreign.Found
                    ? "Add GoGoLoco from My Avatar beside the setup already on this avatar (one Undo step). Only if you know the other one is not GoGoLoco or you will remove it."
                    : "Add GoGoLoco to this avatar (one Undo step).") +
                  (replaces ? " " + string.Join(" and ", others.Select(o => "“" + o.name + "”")) + " is left out of uploads in its place." : "");
            add.SetEnabled(!waiting && shared == null);
            if (report.LeftOut.Count > 0)
            {
                // GoGoLoco went (deleted in the Hierarchy, not with Remove) and what made way for it is still left out.
                var leftOut = report.LeftOut;
                ToolHero.Warning(frame.Actions, GoGoLoco.Describe(leftOut) + (leftOut.Count == 1 ? " is" : " are") + " still left out of uploads from when GoGoLoco was " +
                    "on this avatar, so it uploads without " + (leftOut.Count == 1 ? "that" : "those") + " locomotion. Bring " + (leftOut.Count == 1 ? "it" : "them") +
                    " back, or add GoGoLoco again.", strong: true);
                var back = MyAvatarEditor.Button("Bring it back", () =>
                {
                    Undo.IncrementCurrentGroup();
                    GoGoLoco.BringBack(root != null ? root.transform : null);
                    Undo.SetCurrentGroupName("Bring the other locomotion back into uploads");
                    SetNote(null, false);
                    Refresh();
                });
                back.AddToClassList("ft-ghost");
                back.tooltip = "Give " + string.Join(" and ", leftOut.Select(o => "“" + o.name + "”")) + " its own tag back: uploads take it again (one Undo step).";
                frame.Actions.Add(back);
            }
            if (foreign.Found)
            {
                ToolHero.DuplicateWarning(frame.Actions, DuplicateSetups.GoGoLoco, foreign, installed: false);
                SelectOther(frame.Actions, foreign.Object);
            }
            if (replaces)
            {
                ToolHero.Warning(frame.Actions, shared ?? GoGoLoco.OtherLocomotionWarning(others, installed: false), strong: shared != null);
                if (!foreign.Found) SelectOther(frame.Actions, others[0]);
            }
            frame.Actions.Add(add);

            void Press()
            {
                add.SetEnabled(false);
                var missing = GoGoLoco.Missing();
                if (missing.Count > 0)
                {
                    // The plan of what would be downloaded comes first; nothing changes until it is accepted.
                    SetNote(null, false);
                    plan.Clear();
                    plan.Add(new PackageSetupPrompt(GoGoLoco.Downloads, avatar, missing, "GoGoLoco", (result, warning) =>
                    {
                        plan.Clear();
                        SetNote(result, warning);
                        add.SetEnabled(!GoGoLoco.Downloads.Waiting(avatar));
                        shown = null;
                        Refresh();
                    }));
                    return;
                }
                SetNote("Adding GoGoLoco…", false);
                // Paint the immediate response before the prefab and Undo work.
                schedule.Execute(() =>
                {
                    string result = root != null ? GoGoLoco.Start(avatar, root.transform, others) : "The avatar is no longer open.";
                    var leftOut = result == null && root != null ? GoGoLoco.LeftOut(root.transform) : new List<GameObject>();
                    if (leftOut.Count > 0)
                        SetNote("GoGoLoco is on in place of " + GoGoLoco.Describe(leftOut) +
                                (leftOut.Count == 1 ? ", which stays in the scene but is" : ", which stay in the scene but are") +
                                " left out of uploads. Nothing else changed. Removing GoGoLoco brings it back.", false);
                    else SetNote(result, result != null);
                    shown = null;
                    add.SetEnabled(true);
                    Refresh();
                });
            }
        }

        private void ShowOurs()
        {
            var prefab = report.Prefab;
            string version = GoGoLoco.Version;
            var foreign = report.Foreign;
            var frame = Hero(foreign.Found ? "GOGOLOCO SET UP TWICE" : "GOGOLOCO ON",
                foreign.Found || report.OtherLocomotion.Count > 0 ? "warning" : null, report.Variant != null ? "GoGoLoco " + report.Variant.Name : "GoGoLoco",
                "“" + prefab.name + "” is on this avatar: its menu is in the Action Menu in VRChat." +
                (report.LeftOut.Count > 0 ? " In its place, " + GoGoLoco.Describe(report.LeftOut) + " stays in the scene and is left out of uploads; removing GoGoLoco brings it back." : ""),
                version != null ? "v" + version : null);
            if (foreign.Found)
            {
                ToolHero.DuplicateWarning(frame.Actions, DuplicateSetups.GoGoLoco, foreign, installed: true);
                SelectOther(frame.Actions, foreign.Object);
            }
            if (report.OtherLocomotion.Count > 0)
            {
                // GoGoLoco added beside it (before My Avatar knew of it): VRCFury stops every upload until one makes way.
                var others = report.OtherLocomotion.ToList();
                ToolHero.Warning(frame.Actions, report.Shared ?? GoGoLoco.OtherLocomotionWarning(others, installed: true), strong: true);
                if (report.Shared == null)
                {
                    var leave = MyAvatarEditor.Button("Leave it out of uploads", () =>
                    {
                        var now = root != null ? GoGoLoco.OtherLocomotion(root.transform, prefab != null ? prefab.transform : null) : new List<GameObject>();
                        string problem = now.Count == others.Count && now.All(others.Contains) ? null
                            : "The avatar's other locomotion changed since this was shown. Nothing was changed: look at the frame again.";
                        if (problem == null)
                        {
                            Undo.IncrementCurrentGroup();
                            problem = GoGoLoco.LeaveOut(root.transform, others);
                            Undo.SetCurrentGroupName("Leave the other locomotion out of uploads");
                        }
                        SetNote(problem ?? "Left out of uploads: " + GoGoLoco.Describe(others) + ". Nothing else changed.", problem != null);
                        shown = null;
                        Refresh();
                    });
                    leave.AddToClassList("ft-primary");
                    leave.tooltip = "Tag " + string.Join(" and ", others.Select(o => "“" + o.name + "”")) + " EditorOnly: it stays in the scene, uploads leave it out (one Undo step).";
                    frame.Actions.Add(leave);
                }
                if (!foreign.Found) SelectOther(frame.Actions, others[0]);
            }
            ShowVariants(frame.Frame, prefab);
            var select = MyAvatarEditor.Button("Select", () => { Selection.activeGameObject = prefab; EditorGUIUtility.PingObject(prefab); });
            select.AddToClassList("avatar-link");
            select.tooltip = "Select GoGoLoco on the avatar.";
            Actions.Add(select);
            if (!GoGoLoco.Removable(prefab)) return;
            var remove = MyAvatarEditor.PressButton("Remove", () =>
            {
                SetEnabled(false);
                schedule.Execute(() => { GoGoLoco.Remove(prefab); SetEnabled(true); SetNote(null, false); Refresh(); });
            });
            remove.AddToClassList("avatar-link");
            remove.tooltip = "Take GoGoLoco off this avatar. Undo puts it back; the downloaded package stays installed.";
            Actions.Add(remove);
        }

        // One big tile per version, like face tracking's trackers: the one on the avatar lit, the others a press away.
        private void ShowVariants(VisualElement frame, GameObject prefab)
        {
            var current = report.Variant;
            var variants = GoGoLoco.Variants(current != null ? current.ModularAvatar : GoGoLoco.UsesModularAvatar);
            if (variants.Count == 0 || (variants.Count == 1 && current != null && variants[0].Path == current.Path)) return;
            bool removable = GoGoLoco.Removable(prefab);
            var block = new VisualElement(); block.AddToClassList("gogo-variants"); frame.Add(block);
            var title = new Label("Version"); title.AddToClassList("ft-setting__title"); title.AddToClassList("gogo-variants__title"); block.Add(title);
            var tiles = new VisualElement(); tiles.AddToClassList("ft-trackers"); block.Add(tiles);
            var caption = new Label(); caption.AddToClassList("ft-trackers__caption"); block.Add(caption);
            var buttons = new List<(GoGoLocoVariant variant, Button tile)>();
            foreach (var variant in variants)
            {
                int bits = variant.BitsOn(root != null ? root.transform : null);
                var tile = MyAvatarEditor.PressButton("", () => Switch(prefab, variant, buttons, tiles, caption));
                tile.AddToClassList("ft-tracker"); tile.AddToClassList("gogo-variant");
                tile.EnableInClassList("ft-tracker--on", current != null && variant.Path == current.Path);
                var icon = AssetDatabase.LoadAssetAtPath<Texture2D>(variant.IconPath);
                if (icon != null)
                {
                    var picture = new Image { image = icon, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
                    picture.AddToClassList("gogo-variant__icon"); tile.Add(picture);
                }
                var name = new Label(variant.Name); name.AddToClassList("ft-tracker__name"); name.pickingMode = PickingMode.Ignore; tile.Add(name);
                var sub = new Label(variant.Tagline); sub.AddToClassList("ft-tracker__sub"); sub.pickingMode = PickingMode.Ignore; tile.Add(sub);
                var cost = new Label(bits == variant.Bits ? bits + " bits" : "+" + bits + " bits");
                cost.AddToClassList("ft-bits"); cost.AddToClassList("gogo-variant__bits"); cost.pickingMode = PickingMode.Ignore; tile.Add(cost);
                tile.tooltip = variant.Description + " " + Cost(variant, bits) +
                               (removable ? "" : "\nGoGoLoco is part of this avatar's own prefab: change its version in that prefab.");
                tile.SetEnabled(removable);
                tiles.Add(tile);
                buttons.Add((variant, tile));
            }
            caption.text = current != null ? current.Description + " " + Cost(current, current.BitsOn(root != null ? root.transform : null))
                : "“" + prefab.name + "” isn't one of this GoGoLoco's versions: choose one to put it in its place.";
        }

        private static string Cost(GoGoLocoVariant variant, int bits) =>
            variant.Bits == 0 ? "" : bits == variant.Bits ? bits + " synced parameter bits."
                : bits + " synced parameter bits on this avatar (" + variant.Bits + " in all; the rest it shares with the avatar's own, like VRCEmote).";

        // The pressed tile lights at once and the others wait; the prefab is swapped on the next frame (one Undo step).
        private void Switch(GameObject prefab, GoGoLocoVariant target, List<(GoGoLocoVariant variant, Button tile)> buttons, VisualElement tiles, Label caption)
        {
            if (report.Variant != null && report.Variant.Path == target.Path) return;
            foreach (var (variant, tile) in buttons) tile.EnableInClassList("ft-tracker--on", variant == target);
            tiles.SetEnabled(false);
            caption.text = "Switching to GoGoLoco " + target.Name + "…";
            SetNote(null, false);
            schedule.Execute(() =>
            {
                bool done = GoGoLoco.Switch(prefab, target, out string problem);
                tiles.SetEnabled(true);
                SetNote(done ? problem ?? "GoGoLoco " + target.Name + " is on this avatar. Undo goes back." : problem, problem != null);
                shown = null;
                Refresh();
            });
        }

        // Selects the object carrying the other setup, when one does (not the avatar's own controllers).
        private void SelectOther(VisualElement actions, GameObject other)
        {
            if (other == null || (root != null && other == root)) return;
            var select = MyAvatarEditor.Button("Select the other", () => { Selection.activeGameObject = other; EditorGUIUtility.PingObject(other); });
            select.AddToClassList("ft-ghost");
            select.tooltip = "Select “" + other.name + "” on this avatar.";
            actions.Add(select);
        }

        private void ShowOther()
        {
            var frame = Hero("GOGOLOCO", "muted", "Already set up", "GoGoLoco is already set up: " + (report.Foreign.Found ? report.Foreign.Summary : report.Existing) + ".");
            if (report.ExistingObject == null) return;
            var target = report.ExistingObject;
            var select = MyAvatarEditor.Button("Select", () => { Selection.activeGameObject = target; EditorGUIUtility.PingObject(target); });
            select.AddToClassList("ft-ghost");
            frame.Actions.Add(select);
        }

        private void SetNote(string text, bool warning, bool report = true) => AvatarSection.ShowNote(note, text, warning, "Locomotion", avatar, report);
    }
}
