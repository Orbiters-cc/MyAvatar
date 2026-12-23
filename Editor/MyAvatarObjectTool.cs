using System;
using System.Collections.Generic;
using System.Linq;
using Orbiters.MyAvatar.Editor.Gallery;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.VRChat;
using UnityEditor;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor
{
    /// <summary>
    /// My Avatar in other views of the avatar's objects (Mixer's Hierarchy): a drop on the avatar root goes to its drop
    /// field, and an accessory it added whose fit is in question offers ReFit. Both are done by the avatar's own
    /// Inspector, so they show and behave exactly as there. A gallery asset with a newer version offers its update, which
    /// runs in the background as from its line in My Avatar's list.
    /// </summary>
    [InitializeOnLoad]
    internal sealed class MyAvatarObjectTool : IAvatarObjectTool, IAvatarObjectUpdates, IAvatarFaceTrackingTool
    {
        // Seconds after which the avatar opens in an Inspector of its own (the selection showed it in none), and after which
        // what waits for an Inspector is given up: a drop never runs long after it was made.
        private const double OwnInspectorAfter = 1.5, GiveUpAfter = 10;

        // A drop or a ReFit waiting for the avatar's Inspector to show: each one is kept, in the order asked.
        private sealed class Request
        {
            public MyAvatar Avatar;
            public Action<MyAvatarEditor> Work;
            // For the warning when it is given up: "A drop", and what to do then.
            public string What, Again;
            public double Asked;
            public bool OwnInspector;
        }

        private static readonly List<Request> Waiting = new List<Request>();
        private static double nextLook;
        // The step each gallery job was at when the views last heard of it: they refresh on a new step, not on progress.
        private static readonly Dictionary<string, string> JobSteps = new Dictionary<string, string>();

        static MyAvatarObjectTool()
        {
            var tool = new MyAvatarObjectTool();
            AvatarObjectTools.Register(tool);
            AvatarObjectTools.RegisterUpdates(tool);
            AvatarFaceTracking.Register(tool);
            AccessoryService.Changed += _ => AvatarObjectTools.NotifyChanged();
            Gallery.GalleryUpdates.Read += AvatarObjectTools.NotifyChanged;
            Gallery.GalleryJournal.Changed += job =>
            {
                if (job == null) return;
                // Asking, checking again and failing can all happen within the dependencies step.
                string state = job.stage + "|" + job.waiting + "|" + job.packages?.state + "|" + job.packages?.Blocker?.id + "|" + job.packages?.error;
                if (job.Terminal || !GalleryJournal.All.Contains(job)) JobSteps.Remove(job.id);
                else if (JobSteps.TryGetValue(job.id, out var step) && step == state) return;
                else JobSteps[job.id] = state;
                AvatarObjectTools.NotifyChanged();
            };
            AssemblyReloadEvents.beforeAssemblyReload += () => GiveUp(Waiting.ToList(), "scripts reloaded before an Inspector showed the avatar");
        }

        public AvatarObjectUpdate UpdateOf(GameObject go)
        {
            var attachment = go ? go.GetComponent<OrbitersAttachment>() : null;
            var installed = attachment ? attachment.gallery : null;
            if (installed == null || !installed.Installed) return null;
            var avatar = go.GetComponentInParent<MyAvatar>(true);
            if (!avatar || EditorUtility.IsPersistent(avatar)) return null;
            var job = Gallery.GalleryUpdates.Job(avatar, installed);
            var offered = GalleryUpdates.Known(avatar, installed.assetId);
            return UpdateState(attachment.DisplayName, installed.version, GalleryUI.Newer(offered, installed), job,
                () => GalleryUpdates.Start(avatar, offered, installed),
                () => ShowQuestion(avatar, job));
        }

        internal static void ShowQuestion(MyAvatar avatar, GalleryJob job)
        {
            Ask(avatar, "An update", "open its details again", editor => editor.ShowUpdateQuestion(job));
        }

        internal static AvatarObjectUpdate UpdateState(string name, string from, string newer, GalleryJob job, Action start, Action details)
        {
            bool waiting = job?.Waiting == true && !job.Terminal;
            bool running = job != null && !job.Terminal && !waiting;
            bool blocked = waiting && job.packages?.state == GalleryPackagePlan.Blocked;
            string package = blocked ? job.packages.Blocker?.name ?? "Package" : null;
            if (package?.StartsWith("Orbiters ", StringComparison.Ordinal) == true) package = package.Substring("Orbiters ".Length);
            bool packageError = waiting && job.packages?.state == GalleryPackagePlan.Failed;
            bool failed = blocked || packageError || job?.stage == GalleryJob.Failed;
            if (newer == null && !running && !waiting && !failed) return null;
            return new AvatarObjectUpdate
            {
                Name = name, From = from, To = running || waiting || failed ? job.version : newer,
                Running = running, Waiting = waiting, Failed = failed,
                Reason = blocked ? package + " blocked" :
                    packageError ? "Package error" : failed ? job.failureStep == GalleryJob.Download ? "Download failed" : "Update failed" : null,
                Status = blocked ? job.packages.Text(name) : packageError ? job.packages.error :
                    failed ? job.error : waiting ? job.questionSummary : running ? job.status : null,
                Start = waiting ? details : start,
            };
        }

        private static MyAvatar AvatarOn(GameObject root) => root ? root.GetComponent<MyAvatar>() : null;

        public bool TakesDrops(GameObject avatarRoot)
        {
            var avatar = AvatarOn(avatarRoot);
            return avatar && !EditorUtility.IsPersistent(avatar) && !EditorApplication.isPlayingOrWillChangePlaymode;
        }

        // Busy from the drop on, also while it waits for the Inspector: the view keeps saying so.
        public bool Busy(GameObject avatarRoot)
        {
            var avatar = AvatarOn(avatarRoot);
            return avatar && (AccessoryService.Busy(avatar) || Asked(avatar));
        }

        /// <summary>Something another view asked for still waits for the avatar's Inspector.</summary>
        internal static bool Asked(MyAvatar avatar) => Waiting.Any(r => r.Avatar == avatar);

        public void Drop(GameObject avatarRoot, string[] paths)
        {
            var avatar = AvatarOn(avatarRoot);
            if (!avatar || paths == null || paths.Length == 0) return;
            Ask(avatar, "A drop", "drop it again", editor => editor.DropFromElsewhere(paths));
        }

        // MCB found face tracking made for the body before a version swap: My Avatar's face tracking card, where it is
        // replaced. An avatar without My Avatar gets it (one Undo step), as Add Component would.
        public void ShowReplace(GameObject avatarRoot)
        {
            if (avatarRoot == null || EditorUtility.IsPersistent(avatarRoot) || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var avatar = AvatarOn(avatarRoot);
            if (!avatar) avatar = Undo.AddComponent<MyAvatar>(avatarRoot);
            Ask(avatar, "Face tracking", "open its face tracking card", editor => editor.RevealFaceTracking());
        }

        // MCB's one click: replaced at once when nothing needs the person's say, else the card that asks.
        public AvatarFaceTrackingReplace Replace(GameObject avatarRoot)
        {
            var result = new AvatarFaceTrackingReplace();
            if (avatarRoot == null || EditorUtility.IsPersistent(avatarRoot) || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                result.Why = "Leave Play Mode first.";
                return result;
            }
            result.Why = FaceTracking.FaceTrackingReplace.ReplaceWithoutAsking(avatarRoot.transform, out var old);
            if (result.Why == null)
            {
                result.Replaced = true;
                result.LeftOut.AddRange(old);
                Debug.Log(old.Count == 0 ? "[My Avatar] Native face tracking set up on '" + avatarRoot.name + "'."
                    : "[My Avatar] Face tracking on '" + avatarRoot.name + "' replaced: native face tracking for this body, " + FaceTracking.FaceTrackingReplace.Named(old) + " left out of uploads.");
            }
            else ShowReplace(avatarRoot);
            return result;
        }

        // My Avatar's own legacy template: its shape names are matched to the face at upload, whatever the body.
        public bool MatchesAtUpload(GameObject setup, Transform avatarRoot) =>
            Orbiters.Toolkit.Editor.VRChat.AvatarScope.Uploaded<MyAvatarFaceTracking>(avatarRoot).Any(m => setup.transform.IsChildOf(m.transform));

        public bool AsksForRefit(GameObject item)
        {
            var attachment = item ? item.GetComponent<OrbitersAttachment>() : null;
            if (!attachment) return false;
            var avatar = item.GetComponentInParent<MyAvatar>(true);
            // A question asked before the accessory was marked as not worn on the body is answered by that (the avatar's
            // Inspector drops it when it next shows).
            return avatar && avatar.accessoryNotes != null && avatar.accessoryNotes.Any(n => n.accessory == attachment && AccessoryFit.IsQuestion(n)) &&
                   !AccessoryFit.NeverRefit(attachment);
        }

        public void Refit(GameObject item)
        {
            var attachment = item ? item.GetComponent<OrbitersAttachment>() : null;
            var avatar = item ? item.GetComponentInParent<MyAvatar>(true) : null;
            if (!attachment || !avatar) return;
            Ask(avatar, "A ReFit", "click ReFit again", editor => editor.Accessories?.RefitFromElsewhere(attachment));
        }

        // The avatar's Inspector does the work: the one showing it now; else the selection goes to the avatar (as a click
        // on it would) and the Inspector that shows it does; else (every Inspector locked elsewhere) one of its own.
        private static void Ask(MyAvatar avatar, string what, string again, Action<MyAvatarEditor> work)
        {
            var live = LiveEditor(avatar);
            if (live != null) { work(live); return; }
            Waiting.Add(new Request { Avatar = avatar, Work = work, What = what, Again = again, Asked = EditorApplication.timeSinceStartup });
            Unfold(avatar);
            Selection.activeGameObject = avatar.gameObject;
            EditorApplication.update -= Pump;
            EditorApplication.update += Pump;
            AvatarObjectTools.NotifyChanged();
        }

        // Folded in the Inspector, My Avatar builds none of its page (nor would an Inspector of its own: Unity keeps the fold
        // for every My Avatar), and nothing could answer. What was asked shows there, so it unfolds, as a click on its header
        // would.
        private static void Unfold(MyAvatar avatar)
        {
            UnityEditorInternal.InternalEditorUtility.SetIsInspectorExpanded(avatar, true);
            var editors = Resources.FindObjectsOfTypeAll<MyAvatarEditor>().Where(e => e.Avatar == avatar).ToList();
            if (editors.Count == 0) return;
            // Each Inspector (a locked one has a tracker of its own) keeps the fold it was built with.
            var type = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.PropertyEditor");
            var property = type?.GetProperty("tracker", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            var trackers = property == null ? new List<ActiveEditorTracker>()
                : Resources.FindObjectsOfTypeAll(type).Select(w => property.GetValue(w) as ActiveEditorTracker).ToList();
            trackers.Add(ActiveEditorTracker.sharedTracker);
            foreach (var tracker in trackers.Where(t => t != null).Distinct())
            {
                int index = Array.FindIndex(tracker.activeEditors, e => editors.Contains(e as MyAvatarEditor));
                if (index < 0 || tracker.GetVisible(index) == 1) continue;
                // The Inspector reads the fold when it builds a component's part of the page, never after.
                tracker.SetVisible(index, 1);
                tracker.ForceRebuild();
            }
            // Kept for the next time it is built too: the rebuild above stored the fold it found.
            UnityEditorInternal.InternalEditorUtility.SetIsInspectorExpanded(avatar, true);
        }

        // Hands what waits to the avatar's Inspector once one shows it (a selection takes a few frames, and an Inspector
        // being built or rebuilt isn't live yet), opens the avatar in an Inspector of its own when none did, and gives up on
        // what waited too long.
        private static void Pump()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < nextLook) return;
            nextLook = now + .1;
            // Avatars deleted meanwhile: nothing to do it on.
            bool changed = Waiting.RemoveAll(r => !r.Avatar) > 0;
            foreach (var avatar in Waiting.Select(r => r.Avatar).Distinct().ToList())
            {
                var live = LiveEditor(avatar);
                if (live != null) { RunWaiting(live); continue; }
                var mine = Waiting.Where(r => r.Avatar == avatar).ToList();
                if (mine.Any(r => r.OwnInspector) || now - mine[0].Asked < OwnInspectorAfter) continue;
                mine.ForEach(r => r.OwnInspector = true);
                EditorUtility.OpenPropertyEditor(avatar);
            }
            GiveUp(Waiting.Where(r => now - r.Asked >= GiveUpAfter).ToList(), "no Inspector showed the avatar within " + GiveUpAfter + " seconds");
            if (Waiting.Count == 0) EditorApplication.update -= Pump;
            if (changed) AvatarObjectTools.NotifyChanged();
        }

        private static void GiveUp(List<Request> requests, string why)
        {
            if (requests.Count == 0) return;
            foreach (var request in requests)
            {
                Waiting.Remove(request);
                Debug.LogWarning("[My Avatar] " + request.What + " from another view on " + (request.Avatar ? "'" + request.Avatar.name + "'" : "an avatar") +
                                 " was not done: " + why + ". Select the avatar and " + request.Again + ".");
            }
            if (Waiting.Count == 0) EditorApplication.update -= Pump;
            AvatarObjectTools.NotifyChanged();
        }

        /// <summary>Called by a My Avatar Inspector once it shows its avatar: runs what waited for it, in order.</summary>
        internal static void RunWaiting(MyAvatarEditor editor)
        {
            if (editor == null || !editor.Live) return;
            var mine = Waiting.Where(r => r.Avatar == editor.Avatar).ToList();
            if (mine.Count == 0) return;
            Waiting.RemoveAll(mine.Contains);
            if (Waiting.Count == 0) EditorApplication.update -= Pump;
            foreach (var request in mine)
            {
                try { request.Work(editor); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
            AvatarObjectTools.NotifyChanged();
        }

        private static MyAvatarEditor LiveEditor(MyAvatar avatar) =>
            Resources.FindObjectsOfTypeAll<MyAvatarEditor>().FirstOrDefault(e => e != null && e.Avatar == avatar && e.Live);
    }
}
