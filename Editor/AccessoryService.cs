using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.VRChat;
using Orbiters.Toolkit.Editor.VRChat.Attachments;
using Orbiters.Toolkit.Editor.VRChat.Posing;
using Orbiters.Toolkit.VRChat;
using UnityEditor;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor
{
    // One accessory drop from files to an attached accessory: open archives, review and import packages, pick the variant,
    // place it under the avatar root and attach it, as one Undo step. A package with scripts recompiles Unity mid-way: each
    // avatar's job is kept in SessionState and resumes after the domain reload, with or without an Inspector open; what the
    // drop still has to do then (its images, AI help) waits for the avatar's Inspector.
    internal static class AccessoryService
    {
        internal const string JobKey = "Orbiters.MyAvatar.AccessoryJobs";
        /// <summary>The answer that adds every item a drop offered.</summary>
        internal const string AllOptions = "*";
        internal const string CodeMessage = "Orbiters does not control the content of this package or its scripts. Unity compiles and runs code as soon as it is imported.";
        // How often a drop resumed after a reload looks again whether its avatar is free.
        private const int ResumeRetryMs = 500;

        // JsonUtility writes null strings as "": test hand and pick with IsNullOrEmpty.
        [Serializable]
        internal sealed class Job
        {
            public string avatar, batch, hand, pick;
            /// <summary>The avatar's instance ID: finds it again after a domain reload, also in a scene that was never saved.</summary>
            public int instance;
            /// <summary>Asset paths offered when a drop holds several different items.</summary>
            public List<string> options = new List<string>();
            public AccessoryImport.Drop drop = new AccessoryImport.Drop();
            /// <summary>The reviewed packages, imported in order from <see cref="nextPackage"/>.</summary>
            public List<AccessoryImport.Package> imports = new List<AccessoryImport.Package>();
            /// <summary>GUIDs of the prefabs, models and setup scenes the packages bring: found wherever Unity puts them.</summary>
            public List<string> guids = new List<string>();
            /// <summary>GUIDs of the textures the packages bring: the drop's textures when it brings nothing to put on.</summary>
            public List<string> imageGuids = new List<string>();
            public int nextPackage;
            /// <summary>What was dropped, as dropped: dropped again once a download it waited for is in (VRCLens).</summary>
            public List<string> dropped = new List<string>();
            /// <summary>The drop's outcome, written once the drop really ends (<see cref="DropLog"/>).</summary>
            public DropRecord record;
            /// <summary>Items of this drop put on so far: kept when its choice ends (<see cref="AccessoryImport.ReleaseCopies"/>).</summary>
            public List<string> added = new List<string>();
        }

        [Serializable] private sealed class Jobs { public List<Job> list = new List<Job>(); }

        internal sealed class Outcome
        {
            public OrbitersAttachment attachment;
            public AttachmentPlan plan;
            public AccessoryCandidates.Candidate candidate;
            public List<AccessoryImport.Doc> docs;
            public List<string> images;
            /// <summary>The drop's opened archives, released once its images are applied.</summary>
            public string staging;
            /// <summary>The avatar already wore this item (put on by hand): My Avatar took it over instead of adding a copy.</summary>
            public bool adopted;
            /// <summary>The drop's Undo group: what follows the install right away (material repair, textures) joins it.</summary>
            internal int undoGroup;
            /// <summary>The current Undo group right after the drop's step closed: later work joins the step only from there (<see cref="UndoTail"/>).</summary>
            internal int undoNext;
            internal string followUp;
            /// <summary>A drop that put nothing on and hands its textures on: its outcome, written once they are applied.</summary>
            public DropRecord record;
            /// <summary>What that texture result also says: what the archive or package left out (never source-file notes).</summary>
            public string textureNote;
        }

        /// <summary>Raised whenever an avatar's accessory status or list changes, so Inspectors can refresh.</summary>
        internal static event Action<MyAvatar> Changed;
        /// <summary>Asks before a package with code is imported; replaced in tests.</summary>
        internal static Func<UntrustedCodeDialog.Request, bool> ConfirmCode = UntrustedCodeDialog.Confirm;
        /// <summary>Asks before a package replaces files the project has with other content; replaced in tests.</summary>
        internal static Func<UntrustedCodeDialog.Request, bool> ConfirmReplace = UntrustedCodeDialog.Confirm;
        /// <summary>Whether an accessory drop or a gallery installation is adding something to the avatar (<see cref="AvatarWork"/>).</summary>
        internal static bool Busy(MyAvatar avatar) => AvatarWork.Installing(avatar);

        /// <summary>Tells Inspectors the avatar's accessories changed (a gallery installation finished or was removed).</summary>
        internal static void NotifyChanged(MyAvatar avatar) { if (avatar) Changed?.Invoke(avatar); }
        internal static bool HasFollowUp(MyAvatar avatar) => AccessoryFollowUps.Has(avatar);

        internal static List<Outcome> TakeFollowUp(MyAvatar avatar)
        {
            return AccessoryFollowUps.Take(avatar);
        }

        /// <param name="record">The drop's outcome (its census and route): written when the drop ends, kept with a choice it waits on.</param>
        internal static Task<List<Outcome>> DropAsync(MyAvatar avatar, string[] paths, Action<float, string> progress, CancellationToken cancellation, DropRecord record = null) => Locked(avatar, async () =>
        {
            var job = new Job { avatar = GlobalObjectId.GetGlobalObjectIdSlow(avatar).ToString(), instance = avatar.GetInstanceID(), batch = Guid.NewGuid().ToString("N").Substring(0, 12),
                dropped = paths.ToList(), record = record ?? new DropRecord { route = "accessory" } };
            progress(.05f, "Opening the drop…");
            string root = AccessoryImport.ProjectRoot, staging = AccessoryImport.Staging, folder = Path.Combine(staging, job.batch);
            var keep = KeptStaging();
            try
            {
                job.drop = await DedicatedTask.Run(() => { AccessoryImport.SweepStaging(staging, keep); return AccessoryImport.Expand(paths, root, folder); }, cancellation);
                await LeaveOutOwnModelAsync(avatar, job.drop, cancellation);
                if (!await ReviewPackagesAsync(avatar, job, progress, cancellation)) { AccessoryImport.DeleteStaging(folder); return new List<Outcome>(); }
                cancellation.ThrowIfCancellationRequested();
                job.drop.assets.AddRange(AccessoryImport.CopyModels(job.drop, job.batch));
                job.drop.assets.AddRange(AccessoryScenes.CopyScenes(job.drop, job.batch));
                return await RunAsync(avatar, job, progress, cancellation);
            }
            catch (Exception ex)
            {
                AccessoryImport.DeleteStaging(folder); AccessoryImport.ReleaseCopies(job.batch, job.added);
                job.record.reason = ex is OperationCanceledException ? "cancelled" : "accessory-failed";
                DropLog.Write(job.record);
                throw;
            }
        });

        // Every package is read from a copy in the drop's folder before anything is imported (AccessoryImport.ReviewAsync):
        // one that would write outside the project is refused, its files for Packages/ are left out, code and files the
        // project has with other content ask first, and Cancel stops the drop. Only the copies reviewed are imported.
        private static async Task<bool> ReviewPackagesAsync(MyAvatar avatar, Job job, Action<float, string> progress, CancellationToken cancellation)
        {
            var reviews = new List<AccessoryImport.Review>();
            foreach (var package in job.drop.packages)
            {
                progress(.15f, "Reading " + Path.GetFileName(package) + "…");
                var review = await AccessoryImport.ReviewAsync(package, PackageFolder(job), cancellation);
                if (review.refused != null) { job.drop.refused.Add(review.refused); continue; }
                if (review.note != null) job.drop.refused.Add(review.note);
                reviews.Add(review);
            }
            job.drop.packages.Clear();
            // VRCLens 1.10 and later need a VPM package first, or the project stops compiling: nothing is imported before it.
            string waiting = await VrcLens.CheckAsync(avatar, reviews, job.dropped, cancellation);
            if (waiting != null) { Status(avatar, waiting, false, Notes(job)); End(job, "waiting-for-package"); return false; }
            string declined = Consent(reviews);
            if (declined != null) { Status(avatar, declined, false, Notes(job)); End(job, "declined"); return false; }
            // A drop that puts nothing on: its texture packs bring only the textures it will use, the rest is never imported.
            if (job.drop.assets.Count == 0 && job.drop.models.Count == 0 && job.drop.scenes.Count == 0 && reviews.All(r => r.guids.Count == 0) && reviews.Any(r => r.texturesOnly))
            {
                var namesPart = TextureMatching.NamesPart(TextureMatching.Slots(avatar));
                foreach (var review in reviews) await AccessoryImport.KeepTexturesAsync(review, job.drop, namesPart, cancellation);
            }
            foreach (var review in reviews)
            {
                foreach (var doc in review.docs) AccessoryImport.AddDoc(job.drop.docs, doc.name, () => doc.text);
                job.guids.AddRange(review.guids);
                // Only a texture pack's textures are a drop's textures: a shader or tool package's images are its own.
                if (review.texturesOnly) job.imageGuids.AddRange(review.images);
                if (review.package != null) job.imports.Add(review.package);
            }
            return true;
        }

        // Null when the user allowed what the packages do (code first, then replacing files the project has with other
        // content), else the status telling why nothing was imported.
        private static string Consent(List<AccessoryImport.Review> reviews)
        {
            var code = reviews.Where(r => r.code.Count > 0).ToList();
            if (code.Count > 0 && !ConfirmCode(new UntrustedCodeDialog.Request
                { Subject = Subject(code), Message = CodeMessage, ConfirmLabel = "Import anyway", Files = Listed(code, r => r.code) }))
                return $"Cancelled · nothing was imported, {Subject(code)} {(code.Count == 1 ? "contains" : "contain")} code.";
            var replacing = reviews.Where(r => r.replaced.Count > 0).ToList();
            if (replacing.Count == 0) return null;
            string what = UnityPackagePreview.Summary(replacing.SelectMany(r => r.replaced));
            if (ConfirmReplace(new UntrustedCodeDialog.Request
            {
                Subject = Subject(replacing), Title = "This drop replaces files of your project", WindowTitle = "Files this drop replaces", FileKind = "existing file",
                Message = $"Importing {Subject(replacing)} replaces {what} your project already has with other content, for every avatar and scene using them. Cancel keeps your files and imports nothing.",
                ConfirmLabel = "Replace them",
                Files = Listed(replacing, r => r.replaced.Select(c => c.ProjectPath + (c.Moved ? "  (the package names it " + c.PackagePath + ")" : ""))),
            })) return null;
            return $"Cancelled · nothing was imported, {Subject(replacing)} would replace {what} of your project.";
        }

        private static string Subject(List<AccessoryImport.Review> reviews) => reviews.Count == 1 ? reviews[0].name : $"{reviews.Count} packages of this drop";

        private static List<string> Listed(List<AccessoryImport.Review> reviews, Func<AccessoryImport.Review, IEnumerable<string>> files) =>
            reviews.SelectMany(r => files(r).Select(f => reviews.Count == 1 ? f : r.name + " › " + f)).ToList();

        private static string PackageFolder(Job job) => Path.Combine(job.drop.staging ?? Path.Combine(AccessoryImport.Staging, job.batch), "packages");

        // Why a drop put nothing on and brought no texture, naming what it held instead.
        internal static string NothingToPutOn(AccessoryImport.Drop drop)
        {
            var others = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var extension in drop.others) TextureImport.Census.Count(others, "file" + extension);
            return "Nothing to put on the avatar in this drop: no prefab, model with a mesh or texture (" + TextureImport.FormatNames + ")" +
                   (others.Count > 0 ? ", only " + TextureImport.Census.Describe(others) + " file" + (others.Values.Sum() == 1 ? "" : "s") : "") + ".";
        }

        /// <summary>
        /// The model files the avatar itself is made from: the model its root is an instance of, and the one its humanoid
        /// Avatar comes from. Not what it wears: an accessory's "Model.fbx" is not the avatar's. Main thread.
        /// </summary>
        internal static List<string> OwnModels(MyAvatar avatar)
        {
            var paths = new List<string>();
            var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(avatar.gameObject);
            if (source) paths.Add(AssetDatabase.GetAssetPath(source));
            if (avatar.TryGetComponent<Animator>(out var animator) && animator.avatar) paths.Add(AssetDatabase.GetAssetPath(animator.avatar));
            return paths.Where(p => !string.IsNullOrEmpty(p) && IsModel(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static bool IsModel(string path) { string extension = Path.GetExtension(path).ToLowerInvariant(); return extension == ".fbx" || extension == ".obj"; }

        /// <summary>Whether two files hold the same bytes: the same size, then the same SHA-256. Background thread.</summary>
        internal static bool SameContent(string a, string b)
        {
            try
            {
                if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
                return string.Equals(Orbiters.Toolkit.Hashing.Sha256File(a), Orbiters.Toolkit.Hashing.Sha256File(b), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        // Texture packs often ship the avatar's own model for painting: that very model (the same asset, or a file with the
        // same bytes as the one the avatar is made from) is not something to put on. It is left out, said in a note.
        internal static async Task LeaveOutOwnModelAsync(MyAvatar avatar, AccessoryImport.Drop drop, CancellationToken cancellation)
        {
            var own = OwnModels(avatar);
            if (own.Count == 0) return;
            var guids = new HashSet<string>(own.Select(AssetDatabase.AssetPathToGUID), StringComparer.OrdinalIgnoreCase);
            var files = own.Select(p => Path.GetFullPath(FileUtil.GetPhysicalPath(p))).ToList();
            var assets = drop.assets.Where(a => IsModel(a) && guids.Contains(AssetDatabase.AssetPathToGUID(a))).ToList();
            var candidates = drop.models.Where(IsModel).ToList();
            var models = candidates.Count == 0 ? new List<string>() :
                await Task.Run(() => candidates.Where(m => files.Any(f => SameContent(f, m))).ToList(), cancellation);
            foreach (var model in assets.Concat(models).Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase))
                drop.notes.Add(model + ": this avatar's own model (texture packs bring it for painting), left out.");
            drop.assets.RemoveAll(assets.Contains);
            drop.models.RemoveAll(models.Contains);
            drop.companions.RemoveAll(c => models.Contains(c.model));
        }

        // The drop is over: its outcome is written (once), with what was put on.
        private static void End(Job job, string reason, int added = 0)
        {
            if (job.record == null) return;
            job.record.applied += added;
            job.record.reason = reason;
            job.record.ignored = Ignored(job.drop);
            DropLog.Write(job.record);
        }

        // What a drop left out: refused files and packages, files of other kinds (source files among them), links.
        private static int Ignored(AccessoryImport.Drop drop) => drop.refused.Count + drop.others.Count + drop.links;

        private static List<MyAvatar.AccessoryNote> Notes(Job job)
        {
            var result = new List<MyAvatar.AccessoryNote>();
            if (job?.drop == null) return result;
            if (job.drop.refused != null)
                result.AddRange(job.drop.refused.Select(r => new MyAvatar.AccessoryNote { text = r, warning = true, reason = AccessoryNoteReason.DropRefused }));
            if (job.drop.sources != null)
                result.AddRange(job.drop.sources.Select(r => new MyAvatar.AccessoryNote { text = r, warning = true, reason = AccessoryNoteReason.SourceFile }));
            if (job.drop.sceneNotes != null)
                result.AddRange(job.drop.sceneNotes.Select(r => new MyAvatar.AccessoryNote { text = r, warning = true, reason = AccessoryNoteReason.SetupScene }));
            if (job.drop.notes != null)
                result.AddRange(job.drop.notes.Select(r => new MyAvatar.AccessoryNote { text = r, warning = true, reason = AccessoryNoteReason.DropNote }));
            return result;
        }

        /// <summary>The question a drop is waiting on: hands ("left", "right", "both") or items (asset paths), with labels.</summary>
        internal static List<(string label, string value)> PendingOptions(MyAvatar avatar, out bool hands)
        {
            hands = false;
            var result = new List<(string, string)>();
            var job = Pending(avatar);
            if (job == null) return result;
            hands = job.options.Count == 0;
            if (hands) return new List<(string, string)> { ("Left hand", "left"), ("Right hand", "right"), ("Both", "both") };
            foreach (var path in job.options) result.Add((Path.GetFileNameWithoutExtension(path), path));
            return result;
        }

        /// <summary>
        /// Continues a drop that waited for the user: a hand, one of several items (the others stay offered) or all of them
        /// (<see cref="AllOptions"/>).
        /// </summary>
        internal static Task<List<Outcome>> ChooseAsync(MyAvatar avatar, string answer, Action<float, string> progress, CancellationToken cancellation) => Locked(avatar, () =>
        {
            var job = Pending(avatar) ?? throw new InvalidOperationException("This choice is no longer pending.");
            job.record ??= new DropRecord { route = "accessory" };
            if (job.options.Count == 0) { job.hand = answer; avatar.accessoryChoice = null; }
            else if (answer == AllOptions) { job.pick = AllOptions; avatar.accessoryChoice = null; }
            else
            {
                job.options.Remove(answer);
                avatar.accessoryChoice = job.options.Count > 0 ? JsonUtility.ToJson(job) : null;
                job.pick = answer;
            }
            Dirty(avatar);
            return Ended(job, RunAsync(avatar, job, progress, cancellation));
        });

        // A choice that fails ends its drop.
        private static async Task<List<Outcome>> Ended(Job job, Task<List<Outcome>> work)
        {
            try { return await work; }
            catch (Exception ex) { End(job, ex is OperationCanceledException ? "cancelled" : "accessory-failed"); throw; }
        }

        internal static void DismissChoice(MyAvatar avatar)
        {
            var job = Pending(avatar);
            avatar.accessoryChoice = null; Dirty(avatar);
            if (job != null) { Release(avatar, job.drop.staging); AccessoryImport.ReleaseCopies(job.batch, job.added); End(job, "choice-dismissed"); }
            Changed?.Invoke(avatar);
        }

        /// <summary>Removes a drop's opened archives once nothing needs them: its images applied, no choice still offered from it.</summary>
        internal static void Release(MyAvatar avatar, string staging)
        {
            if (string.IsNullOrEmpty(staging) || avatar && Pending(avatar)?.drop.staging == staging) return;
            AccessoryImport.DeleteStaging(staging);
        }

        private static Job Pending(MyAvatar avatar) => avatar && !string.IsNullOrEmpty(avatar.accessoryChoice) ? JsonUtility.FromJson<Job>(avatar.accessoryChoice) : null;

        // What a waiting choice keeps in the scene: the drop's items as asset paths (its packages are imported by then), its
        // readmes, images and notes, and its opened archives.
        private static string Pending(Job job, AccessoryCandidates.Choice choice) => JsonUtility.ToJson(new Job
        {
            avatar = job.avatar, instance = job.instance, batch = job.batch, hand = job.hand, pick = job.pick, options = job.options,
            drop = new AccessoryImport.Drop { assets = choice.all.Select(c => c.path).ToList(), images = job.drop.images, docs = job.drop.docs, refused = job.drop.refused,
                sources = job.drop.sources, others = job.drop.others, notes = job.drop.notes, sceneNotes = job.drop.sceneNotes, links = job.drop.links, staging = job.drop.staging },
            record = job.record, added = job.added,
        });

        // One job per avatar at a time; drops on other avatars run on their own.
        internal static async Task<List<Outcome>> Locked(MyAvatar avatar, Func<Task<List<Outcome>>> work)
        {
            var hold = AvatarWork.TryEnter(avatar, AvatarWork.Kind.Accessory) ??
                       throw new InvalidOperationException("My Avatar is still adding an accessory to this avatar. Try again when it is done.");
            try { return await work(); }
            finally { hold.Dispose(); Changed?.Invoke(avatar); }
        }

        private static async Task<List<Outcome>> RunAsync(MyAvatar avatar, Job job, Action<float, string> progress, CancellationToken cancellation)
        {
            // Saved before each import: a package with scripts reloads the domain, and the job resumes from the next package.
            // Anything that ends the job here (done, failed, cancelled) forgets it; a domain reload does not.
            try
            {
                while (job.nextPackage < job.imports.Count)
                {
                    // The editor can reload while this job waits for another avatar's native import. Keep the queued
                    // package pending until it actually starts; only then may recovery advance past it.
                    Save(job);
                    // What the user allowed is what is imported: a copy changed since (also across a reload) is asked again.
                    if (!await AccessoryImport.UnchangedAsync(job.imports[job.nextPackage], cancellation) && !await ReviewAgainAsync(job, cancellation)) continue;
                    var package = job.imports[job.nextPackage];
                    progress(.25f + .4f * (job.nextPackage + 1) / job.imports.Count, "Importing " + Path.GetFileNameWithoutExtension(package.name) + "…");
                    await AccessoryImport.ImportPackageAsync(package.path, cancellation, () => { job.nextPackage++; Save(job); });
                }
                // Kept until Unity is idle: the import may still trigger a recompile and domain reload.
                if (job.imports.Count > 0) Save(job);
                while (EditorApplication.isCompiling || EditorApplication.isUpdating) await Task.Delay(100, cancellation);
            }
            finally { Forget(job); }
            return InstallAll(avatar, job, progress);
        }

        // The package to import is not the file reviewed any more: reviewed and asked about again. False leaves it out, said
        // in a note.
        private static async Task<bool> ReviewAgainAsync(Job job, CancellationToken cancellation)
        {
            var package = job.imports[job.nextPackage];
            var review = File.Exists(package.path) ? await AccessoryImport.ReviewAsync(package.path, PackageFolder(job), cancellation, package.name) : null;
            if (review?.package != null && Consent(new List<AccessoryImport.Review> { review }) == null)
            {
                job.imports[job.nextPackage] = review.package;
                job.guids.AddRange(review.guids.Except(job.guids));
                if (review.texturesOnly) job.imageGuids.AddRange(review.images.Except(job.imageGuids));
                return true;
            }
            job.drop.refused.Add(review?.refused ?? package.name + ": not imported, it changed after you allowed it.");
            job.imports.RemoveAt(job.nextPackage);
            Save(job);
            return false;
        }

        private static List<Outcome> InstallAll(MyAvatar avatar, Job job, Action<float, string> progress)
        {
            var outcomes = new List<Outcome>();
            if (!avatar) { AccessoryImport.ReleaseCopies(job.batch, job.added); return outcomes; }
            // Only the prefabs, models and setup scenes of the packages were kept: few paths to look up.
            var assets = job.drop.assets.Concat(job.guids.Select(AssetDatabase.GUIDToAssetPath).Where(p => !string.IsNullOrEmpty(p))).ToList();
            // A setup scene offers what it holds, as prefabs in the drop's folder: a choice waiting on them keeps those.
            if (assets.Any(AccessoryScenes.IsScene))
            {
                progress(.7f, "Reading the setup scene…");
                assets = AccessoryScenes.Expand(assets, AccessoryImport.Folder + "/" + job.batch, OwnModels(avatar), job.drop.sceneNotes);
                if (job.record != null) job.record.route = AccessoryScenes.Route;
            }
            var notes = Notes(job);
            // VRCLens comes with its own setup: My Avatar runs it rather than placing one of its prefabs.
            string lens = VrcLens.SetupPrefab(assets);
            if (lens != null)
            {
                progress(.85f, "Setting up VRCLens…");
                Release(avatar, job.drop.staging);
                AccessoryImport.ReleaseCopies(job.batch, job.added);
                VrcLens.Install(avatar, lens, notes);
                End(job, "none", 1);
                return outcomes;
            }
            progress(.75f, "Choosing what to put on…");
            var choice = AccessoryCandidates.Choose(assets);
            if (choice.best == null)
            {
                // A package that brought only textures (a texture pack, a material set): they are the drop's textures.
                var root = AccessoryImport.ProjectRoot + "/";
                job.drop.images.AddRange(job.imageGuids.Select(AssetDatabase.GUIDToAssetPath).Where(p => !string.IsNullOrEmpty(p)).Select(p => root + p)
                    .Where(p => !job.drop.images.Contains(p)).ToList());
                Status(avatar, job.drop.images.Count > 0 ? null : NothingToPutOn(job.drop), true, notes, "nothing_to_put_on");
                // The textures are the drop from here: their result ends it (AccessoriesSection.FollowUp).
                if (job.drop.images.Count > 0 && job.record != null) job.record.ignored = Ignored(job.drop);
                if (job.drop.images.Count > 0) outcomes.Add(new Outcome { docs = job.drop.docs, images = job.drop.images, staging = job.drop.staging, record = job.record, textureNote = TextureNote(job.drop) });
                else { Release(avatar, job.drop.staging); End(job, "nothing-to-put-on"); }
                AccessoryImport.ReleaseCopies(job.batch, job.added);
                return outcomes;
            }
            if (choice.NeedsHand && string.IsNullOrEmpty(job.hand))
            {
                avatar.accessoryChoice = Pending(job, choice); Dirty(avatar);
                Status(avatar, "Left hand, right hand or both?", false, notes);
                return outcomes;
            }
            // Several different items of equal standing (a collection, or an item and its add-on): the user picks, one or more.
            if (string.IsNullOrEmpty(job.pick) && !choice.NeedsHand && choice.rivals.Count >= 1)
            {
                job.options = new[] { choice.best }.Concat(choice.rivals).Select(c => c.path).ToList();
                avatar.accessoryChoice = Pending(job, choice); Dirty(avatar);
                Status(avatar, $"This drop holds {job.options.Count} different items: choose what to add.", false, notes);
                return outcomes;
            }
            var chosen = new List<AccessoryCandidates.Candidate>();
            if (job.pick == AllOptions) chosen.AddRange(choice.all.Where(c => job.options.Contains(c.path)));
            else if (!string.IsNullOrEmpty(job.pick)) chosen.AddRange(choice.all.Where(c => c.path == job.pick));
            else if (choice.NeedsHand)
            {
                if (job.hand != "right") chosen.Add(choice.left);
                if (job.hand != "left") chosen.Add(choice.right);
            }
            else chosen.Add(choice.best);
            string names = string.Join(" and ", chosen.Select(c => c.name));
            progress(.9f, "Attaching " + names + "…");
            foreach (var outcome in InstallEach(avatar, chosen, notes, "My Avatar: add " + names))
            {
                outcome.docs = job.drop.docs;
                outcome.images = job.drop.images;
                outcome.staging = job.drop.staging;
                outcomes.Add(outcome);
            }
            // What was put on, and what a note offers to put on again ("Replace", "Add another"), stay when the choice ends.
            job.added.AddRange(outcomes.Where(o => o.candidate != null).Select(o => o.candidate.path)
                .Concat(notes.Where(n => !string.IsNullOrEmpty(n.duplicate)).Select(n => n.duplicate)).Except(job.added).ToList());
            // Without images to apply nothing reads the opened archives any more.
            if (outcomes.Count == 0 || job.drop.images.Count == 0) Release(avatar, job.drop.staging);
            // No choice left from this drop: the models it copied that were not put on go.
            if (Pending(avatar)?.batch != job.batch) AccessoryImport.ReleaseCopies(job.batch, job.added);
            // Variants left out: not the items still offered for a later pick.
            int leftOut = choice.all.Count(c => !chosen.Contains(c) && (job.pick == AllOptions || !job.options.Contains(c.path)));
            Status(avatar, Summary(outcomes, leftOut), notes.Any(n => n.warning), notes);
            // Items still offered from this drop: it goes on with them, counting what this pick put on.
            int added = outcomes.Count(o => o.attachment);
            var waiting = Pending(avatar);
            if (waiting?.batch == job.batch && job.record != null)
            {
                waiting.record = job.record; waiting.record.applied += added; waiting.added = job.added;
                avatar.accessoryChoice = JsonUtility.ToJson(waiting); Dirty(avatar);
            }
            else End(job, "none", added);
            return outcomes;
        }

        // What the texture result of a drop that put nothing on also says: what its packages left out, the links and
        // unreadable entries it skipped, and the files that are not textures. Never its source-file notes.
        private static string TextureNote(AccessoryImport.Drop drop)
        {
            var others = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var extension in drop.others) TextureImport.Census.Count(others, "file" + extension);
            var parts = drop.notes.Concat(drop.sceneNotes).Concat(drop.refused).ToList();
            int count = others.Values.Sum();
            if (count > 0) parts.Add($"Also left out {count} file{(count == 1 ? "" : "s")} that {(count == 1 ? "is not a texture" : "are not textures")} ({TextureImport.Census.Describe(others)}).");
            return parts.Count == 0 ? null : string.Join(" ", parts);
        }

        /// <summary>Adds one more copy of an accessory already on the avatar (the "Add another" choice).</summary>
        internal static Task<List<Outcome>> InstallPathAsync(MyAvatar avatar, string path) => Locked(avatar, () =>
        {
            var outcomes = new List<Outcome>();
            var candidate = AccessoryCandidates.Choose(new[] { path }).best;
            var notes = avatar.accessoryNotes.Where(n => n.duplicate != path).ToList();
            if (candidate != null) outcomes.AddRange(InstallEach(avatar, new List<AccessoryCandidates.Candidate> { candidate }, notes, "My Avatar: add " + candidate.name, allowDuplicate: true));
            var outcome = outcomes.FirstOrDefault();
            Status(avatar, outcome != null ? outcome.attachment.name + " " + Describe(outcome.attachment, outcome.plan) : "Nothing was added.", notes.Any(n => n.warning), notes);
            return Task.FromResult(outcomes);
        });

        // The items of one drop are one Undo group. One that fails is taken back alone (its own group reverted, its copy
        // destroyed) and said in a note; the others stay. They are placed with a posing preview paused, which then follows
        // them too.
        private static List<Outcome> InstallEach(MyAvatar avatar, List<AccessoryCandidates.Candidate> candidates, List<MyAvatar.AccessoryNote> notes, string undoName, bool allowDuplicate = false)
        {
            var outcomes = new List<Outcome>();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            try
            {
                using (AccessoryPoseSync.Pause(avatar.transform))
                    foreach (var candidate in candidates)
                    {
                        Undo.IncrementCurrentGroup();
                        int item = Undo.GetCurrentGroup();
                        Undo.SetCurrentGroupName(undoName);
                        try
                        {
                            var outcome = Install(avatar, candidate, notes, allowDuplicate);
                            if (outcome == null) continue;
                            outcome.undoGroup = group;
                            outcomes.Add(outcome);
                        }
                        catch (Exception ex)
                        {
                            Undo.CollapseUndoOperations(item);
                            Undo.RevertAllDownToGroup(item);
                            notes.Add(new MyAvatar.AccessoryNote { text = candidate.name + " could not be put on: " + ex.Message, warning = true, reason = AccessoryNoteReason.InstallFailed });
                            Debug.LogException(ex);
                        }
                    }
            }
            finally
            {
                Undo.CollapseUndoOperations(group);
                // Close the group: at the end of a prefab drag Unity reverts whatever is in the current Undo group, which
                // would otherwise take the accessory away right after it was added.
                Undo.IncrementCurrentGroup();
            }
            int next = Undo.GetCurrentGroup();
            foreach (var outcome in outcomes) outcome.undoNext = next;
            foreach (var outcome in outcomes) EditorGUIUtility.PingObject(outcome.attachment.gameObject);
            return outcomes;
        }

        private static Outcome Install(MyAvatar avatar, AccessoryCandidates.Candidate candidate, List<MyAvatar.AccessoryNote> notes, bool allowDuplicate)
        {
            string guid = AssetDatabase.AssetPathToGUID(candidate.path);
            string origin = AccessoryCandidates.Origin(candidate.asset);
            // The same item, also when it came as its model before (or its prefab now): one prefab and the model it is made of.
            var existing = allowDuplicate ? null : AttachmentInstaller.Installed(avatar.transform)
                .FirstOrDefault(a => a.source == guid && a.variant == candidate.path || origin != null && AccessoryCandidates.Origin(a.gameObject) == origin);
            if (existing != null)
            {
                // An item read again from a setup scene is offered again as the copy already worn: the new one is not kept.
                string again = AccessoryScenes.Saved(candidate.path) && !string.IsNullOrEmpty(existing.variant) && AssetDatabase.LoadAssetAtPath<GameObject>(existing.variant) ? existing.variant : candidate.path;
                notes.Add(new MyAvatar.AccessoryNote { target = existing.gameObject, accessory = existing, text = candidate.name + " is already on this avatar.", duplicate = again });
                return null;
            }
            // Put on by hand before: the very same prefab is taken over (no second copy); another prefab of the same model
            // is asked about.
            var worn = allowDuplicate ? null : Worn(avatar.transform, origin);
            if (worn != null && Source(worn) != candidate.path)
            {
                notes.Add(new MyAvatar.AccessoryNote { target = worn, text = candidate.name + " looks like “" + worn.name + "”, already on this avatar.", duplicate = candidate.path });
                return null;
            }
            var instance = worn ?? AccessoryPlacement.Instantiate(candidate.asset, avatar.transform, candidate.name);
            // A copy taken over counts as placed by My Avatar: dropping the item again handed it over, and Remove takes it off.
            var attachment = AccessoryPlacement.Install(instance, avatar.transform, guid, candidate.path, out var plan);
            if (attachment == null)
            {
                if (worn == null) Undo.DestroyObjectImmediate(instance);
                notes.Add(new MyAvatar.AccessoryNote { text = candidate.name + " has nothing to show on the avatar.", warning = true, reason = AccessoryNoteReason.EmptyItem });
                return null;
            }
            // Clothing made for another body (its hips at the avatar's chest, another height): resized and moved onto this
            // avatar's armature (its original base's, over the body, on a custom base that moved its bones), said in its
            // entry with a way back. One put on by hand stays where its owner placed it.
            if (worn == null && AccessoryPlacement.Fitted(plan) &&
                AttachmentFit.Fit(attachment, avatar.transform) is AttachmentFit.Measure fit)
                notes.Add(new MyAvatar.AccessoryNote { accessory = attachment, armatureFit = true, text = FitText(candidate.name, fit) });
            foreach (var note in plan.Notes)
            {
                bool needsModularAvatar = plan.NeedsModularAvatar && note.Target == instance;
                notes.Add(new MyAvatar.AccessoryNote
                {
                    target = note.Target, accessory = attachment, text = note.Reason, warning = true,
                    modularAvatar = needsModularAvatar,
                    reason = needsModularAvatar ? AccessoryNoteReason.ModularAvatar : AccessoryNoteReason.ManualSetup,
                });
            }
            if (!VrcFury.Installed && plan.Kind != AttachmentKind.Configured)
                notes.Add(new MyAvatar.AccessoryNote { accessory = attachment, text = "Install VRCFury to get a menu toggle and exact armature links for accessories.", vrcFury = true });
            return new Outcome { attachment = attachment, plan = plan, candidate = candidate, adopted = worn != null };
        }

        internal static string FitText(string name, AttachmentFit.Measure fit) =>
            // Measured against the original base's armature over a custom base, and matching it: made for that base.
            !fit.NeedsFit ? name + " was made for this avatar's original base: placed on that base's armature, over the body." :
            name + " was made for another body: " + (fit.Segments > 0 && Mathf.Abs(fit.Scale - 1f) > 0.005f ? (fit.Scale > 1f ? "enlarged" : "shrunk") + " to " +
            Mathf.RoundToInt(fit.Scale * 100f) + "% and " : "") + "aligned to this avatar's armature and pose.";

        // A copy of the item the avatar already wears without My Avatar: an outermost prefab instance under the avatar made
        // of the same model or prefab, outside every accessory My Avatar placed.
        private static GameObject Worn(Transform avatarRoot, string origin)
        {
            if (string.IsNullOrEmpty(origin)) return null;
            foreach (var t in avatarRoot.GetComponentsInChildren<Transform>(true))
            {
                var go = t.gameObject;
                if (t == avatarRoot || !PrefabUtility.IsOutermostPrefabInstanceRoot(go) || go.GetComponentInParent<OrbitersAttachment>(true) != null) continue;
                if (AccessoryCandidates.Origin(go) == origin) return go;
            }
            return null;
        }

        private static string Source(GameObject instance)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromSource(instance);
            return source != null ? AssetDatabase.GetAssetPath(source) : null;
        }

        private static string Summary(List<Outcome> outcomes, int leftOut)
        {
            if (outcomes.Count == 0) return "Nothing new was added.";
            var parts = outcomes.Where(o => o.attachment != null)
                .Select(o => o.attachment.name + (o.adopted ? " was already on the avatar: My Avatar manages it now and " : " ") + Describe(o.attachment, o.plan)).ToList();
            string skipped = leftOut > 0 ? $" · {leftOut} other variant{(leftOut == 1 ? "" : "s")} left out" : "";
            return string.Join(" · ", parts) + skipped;
        }

        internal static string Describe(OrbitersAttachment attachment, AttachmentPlan plan = null)
        {
            if (VrcLens.IsItem(attachment)) return VrcLens.Describe(attachment);
            if (attachment.stickToSkin && SkinStick.Find(attachment, out _) is SkinSpot spot) return "sticks to the skin: " + SkinStick.Describe(spot);
            switch (attachment.mode)
            {
                case OrbitersAttachment.AttachMode.Configured: return "uses its creator's setup";
                case OrbitersAttachment.AttachMode.VrcFury: return "linked with VRCFury";
                case OrbitersAttachment.AttachMode.Merge:
                    return plan != null ? $"follows {plan.MatchedCount} of {plan.Matches.Count + plan.Unmatched.Count(u => plan.Matches.All(m => m.Source != u))} bones" : $"follows {attachment.links.Count} bones";
                default: return attachment.parent != null ? "follows " + attachment.parent.name : "needs a bone";
            }
        }

        /// <summary>Shows <paramref name="status"/> in the accessories' field. A warning that no note explains gives diagnostics its
        /// <paramref name="cause"/>: a fixed word or <see cref="Cause"/>, never the shown text.</summary>
        internal static void Status(MyAvatar avatar, string status, bool warning, List<MyAvatar.AccessoryNote> notes, string cause = null)
        {
            if (!avatar) return;
            ReportShown(avatar, status, warning, notes, cause);
            avatar.accessoryStatus = status;
            avatar.accessoryWarning = warning;
            avatar.accessoryNotes = notes ?? new List<MyAvatar.AccessoryNote>();
            Dirty(avatar);
            Changed?.Invoke(avatar);
        }

        // A warning the accessories' field or notes newly show goes to My Avatar's diagnostics, as what it is and never in
        // its words: statuses and notes start with the item's name, which no masking recognises (a success is not sent at
        // all; failures with an exception are sent where they are caught). A note changed in place (the list passed back)
        // is not told apart from before.
        private static void ReportShown(MyAvatar avatar, string status, bool warning, List<MyAvatar.AccessoryNote> notes, string cause)
        {
            string line = DiagnosticsForStatusChange(avatar, status, warning, notes, cause);
            if (line != null) MyAvatarIssueReporter.Reporter.Shown(line);
        }

        /// <summary>What went wrong as one safe word: the exception's type, or that the project's own scripts have errors.</summary>
        internal static string Cause(Exception error) =>
            error is Orbiters.Toolkit.Editor.VRChat.ScriptErrorsException ? "script_errors" : error.GetType().Name;

        internal static string DiagnosticsForStatusChange(MyAvatar avatar, string status, bool warning, List<MyAvatar.AccessoryNote> notes, string cause = null)
        {
            var before = new HashSet<MyAvatar.AccessoryNote>();
            var beforeTexts = new HashSet<string>();
            if (avatar.accessoryNotes != null)
                foreach (var note in avatar.accessoryNotes)
                    if (note != null && note.warning) { before.Add(note); if (note.text != null) beforeTexts.Add(note.text); }
            var appeared = (notes ?? new List<MyAvatar.AccessoryNote>())
                .Where(n => n != null && n.warning && !before.Contains(n) && !beforeTexts.Contains(n.text ?? "")).ToList();
            bool statusAppeared = warning && !string.IsNullOrEmpty(status) && (status != avatar.accessoryStatus || !avatar.accessoryWarning);
            if (!statusAppeared && appeared.Count == 0) return null;
            return DiagnosticsLine(statusAppeared, notes, appeared, cause);
        }

        /// <summary>
        /// What diagnostics get of the accessories' warnings: "Accessories: the status shows a warning; 3 notes, 1 new
        /// warning (fit failed)". Kinds only, from the notes' safe reason/flags: never their texts.
        /// </summary>
        internal static string DiagnosticsLine(bool statusWarning, List<MyAvatar.AccessoryNote> notes, List<MyAvatar.AccessoryNote> appeared, string cause = null)
        {
            string kinds = string.Join(", ", appeared.Select(NoteKind).Distinct());
            // Nothing new explains the status: its cause, else the warnings it stands for that were already there.
            if (statusWarning && appeared.Count == 0 && cause == null)
            {
                cause = string.Join(", ", (notes ?? new List<MyAvatar.AccessoryNote>()).Where(n => n != null && n.warning).Select(NoteKind).Distinct());
                if (cause.Length == 0) cause = "not named";
            }
            return "Accessories: " + (statusWarning ? "the status shows a warning" : "the status is unchanged") + "; " +
                   (notes?.Count ?? 0) + " notes, " + appeared.Count + " new warning" + (appeared.Count == 1 ? "" : "s") +
                   (kinds.Length > 0 ? " (" + kinds + ")" : "") + (statusWarning && cause != null ? "; cause: " + cause : "");
        }

        internal static string NoteKind(MyAvatar.AccessoryNote note)
        {
            if (note == null) return "other";
            string explicitKind = ReasonKind(note.reason);
            if (explicitKind != null) return explicitKind;
            return !string.IsNullOrEmpty(note.fit) ? "fit " + note.fit + (note.fitRough ? ", rough" : "")
                : note.armatureFit ? "armature fitted"
                : !string.IsNullOrEmpty(note.duplicate) ? "duplicate"
                : note.modularAvatar ? "Modular Avatar"
                : note.vrcFury ? "VRCFury"
                : "other";
        }

        private static string ReasonKind(AccessoryNoteReason reason)
        {
            switch (reason)
            {
                case AccessoryNoteReason.DropRefused: return "drop_refused";
                case AccessoryNoteReason.SourceFile: return "source_file";
                case AccessoryNoteReason.DropNote: return "drop_note";
                case AccessoryNoteReason.SetupScene: return "setup_scene";
                case AccessoryNoteReason.InstallFailed: return "install_failed";
                case AccessoryNoteReason.EmptyItem: return "empty_item";
                case AccessoryNoteReason.ManualSetup: return "manual_setup";
                case AccessoryNoteReason.ModularAvatar: return "Modular Avatar";
                case AccessoryNoteReason.MaterialRepairFailed: return "material_repair_failed";
                case AccessoryNoteReason.AiUnavailable: return "ai_unavailable";
                case AccessoryNoteReason.AiSetup: return "ai_setup";
                case AccessoryNoteReason.VrcLensFailed: return "vrclens_failed";
                case AccessoryNoteReason.VrcLensMissingVrcFury: return "vrclens_missing_vrcfury";
                case AccessoryNoteReason.ArmatureFitMoved: return "armature_fit_moved";
                case AccessoryNoteReason.FitFailed: return "fit failed";
                case AccessoryNoteReason.FitRough: return "fit done, rough";
                default: return null;
            }
        }

        // Status and notes are part of the component so they survive reloads; they stay out of Unity Undo, which would bring
        // back stale notes when the user undoes the accessory itself.
        private static void Dirty(MyAvatar avatar) => EditorUtility.SetDirty(avatar);

        // ---- Jobs across domain reloads ----------------------------------------------------------------------------

        internal static List<Job> Saved()
        {
            var json = SessionState.GetString(JobKey, null);
            return string.IsNullOrEmpty(json) ? new List<Job>() : JsonUtility.FromJson<Jobs>(json)?.list ?? new List<Job>();
        }

        internal static void Save(Job job) { var jobs = Saved(); jobs.RemoveAll(j => j.batch == job.batch); jobs.Add(job); Write(jobs); }
        internal static void Forget(Job job) { var jobs = Saved(); if (jobs.RemoveAll(j => j.batch == job.batch) > 0) Write(jobs); }

        private static void Write(List<Job> jobs)
        {
            if (jobs.Count == 0) SessionState.EraseString(JobKey);
            else SessionState.SetString(JobKey, JsonUtility.ToJson(new Jobs { list = jobs }));
        }

        // The instance ID holds for the whole editor session, also in a scene that was never saved; the global ID after the
        // scene was reopened.
        internal static MyAvatar Find(Job job)
        {
            var avatar = EditorUtility.InstanceIDToObject(job.instance) as MyAvatar;
            if (avatar) return avatar;
            return GlobalObjectId.TryParse(job.avatar, out var id) ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as MyAvatar : null;
        }

        // Opened archives still needed by a pending choice or a job in progress.
        private static HashSet<string> KeptStaging()
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stagings = UnityEngine.Object.FindObjectsByType<MyAvatar>(FindObjectsInactive.Include, FindObjectsSortMode.None).Select(a => Pending(a)?.drop.staging)
                .Concat(Saved().Select(j => j.drop.staging)).Concat(AccessoryFollowUps.Staging());
            foreach (var staging in stagings.Where(s => !string.IsNullOrEmpty(s)))
                try { keep.Add(Path.GetFullPath(staging)); }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { }
            return keep;
        }

        // A job interrupted by a domain reload (a package with scripts) picks up where it was; each waits for its avatar.
        [InitializeOnLoadMethod]
        private static void Resume() => EditorApplication.delayCall += TryResume;

        private static async void TryResume()
        {
            var jobs = Saved();
            if (jobs.Count == 0) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) { EditorApplication.delayCall += TryResume; return; }
            await Task.WhenAll(jobs.Select(ResumeAsync));
        }

        internal static async Task ResumeAsync(Job job)
        {
            var avatar = Find(job);
            string items = job.imports.Count > 0 ? string.Join(", ", job.imports.Select(p => Path.GetFileNameWithoutExtension(p.name))) : "the dropped accessory";
            // Another drop or a gallery installation is at work on this avatar: this one waits its turn, said in the field.
            for (bool told = false; Busy(avatar); await Task.Delay(ResumeRetryMs))
            {
                if (!Saved().Any(j => j.batch == job.batch)) return;
                if (!told) Status(avatar, "Waiting for the current installation on this avatar, then adding " + items + "…", false, avatar.accessoryNotes);
                told = true;
            }
            if (!avatar)
            {
                Forget(job); AccessoryImport.DeleteStaging(job.drop.staging); AccessoryImport.ReleaseCopies(job.batch, job.added);
                Debug.LogWarning("My Avatar could not find the avatar it was adding " + items +
                    " to. The package was imported, but nothing was put on: drop it again on the avatar.");
                return;
            }
            try
            {
                Status(avatar, "Finishing the accessory import…", false, null);
                var outcomes = await Locked(avatar, () => RunAsync(avatar, job, (_, __) => { }, CancellationToken.None));
                if (outcomes.Count > 0 && avatar) { AccessoryFollowUps.Save(avatar, outcomes); Changed?.Invoke(avatar); }
            }
            catch (Exception ex) { AccessoryImport.DeleteStaging(job.drop.staging); AccessoryImport.ReleaseCopies(job.batch, job.added); Status(avatar, ex.Message, true, null, Cause(ex)); }
        }
    }
}
