using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor
{
    /// <summary>
    /// A texture drop on an avatar, from files to applied materials, without any UI: expand the files, import them, match
    /// them to the avatar's slots, apply the confident matches as one Undo step, and, when allowed, ask Orbiters AI about the
    /// rest (<see cref="ResolveAsync"/>). The Inspector shows its progress and results; tools and tests call it directly.
    /// </summary>
    internal static class TextureDrops
    {
        /// <summary>What Orbiters AI may still be asked after a drop's local apply: the textures left and the slots open to them.</summary>
        internal sealed class AiRequest
        {
            public string Token;
            public object Payload;
            public List<TextureEntry> Entries, Sent;
            public List<TextureSlot> Slots;
            public string Folder;
        }

        /// <summary>What a drop did.</summary>
        internal sealed class Result
        {
            public List<TextureEntry> Entries;
            public string Folder;
            /// <summary>How many textures were applied.</summary>
            public int Applied;
            /// <summary>Null when nothing is left to ask Orbiters AI (or it may not be asked).</summary>
            public AiRequest Ai;
            /// <summary>What the drop held and what of it was left out.</summary>
            public TextureImport.TextureSet Set;

            /// <summary>Dropped files placed, and those left to place by hand (dismissed ones aside), counted per file.</summary>
            internal (int placed, int pending) Counts()
            {
                var files = (Entries ?? new List<TextureEntry>()).GroupBy(TextureMemory.Identity).ToList();
                return (files.Count(g => g.Any(t => t.applied)), files.Count(g => !g.Any(t => t.applied) && !g.All(t => t.dismissed)));
            }
        }

        /// <summary>
        /// Imports and applies the textures in <paramref name="paths"/> to <paramref name="avatar"/>. <paramref name="scope"/>:
        /// only the materials of these objects (the accessories an accessory drop just added). <paramref name="tail"/>: the
        /// drop's Undo step, which the textures join when nothing else was done while they were read. <paramref name="aiAllowed"/>:
        /// whether Orbiters AI may be asked about what stays unmatched (with the account's token), asked once matching is done.
        /// </summary>
        /// <paramref name="listing"/>: the drop as already read (its census and routing read it), else it is read here.
        internal static async Task<Result> ImportAsync(MyAvatar avatar, string[] paths, Transform[] scope, UndoTail tail, Func<bool> aiAllowed,
            Action<float, string> progress, CancellationToken cancellation, TextureImport.Listing listing = null)
        {
            progress(.04f, "Finding textures…");
            var physical = TextureImport.Physical(paths);
            var scoped = scope?.Where(t => t).ToList() ?? new List<Transform>();
            var slots = TextureChanges.Scoped(TextureMatching.Slots(avatar), scoped);
            foreach (var slot in slots) slot.fillOnly = scoped.Count > 0;
            if (slots.Count == 0) throw new DropRefused("no-slots", "No editable texture slots were found below this avatar.");
            // Folders named after the avatar's parts hold its parts' textures, not variants of one set.
            var namesPart = TextureMatching.NamesPart(slots);
            var set = await Orbiters.Toolkit.Editor.DedicatedTask.Run(() => TextureImport.Select(listing ?? TextureImport.List(physical), namesPart), cancellation);
            cancellation.ThrowIfCancellationRequested();
            string folder = "Assets/Orbiters/MyAvatar/" + Guid.NewGuid().ToString("N");
            var entries = await TextureImport.ImportAsync(set.files.ToArray(), folder, progress, cancellation, set.folders.ToArray());
            cancellation.ThrowIfCancellationRequested();
            if (!avatar) return null;
            progress(.78f, "Matching " + entries.Count + " textures…");
            await Task.Yield();
            cancellation.ThrowIfCancellationRequested();
            var stats = TextureAnalysis.Measure(entries.Select(e => e.texture));
            TextureMatching.Match(entries, slots, stats, TextureMemory.Load(avatar));
            string token = AuthenticationService.GetAuth()?.token;
            // Only unresolved textures are sent: measured on DeepSeek, adding resolved ones never produced a
            // useful correction and made fast (non-reasoning) answers less accurate.
            // A texture whose set already has a home that lacks the slot needs a shader change, not a guess elsewhere.
            // At most as many as one request may carry: the rest stay listed to choose by hand.
            var unmatched = entries.Where(e => !e.material && !(e.reason ?? "").StartsWith(TextureMatching.MissingSlotReason, StringComparison.Ordinal))
                .Take(TextureAi.MaxTextures).ToList();
            // Slots filled by this drop's local matches are left out, so an answer cannot displace them. Effect renderers
            // (particles, trails) and secondary layers (detail, matcap, rim...) stay available in the manual slot menu only.
            var open = slots.Where(s => !s.secondary && s.rendererKind != "effect" && unmatched.Any(e => TextureMatching.Compatible(e.role, s) && TextureMatching.CanAutoAssign(e, s)) &&
                !entries.Any(e => e.material == s.material && e.property == s.property)).ToList();
            bool ask = unmatched.Count > 0 && open.Count > 0 && !string.IsNullOrEmpty(token) && aiAllowed != null && aiAllowed();
            // A request carries a bounded number of slots: the ones most worth asking about.
            if (ask) open = TextureAi.Relevant(open, entries);
            object payload = ask ? TextureAi.Payload(unmatched, open, stats) : null;
            progress(.9f, "Applying to " + entries.Where(e => e.material).Select(e => e.material).Distinct().Count() + " materials…");
            await Task.Yield();
            cancellation.ThrowIfCancellationRequested();
            int count = 0;
            void Apply()
            {
                Undo.RecordObject(avatar, "My Avatar: texture set");
                count = TextureChanges.Apply(avatar, entries, folder, scoped);
                if (count == 0) { avatar.undoMaterials.Clear(); avatar.canRedo = false; }
                avatar.textures = entries; avatar.batchFolder = folder; avatar.batchScope = scoped; avatar.notice = null;
                TextureMemory.Record(avatar, entries);
                TextureChanges.Dirty(avatar);
            }
            if (tail != null) tail.Join(Apply); else Apply();
            progress(1f, "Done");
            return new Result
            {
                Entries = entries, Folder = folder, Applied = count, Set = set,
                Ai = ask ? new AiRequest { Token = token, Payload = payload, Entries = entries, Sent = unmatched, Slots = open, Folder = folder } : null,
            };
        }

        /// <summary>Asks Orbiters AI (replaced in tests).</summary>
        internal delegate Task<TextureAi.Result> AskAi(string token, object payload, List<TextureEntry> sent, List<TextureSlot> slots, CancellationToken cancellation);

        /// <summary>
        /// Asks Orbiters AI where the textures a drop left go, and merges its confident answers into the same batch as one
        /// extra Undo step. <paramref name="current"/> is asked once the answer is in, after <paramref name="busy"/> stops
        /// (another operation on the avatar): false drops the answer (anything edited since makes it stale, it must never
        /// overwrite a newer state). True when the answer was merged.
        /// </summary>
        internal static async Task<bool> ResolveAsync(MyAvatar avatar, AiRequest request, AskAi ask, Func<bool> busy, Func<bool> current, CancellationToken cancellation)
        {
            var before = TextureChanges.Capture(avatar, request.Slots);
            var result = await ask(request.Token, request.Payload, request.Sent, request.Slots, cancellation);
            while (busy() && !cancellation.IsCancellationRequested) await Task.Delay(50, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (!avatar || !current()) return false;
            TextureChanges.Revise(avatar, request.Entries, request.Folder, result.changes, before);
            TextureMemory.Record(avatar, request.Entries);
            return true;
        }

        /// <summary>Applies the current set's pending choices again (a slot chosen by hand in the results).</summary>
        internal static void ApplyChoices(MyAvatar avatar)
        {
            TextureChanges.Apply(avatar, avatar.textures, avatar.batchFolder);
            TextureMemory.Record(avatar, avatar.textures);
            TextureChanges.Dirty(avatar);
        }
    }

    /// <summary>A drop refused with words for the drop field and a reason code for diagnostics (<see cref="DropLog.Reasons"/>).</summary>
    internal sealed class DropRefused : InvalidOperationException
    {
        internal readonly string Reason;
        internal DropRefused(string reason, string message) : base(message) { Reason = reason; }
    }

    /// <summary>
    /// One drop's outcome, carried until the drop really ends (a chooser answered or dismissed, an accessory job resumed after
    /// a reload, textures of an archive applied), then written once (<see cref="DropLog.Write"/>). Kept in an accessory job, so
    /// it holds no name: the census as text (<see cref="TextureImport.Census.ToString"/>), counts and a reason code.
    /// </summary>
    [Serializable]
    internal sealed class DropRecord
    {
        // JsonUtility writes a null record as an empty one: a record without its census is none, and is never written.
        public string census, route = "textures", reason;
        public int applied, unmatched, ignored;
        public bool written;
    }

    /// <summary>
    /// One event per drop for My Avatar's diagnostics: what was dropped as kinds and counts (folders, files per known extension,
    /// depth, links skipped; never names or paths), the route it took, what came of it, and a reason code from a closed list.
    /// </summary>
    internal static class DropLog
    {
        /// <summary>Why a drop ended as it did. Anything else is sent as "other": free text could carry a name.</summary>
        internal static readonly HashSet<string> Reasons = new HashSet<string>(StringComparer.Ordinal) {
            "none", "cancelled", "error", "busy", "no-files", "only-links", "no-images", "only-unusable-images", "no-slots", "path-too-long",
            "texture-import-failed", "nothing-to-put-on", "declined", "waiting-for-package", "choice-dismissed", "accessory-failed", "other" };

        /// <summary>Each event as it is sent (tests read them).</summary>
        internal static event Action<string> Written;

        /// <summary>The reason code for an exception that ended a drop.</summary>
        internal static string ReasonOf(Exception exception) =>
            exception is DropRefused refused ? refused.Reason : exception is OperationCanceledException ? "cancelled" : exception is System.IO.PathTooLongException ? "path-too-long" : "error";

        /// <summary>
        /// Sends the drop's event once (a record already written is not sent again) and returns its line, null when not sent.
        /// Route: "textures", "accessory", "accessory, then textures" (an archive or package that held only textures), or
        /// "accessory, from a setup scene" (<see cref="AccessoryScenes.Route"/>).
        /// Applied: textures placed, or items put on; unmatched: textures left to place by hand; ignored: files left out.
        /// </summary>
        internal static string Write(DropRecord record)
        {
            if (record == null || record.written || string.IsNullOrEmpty(record.census)) return null;
            record.written = true;
            string route = record.route == "textures" || record.route == "accessory" || record.route == "accessory, then textures" || record.route == AccessoryScenes.Route ? record.route : "other";
            string reason = Reasons.Contains(record.reason ?? "none") ? record.reason ?? "none" : "other";
            string line = $"[My Avatar] Drop: {record.census} · route: {route} · {record.applied} applied, {record.unmatched} unmatched, {record.ignored} ignored · reason: {reason}";
            // An event of My Avatar's diagnostics: in the trail of later reports, and sent on its own while sharing is on.
            MyAvatarIssueReporter.Reporter.Event(line);
            Written?.Invoke(line);
            return line;
        }
    }
}
