using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Orbiters.Toolkit.Editor;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor.Gallery
{
    /// <summary>
    /// One gallery installation, saved after every step in Library (not SessionState): it survives script reloads and
    /// closing Unity, and resumes where it stopped once its avatar is back.
    /// </summary>
    internal sealed class GalleryJob
    {
        public const string Queued = "queued", Download = "download", Validate = "validate", Dependencies = "dependencies",
            Preview = "preview", Import = "import", Attach = "attach", Verify = "verify", Complete = "complete", Failed = "failed", Cancelled = "cancelled";
        public static readonly string[] Steps = { Download, Validate, Dependencies, Import, Attach, Verify, Complete };

        public string id, avatar, scenePath, avatarName;
        public int instance;
        /// <summary>The editor session <see cref="instance"/> was read in (<see cref="GalleryInstaller.Session"/>): it names the avatar only there.</summary>
        public string session;
        /// <summary>The set-up request of Orbiters - N4N0 it carries out (<see cref="GallerySetupRequests"/>'s token), which the desktop reads here too.</summary>
        public string request;
        public int assetId, releaseId, variantId, creatorId, parameterBits;
        public string assetName, version, setupKey, setupLabel, creatorName, sha256, thumbnail;
        public bool creatorTrusted;
        public long sizeBytes;
        public List<string> platforms = new List<string>();
        public List<GalleryDependency> dependencies = new List<GalleryDependency>();
        public GalleryManifest manifest = new GalleryManifest();
        public string stage = Queued;
        /// <summary>What the job waits for the user to decide: "signin" (someone to sign in), "budget", "code", "packages", "conflicts"; null otherwise.</summary>
        public string waiting;
        /// <summary>Details for the question (code files, files replaced, the dependency plan's lines).</summary>
        public List<string> questionLines = new List<string>();
        public string questionSummary;
        /// <summary>
        /// The packages the project must change first, as their dialog shows them, from the plan's review to its end (it is
        /// cleared once the project has them). Kept here, the dialog comes back after the reload a VRChat SDK update causes.
        /// </summary>
        public GalleryPackagePlan packages;
        /// <summary>Questions the user accepted; a resumed job does not ask them again.</summary>
        public List<string> accepted = new List<string>();
        /// <summary>A step changing the project started: after a reload or restart it is checked, never run twice blindly.</summary>
        public bool importing, installingDependencies, cancelRequested;
        /// <summary>Unity's import of the package finished (<see cref="importGuids"/> only says what it would import).</summary>
        public bool imported;
        /// <summary>The imported files' settings are the package's, not perhaps still those of a file the project had before.</summary>
        public bool settled;
        /// <summary>The project's files its question is about, and those a yes was given for, as they were when it was asked: a yes
        /// is for these contents, not for what the files hold later.</summary>
        public List<GalleryFile> asked = new List<GalleryFile>(), agreed = new List<GalleryFile>();
        /// <summary>How often files changed after they were checked or agreed to: it asks again, but not for good.</summary>
        public int again;
        /// <summary>The item was on the avatar already, put there by hand, when this was started: a second copy was asked for.</summary>
        public bool beside;
        public string packagePath, importPath;
        public List<string> importGuids = new List<string>();
        public List<GalleryFile> preexisting = new List<GalleryFile>();
        /// <summary>Of its files, those the project had already as the package has them, and not from this item: another's, only shared. Null from earlier versions.</summary>
        public List<string> found;
        /// <summary>
        /// The content and settings each imported file has in the package (folders have none): a resumed or finished import is only
        /// taken as done once the project's files are these.
        /// </summary>
        public List<GalleryFile> expected = new List<GalleryFile>();
        /// <summary>GUIDs of those the project had with the package's content: not imported, so an edit saved meanwhile is no failed import.</summary>
        public List<string> unchanged = new List<string>();
        /// <summary>The server and account the job was started with (<see cref="GalleryApi.Context"/>): it never goes on with another by
        /// itself. Started while nobody was signed in, it becomes the account's that signs in.</summary>
        public string context;
        public List<string> placed = new List<string>();
        /// <summary>The installation this one updates: its objects are removed once the new ones are in place.</summary>
        public string updateOf;
        public string error, status, failureStep;
        public float progress;
        public long createdAt, updatedAt;

        [JsonIgnore] public bool Terminal => stage == Complete || stage == Failed || stage == Cancelled;
        [JsonIgnore] public bool Waiting => !string.IsNullOrEmpty(waiting);
        /// <summary>0..1 over the visible steps, for the card's progress.</summary>
        [JsonIgnore] public int StepIndex => Math.Max(0, Array.IndexOf(Steps, stage == Preview ? Import : stage == Queued ? Download : stage));
    }

    internal sealed class GalleryFile
    {
        public string guid, path, hash;
        /// <summary>Its import settings when recorded (<see cref="UnityPackageFiles.ImportSettingsHash"/>); null from earlier versions.</summary>
        public string settings;
        /// <summary>The edits made to it in Unity and not saved when it was asked about (<see cref="GalleryInstaller.Unsaved"/>); null without.</summary>
        public string unsaved;
        public long bytes;
    }

    internal static class GalleryJournal
    {
        private const string FileName = "gallery-jobs.json";
        private static List<GalleryJob> jobs;
        internal static event Action<GalleryJob> Changed;

        private sealed class Store { public List<GalleryJob> jobs = new List<GalleryJob>(); }

        internal static IReadOnlyList<GalleryJob> All => Load();

        internal static List<GalleryJob> Load()
        {
            if (jobs != null) return jobs;
            jobs = LibraryStore.Read<Store>(FileName).jobs ?? new List<GalleryJob>();
            // Finished jobs are kept a day for the cards to show what happened, then forgotten.
            long old = DateTime.UtcNow.AddDays(-1).Ticks;
            jobs.RemoveAll(j => j == null || (j.Terminal && j.updatedAt < old));
            return jobs;
        }

        internal static void Save(GalleryJob job, bool notify = true)
        {
            var list = Load();
            job.updatedAt = DateTime.UtcNow.Ticks;
            if (!list.Contains(job)) { list.RemoveAll(j => j.id == job.id); list.Add(job); }
            // The next step may change the project: it only runs once this step is on disk.
            LibraryStore.Commit(FileName, new Store { jobs = list });
            if (notify) Changed?.Invoke(job);
        }

        internal static void Remove(GalleryJob job)
        {
            var list = Load();
            if (list.RemoveAll(j => j.id == job.id) == 0) return;
            LibraryStore.Commit(FileName, new Store { jobs = list });
            Changed?.Invoke(job);
        }

        internal static GalleryJob For(string avatarId, int assetId) =>
            // (One under way before one that ended: cancelled for it, that one may end after it began.)
            Load().Where(j => j.avatar == avatarId && j.assetId == assetId).OrderBy(j => j.Terminal).ThenByDescending(j => j.updatedAt).FirstOrDefault();

        internal static void Notify(GalleryJob job) => Changed?.Invoke(job);

        /// <summary>Tests start from an empty journal.</summary>
        internal static void ResetForTests() { jobs = new List<GalleryJob>(); }
    }

    /// <summary>
    /// What each gallery installation brought into the project: the files it imported, their content when imported and
    /// whether they were there before. Cleanup reads it to tell the gallery's files from the user's and other tools'.
    /// </summary>
    internal static class GalleryLedger
    {
        private const string FileName = "gallery-ledger.json";

        internal sealed class Entry
        {
            public string installId, avatar, avatarName, assetName, version;
            /// <summary>The gallery's server (asset ids are its own); null from earlier versions.</summary>
            public string server;
            public int assetId, releaseId, variantId;
            public long installedAt, removedAt;
            public List<GalleryFile> files = new List<GalleryFile>();
            public List<GalleryFile> preexisting = new List<GalleryFile>();
            /// <summary>Those that were there before, as the import left them: theirs to keep, with this installation's content.</summary>
            public List<GalleryFile> replaced = new List<GalleryFile>();
            /// <summary>Of <see cref="files"/>, those it only found there the same (<see cref="GalleryJob.found"/>); null from earlier versions.</summary>
            public List<string> found;
        }

        private sealed class Store { public List<Entry> entries = new List<Entry>(); }

        internal static List<Entry> Entries => LibraryStore.Read<Store>(FileName).entries ?? new List<Entry>();

        internal static void Record(Entry entry)
        {
            var store = LibraryStore.Read<Store>(FileName);
            store.entries.RemoveAll(e => e.installId == entry.installId);
            store.entries.Add(entry);
            LibraryStore.Commit(FileName, store);
        }

        /// <summary>The installation's objects were removed from its avatar; its files stay until Cleanup.</summary>
        internal static void MarkRemoved(string installId)
        {
            if (string.IsNullOrEmpty(installId)) return;
            var store = LibraryStore.Read<Store>(FileName);
            foreach (var entry in store.entries.Where(e => e.installId == installId)) entry.removedAt = DateTime.UtcNow.Ticks;
            LibraryStore.Commit(FileName, store);
        }

        internal static void Forget(IEnumerable<string> installIds)
        {
            var ids = new HashSet<string>(installIds);
            var store = LibraryStore.Read<Store>(FileName);
            if (store.entries.RemoveAll(e => ids.Contains(e.installId)) > 0) LibraryStore.Commit(FileName, store);
        }

        internal static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);
    }
}
