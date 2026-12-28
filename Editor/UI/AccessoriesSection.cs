using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.Refit;
using Orbiters.Toolkit.Editor.VRChat;
using Orbiters.Toolkit.Editor.VRChat.Attachments;
using Orbiters.Toolkit.Editor.VRChat.Refit;
using Orbiters.Toolkit.VRChat;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor
{
    // Clothes and accessories: a drop field like the texture one, the one question it may ask (which hand), what
    // needs a manual step, and the accessories on the avatar with their bone and a Remove button. On a custom base, each
    // accessory's fit question lives in its entry (AccessoriesSection.Fit.cs).
    internal sealed partial class AccessoriesSection : AvatarSection
    {
        internal const string Feature = "myavatar.accessories";
        internal static bool Enabled => OrbitersFeatures.IsEnabled(Feature);

        // What the section needs from the Inspector: its busy lock, the AI switch state and the texture pipeline.
        internal sealed class Host
        {
            public Func<Func<Task>, Task> Run;
            public Func<bool> AiOn;
            public Action<bool> SetAi;
            /// <summary>Applies the images to the scope (null: the avatar); their Undo joins the tail's step when nothing came in between.</summary>
            public Func<string[], Transform[], UndoTail, Task<TextureDrops.Result>> ApplyTextures;
            /// <summary>Adds words to what the field says under a texture result (what an archive or package left out).</summary>
            public Action<string> AddDetail = _ => { };
            public Action<string> Background;
            /// <summary>The Inspector's shared drop field.</summary>
            public DropZone Zone;
            /// <summary>True while the drop field shows the accessories' progress and status (the last drop was one).</summary>
            public Func<bool> OwnsZone = () => true;
            /// <summary>The field shows the accessories from now on: called before any accessory progress is shown in it.</summary>
            public Action ClaimZone = () => { };
            /// <summary>The field shows textures again: a drop that held nothing to put on, only textures, is a texture set.</summary>
            public Action ReleaseZone = () => { };
        }

        private readonly MyAvatar avatar;
        private readonly Host host;
        private readonly DropZone zone;
        private readonly VisualElement choice, notes, list;
        private CancellationTokenSource ai;
        internal int revision;
        // Accessories placed from their Bone menu: an AI answer still on its way never moves them again.
        private readonly HashSet<OrbitersAttachment> placedByHand = new HashSet<OrbitersAttachment>();
        internal Func<string, AccessoryAi.Request, CancellationToken, Task<AccessoryAi.Result>> RequestAi = AccessoryAi.RequestAsync;
        internal Func<string> Token = () => AuthenticationService.GetAuth()?.token;

        // No card around it: the drop field sits directly in the section, like the texture one.
        internal AccessoriesSection(MyAvatar avatar, Host host) : base("Clothes and accessories", card: false)
        {
            this.avatar = avatar;
            this.host = host;
            // The Inspector's one drop field ("Drop anything"): it sends accessory drops here.
            zone = host.Zone ?? new DropZone(DropZone.Anything, _ => { }, Array.Empty<VisualElement>(), host.SetAi);
            choice = new VisualElement(); choice.AddToClassList("accessory-choice"); Body.Add(choice);
            notes = new VisualElement(); notes.AddToClassList("accessory-notes"); Body.Add(notes);
            list = new VisualElement(); list.AddToClassList("accessory-list"); Body.Add(list);

            RegisterCallback<DetachFromPanelEvent>(_ => { Detach(); detached = true; });
            // It listens while on screen only. Docked again or the Inspector rebuilt: it catches up on what changed meanwhile.
            RegisterCallback<AttachToPanelEvent>(_ => { Subscribe(); if (detached) { detached = false; Schedule(); } });
            FeatureChanged(Feature);
        }

        private bool detached;
        private IDisposable changes;

        private void Subscribe()
        {
            Unsubscribe();
            AccessoryService.Changed += Changed;
            // Changes to this avatar's objects and Undo, told once they settle (AvatarChanges waits as Schedule did).
            changes = AvatarChanges.Watch(avatar, AvatarFacets.Hierarchy | AvatarFacets.Undo, _ => { pending?.Pause(); Refresh(); });
            OrbitersFeatures.Changed += FeatureChanged;
            CustomBaseDetection.Changed += BaseChanged;
            RefitRecords.Changed += RecordChanged;
            RefitEngine.Changed += Schedule;
        }

        private void Unsubscribe()
        {
            AccessoryService.Changed -= Changed; changes?.Dispose(); changes = null;
            OrbitersFeatures.Changed -= FeatureChanged;
            CustomBaseDetection.Changed -= BaseChanged; RefitRecords.Changed -= RecordChanged; RefitEngine.Changed -= Schedule;
        }

        internal void Detach()
        {
            Unsubscribe();
            CancelAi();
            DetachFit();
        }

        internal DropZone Zone => zone;

        private void FeatureChanged(string key)
        {
            if (key != Feature) return;
            Refresh();
        }

        // An operation on the avatar just ended (a drop, an installation, a removal), maybe in this very frame: its objects
        // are read again, not from the snapshot, which may not have heard of them yet.
        private void Changed(MyAvatar changed)
        {
            if (changed != avatar) return;
            AvatarSnapshot.Of(avatar.gameObject)?.Invalidate();
            Refresh();
        }

        // The accessories on the avatar, from its snapshot (shared with the other sections, kept up to date by the change
        // bus and AvatarChanges' signature).
        private List<OrbitersAttachment> Installed()
        {
            var found = new List<OrbitersAttachment>();
            foreach (var attachment in AvatarSnapshot.Of(avatar.gameObject).All<OrbitersAttachment>()) if (attachment) found.Add(attachment);
            return found;
        }

        private IVisualElementScheduledItem pending;
        private void Schedule() { pending?.Pause(); pending = schedule.Execute(Refresh).StartingIn(300); }

        // A new drop, the AI switch turned off or another account: answers still on their way are dropped.
        internal void CancelAi() { revision++; ai?.Cancel(); ai = null; host.Background(null); }

        /// <summary>
        /// What the drop did; null when it failed or was not started. <paramref name="record"/>: the drop's outcome, written
        /// when the drop ends (here when it never started, or by AccessoryService, or once its textures are applied).
        /// </summary>
        internal async Task<List<AccessoryService.Outcome>> Drop(string[] paths, DropRecord record = null)
        {
            host.ClaimZone();
            if (AccessoryService.Busy(avatar))
            {
                zone.ShowDone("Still adding the previous accessory: drop again once it is on.", true);
                if (record != null) { record.reason = "busy"; DropLog.Write(record); }
                return null;
            }
            CancelAi();
            zone.ShowProgress(.02f, "Opening…");
            List<AccessoryService.Outcome> outcomes = null;
            await Report(async () => await FollowUp(outcomes = await AccessoryService.DropAsync(avatar, paths, (value, text) => zone.ShowProgress(value, text), CancellationToken.None, record)));
            // Not written and no choice waiting: the drop never started (another job held the avatar).
            if (record != null && !record.written && AccessoryService.PendingOptions(avatar, out _).Count == 0)
            {
                record.reason = record.reason ?? "accessory-failed";
                DropLog.Write(record);
            }
            return outcomes;
        }

        private async Task Choose(string answer)
        {
            if (AccessoryService.Busy(avatar)) return;
            CancelAi();
            host.ClaimZone();
            zone.ShowProgress(.7f, "Attaching…");
            await Report(async () => await FollowUp(await AccessoryService.ChooseAsync(avatar, answer, (value, text) => zone.ShowProgress(value, text), CancellationToken.None)));
        }

        // Failures belong to this field, not to the texture field the Inspector reports to.
        private async Task Report(Func<Task> work)
        {
            try { await work(); }
            catch (OperationCanceledException) { AccessoryService.Status(avatar, "Cancelled.", false, avatar.accessoryNotes); }
            catch (Exception ex)
            {
                AccessoryService.Status(avatar, ex.Message, true, avatar.accessoryNotes, AccessoryService.Cause(ex));
                // Sent as the exception, without its message (it may name the item).
                MyAvatarIssueReporter.Reporter.Shown("Accessories: the work stopped with an exception.", exception: ex);
            }
        }

        private async Task FollowUp(List<AccessoryService.Outcome> outcomes)
        {
            Refresh();
            // Images of the drop go to the accessories just added (or to the avatar when nothing was added).
            var images = outcomes.SelectMany(o => o.images ?? new List<string>()).Distinct().Where(File.Exists).ToArray();
            // The material repair and the textures join the drop's Undo step (one Undo takes the whole drop back) while
            // nothing else was done meanwhile; otherwise each is its own step, so an edit made while the textures were
            // read never joins the drop. A drop finished after a reload has none: what follows it later is its own step.
            var first = outcomes.FirstOrDefault(o => o.undoGroup > 0);
            var tail = first != null ? new UndoTail(first.undoGroup, first.undoNext) : null;
            try
            {
                foreach (var outcome in outcomes.Where(o => o.attachment))
                {
                    try
                    {
                        int repaired = 0;
                        void Repair() => repaired = AccessoryMaterials.Repair(avatar, outcome.attachment);
                        if (tail != null) tail.Join(Repair); else Repair();
                        if (repaired > 0) AddNotes(new MyAvatar.AccessoryNote { accessory = outcome.attachment,
                            text = $"Prepared {repaired} material(s): repaired broken imports and defaulted missing surface maps to matte. Undo restores the original materials." });
                    }
                    catch (Exception ex) { AddNotes(new MyAvatar.AccessoryNote { accessory = outcome.attachment, text = ex.Message, warning = true, reason = AccessoryNoteReason.MaterialRepairFailed }); }
                }
                if (images.Length > 0)
                {
                    var scope = outcomes.Where(o => o.attachment != null).Select(o => o.attachment.transform).ToArray();
                    // Materials whose shader is missing have no slots: the accessory itself was still added.
                    // Nothing was put on: the drop was textures (an archive or package holding only them), shown as a texture set.
                    if (scope.Length == 0) host.ReleaseZone();
                    if (scope.Length > 0 && TextureChanges.Scoped(TextureMatching.Slots(avatar), scope.ToList()).Count == 0)
                        AccessoryService.Status(avatar, ((avatar.accessoryStatus ?? "") + " Its textures were not applied: its materials have no texture slot My Avatar can edit (is their shader installed?).").Trim(),
                            avatar.accessoryWarning, avatar.accessoryNotes);
                    else if (scope.Length > 0) await host.ApplyTextures(images, scope, tail);
                    else await ApplyDropTextures(outcomes.FirstOrDefault(o => o.record != null || o.textureNote != null), images, tail);
                }
            }
            finally
            {
                foreach (var staging in outcomes.Select(o => o.staging).Distinct()) AccessoryService.Release(avatar, staging);
            }
            if (host.AiOn()) _ = AskAiAsync(outcomes.Where(o => o.attachment != null && o.plan != null).ToList(), revision);
            // Every drop asks again: on a custom base, does it fit?
            _ = CheckFitsAsync(outcomes.Where(o => o.attachment).Select(o => o.attachment).ToList(), dropped: true);
            _ = NameAsync(outcomes.Where(o => o.attachment).Select(o => o.attachment).ToList());
        }

        // The textures of a drop that put nothing on are its result: the field says what they did and what the archive or
        // package left out, and the drop's outcome is written once they are applied (or failed).
        private async Task ApplyDropTextures(AccessoryService.Outcome outcome, string[] images, UndoTail tail)
        {
            var record = outcome?.record;
            if (record != null) record.route = "accessory, then textures";
            TextureDrops.Result result;
            try { result = await host.ApplyTextures(images, null, tail); }
            catch (Exception ex)
            {
                if (record != null) { string reason = DropLog.ReasonOf(ex); record.reason = reason == "error" ? "texture-import-failed" : reason; DropLog.Write(record); }
                throw;
            }
            if (!string.IsNullOrEmpty(outcome?.textureNote)) host.AddDetail(outcome.textureNote);
            if (record == null) return;
            var (placed, pending) = result?.Counts() ?? (0, 0);
            record.applied = placed; record.unmatched = pending; record.ignored += result?.Set?.Ignored ?? 0;
            record.reason = result == null ? "cancelled" : "none";
            DropLog.Write(record);
        }

        // A drop Unity finished after reloading its scripts: its images and AI help, as after any drop.
        private void ResumeFollowUp()
        {
            if (!AccessoryService.HasFollowUp(avatar)) return;
            _ = host.Run(async () =>
            {
                var outcomes = AccessoryService.TakeFollowUp(avatar);
                if (outcomes == null) return;
                CancelAi();
                await Report(() => FollowUp(outcomes));
                AccessoryFollowUps.Complete(avatar, outcomes);
            });
        }

        // Answers are for the drop, account and AI switch they were asked with.
        private bool Current(int started, string token) => started == revision && avatar && host.AiOn() && Token() == token;

        // Where an accessory is attached: an AI answer only applies to the placement it was asked about.
        private static (OrbitersAttachment.AttachMode mode, Transform parent, string links, Transform owner, Vector3 position, Quaternion rotation, Vector3 scale) Placement(OrbitersAttachment attachment) =>
            (attachment.mode, attachment.parent, string.Join(",", attachment.links.Select(l => (l.from ? l.from.GetInstanceID() : 0) + ">" + (l.to ? l.to.GetInstanceID() : 0))),
                attachment.transform.parent, attachment.transform.localPosition, attachment.transform.localRotation, attachment.transform.localScale);

        // After the local install: a guessed bone, unmatched clothing bones and manual steps, answered in the background.
        internal async Task AskAiAsync(List<AccessoryService.Outcome> outcomes, int started)
        {
            string token = Token();
            if (string.IsNullOrEmpty(token)) return;
            var source = ai = new CancellationTokenSource();
            try
            {
                foreach (var outcome in outcomes)
                {
                    if (!Current(started, token)) return;
                    if (!outcome.attachment) continue;
                    var request = AccessoryAi.ForPlan(outcome.plan, outcome.candidate, outcome.docs);
                    if (!request.worthAsking) continue;
                    var placement = Placement(outcome.attachment);
                    host.Background($"Orbiters AI is checking {outcome.attachment.name}…");
                    var result = await RequestAi(token, request, source.Token);
                    source.Token.ThrowIfCancellationRequested();
                    if (!Current(started, token)) return;
                    // Placed by the user meanwhile (Bone menu, Inspector, Undo) or removed: their choice stands.
                    if (!outcome.attachment || placedByHand.Contains(outcome.attachment) || Placement(outcome.attachment) != placement) continue;
                    Apply(outcome, result);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (Current(started, token)) AddNotes(new MyAvatar.AccessoryNote { text = "Orbiters AI unavailable: " + ex.Message, warning = true, reason = AccessoryNoteReason.AiUnavailable }); }
            finally { if (ai == source) { ai = null; host.Background(null); } source.Dispose(); }
        }

        private void Apply(AccessoryService.Outcome outcome, AccessoryAi.Result result)
        {
            var attachment = outcome.attachment;
            // A late answer is its own Undo step: undoing it keeps the drop and whatever was done since.
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Orbiters AI: attach " + attachment.name);
            if (result.target != null && attachment.mode == OrbitersAttachment.AttachMode.Parent && outcome.plan.ParentGuessed)
                AttachmentInstaller.Retarget(attachment, result.target, snap: false);
            if (result.links.Count > 0) AttachmentInstaller.Link(attachment, result.links);
            Undo.CollapseUndoOperations(group);
            Undo.IncrementCurrentGroup();
            AddNotes(result.setup.Select(s => new MyAvatar.AccessoryNote { target = s.target, accessory = attachment, text = s.reason, warning = true, reason = AccessoryNoteReason.AiSetup })
                .Concat(result.warnings.Select(w => new MyAvatar.AccessoryNote { accessory = attachment, text = w })).ToArray());
            Refresh();
        }

        private void AddNotes(params MyAvatar.AccessoryNote[] added)
        {
            if (added.Length == 0) return;
            AccessoryService.Status(avatar, avatar.accessoryStatus, avatar.accessoryWarning || added.Any(n => n.warning), avatar.accessoryNotes.Concat(added).ToList());
        }

        private void Refresh()
        {
            if (!avatar || !Enabled) { style.display = DisplayStyle.None; return; }
            // Keep an active drop's choices reachable, but leave no empty heading on an avatar.
            var installed = Installed();
            bool hasContent = installed.Count > 0 ||
                AccessoryService.PendingOptions(avatar, out _).Count > 0 || VrcLens.AwaitsManager(avatar);
            style.display = hasContent ? DisplayStyle.Flex : DisplayStyle.None;
            if (AccessoryService.Busy(avatar)) return;
            if (AccessoryService.HasFollowUp(avatar)) schedule.Execute(ResumeFollowUp);
            if (host.OwnsZone())
            {
                if (string.IsNullOrEmpty(avatar.accessoryStatus)) zone.ShowIdle();
                else zone.ShowDone(avatar.accessoryStatus, avatar.accessoryWarning);
            }
            RefreshChoice();
            RefreshNotes(installed);
            RefreshList(installed);
            RefreshFit();
            RefreshNames();
        }

        // A VRCLens drop waiting for Avatars 3.0 Manager: what it downloads, kept while it waits (its plan is read once).
        private VisualElement managerPrompt;

        private void RefreshChoice()
        {
            choice.Clear();
            if (VrcLens.AwaitsManager(avatar) && !VrcLens.Downloads.Waiting(avatar))
            {
                choice.style.display = DisplayStyle.Flex;
                managerPrompt ??= new PackageSetupPrompt(VrcLens.Downloads, avatar, new[] { VrcLens.ManagerId }, "VRCLens", (note, warning) =>
                {
                    managerPrompt = null;
                    if (note == null || warning) VrcLens.Forget(avatar);
                    AccessoryService.Status(avatar, note ?? "Cancelled · VRCLens was not imported.", warning, avatar.accessoryNotes);
                });
                choice.Add(managerPrompt);
                return;
            }
            managerPrompt = null;
            var options = AccessoryService.PendingOptions(avatar, out bool hands);
            choice.style.display = options.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            if (options.Count == 0) return;
            if (hands)
            {
                Title("This accessory comes for each hand. Which one should hold it?");
                var row = new VisualElement(); row.AddToClassList("accessory-choice__row"); choice.Add(row);
                foreach (var (label, value) in options)
                {
                    var answer = value;
                    var button = Small(label, () => { choice.style.display = DisplayStyle.None; _ = host.Run(() => Choose(answer)); });
                    button.RemoveFromClassList("accessory-button");
                    row.Add(button);
                }
                return;
            }
            // Each item with its picture and, with AI help on, a clean name; an add-on ("Extra Tentacles") is offered together
            // with the item it goes with.
            _ = NameOptionsAsync(options);
            var addons = options.Where(o => AccessoryCandidates.IsAddon(o.label)).ToList();
            bool together = addons.Count > 0 && addons.Count < options.Count;
            string Names(IEnumerable<(string label, string value)> items, string separator) => string.Join(separator, items.Select(o => OptionName(o.value, o.label)));
            Title(together ? $"{Names(addons, " and ")} look{(addons.Count == 1 ? "s" : "")} like an add-on of {Names(options.Except(addons), " or ")}: add them together, or pick."
                : options.Count == 1 ? $"One more item of this drop: add it, or choose Done to leave it out."
                                    : $"This drop holds {options.Count} different items: choose what to add. The others stay here until you are done.");
            var cards = new VisualElement(); cards.AddToClassList("accessory-choice__cards"); choice.Add(cards);
            // As wide as the field allows, same margins left and right, like MCB's asset gallery; the picture stays square.
            CardGrid.Attach(cards, 112f, 8f, (card, width) =>
            {
                var picture = card.Q(className: "accessory-option__picture");
                if (picture != null) picture.style.height = width - 12f;
            });
            foreach (var (label, value) in options)
            {
                var answer = value;
                var card = new VisualElement { tooltip = label + "\n" + value }; card.AddToClassList("accessory-option"); cards.Add(card);
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(value);
                string key = ModelThumbnails.KeyFor(value);
                var picture = new AssetThumbnail(() => ModelThumbnails.Get(asset, key), asset != null);
                picture.AddToClassList("accessory-option__picture"); card.Add(picture);
                var name = new Label(OptionName(value, label)); name.AddToClassList("accessory-option__name"); card.Add(name);
                var add = Small("Add", () => { card.style.display = DisplayStyle.None; _ = host.Run(() => Choose(answer)); });
                add.AddToClassList("accessory-option__button"); card.Add(add);
            }
            var actions = new VisualElement(); actions.AddToClassList("accessory-choice__actions"); choice.Add(actions);
            var all = Small(options.Count == 2 ? "Add both" : "Add all", () => { choice.style.display = DisplayStyle.None; _ = host.Run(() => Choose(AccessoryService.AllOptions)); });
            if (together) all.AddToClassList("mcb-button--primary");
            // One item left: its own Add is the way to add it.
            if (options.Count > 1) actions.Add(all);
            actions.Add(Small("Done", () => AccessoryService.DismissChoice(avatar)));
        }

        private void Title(string text)
        {
            var title = new Label(text); title.AddToClassList("accessory-choice__title"); choice.Add(title);
        }

        // Notes about an accessory on the avatar go in its entry of the list; the rest (refused files, errors) stay here.
        internal void RefreshNotes(List<OrbitersAttachment> installed = null)
        {
            notes.Clear();
            installed ??= Installed();
            // A note about an accessory or an object on the avatar goes once that is gone (removed, undone), and a fit
            // question once its accessory is no longer attached.
            if (avatar.accessoryNotes.RemoveAll(n => Gone(n.accessory) || Gone(n.target) ||
                    !string.IsNullOrEmpty(n.fit) && !(n.accessory is OrbitersAttachment a && installed.Contains(a))) > 0)
                EditorUtility.SetDirty(avatar);
            foreach (var note in avatar.accessoryNotes.Where(n => !(n.accessory is OrbitersAttachment a && installed.Contains(a))))
                AddNote(notes, note);
            DesktopPrompt(notes, installed);
        }

        // Bound to an object that was destroyed since; a note bound to nothing is not.
        internal static bool Gone(UnityEngine.Object value) => !ReferenceEquals(value, null) && !value;

        // A package an accessory needs, installed in one click. Only a project with VRChat's package resolver can install
        // from Unity (projects made by Orbiters - N4N0 or ALCOM have none): the others say where to add it.
        private static VisualElement InstallPrompt(string package, string name, string pitch, Action installed = null)
        {
#if MYAVATAR_VPM
            var prompt = new Orbiters.Toolkit.Editor.Vpm.DependencyPrompt(package, pitch, "orbiters.myavatar");
            if (installed != null) prompt.Installed += installed;
            return prompt;
#else
            var text = new Label(pitch + " Add " + name + " to this project in Orbiters - N4N0, ALCOM or the Creator Companion.");
            text.AddToClassList("accessory-note__text");
            return text;
#endif
        }

        private void AddNote(VisualElement parent, MyAvatar.AccessoryNote note)
        {
            if (!string.IsNullOrEmpty(note.fit)) { FitCard(parent, note); return; }
            var row = new VisualElement(); row.AddToClassList("accessory-note"); parent.Add(row);
            var dot = new VisualElement(); dot.AddToClassList("accessory-note__dot"); dot.EnableInClassList("warning", note.warning); row.Add(dot);
            var text = new Label(note.text); text.AddToClassList("accessory-note__text"); row.Add(text);
            if (note.modularAvatar) parent.Add(InstallPrompt("nadena.dev.modular-avatar", "Modular Avatar", "This accessory is made for Modular Avatar."));
            if (note.vrcFury) parent.Add(InstallPrompt("com.vrcfury.vrcfury", "VRCFury", "VRCFury adds a menu toggle and exact armature links."));
            if (!string.IsNullOrEmpty(note.duplicate))
            {
                var path = note.duplicate;
                var target = note.target as GameObject;
                row.Add(Small("Replace", () => _ = host.Run(() => Replace(note.accessory as OrbitersAttachment, target, path))));
                row.Add(Small("Add another", () => _ = host.Run(() => AddAnother(path))));
            }
            if (note.target != null)
            {
                var target = note.target;
                row.Add(Small("Select", () => Select(target)));
            }
            if (note.armatureFit && note.accessory is OrbitersAttachment fitted)
            {
                row.Add(Small("Cancel", () =>
                {
                    // Bones moved since the fit are the user's: asked about first, put back on a second Cancel.
                    if (AttachmentFit.Cancel(fitted, force: note.warning))
                        AccessoryService.Status(avatar, avatar.accessoryStatus, avatar.accessoryWarning, avatar.accessoryNotes.Where(n => n != note).ToList());
                    else
                    {
                        int moved = fitted.fitted.Count;
                        note.warning = true;
                        note.reason = AccessoryNoteReason.ArmatureFitMoved;
                        note.text = $"{fitted.DisplayName}: bones moved since the fit stay as they are ({moved}). Cancel again puts them back too.";
                        AccessoryService.Status(avatar, avatar.accessoryStatus, true, avatar.accessoryNotes);
                    }
                }));
            }
        }

        internal void RefreshList(List<OrbitersAttachment> installed = null)
        {
            list.Clear();
            installed ??= Installed();
            if (installed.Count == 0) return;
            // The avatar's slots once for every accessory's texture card.
            List<TextureSlot> slots = null;
            var title = new Label("On this avatar"); title.AddToClassList("accessory-list__title"); list.Add(title);
            foreach (var attachment in installed)
            {
                var entry = new VisualElement(); entry.AddToClassList("accessory-entry"); list.Add(entry);
                var row = new VisualElement(); row.AddToClassList("accessory-item"); entry.Add(row);
                // What it looks like as worn (its refit included), rendered in the background and kept.
                var worn = attachment.gameObject;
                bool lens = VrcLens.IsItem(attachment);
                string look = ModelThumbnails.KeyFor(attachment.variant) + "|" + attachment.name + "|" + string.Join(",",
                    attachment.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(r => r.sharedMesh ? r.sharedMesh.GetInstanceID() : 0)) + "|" + string.Join(",",
                    attachment.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Select(m => m ? m.GetInstanceID() : 0));
                // VRCLens's camera shows only in game: its own camera model stands for it.
                var picture = new AssetThumbnail(() => lens ? VrcLens.Picture() : ModelThumbnails.Get(worn, look));
                picture.AddToClassList("accessory-item__picture"); row.Add(picture);
                // Beside the picture: its name and pills on top with actions that wrap cleanly when narrow, then how it is attached.
                var body = new VisualElement(); body.AddToClassList("accessory-item__body"); row.Add(body);
                var top = new VisualElement(); top.AddToClassList("accessory-item__top"); body.Add(top);
                var identity = new VisualElement(); identity.AddToClassList("accessory-item__identity"); top.Add(identity);
                var name = new Label(attachment.DisplayName) { tooltip = attachment.DisplayName != attachment.name ? attachment.name : null };
                name.AddToClassList("accessory-item__name"); identity.Add(name);
                var status = FitStatus(attachment); if (status != null) identity.Add(status);
                if (attachment.gallery != null && attachment.gallery.Installed)
                {
                    var gallery = new Label("Gallery " + attachment.gallery.version) { tooltip = attachment.gallery.assetName + " " + attachment.gallery.version + " from the asset gallery" +
                        (string.IsNullOrEmpty(attachment.gallery.creatorName) ? "" : ", by " + attachment.gallery.creatorName) + "." };
                    gallery.AddToClassList("accessory-item__gallery"); identity.Add(gallery);
                }
                var actions = new VisualElement(); actions.AddToClassList("accessory-item__actions"); top.Add(actions);
                if (attachment.gallery != null && attachment.gallery.Installed) GalleryUpdate(top, actions, attachment);
                string description = AccessoryService.Describe(attachment);
                var how = new Label(description) { tooltip = description }; how.AddToClassList("accessory-item__how"); body.Add(how);
                foreach (var option in AttachmentHooks.Options(attachment.gameObject)) body.Add(OptionRow(option));
                LineUpOptions(body);
                Customize(body, attachment);
                foreach (var picker in AttachmentHooks.Pickers(attachment.gameObject)) entry.Add(PickerRow(picker));
                var item = attachment;
                if (attachment.mode == OrbitersAttachment.AttachMode.Parent)
                    actions.Add(Small("Bone ▾", () => BoneMenu(item)));
                actions.Add(Small("Select", () => Select(item.gameObject)));
                if (RefitFbxExport.Applied(item.transform).Count > 0)
                {
                    var export = Small("Export FBX", () => RefitFbxExport.Save(RefitFbxExport.Applied(item.transform), item.name));
                    export.tooltip = "Writes its refitted meshes as they look fitted, with their bones and blendshapes, to an FBX file.";
                    actions.Add(export);
                }
                actions.Add(Small("Remove", () =>
                {
                    entry.style.display = DisplayStyle.None;
                    // A gallery asset comes off with all its parts; its files stay for Cleanup.
                    if (item.gallery != null && item.gallery.Installed) { Gallery.GalleryInstaller.Remove(avatar, item.gallery.installId); return; }
                    // VRCLens also left its pickups on the hands and head.
                    if (lens) VrcLens.Remove(item);
                    else AttachmentInstaller.Remove(item);
                    AccessoryService.Status(avatar, avatar.accessoryStatus, avatar.accessoryWarning, avatar.accessoryNotes.Where(n => n.accessory != item).ToList());
                }));
                // Gallery assets come set up by their creator, VRCLens by its own setup: no texture slots or material repair to offer.
                if ((item.gallery == null || !item.gallery.Installed) && !lens) TextureCard(entry, item, slots ??= TextureMatching.Slots(avatar, includeAll: true));
                var own = avatar.accessoryNotes.Where(n => n.accessory == item).ToList();
                if (!own.Any(n => !string.IsNullOrEmpty(n.fit)))
                {
                    var completed = AccessoryFit.CompletedNote(item);
                    if (completed != null) own.Add(completed);
                }
                if (own.Count == 0) continue;
                var box = new VisualElement(); box.AddToClassList("accessory-entry__notes"); entry.Add(box);
                foreach (var note in own) AddNote(box, note);
            }
            var budget = Orbiters.Toolkit.Editor.VRChat.Parameters.AvatarParameterBudget.Estimate(avatar.gameObject);
            var cost = new Label(budget.VrcFuryPresent ? $"Menu toggles are VRCFury toggles under Accessories · {budget.TotalBeforeCompression} of 256 parameter bits used" : "Install VRCFury for menu toggles.");
            cost.AddToClassList("accessory-list__cost"); list.Add(cost);
        }

        // A card's settings take the widest label's width, so their switches start in one column.
        private static void LineUpOptions(VisualElement body)
        {
            var labels = body.Query<Label>(className: "accessory-item__option-label").ToList();
            if (labels.Count < 2) return;
            body.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                float widest = Mathf.Ceil(labels.Max(l => l.layout.width));
                foreach (var label in labels) if (Mathf.Abs(label.resolvedStyle.minWidth.value - widest) > .5f) label.style.minWidth = widest;
            });
        }

        // The project's own script errors, which the person was told to fix, are no fault of ours.
        internal static bool IsFault(Exception error) => !(error is Orbiters.Toolkit.Editor.VRChat.ScriptErrorsException);

        private static void ReportOption(Exception error)
        {
            if (IsFault(error)) MyAvatarIssueReporter.Reporter.Shown("Accessories: an item's option could not be changed.", exception: error);
        }

        // A setting the prop offers (N4N0's text slots): its name and a small switch, which shows the new choice at once,
        // then the parameter budget below the list follows. A setting with pictures (N4N0's look) shows the chosen one under
        // its switch, and the other while the pointer is over that choice.
        private VisualElement OptionRow(AttachmentOption option)
        {
            var row = new VisualElement { tooltip = option.Tooltip }; row.AddToClassList("accessory-item__option");
            var label = new Label(option.Label); label.AddToClassList("accessory-item__option-label"); row.Add(label);
            if (option.IsToggle)
            {
                // The switch moves on press; the change (its first time builds the prop's new controller) runs after that frame.
                ToggleSwitch toggle = null;
                toggle = new ToggleSwitch(option.Current == 1, on => row.schedule.Execute(() =>
                {
                    try { option.Choose(on ? 1 : 0); option.Current = on ? 1 : 0; }
                    catch (Exception e)
                    {
                        toggle.SetValueWithoutNotify(option.Current == 1);
                        AccessoryService.Status(avatar, "Could not change " + option.Label.ToLowerInvariant() + ": " + e.Message, true, avatar.accessoryNotes, AccessoryService.Cause(e));
                        ReportOption(e);
                        return;
                    }
                    Schedule();
                }).StartingIn(30));
                row.Add(toggle);
                return row;
            }
            var pictures = option.ChoicePictures != null && option.ChoicePictures.Count == option.Choices.Count ? option.ChoicePictures : null;
            Image picture = null;
            int chosen = option.Current;
            void Show(int index) { if (picture != null && index >= 0) picture.image = pictures[index]; }
            SegmentedControl choices = null;
            choices = new SegmentedControl(option.Choices.Select((c, i) => new SegmentedControl.Option(c, null, option.ChoiceTooltips?.ElementAtOrDefault(i))), index =>
            {
                chosen = index;
                Show(index);
                if (index == option.Current) return;
                // The switch moves on press; the change (its first time builds the prop's new controller) runs after that frame.
                row.schedule.Execute(() =>
                {
                    try { option.Choose(index); option.Current = index; }
                    catch (Exception e)
                    {
                        choices.SetIndex(option.Current);
                        chosen = option.Current;
                        Show(chosen);
                        AccessoryService.Status(avatar, "Could not change " + option.Label.ToLowerInvariant() + ": " + e.Message, true, avatar.accessoryNotes, AccessoryService.Cause(e));
                        ReportOption(e);
                        return;
                    }
                    Schedule();
                }).StartingIn(30);
            });
            if (option.Current >= 0) choices.SetIndex(option.Current);
            row.Add(choices);
            if (pictures == null) return row;
            var group = new VisualElement(); group.AddToClassList("accessory-item__option-group");
            group.Add(row);
            picture = new Image { scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
            picture.AddToClassList("accessory-item__option-picture");
            group.Add(picture);
            Show(Math.Max(chosen, 0));
            var tabs = choices.Query(className: "orbiters-segmented__tab").ToList();
            for (int i = 0; i < tabs.Count && i < pictures.Count; i++)
            {
                int index = i;
                tabs[i].RegisterCallback<PointerEnterEvent>(_ => Show(index));
            }
            choices.RegisterCallback<PointerLeaveEvent>(_ => Show(Math.Max(chosen, 0)));
            return group;
        }

        // A choice of several things the prop can carry (N4N0's hand player designs).
        private VisualElement PickerRow(AttachmentPicker picker)
        {
            AccessoryPicker row = null;
            return row = new AccessoryPicker(picker, chosen =>
            {
                try { picker.Choose(chosen); }
                catch (Exception e)
                {
                    row.Failed();
                    AccessoryService.Status(avatar, "Could not change " + picker.Label.ToLowerInvariant() + ": " + e.Message, true, avatar.accessoryNotes, AccessoryService.Cause(e));
                    ReportOption(e);
                    return;
                }
                Schedule();
            });
        }

        private void BoneMenu(OrbitersAttachment attachment)
        {
            var menu = new GenericMenu();
            var index = Orbiters.Toolkit.Armature.AvatarBoneIndex.Build(avatar.transform, Orbiters.Toolkit.Editor.Posing.AvatarSkeleton.Bones(avatar.transform, AttachmentPlanner.Body(avatar.transform)));
            for (var id = HumanBodyBones.Hips; id < HumanBodyBones.LastBone; id++)
            {
                var bone = index.Humanoid(id);
                if (bone == null) continue;
                var target = bone;
                string group = id.ToString().Contains("Left") ? "Left/" : id.ToString().Contains("Right") ? "Right/" : "";
                menu.AddItem(new GUIContent(group + ObjectNames.NicifyVariableName(id.ToString())), attachment.parent == bone, () =>
                {
                    placedByHand.Add(attachment);
                    AttachmentInstaller.Retarget(attachment, target, snap: true);
                    Selection.activeGameObject = attachment.gameObject;
                    Refresh();
                });
            }
            menu.ShowAsContext();
        }

        // The copy on the avatar goes first: one My Avatar placed is removed as such, one put on by hand is deleted (Undo).
        private Task Replace(OrbitersAttachment existing, GameObject worn, string path)
        {
            if (existing != null) AttachmentInstaller.Remove(existing);
            else if (worn != null) Undo.DestroyObjectImmediate(worn);
            return AddAnother(path);
        }

        private async Task AddAnother(string path)
        {
            var outcomes = await AccessoryService.InstallPathAsync(avatar, path);
            await FollowUp(outcomes);
        }

        private static void Select(UnityEngine.Object target)
        {
            var go = target as GameObject ?? (target as Component)?.gameObject;
            if (go == null) return;
            Selection.activeGameObject = go;
            EditorGUIUtility.PingObject(go);
        }

        private static Button Small(string text, Action action)
        {
            var button = MyAvatarEditor.Button(text, () => { });
            button.AddToClassList("accessory-button");
            ButtonInteraction.RegisterImmediateClick(button, action);
            return button;
        }
    }

    [InitializeOnLoad]
    internal static class MyAvatarFeatures
    {
        static MyAvatarFeatures()
        {
            OrbitersSettingsWindow.RegisterSection("My Avatar · Asset gallery files", () =>
            {
                var box = new VisualElement();
                var text = new Label("Removing a gallery asset takes it off the avatar; its files stay in the project for other avatars. Cleanup frees those nothing uses any more.");
                text.AddToClassList("orbiters-settings__caption"); box.Add(text);
                var cleanup = MyAvatarEditor.Button("Cleanup…", Gallery.GalleryCleanupWindow.Open);
                cleanup.style.alignSelf = Align.FlexStart; cleanup.style.marginTop = 8;
                box.Add(cleanup);
                return box;
            });
            Register();
        }

        private static void Register() => OrbitersFeatures.Register(new OrbitersFeature
        {
            Key = AccessoriesSection.Feature, Product = "My Avatar", Label = "Clothes and accessories",
            Description = "Add clothing and accessories from the asset gallery or drop their packages on the avatar: My Avatar places them and attaches them without changing the avatar.",
            Stage = FeatureStage.Stable, Default = true,
        });
    }
}
