using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Orbiters.Toolkit.Editor.Photoshoot;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor
{
    [CustomEditor(typeof(MyAvatar))]
    public sealed class MyAvatarEditor : UnityEditor.Editor
    {
        private MyAvatar avatar;
        private VisualElement root, content, results, page;
        private DropZone zone;
        private AccessoriesSection accessories;
        private Button undo, save;
        private CancellationTokenSource operation, background;
        private readonly PhotoshootState photoshoot = new PhotoshootState();
        internal Func<Task> pendingAi;
        // Transient UI state: Unity would otherwise serialize these across script reloads (turning null strings into "").
        [NonSerialized] private string note, backgroundStatus;
        // A refused drop: a short headline on the field, and why under it (what the drop holds instead).
        private const string Refused = "No texture applied from this drop";
        [NonSerialized] private string refusal;
        [NonSerialized] private bool noteWarning;
        [NonSerialized] internal int revision;
        [NonSerialized] private bool busy, aiConnected, aiEnabled, active, localAiChoice;
        // True from a successful Save until the next change: Undo and Save have nothing left to do.
        [NonSerialized] private bool saved;
        // The drop field shows what the last drop was: textures (their status, Undo and Save) or an accessory.
        [NonSerialized] private bool accessoryDrop;
        // What the last texture drop held and left out, and why in words (TextureImport.TextureSet.Summary), shown under
        // its status line.
        [NonSerialized] private string dropDetail;
        // A drop made while another is applied: it runs right after, never dropped silently.
        [NonSerialized] private string[] queuedDrop;
        private IVisualElementScheduledItem queuedPoll;
        internal Func<string, object, List<TextureEntry>, List<TextureSlot>, CancellationToken, Task<TextureAi.Result>> RequestAi = TextureAi.RequestAsync;
        private void OnEnable()
        {
            // An inspector kept past its object (a closed scene) has nothing to show.
            avatar = target as MyAvatar; active = avatar != null;
            if (!avatar) return;
            Undo.undoRedoPerformed += Reload; AssemblyReloadEvents.beforeAssemblyReload += Cancel;
            TextureAi.Preferences.Changed += PreferenceChanged;
            AuthenticationService.Changed += AccountChanged; OrbitersEnvironment.Changed += AccountChanged;
        }
        private void OnDisable()
        {
            Undo.undoRedoPerformed -= Reload; AssemblyReloadEvents.beforeAssemblyReload -= Cancel;
            TextureAi.Preferences.Changed -= PreferenceChanged;
            AuthenticationService.Changed -= AccountChanged; OrbitersEnvironment.Changed -= AccountChanged;
            Cancel(); photoshoot.Dispose();
        }
        private void Cancel() { active = false; Edited(); operation?.Cancel(); }
        // Any edit, Undo or Redo makes a pending AI answer stale: it must never overwrite a newer state.
        private void Edited() { revision++; saved = false; pendingAi = null; background?.Cancel(); if (active) SetBackground(null); }
        internal void ApplyAiEnabled(bool enabled)
        {
            if (aiEnabled != enabled || !enabled) Edited();
            if (!enabled) accessories?.CancelAi();
            aiEnabled = enabled;
            zone?.SetAi(aiConnected, aiEnabled);
        }
        private void AccountChanged() { localAiChoice = false; ApplyAiEnabled(false); }
        private void PreferenceChanged(string token, bool enabled)
        {
            if (!active || token != AuthenticationService.GetAuth()?.token) return;
            localAiChoice = true; ApplyAiEnabled(enabled);
        }
        private void Reload() { Edited(); if (avatar && root != null) RefreshResults(); }

        // Built once on screen: Unity asks the Inspector tabs hidden behind others too, at each selection.
        public override VisualElement CreateInspectorGUI()
        {
            var shell = new OrbitersInspectorShell();
            Orbiters.Toolkit.Editor.ShownContent.WhenShown(shell, () => { if (this && active && avatar) Build(shell); });
            return shell;
        }

        internal void Build(OrbitersInspectorShell shell)
        {
            if (TextureAi.Preferences.TryGetPendingChoice(AuthenticationService.GetAuth()?.token, out bool choice))
            { localAiChoice = true; ApplyAiEnabled(choice); }
            root = shell; root.AddToClassList("myavatar");
            root.styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>("Packages/orbiters.myavatar/Editor/UI/myavatar.uss"));
            var asset = AssetDatabase.LoadAssetAtPath<TextAsset>("Packages/orbiters.myavatar/Editor/UI/MyAvatarLogo.svg.txt");
            if (asset) { var logo = new OrbitersVectorLogo(asset.text, new Vector2(309,258)); logo.AddToClassList("avatar-logo"); shell.Banner.Add(logo); }
            shell.Header.Add(new Orbiters.Toolkit.Editor.InspectorLockButton(
                "Lock this Inspector on the avatar: pick textures in the Project window, then drag them onto the drop zone.",
                "Locked on this avatar. Click to follow the selection again."));
            // The account only matters for AI texture matching; the corner robot on the drop zone shows whether it is on.
            shell.Account.Add(new OrbitersAccountElement("myavatar/connection", ai =>
                {
                    aiConnected = !string.IsNullOrEmpty(AuthenticationService.GetAuth()?.token);
                    if (!active) return;
                    if (!aiConnected || !localAiChoice) ApplyAiEnabled(aiConnected && ai);
                },
                "Allow My Avatar to use AI when it can’t find where to put a texture (you can turn it off easily here)."));
            content = new VisualElement(); content.AddToClassList("content"); root.Add(content);
            // A VRM avatar, or one without VRChat's avatar descriptor, is offered to be made VRChat ready first.
            content.Add(new VrchatReadySection(avatar));
            // A rename or move that broke the avatar's animations: Fix / Leave (Toolkit's AnimationPathWatch).
            content.Add(new AnimationPathsNotice(avatar));
            // Face tracking that needs a look (made for another body, set up twice): said here, fixed or shown in its card.
            var faceTrackingNotice = new FaceTrackingNotice(); content.Add(faceTrackingNotice);
            var section = new Label("Drop anything"); section.AddToClassList("section-title"); content.Add(section);
            undo = Button("Undo", () => _ = Run(() => { note = null; TextureChanges.UndoLast(avatar); RefreshResults(); return Task.CompletedTask; }));
            undo.tooltip = "Restore the materials from before this texture set. Click again to redo.";
            save = Button("Save", () => _ = Run(async () => {
                SetNote("Saving…", false);
                var result = await TextureChanges.SaveAsync(avatar);
                note = result.Message; noteWarning = result.Warning;
                if (result.Saved) saved = true;
            }, false));
            save.tooltip = TextureChanges.Commits ? "Save the scene and generated assets, and record a “texture change” checkpoint in Mixer Git. Nothing is pushed."
                : "Save the scene and the generated textures and materials. Install Mixer Git to also record a local checkpoint.";
            save.AddToClassList("mcb-button--primary");
            undo.AddToClassList("drop-zone__undo"); save.AddToClassList("drop-zone__save");
            zone = new DropZone(AccessoriesSection.Enabled ? DropZone.Anything : DropZone.Textures, Drop,
                new VisualElement[] { undo, save }, enabled => _ = SetAiAsync(enabled));
            zone.SetAi(aiConnected, aiEnabled); content.Add(zone);
            results = new VisualElement(); results.AddToClassList("results"); content.Add(results);
            // Materials worth changing, folded under the drop zone.
            content.Add(new MaterialsSection(avatar));
            // The import settings VRChat's SDK panel asks of the avatar's files, fixed by themselves.
            content.Add(new ImportSettingsSection(avatar));
            // The way into the asset gallery; it hides while clothes and accessories are switched off.
            var hero = new Gallery.GalleryHero(avatar, OpenGallery);
            content.Add(hero);
            void ShowHero(string key) { if (key == AccessoriesSection.Feature) hero.style.display = AccessoriesSection.Enabled ? DisplayStyle.Flex : DisplayStyle.None; }
            ShowHero(AccessoriesSection.Feature);
            if (hero.panel != null) Orbiters.Toolkit.Editor.OrbitersFeatures.Changed += ShowHero;
            hero.RegisterCallback<DetachFromPanelEvent>(_ => Orbiters.Toolkit.Editor.OrbitersFeatures.Changed -= ShowHero);
            // Docked again without a rebuild: it follows the switch again, as it is now.
            hero.RegisterCallback<AttachToPanelEvent>(_ =>
            {
                Orbiters.Toolkit.Editor.OrbitersFeatures.Changed -= ShowHero; Orbiters.Toolkit.Editor.OrbitersFeatures.Changed += ShowHero;
                ShowHero(AccessoriesSection.Feature);
            });
            accessories = new AccessoriesSection(avatar, new AccessoriesSection.Host
            {
                Run = work => Run(work),
                AiOn = () => aiConnected && aiEnabled,
                SetAi = enabled => _ = SetAiAsync(enabled),
                ApplyTextures = (images, scope, tail) => Import(images, scope, tail),
                Background = status => zone.SetBackground(status),
                Zone = zone,
                OwnsZone = () => accessoryDrop,
                ClaimZone = () => { accessoryDrop = true; zone.SetActionsShown(false); },
                ReleaseZone = () => accessoryDrop = false,
                AddDetail = text => dropDetail = string.Join(" ", new[] { dropDetail, text }.Where(t => !string.IsNullOrEmpty(t))),
            });
            content.Add(accessories);
            // The cards below the first screen come over the next frames; face tracking is read first, for its notice above.
            // The avatar may be removed meanwhile, before the Inspector is taken down: the rest is not built then.
            cards = Orbiters.Toolkit.Editor.ShownContent.FillInSteps(content, new Action[]
            {
                () => faceTracking = new FaceTrackingSection(avatar) { Notice = faceTrackingNotice },
                () => content.Add(new ThumbnailSection(avatar, photoshoot)),
                () => content.Add(new PosingSection(avatar)),
                () => content.Add(new AvatarCustomizationSection(avatar)),
                () => { if (faceTracking != null) content.Add(faceTracking); },
                () => content.Add(new GoGoLocoSection(avatar)),
                () => content.Add(new Expressions.MenuSection(avatar)),
                () => content.Add(new OptimizationSection(avatar)),
                () => content.Add(new VrmSection(avatar)),
                () => content.Add(new Painter.PainterSection(avatar)),
#if MYAVATAR_UNITGIT
                () => content.Add(new VersioningSection()),
#endif
                () => content.Add(new ToolsSection(avatar)),
            }.Select(build => (Action)(() => { if (avatar) build(); })), "MyAvatar." + avatar.GetInstanceID());
            RefreshResults();
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorUtility.IsPersistent(avatar))
            { content.SetEnabled(false); root.Add(new OrbitersNoticeElement("Use My Avatar on a scene avatar outside Play Mode.", HelpBoxMessageType.Info)); }
            content.AddToClassList("myavatar-page");
            // Says once, at the bottom of the page (under the gallery too), that My Avatar's diagnostics are sent; it hides
            // itself once answered.
            var diagnostics = new Orbiters.Toolkit.Editor.DiagnosticsNotice(MyAvatarIssueReporter.Reporter, "in Settings (below), under My Avatar · Diagnostics");
            diagnostics.AddToClassList("myavatar-diagnostics"); root.Add(diagnostics);
            var credit = new Orbiters.Toolkit.Editor.SupportCredit(); credit.AddToClassList("myavatar-credit"); root.Add(credit);
            var toolbar = new IMGUIContainer(() => DrawToolbar(avatar)); toolbar.AddToClassList("myavatar-toolbar"); root.Add(toolbar);
            if (AccessoriesSection.Enabled && content.enabledSelf && SessionState.GetBool(PageKey, false)) ShowPage(GalleryPage(), instant: true);
            // A drop or a ReFit asked from another view (Mixer's Hierarchy) before this Inspector showed the avatar.
            root.schedule.Execute(() => MyAvatarObjectTool.RunWaiting(this)).StartingIn(100);
        }

        // ---- Asked from other views (MyAvatarObjectTool) ----

        internal MyAvatar Avatar => avatar;
        internal AccessoriesSection Accessories => accessories;
        private FaceTrackingSection faceTracking;
        private Orbiters.Toolkit.Editor.StepwiseContent cards;
        internal FaceTrackingSection FaceTracking => faceTracking;

        /// <summary>Shows the face tracking card (back from the gallery first), as asked from another tool.</summary>
        internal void RevealFaceTracking()
        {
            if (page != null) CloseGallery();
            cards?.Finish();
            faceTracking?.Reveal();
        }
        /// <summary>Shown in an Inspector now: its drop field and sections can answer.</summary>
        internal bool Live => active && avatar && root?.panel != null && content != null && content.enabledSelf;

        /// <summary>A drop made on the avatar elsewhere: the same as a drop on this field.</summary>
        internal void DropFromElsewhere(string[] paths) => Drop(paths);

        // ---- Pages: the main page and the asset gallery slide into each other ----

        // The open page survives the Inspector being rebuilt (selecting something else, then the avatar again).
        private string PageKey => "Orbiters.MyAvatar.GalleryOpen." + (avatar ? GlobalObjectId.GetGlobalObjectIdSlow(avatar).ToString() : "");
        private Gallery.AssetGalleryPage GalleryPage() => new Gallery.AssetGalleryPage(avatar, CloseGallery, () => Gallery.GalleryCreatorWindow.Open(avatar));
        internal void ShowUpdateQuestion(Gallery.GalleryJob job)
        {
            if (!job.Waiting || job.Terminal) return;
            if (!(page is Gallery.AssetGalleryPage)) OpenGallery();
            ((Gallery.AssetGalleryPage)page).ShowQuestion(job);
        }

        private void OpenGallery() { SessionState.SetBool(PageKey, true); ShowPage(GalleryPage()); }
        private void CloseGallery() { SessionState.EraseBool(PageKey); ShowPage(null); }

        private void ShowPage(VisualElement next, bool instant = false)
        {
            var leaving = page ?? content;
            var entering = next ?? content;
            if (leaving == entering || root == null) return;
            if (instant)
            {
                entering.AddToClassList("myavatar-page");
                if (entering != content) { entering.AddToClassList("content"); root.Insert(root.IndexOf(content) + 1, entering); }
                entering.style.display = DisplayStyle.Flex;
                if (leaving == content) content.style.display = DisplayStyle.None; else leaving.RemoveFromHierarchy();
                page = next;
                return;
            }
            bool forward = next != null && (page == null || !(next is Gallery.AssetGalleryPage));
            // Back to the top first, so the whole transition plays where the user looks (the gallery is often opened from
            // its card further down).
            root.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(root);
            entering.AddToClassList("myavatar-page");
            entering.EnableInClassList("myavatar-page--right", forward);
            entering.EnableInClassList("myavatar-page--left", !forward);
            if (entering != content) { entering.AddToClassList("content"); root.Insert(root.IndexOf(content) + 1, entering); }
            entering.style.display = DisplayStyle.Flex;
            leaving.EnableInClassList(forward ? "myavatar-page--left" : "myavatar-page--right", true);
            // The outgoing page fades out as the incoming one slides in; then the outgoing one leaves the layout.
            entering.schedule.Execute(() => { entering.RemoveFromClassList("myavatar-page--right"); entering.RemoveFromClassList("myavatar-page--left"); });
            leaving.schedule.Execute(() =>
            {
                if (leaving == content) content.style.display = DisplayStyle.None; else leaving.RemoveFromHierarchy();
                leaving.RemoveFromClassList("myavatar-page--left"); leaving.RemoveFromClassList("myavatar-page--right");
            }).StartingIn(140);
            // Out of the layout while it fades, but pinned where it was: an absolute element without offsets would jump to
            // the top of the Inspector, behind the banner.
            var at = leaving.layout;
            leaving.style.position = Position.Absolute;
            leaving.style.left = at.x; leaving.style.top = at.y; leaving.style.width = at.width;
            leaving.schedule.Execute(() =>
            {
                leaving.style.position = Position.Relative;
                leaving.style.left = StyleKeyword.Null; leaving.style.top = StyleKeyword.Null; leaving.style.width = StyleKeyword.Null;
            }).StartingIn(150);
            page = next;
            root.schedule.Execute(() => root.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(root));
        }

        // A drop answers at once: the field shows progress before anything is read. One made while another drop (or an
        // accessory job resumed after a reload) is running waits for it, and the field says so.
        private void Drop(string[] paths)
        {
            if (!active || !avatar || paths == null || paths.Length == 0) return;
            if (busy || AvatarWork.Busy(avatar))
            {
                queuedDrop = paths;
                zone.SetQueued("Next: " + DropName(paths) + ", once this is done");
                queuedPoll ??= root.schedule.Execute(StartQueuedDrop).Every(150);
                return;
            }
            zone.ShowProgress(.02f, "Opening " + DropName(paths) + "…");
            _ = Run(() => DropAnything(paths));
        }

        private void StartQueuedDrop()
        {
            if (queuedDrop == null || !active || !avatar) { queuedPoll?.Pause(); queuedPoll = null; return; }
            if (busy || AvatarWork.Busy(avatar)) return;
            var paths = queuedDrop; queuedDrop = null;
            queuedPoll?.Pause(); queuedPoll = null;
            zone.SetQueued(null);
            Drop(paths);
        }

        private static string DropName(string[] paths) =>
            paths.Length == 1 ? "“" + System.IO.Path.GetFileName(paths[0].TrimEnd('/', '\\')) + "”" : paths.Length + " files";

        // One field for everything: a drop holding a package, archive, prefab or model is an accessory (its images go to it);
        // anything else is a texture set. An archive or package that holds only textures ends as a texture set too. Each
        // drop's outcome is logged in one line (DropLog).
        private async Task DropAnything(string[] paths)
        {
            // One reading of the drop serves its census, its route and its textures.
            var physical = TextureImport.Physical(paths);
            var listing = await Orbiters.Toolkit.Editor.DedicatedTask.Run(() => TextureImport.List(physical));
            var record = new DropRecord { census = listing.census.ToString() };
            if (AccessoriesSection.Enabled && AccessoryImport.HoldsAccessory(listing))
            {
                // Its outcome is written where the drop ends: AccessoryService, a choice it waits on, or its textures
                // (AccessoriesSection.FollowUp, which gives the field back to them).
                record.route = "accessory";
                accessoryDrop = true;
                zone.SetActionsShown(false);
                await accessories.Drop(paths, record);
                // Textures that failed after the accessory route gave the field back: what went wrong is its status.
                if (!accessoryDrop && !string.IsNullOrEmpty(avatar.accessoryStatus)) { note = avatar.accessoryStatus; noteWarning = avatar.accessoryWarning; }
                return;
            }
            accessoryDrop = false;
            try
            {
                var result = await Import(paths, listing: listing);
                var (placed, pending) = result?.Counts() ?? (0, 0);
                record.applied = placed; record.unmatched = pending; record.ignored = result?.Set?.Ignored ?? 0;
                record.reason = result == null ? "cancelled" : "none";
            }
            catch (Exception ex) { record.reason = DropLog.ReasonOf(ex); record.ignored = listing.census.files; throw; }
            finally { DropLog.Write(record); }
        }

        // The drop itself is TextureDrops' (no UI): this shows its progress, then offers its AI follow-up. Scope: only the
        // materials of these objects (the accessories an accessory drop just added). Tail: the drop's Undo step, which the
        // textures join when nothing else was done while they were read. Listing: the drop as already read. Returns what this
        // drop did (null when the avatar went away), never the state of an earlier one.
        private async Task<TextureDrops.Result> Import(string[] paths, Transform[] scope = null, UndoTail tail = null, TextureImport.Listing listing = null)
        {
            var cancellation = operation.Token;
            int started = revision;
            note = null; results.Clear(); dropDetail = null;
            var drop = await TextureDrops.ImportAsync(avatar, paths, scope, tail, () => aiEnabled, (value, text) => { if (active) zone.ShowProgress(value, text); }, cancellation, listing);
            if (drop == null) return null;
            dropDetail = drop.Set?.Summary();
            var ai = drop.Ai;
            await FinishImportAsync(ai != null ? () => ResolveAsync(ai.Token, ai.Payload, ai.Entries, ai.Sent, ai.Slots, ai.Folder) : (Func<Task>)null,
                cancellation, started);
            return drop;
        }

        internal async Task FinishImportAsync(Func<Task> next, CancellationToken cancellation, int started)
        {
            await Task.Delay(260, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (active && avatar && aiEnabled && started == revision) pendingAi = next;
        }

        // Runs after the local apply has released the UI; merges confident answers into the same batch.
        internal async Task ResolveAsync(string token, object payload, List<TextureEntry> entries, List<TextureEntry> sent, List<TextureSlot> slots, string folder)
        {
            if (!active || !avatar || !aiEnabled) return;
            background?.Cancel();
            var source = background = new CancellationTokenSource();
            int started = revision;
            SetBackground($"Orbiters AI is placing {sent.Count} more texture{(sent.Count == 1 ? "" : "s")}…");
            try
            {
                var request = new TextureDrops.AiRequest { Token = token, Payload = payload, Entries = entries, Sent = sent, Slots = slots, Folder = folder };
                if (!await TextureDrops.ResolveAsync(avatar, request, (t, p, e, sl, c) => RequestAi(t, p, e, sl, c), () => busy,
                        () => active && aiEnabled && started == revision, source.Token)) return;
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { return; }
            // The request's own timeout is a cancellation too, but nobody cancelled: the textures stay listed to choose by hand.
            catch (OperationCanceledException) { Failed("Orbiters AI timed out. Choose a slot for the remaining textures below."); return; }
            catch (Exception ex) { Failed("Orbiters AI unavailable: " + ex.Message); return; }
            finally
            {
                if (background == source) { background = null; if (active) SetBackground(null); }
                source.Dispose();
            }
            if (!active || !avatar || !aiEnabled || started != revision) return;
            // Matches that arrive after a Save are not in it: Undo and Save come back, and the next Save checkpoints them.
            saved = false; note = null;
            TextureChanges.Dirty(avatar); RefreshResults();

            void Failed(string text)
            {
                if (active && avatar && aiEnabled && started == revision) { note = null; SetNote(StatusText() + " · " + text, true); }
            }
        }

        private void SetBackground(string status)
        {
            backgroundStatus = status;
            zone?.SetBackground(status);
        }

        private void SetNote(string text, bool warning)
        {
            note = text; noteWarning = warning;
            RefreshResults();
        }

        private async Task Run(Func<Task> work, bool edits = true)
        {
            if (!active || !avatar || busy) return;
            var hold = AvatarWork.TryEnter(avatar, AvatarWork.Kind.Inspector);
            if (hold == null) return;
            if (edits) Edited();
            busy = true; operation = new CancellationTokenSource();
            PauseButtons();
            try { await work(); }
            catch (OperationCanceledException) { note = "Cancelled."; noteWarning = false; }
            // A drop refused for what it holds is no failure of the inspector: the field says why, and DropLog has its event.
            catch (DropRefused ex) { note = Refused; refusal = ex.Message; noteWarning = true; }
            // Shown on the drop field, not logged: sent as the exception it is, its type and stack trace without its message
            // (which may name the person's files or objects).
            catch (Exception ex) { note = ex.Message; noteWarning = true; MyAvatarIssueReporter.Reporter.Shown("The inspector's work stopped with an exception.", exception: ex); }
            finally
            {
                hold.Dispose(); busy = false; operation?.Dispose(); operation = null;
                if (active && root != null) { ResumeButtons(); RefreshResults(); }
                else paused.Clear();
                var next = pendingAi; pendingAi = null;
                if (next != null && active && aiEnabled && avatar) _ = next();
            }
        }

        // While a drop works, the page's buttons wait; afterwards only those paused here come back: one a section turned off
        // for its own reason (a version that can't be removed, a limit, a download under way) stays off.
        private readonly List<Button> paused = new List<Button>();

        private void PauseButtons()
        {
            // The cards still to come too: built later, their buttons would work meanwhile.
            cards?.Finish();
            paused.Clear();
            content.Query<Button>().ForEach(b => { if (b.enabledSelf) { b.SetEnabled(false); paused.Add(b); } });
        }

        private void ResumeButtons()
        {
            foreach (var button in paused) if (button.panel != null && !button.enabledSelf) button.SetEnabled(true);
            paused.Clear();
        }

        // The current set's files placed and those still waiting for a slot: counted per dropped file, not per material it
        // was applied to. Files the user dismissed are left out: they were never meant for this avatar.
        private (int placed, int pending) Counts()
        {
            var files = avatar.textures.GroupBy(TextureMemory.Identity).ToList();
            return (files.Count(g => g.Any(t => t.applied)), files.Count(g => !g.Any(t => t.applied) && !g.All(t => t.dismissed)));
        }

        // One line that says what the current set did, and where to finish by hand.
        private string StatusText()
        {
            if (avatar.canRedo) return "Undone · original materials restored";
            var (placed, pending) = Counts();
            var materials = avatar.textures.Where(t => t.applied && t.material).Select(t => t.material.name).Distinct().ToList();
            string on = materials.Count == 0 ? "" : materials.Count <= 3 ? " on " + TextureImport.Join(materials) : $" on {materials.Count} materials";
            string done = $"{placed} texture{(placed == 1 ? "" : "s")} placed{on}";
            if (pending == 0) return placed == 0 ? "No texture placed" : done;
            if (placed == 0) return (pending == 1 ? "This texture was not placed" : $"None of the {pending} textures was placed") + ": " + Waiting(pending, Likely());
            return $"{done} · {pending} not placed: {Waiting(pending, Likely())}";
        }

        // Files left to place that have a likely slot (listed under their material) to confirm.
        private int Likely() => avatar.textures.Where(t => !t.applied && !t.dismissed).GroupBy(TextureMemory.Identity)
            .Count(g => !avatar.textures.Any(t => t.applied && TextureMemory.Identity(t) == g.Key) && g.Any(t => MyAvatarResults.Target(t) != null));

        /// <summary>What the files left to place wait for: "5 have a likely slot to confirm, 3 need one chosen below".</summary>
        internal static string Waiting(int pending, int likely)
        {
            int rest = pending - likely;
            if (pending == 1) return likely == 1 ? "its likely slot is below to confirm" : "choose its slot below";
            if (rest == 0) return "each has a likely slot below to confirm";
            if (likely == 0) return "choose a slot for each below";
            return $"{likely} {(likely == 1 ? "has" : "have")} a likely slot to confirm, {rest} {(rest == 1 ? "needs" : "need")} one chosen below";
        }

        private void RefreshResults()
        {
            if (!avatar || results == null) return;
            results.Clear();
            undo.text = avatar.canRedo ? "Redo" : "Undo";
            undo.SetEnabled(avatar.undoMaterials.Count > 0 && !busy); save.SetEnabled(avatar.textures.Count > 0 && !busy);
            if (busy && string.IsNullOrEmpty(note)) return;
            // The field shows the accessory drop; the texture set's results stay listed below it.
            bool showZone = !accessoryDrop;
            if (!showZone) zone.SetActionsShown(false);
            if (avatar.textures.Count == 0) { if (showZone) zone.ShowIdle(string.IsNullOrEmpty(note) ? null : note == Refused ? refusal : note, noteWarning); return; }
            bool pending = !avatar.canRedo && avatar.textures.GroupBy(TextureMemory.Identity).Any(g => !g.Any(t => t.applied) && !g.All(t => t.dismissed));
            bool hasNote = !string.IsNullOrEmpty(note);
            if (showZone)
            {
                zone.ShowDone(hasNote ? note : StatusText(), hasNote ? noteWarning : pending,
                    hasNote ? (note == Refused ? refusal : null) : avatar.canRedo ? null : dropDetail);
                zone.SetActionsShown(!saved);
                zone.SetBackground(backgroundStatus);
            }
            if (!avatar.canRedo) MyAvatarResults.Populate(results, avatar, Edited, () => _ = Run(() => {
                note = null;
                TextureDrops.ApplyChoices(avatar); return Task.CompletedTask;
            }), RefreshResults);
        }

        // Blendshape Links still ships with MCB; the button opens it when MCB is installed.
        private const string BlendShapeLinksMenu = "Tools/My Custom Base (MCB)/Blendshape Links";
        private static readonly bool BlendShapeLinksInstalled = Type.GetType("BlendShapeLinksDebugWindow, mcb.Editor") != null;

        // Bottom toolbar in Unity's own style, like MCB's. Settings opens on this avatar: its Checks act on it.
        private static void DrawToolbar(MyAvatar avatar)
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            if (GUILayout.Button(new GUIContent("Settings", "Orbiters settings: the server (production by default), and the checks of this avatar as it uploads."), EditorStyles.toolbarButton, GUILayout.Width(126f)))
                ChecksSettings.Open(avatar);
            using (new EditorGUI.DisabledScope(!BlendShapeLinksInstalled))
            {
                var links = new GUIContent("Blendshape Links", BlendShapeLinksInstalled
                    ? "Open the Blendshape Links tool."
                    : "Blendshape Links comes with MCB for now: install My Custom Base to use it.");
                if (GUILayout.Button(links, EditorStyles.toolbarButton, GUILayout.Width(126f))) EditorApplication.ExecuteMenuItem(BlendShapeLinksMenu);
            }
            if (GUILayout.Button(new GUIContent("About", "My Avatar's version and the projects it works with, with their licenses and credits."), EditorStyles.toolbarButton, GUILayout.Width(70f)))
                MyAvatarAboutWindow.Open();
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        // The shared writer publishes optimistic state and serializes account writes across inspectors.
        private async Task SetAiAsync(bool enabled)
        {
            if (!active) return;
            localAiChoice = true;
            ApplyAiEnabled(enabled);
            string token = AuthenticationService.GetAuth()?.token;
            Task<bool> request = TextureAi.SetEnabledAsync(token, enabled);
            long choice = TextureAi.Preferences.Revision;
            try { await request; }
            catch (Exception)
            {
                if (active && choice == TextureAi.Preferences.Revision && token == AuthenticationService.GetAuth()?.token)
                {
                    SetNote("AI is paused locally. Could not save the account setting; check your connection and try again.", true);
                    MyAvatarIssueReporter.Reporter.Shown("The AI setting could not be saved to the account.");
                }
            }
        }

        internal static Button Button(string text, Action action)
        {
            var button = new Button(action) { text = text };
            button.AddToClassList("mcb-button");
            // Immediate feedback on press; the click itself still follows Unity's normal release behaviour.
            button.RegisterCallback<PointerDownEvent>(_ => button.AddToClassList("pressed"), TrickleDown.TrickleDown);
            button.RegisterCallback<PointerUpEvent>(_ => button.RemoveFromClassList("pressed"), TrickleDown.TrickleDown);
            button.RegisterCallback<PointerLeaveEvent>(_ => button.RemoveFromClassList("pressed"));
            return button;
        }

        /// <summary>A button acting on press (pointer, mouse or keyboard), with Unity's click as the fallback (ButtonInteraction).</summary>
        internal static Button PressButton(string text, Action action)
        {
            var button = Button(text, () => { });
            Orbiters.Toolkit.Editor.ButtonInteraction.RegisterImmediateClick(button, action);
            return button;
        }
        [MenuItem("GameObject/Orbiters/My Avatar", false, 20)]
        private static void AddComponent()
        {
            var selected = Selection.activeGameObject;
            if (!selected || EditorUtility.IsPersistent(selected)) return;
            if (!selected.GetComponent<MyAvatar>()) Undo.AddComponent<MyAvatar>(selected);
        }
        [MenuItem("GameObject/Orbiters/My Avatar", true)]
        private static bool CanAdd() => Selection.activeGameObject && !EditorUtility.IsPersistent(Selection.activeGameObject);
    }
}
