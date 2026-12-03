using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.Photoshoot;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor
{
    // Avatar thumbnail: a compact summary that opens the shared Orbiters photoshoot, thumbnail only, in VRChat's 4:3 format,
    // with an optional line of text placed right on the card.
    // While it is open: Save takes the thumbnail as the card shows it, applies it and keeps the arrangement; Cancel closes
    // leaving the thumbnail as it was (asking once whether to keep a changed arrangement); Browse (in the photoshoot) uses
    // an image file instead. The arrangement is kept in the project beside the thumbnails (photoshoot.json,
    // PhotoshootSetupStore), so Edit thumbnail opens on it again months later, after a package update, a Library
    // deletion or a project copy.
    internal sealed class ThumbnailSection : VisualElement
    {
        internal const string SetupRoot = "Assets/Orbiters/MyAvatar/Thumbnails";
        /// <summary>Cancel's question when the arrangement changed: 0 keep it for next time, 1 back to editing, 2 discard.</summary>
        internal static Func<int> AskKeepArrangement = () => EditorUtility.DisplayDialogComplex("Keep this arrangement?",
            "The thumbnail stays as it was.\n\nKeep the pose, light and framing you arranged, so Edit thumbnail opens on them next time?",
            "Keep for next time", "Back to editing", "Discard");

        private readonly MyAvatar avatar;
        private readonly PhotoshootState state;
        private readonly VrcAvatarCard card;
        private readonly Label status;
        private readonly Button create, cancel, openSdk, refSheet;
        private readonly VisualElement studio, cardStage, actions;
        private PhotoshootPanel studioPanel;
        private Texture live;
        // The stored arrangement's file (null until one is saved) and the arrangement the photoshoot opened on, to tell
        // whether Cancel has anything to ask about.
        private string setupPath;
        private PhotoshootSetup opened;

        internal ThumbnailSection(MyAvatar avatar, PhotoshootState state)
        {
            this.avatar = avatar; this.state = state;
            AddToClassList("thumbnail-section");
            var title = new Label("Thumbnail"); title.AddToClassList("section-title"); Add(title);

            // The thumbnail is always shown on the card it will appear on in VRChat, also while it is being made.
            card = new VrcAvatarCard();
            VrcAvatarCardSdk.FollowSignedInUser(card);
            cardStage = new VrcCardStage(card); Add(cardStage);
            // The performance rank walks the whole avatar; it is measured once the Inspector has drawn.
            schedule.Execute(() => { if (avatar) VrcAvatarCardSdk.ShowPerformance(card, avatar.gameObject, avatar); });
            // Same rhythm as the texture actions above: the secondary button, then the primary one taking two thirds.
            actions = new VisualElement(); actions.AddToClassList("thumbnail-actions"); Add(actions);
            openSdk = MyAvatarEditor.Button("Open in VRChat SDK", () => VrcSdkThumbnail.Open(avatar));
            openSdk.AddToClassList("thumbnail-actions__sdk");
            openSdk.tooltip = "Show the VRChat SDK panel on this avatar with this thumbnail filled in. It is filled in whenever the SDK shows this avatar.";
            actions.Add(openSdk);
            // While the photoshoot is open, Cancel takes the secondary place and the main button saves.
            cancel = MyAvatarEditor.Button("Cancel", Cancel);
            cancel.AddToClassList("thumbnail-actions__sdk");
            cancel.tooltip = "Close without changing the thumbnail.";
            actions.Add(cancel);
            create = MyAvatarEditor.Button("Create thumbnail", Main); create.AddToClassList("thumbnail-actions__main"); actions.Add(create);
            // Under them, a link to the other photoshoot: the avatar from the front, the back and the side on one sheet.
            refSheet = MyAvatarEditor.Button("Create ref sheet", () => Open(true));
            refSheet.AddToClassList("avatar-link"); refSheet.AddToClassList("thumbnail-refsheet");
            refSheet.tooltip = "Pose the avatar once and get it from the front, the back and the side on one 1920×1080 sheet, saved beside the thumbnails.";
            Add(refSheet);
            status = new Label(); status.AddToClassList("thumbnail-status"); Add(status);

            studio = new VisualElement(); studio.AddToClassList("thumbnail-studio"); Add(studio);
            RegisterCallback<DetachFromPanelEvent>(_ => Close());
            Refresh();
        }

        // The main button opens the photoshoot; once it is open, it saves (the ref sheet's closes: its sheets are saved by
        // its own Capture).
        private void Main()
        {
            if (studioPanel == null) Open(false);
            else if (studioPanel.RefSheetOpen) Close();
            else Save();
        }

        private void Open(bool sheet)
        {
            if (studioPanel != null) return;
            if (!avatar.GetComponentInChildren<Animator>(true))
            {
                status.text = "Add an Animator with a humanoid avatar to pose this avatar.";
                status.style.display = DisplayStyle.Flex;
                return;
            }
            state.RefSheetOpen = sheet;
            string missing = LoadArrangement();
            state.Status = missing;
            studioPanel = new PhotoshootPanel(state, new PhotoshootOptions
            {
                TextFonts = TextFonts(),
                AvatarRoot = () => avatar ? avatar.gameObject : null,
                IncludeBanner = false,
                ThumbnailSize = AvatarThumbnail.Size,
                // Save captures (the panel has no Capture of its own); the card follows the live camera until then.
                HostSaves = true,
                GetShot = _ => null,
                SetShot = (_, image) => { Assign(image); if (image) card.Flash(); },
                // A picture chosen instead: it is the thumbnail now, and the arrangement stays for next time.
                Browsed = _ => { KeepArrangement(); Finish(); },
                ThumbnailPreview = texture => { live = texture; ShowCard(); },
                Changed = Refresh,
                RefSheet = SaveRefSheet,
            });
            studio.Add(studioPanel);
            // The card and Done lead the photoshoot: beside its style when the Inspector is wide.
            var lead = new VisualElement();
            lead.AddToClassList("thumbnail-lead");
            lead.Add(cardStage); lead.Add(actions); lead.Add(status);
            studioPanel.SetLead(lead);
            AssemblyReloadEvents.beforeAssemblyReload += KeepDraft;
            Refresh();
        }

        // ---- The arrangement kept in the project ------------------------------------------------------------------------

        // Unity's id of the avatar in its saved scene; none for an avatar in no saved scene (it then goes by its blueprint id).
        private string ObjectId
        {
            get
            {
                var id = GlobalObjectId.GetGlobalObjectIdSlow(avatar);
                return id.identifierType == 0 || id.assetGUID.Empty() || id.targetObjectId == 0 ? "" : id.ToString();
            }
        }
        private string BlueprintId => avatar ? avatar.GetComponent<VRC.Core.PipelineManager>()?.blueprintId?.Trim() ?? "" : "";
        // An arrangement left open when the Inspector closed or scripts reloaded, until Save or Cancel (this editor session).
        private string DraftKey => "Orbiters.MyAvatar.PhotoshootDraft." + (ObjectId.Length > 0 ? ObjectId : BlueprintId);

        // The old home of the line of text (this computer's preferences), read and forgotten once; tests replace them.
        internal static Func<string, string> LegacyText = key => EditorPrefs.GetString(key, "");
        internal static Action<string> ForgetLegacyText = EditorPrefs.DeleteKey;

        internal bool IsOpen => studioPanel != null;
        internal void Edit() => Open(false);

        // The stored arrangement (or the defaults), then any draft left open over it. Returns what could not be put back.
        private string LoadArrangement()
        {
            var root = avatar.gameObject;
            setupPath = PhotoshootSetupStore.Find(SetupRoot, BlueprintId, ObjectId);
            var stored = PhotoshootSetupStore.Load(setupPath) ?? MigrateLegacyText(root);
            bool refSheetOpen = state.RefSheetOpen;
            string missing = null;
            if (stored != null) missing = stored.ApplyTo(state, root, PhotoshootSetupStore.CopiesFolder(setupPath));
            else { state.Reset(false); state.RefSheetOpen = refSheetOpen; state.Text = new PhotoshootText(); }
            opened = PhotoshootSetup.From(state, root);
            var draft = PhotoshootSetup.FromJson(SessionState.GetString(DraftKey, ""));
            if (draft != null) missing = draft.ApplyTo(state, root, PhotoshootSetupStore.CopiesFolder(setupPath));
            return missing;
        }

        // Before the arrangement was kept in the project, only the line of text was, in this computer's preferences: it
        // moves into the project once, and the preference goes.
        private PhotoshootSetup MigrateLegacyText(GameObject root)
        {
            string key = TextKey;
            var text = PhotoshootText.FromJson(LegacyText(key));
            if (text == null) return null;
            bool refSheetOpen = state.RefSheetOpen;
            state.Reset(false);
            state.RefSheetOpen = refSheetOpen;
            state.Text = text;
            try { StoreArrangement(PhotoshootSetup.From(state, root)); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return PhotoshootSetup.From(state, root); }
            ForgetLegacyText(key);
            return PhotoshootSetupStore.Load(setupPath);
        }

        private void StoreArrangement(PhotoshootSetup setup)
        {
            setup.subject = avatar.gameObject.name;
            setup.blueprintId = BlueprintId;
            setup.objectId = ObjectId;
            string path = setupPath ?? AvatarThumbnail.Folder(avatar) + "/" + PhotoshootSetupStore.FileName;
            PhotoshootSetupStore.Save(path, setup);
            setupPath = path;
            opened = setup;
        }

        // Keeps what is arranged now; says so when the project could not be written to.
        private bool KeepArrangement()
        {
            try
            {
                StoreArrangement(PhotoshootSetup.From(state, avatar.gameObject));
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Debug.LogWarning("[My Avatar] The photoshoot's arrangement could not be kept: " + ex.Message);
                return false;
            }
        }

        private bool ArrangementChanged() => opened == null || !PhotoshootSetup.From(state, avatar.gameObject).SameArrangement(opened);

        private void KeepDraft()
        {
            if (studioPanel == null || studioPanel.RefSheetOpen || !avatar) return;
            if (ArrangementChanged()) SessionState.SetString(DraftKey, PhotoshootSetup.From(state, avatar.gameObject).ToJson());
            else SessionState.EraseString(DraftKey);
        }

        // ---- Save, Cancel ----------------------------------------------------------------------------------------------

        // The thumbnail as the card shows it, applied to the avatar, and the arrangement kept for next time.
        internal void Save()
        {
            if (studioPanel == null || !avatar) return;
            if (!studioPanel.CaptureShot(PhotoshootService.ShotKind.Thumbnail))
            {
                Say(string.IsNullOrEmpty(state.Error) ? "The thumbnail could not be taken. Try Save again." : state.Error);
                return;
            }
            bool kept = KeepArrangement();
            Finish();
            if (!kept) Say("The thumbnail is saved, but its arrangement could not be kept in the project (see the Console).");
        }

        // Leaves the thumbnail as it was; a changed arrangement is kept or dropped as the person says.
        internal void Cancel()
        {
            if (studioPanel == null) return;
            if (!studioPanel.RefSheetOpen && avatar && ArrangementChanged())
            {
                int choice = AskKeepArrangement();
                if (choice == 1) return;
                if (choice == 0 && !KeepArrangement())
                {
                    Say("The arrangement could not be kept in the project (see the Console).");
                    return;
                }
            }
            Finish();
        }

        // Closed by Save, Cancel or Browse: nothing is left over for the next time but what was kept.
        private void Finish()
        {
            if (avatar) SessionState.EraseString(DraftKey);
            AssemblyReloadEvents.beforeAssemblyReload -= KeepDraft;
            ClosePanel();
        }

        // Closed any other way (the Inspector closing, another object selected): the arrangement waits as a draft.
        private void Close()
        {
            if (studioPanel == null) return;
            KeepDraft();
            AssemblyReloadEvents.beforeAssemblyReload -= KeepDraft;
            ClosePanel();
        }

        private void Say(string text)
        {
            status.text = text ?? "";
            status.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void ClosePanel()
        {
            if (studioPanel == null) return;
            studioPanel.DetachFraming(card.Media);
            studioPanel.SetLead(null);
            Insert(IndexOf(refSheet), cardStage); Insert(IndexOf(refSheet), actions); Insert(IndexOf(refSheet) + 1, status);
            studioPanel.RemoveFromHierarchy(); studioPanel = null; live = null;
            state.ClosePreview();
            Refresh();
        }

        private const string FontFolder = "Packages/orbiters.myavatar/Editor/Fonts";
        // Where the line of text was kept before the arrangement was (read once, by MigrateLegacyText).
        internal string TextKey => "Orbiters.MyAvatar.ThumbnailText." + GlobalObjectId.GetGlobalObjectIdSlow(avatar);

        // Unity's default font, then the ones My Avatar ships (Fonts folder, SIL Open Font License).
        private static IReadOnlyList<string> TextFonts() => new[] { "" }
            .Concat(AssetDatabase.FindAssets("t:Font", new[] { FontFolder }).Select(AssetDatabase.GUIDToAssetPath).OrderBy(p => p, System.StringComparer.OrdinalIgnoreCase))
            .ToList();

        // Kept beside the thumbnails, named after the avatar, and shown in the Project window.
        private void SaveRefSheet(Texture2D sheet)
        {
            try
            {
                var saved = AvatarThumbnail.Save(avatar, sheet, "ref sheet");
                EditorGUIUtility.PingObject(saved);
                state.Status = "Ref sheet saved to " + AssetDatabase.GetAssetPath(saved);
                KeepRefSheetFraming();
            }
            finally { UnityEngine.Object.DestroyImmediate(sheet); }
        }

        // The ref sheet's own background and framing are kept with the stored arrangement; the thumbnail's stays as saved.
        private void KeepRefSheetFraming()
        {
            try
            {
                var now = PhotoshootSetup.From(state, avatar.gameObject);
                var stored = PhotoshootSetupStore.Load(setupPath) ?? opened ?? now;
                stored.refSheetBackground = now.refSheetBackground;
                stored.refSheetSideFacesRight = now.refSheetSideFacesRight;
                stored.refSheetZoom = now.refSheetZoom;
                stored.refSheetLift = now.refSheetLift;
                StoreArrangement(stored);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Debug.LogWarning("[My Avatar] The ref sheet's framing could not be kept: " + ex.Message);
            }
        }

        internal void Assign(Texture2D image)
        {
            Undo.RecordObject(avatar, "My Avatar: thumbnail");
            if (image == null) avatar.thumbnail = null;
            else if (!string.IsNullOrEmpty(AssetDatabase.GetAssetPath(image))) avatar.thumbnail = image;
            else
            {
                avatar.thumbnail = AvatarThumbnail.Save(avatar, image);
                UnityEngine.Object.DestroyImmediate(image);
            }
            TextureChanges.Dirty(avatar);
        }

        private void Refresh()
        {
            bool has = avatar && avatar.thumbnail;
            ShowCard();
            status.text = "";
            status.style.display = DisplayStyle.None;
            bool open = studioPanel != null;
            bool sheet = open && studioPanel.RefSheetOpen;
            create.text = sheet ? "Close" : open ? "Save" : has ? "Edit thumbnail" : "Create thumbnail";
            create.tooltip = sheet ? "Close the ref sheet. Each sheet is saved by its Capture."
                : open ? "Take the thumbnail as the card shows it, use it for this avatar, and keep this arrangement for next time."
                : has ? "Open the photoshoot as you left it, to make a new thumbnail." : "Pose, light and frame the avatar, then save a 4:3 VRChat thumbnail.";
            create.EnableInClassList("mcb-button--primary", !sheet);
            cancel.style.display = open && !sheet ? DisplayStyle.Flex : DisplayStyle.None;
            // Only a way in: the open photoshoot shows no ref sheet link.
            refSheet.style.display = open ? DisplayStyle.None : DisplayStyle.Flex;
            openSdk.style.display = has && !open ? DisplayStyle.Flex : DisplayStyle.None;
            // While the card follows the live preview, the avatar is framed right on it.
            studioPanel?.AttachFraming(card.Media, () =>
            {
                float width = card.Media.contentRect.width;
                return new Vector2(width, width * AvatarThumbnail.Size.y / AvatarThumbnail.Size.x);
            });
        }

        private void ShowCard()
        {
            if (!avatar) return;
            // The live camera while the studio shows it; the saved thumbnail otherwise (also during a ref sheet).
            Texture shown = studioPanel != null && live != null ? live : avatar.thumbnail;
            card.Show(avatar.gameObject.name, shown, studioPanel != null && live != null);
            VrcAvatarCardSdk.ShowBuildTarget(card);
        }
    }
}
