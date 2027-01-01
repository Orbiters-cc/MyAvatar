using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.VRChat.Parameters;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
#if MYAVATAR_VPM
using Orbiters.Toolkit.Editor.Vpm;
#endif

namespace Orbiters.MyAvatar.Editor.Gallery
{
    /// <summary>
    /// Installs gallery assets: download (staged in Library, outside Assets), validate (checksum, safe paths, code from
    /// untrusted creators), dependencies (the complete VPM plan), preview (what the import would replace), import, attach
    /// (exactly what the creator's manifest declares), verify. Each step is saved in the <see cref="GalleryJournal"/> first;
    /// questions wait for the user's answer in My Avatar; a reload or restart resumes the job once its avatar is back.
    /// Unity's native import cannot be undone file by file, so nothing here promises an atomic install: a failed attach
    /// reports the imported files, which Cleanup can remove.
    /// </summary>
    internal static partial class GalleryInstaller
    {
        private static readonly HashSet<string> Running = new HashSet<string>();
        /// <summary>Whether an installation is at work now (not one that waits for an answer or for its scene).</summary>
        internal static bool Working => Running.Count > 0;
        private static readonly Dictionary<string, CancellationTokenSource> Cancellations = new Dictionary<string, CancellationTokenSource>();

        /// <summary>Replaced in tests: the server's dependency catalog and the download.</summary>
        internal static Func<CancellationToken, Task<KnownCatalog>> RefreshDependencies = GalleryApi.FreshDependenciesAsync;
        internal static Func<CancellationToken, Task<KnownCatalog>> KnownDependencies = GalleryApi.KnownDependenciesAsync;
        internal static Func<GalleryJob, string, Toolkit.Editor.Net.OrbitersTransfer.Progress, CancellationToken, Task<Toolkit.Editor.Net.OrbitersTransfer.Result>> Download =
            (job, path, progress, cancellation) => GalleryApi.DownloadAsync(job.assetId, job.variantId, path, job.sha256, job.sizeBytes, progress, cancellation);
        /// <summary>Replaced in tests: whether Orbiters trusts the asset's creator now (null when it cannot be asked).</summary>
        internal static Func<GalleryJob, CancellationToken, Task<bool?>> CreatorTrustedNow = async (job, cancellation) =>
        {
            try { return (await GalleryApi.DetailAsync(job.assetId, AvatarPlatform.Current, null, cancellation))?.creator?.trusted; }
            catch (Exception ex) when (!(ex is OperationCanceledException)) { return null; }
        };
        /// <summary>Replaced in tests: the server and account in use now, and whether an account is signed in.</summary>
        internal static Func<string> Context = () => GalleryApi.Context;
        internal static Func<bool> SignedIn = () => !string.IsNullOrEmpty(GalleryApi.Token);
        // The jobs whose creator's trust was read from Orbiters by this editor, and when: a resumed job asks again.
        private static readonly Dictionary<string, DateTime> TrustRead = new Dictionary<string, DateTime>();
        private static readonly TimeSpan TrustLife = TimeSpan.FromMinutes(10);

        /// <summary>Whether an installation is running on the avatar (not one waiting for an answer): <see cref="AvatarWork"/>.</summary>
        internal static bool Busy(MyAvatar avatar) => AvatarWork.Holds(avatar, AvatarWork.Kind.Gallery);

        internal static string AvatarId(MyAvatar avatar) => GlobalObjectId.GetGlobalObjectIdSlow(avatar).ToString();

        internal static MyAvatar FindAvatar(GalleryJob job)
        {
            var avatar = EditorUtility.InstanceIDToObject(job.instance) as MyAvatar;
            // In the session that started it the object is the avatar, whatever its id became (its scene saved under another name).
            if (avatar && (AvatarId(avatar) == job.avatar || job.session == Session && !EditorApplication.isPlaying)) return avatar;
            return GlobalObjectId.TryParse(job.avatar, out var id) ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as MyAvatar : null;
        }

        /// <summary>This run of the editor: instance ids mean nothing in the next one.</summary>
        internal static string Session
        {
            get
            {
                const string key = "Orbiters.MyAvatar.Gallery.Session";
                string session = SessionState.GetString(key, "");
                if (session.Length == 0) SessionState.SetString(key, session = Guid.NewGuid().ToString("N"));
                return session;
            }
        }

        /// <summary>
        /// An avatar's id names its scene's file, so it changes once the scene is saved for the first time or under another name.
        /// The job goes on under the id its avatar has now: its card, its question and the job still find each other.
        /// </summary>
        private static void Follow(GalleryJob job, MyAvatar avatar)
        {
            string id = AvatarId(avatar);
            if (job.avatar == id && job.session == Session) return;
            job.avatar = id; job.instance = avatar.GetInstanceID(); job.session = Session; job.scenePath = avatar.gameObject.scene.path;
            GalleryJournal.Save(job);
        }

        private static void FollowSaved()
        {
            foreach (var job in GalleryJournal.All.Where(j => !j.Terminal || j.stage == GalleryJob.Failed).ToList())
            {
                var avatar = FindAvatar(job);
                if (!avatar) continue;
                try { Follow(job, avatar); }
                catch (IOException ex) { Debug.LogWarning("[My Avatar] " + job.assetName + ": " + ex.Message + "."); }
            }
        }

        /// <summary>Whether the job's avatar is nowhere although its scene is open: nobody could answer the job, or end it.</summary>
        private static bool Gone(GalleryJob job) => !EditorApplication.isPlayingOrWillChangePlaymode && job.scenePath != null && !FindAvatar(job) &&
            (job.scenePath.Length == 0 || SceneManager.GetSceneByPath(job.scenePath).isLoaded);

        /// <summary>Ends a job whose avatar is gone; true when it did.</summary>
        internal static bool EndIfGone(GalleryJob job)
        {
            if (job.Terminal || !Gone(job)) return false;
            Fail(job, $"{job.avatarName} is no longer in its scene, or My Avatar is no longer on it (the scene was closed without saving it, or it was removed). Add {job.assetName} again.", report: false);
            return true;
        }

        /// <summary>Ends a job that waits for an answer nobody needs any more: the avatar has the item another way.</summary>
        internal static void Drop(GalleryJob job)
        {
            if (job != null && job.Waiting) Finish(job, GalleryJob.Cancelled, $"{job.assetName} is on {job.avatarName} already.");
        }

        /// <summary>
        /// Ends what is under way for the item on the avatar and has nothing left to do, as the item is there by hand since: never one
        /// that was to put a second copy beside it, nor an update whose older copy is still there.
        /// </summary>
        internal static void DropOthers(MyAvatar avatar, int assetId)
        {
            foreach (var job in GalleryJournal.All.Where(j => !j.Terminal && !j.cancelRequested && j.assetId == assetId && j.placed.Count == 0 && OnServer(j, Context()) &&
                         FindAvatar(j) == avatar && Otherwise(j, avatar) != null).ToList())
            {
                if (job.Waiting) Drop(job); else Cancel(job);
            }
        }

        /// <summary>
        /// The version of the job's item that is on the avatar another way: another installation's, or "" put there by hand from the
        /// same prefabs (its package imported, its prefab dragged in; not when it was before the job started). Null when it is not, and
        /// for an update while the copy it is to replace is still there.
        /// </summary>
        internal static string Otherwise(GalleryJob job, MyAvatar avatar)
        {
            if (!avatar || job.assetId <= 0 || !string.IsNullOrEmpty(job.updateOf) && Of(avatar, job.updateOf).Count > 0) return null;
            var receipt = Installed(avatar).Select(i => i.receipt).FirstOrDefault(r => r.assetId == job.assetId && r.installId != job.id && r.installId != job.updateOf);
            if (receipt != null) return receipt.version ?? "";
            return !job.beside && ByHand(avatar, job.manifest?.Setup(job.setupKey)) ? "" : null;
        }

        /// <summary>Whether all prefabs of <paramref name="setup"/> are on the avatar without an installation having placed them.</summary>
        internal static bool ByHand(MyAvatar avatar, GallerySetup setup)
        {
            var prefabs = (setup?.prefabs ?? new List<GallerySetupPrefab>()).Select(p => p.guid).Where(g => !string.IsNullOrEmpty(g)).ToList();
            if (prefabs.Count == 0) return false;
            // (What an installation placed has its receipt.)
            bool Placed(GameObject o) => o.GetComponentInParent<Toolkit.VRChat.OrbitersAttachment>(true) is var a && a && a.gallery != null && a.gallery.Installed;
            var there = new HashSet<string>(avatar.GetComponentsInChildren<Transform>(true).Select(t => t.gameObject).Where(o => PrefabUtility.IsAnyPrefabInstanceRoot(o) && !Placed(o))
                .Select(o => AssetDatabase.AssetPathToGUID(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(o))), StringComparer.OrdinalIgnoreCase);
            foreach (var attachment in Toolkit.Editor.VRChat.Attachments.AttachmentInstaller.Installed(avatar.transform))
                if (attachment && (attachment.gallery == null || !attachment.gallery.Installed) && !string.IsNullOrEmpty(attachment.source)) there.Add(attachment.source);
            return prefabs.All(there.Contains);
        }

        /// <summary>
        /// Ends an installation that goes on after a wait (answered, signed in, its scene opened again) when the avatar got the item
        /// another way meanwhile, perhaps days ago: never a second copy of it. An update too, once the older copy is gone. True when it did.
        /// </summary>
        private static bool EndIfOnAlready(GalleryJob job)
        {
            if (job.Terminal || job.placed.Count > 0 || Otherwise(job, FindAvatar(job)) == null) return false;
            Finish(job, GalleryJob.Cancelled, $"{job.assetName} is on {job.avatarName} already.");
            return true;
        }

        /// <summary>Whether the job belongs to the server of <paramref name="context"/> (asset ids are their server's).</summary>
        internal static bool OnServer(GalleryJob job, string context) => Parts(job.context).server == Parts(context).server;

        /// <summary>Starts installing a package of a gallery asset on the avatar (or updating an installation).</summary>
        internal static GalleryJob Start(MyAvatar avatar, GalleryAsset asset, GalleryRelease release, GalleryVariant variant, string setupKey, string updateOf = null)
        {
            var setup = variant.manifest?.Setup(setupKey);
            // Under way on this avatar already (Orbiters - N4N0 asked for it and the person pressed Add as well): one
            // installation, one question. One of another version or setup makes room for this one, as one being cancelled does;
            // only when it is on the avatar already and about to end is it let end.
            string request = null;
            var running = GalleryJournal.All.FirstOrDefault(j => !j.Terminal && !j.cancelRequested && asset.id > 0 && j.assetId == asset.id && OnServer(j, Context()) && FindAvatar(j) == avatar);
            if (running != null)
            {
                bool same = running.releaseId == release.id && running.variantId == variant.id && running.setupKey == setup?.key && running.updateOf == updateOf;
                if (same || running.placed.Count > 0) { _ = RunAsync(running); return running; }
                // The request is for this version or a newer one.
                if (GalleryUI.CompareVersions(release.version, running.version) >= 0) { request = running.request; running.request = null; }
                Cancel(running);
            }
            var job = new GalleryJob
            {
                id = Guid.NewGuid().ToString("N"), avatar = AvatarId(avatar), instance = avatar.GetInstanceID(), avatarName = avatar.name,
                scenePath = avatar.gameObject.scene.path, session = Session, request = request,
                assetId = asset.id, releaseId = release.id, variantId = variant.id, assetName = asset.name, version = release.version,
                creatorId = asset.creator?.id ?? 0, creatorName = asset.creator?.username, creatorTrusted = asset.creator?.trusted == true,
                thumbnail = asset.thumbnail, sha256 = variant.sha256, sizeBytes = variant.sizeBytes, parameterBits = variant.parameterBits,
                platforms = variant.platforms ?? new List<string>(), dependencies = variant.dependencies ?? new List<GalleryDependency>(),
                manifest = variant.manifest ?? new GalleryManifest(), setupKey = setup?.key, setupLabel = setup?.label, updateOf = updateOf,
                createdAt = DateTime.UtcNow.Ticks, status = "Starting…", context = Context(),
            };
            job.beside = updateOf == null && ByHand(avatar, setup);
            // A new install of the same asset replaces an old failed or cancelled one on this avatar.
            foreach (var old in GalleryJournal.All.Where(j => j.avatar == job.avatar && j.assetId == asset.id && j.Terminal).ToList()) GalleryJournal.Remove(old);
            GalleryJournal.Save(job);
            _ = RunAfter(GalleryJournal.All.Where(j => j != job && !j.Terminal && j.assetId == asset.id && Running.Contains(j.id) && FindAvatar(j) == avatar).ToList(), job);
            return job;
        }

        // Once those it takes the place of have ended: two never work on the same item at once.
        private static async Task RunAfter(List<GalleryJob> ending, GalleryJob job)
        {
            while (ending.Any(j => j.cancelRequested && Running.Contains(j.id))) await Task.Delay(50);
            await RunAsync(job);
        }

        /// <summary>
        /// Installs the newest version of <paramref name="asset"/> in place of <paramref name="installed"/>, with its setup.
        /// Null when the gallery offers no package of it for this avatar any more.
        /// </summary>
        internal static GalleryJob Update(MyAvatar avatar, GalleryAsset asset, Toolkit.VRChat.OrbitersAttachment.GalleryReceipt installed)
        {
            if (asset?.fit == null || !asset.fit.Compatible) return null;
            var variant = asset.fit.variants.FirstOrDefault(v => v.manifest?.setups?.Any(s => s.key == installed.setup) == true) ?? asset.fit.variants[0];
            return Start(avatar, asset, asset.fit.release, variant, installed.setup, installed.installId);
        }

        /// <summary>
        /// A creator's test of a package before publishing it: the same steps as a gallery installation from the built
        /// package (no download), so what buyers get is what the creator saw working on this avatar.
        /// </summary>
        internal static GalleryJob StartLocal(MyAvatar avatar, string name, string packagePath, string sha256, GalleryManifest manifest, string setupKey,
            List<GalleryDependency> dependencies, int parameterBits)
        {
            var setup = manifest?.Setup(setupKey);
            var job = new GalleryJob
            {
                id = Guid.NewGuid().ToString("N"), avatar = AvatarId(avatar), instance = avatar.GetInstanceID(), avatarName = avatar.name,
                scenePath = avatar.gameObject.scene.path, session = Session, assetName = name + " (test)", version = "test", sha256 = sha256,
                creatorId = ContentTrust.SignedInUserId(), creatorTrusted = true, packagePath = packagePath, parameterBits = parameterBits,
                platforms = new List<string> { AvatarPlatform.Current }, dependencies = dependencies ?? new List<GalleryDependency>(),
                manifest = manifest ?? new GalleryManifest(), setupKey = setup?.key, setupLabel = setup?.label,
                stage = GalleryJob.Validate, createdAt = DateTime.UtcNow.Ticks, status = "Checking the package…", progress = 0.4f, context = Context(),
            };
            GalleryJournal.Save(job);
            _ = RunAsync(job);
            return job;
        }

        /// <summary>The user's answer to the job's question: continue, or cancel the installation.</summary>
        internal static void Answer(GalleryJob job, bool accept)
        {
            if (job == null || !job.Waiting) return;
            if (!accept) { Finish(job, GalleryJob.Cancelled, CancelledText(job)); return; }
            if (EndIfOnAlready(job)) return;
            if (job.waiting == PackagesQuestion) { ApprovePackages(job); return; }
            // Answered by signing in (SignedInNow), never by a click alone.
            if (job.waiting == SignInQuestion) { if (SignedIn()) Continue(job); return; }
            var (question, summary, lines, status) = (job.waiting, job.questionSummary, job.questionLines, job.status);
            // A yes to replacing files is for those it named, as they were then: never for all.
            var (asked, agreed) = (job.asked, job.agreed);
            if (question == "conflicts")
            {
                job.agreed = agreed.Where(f => !asked.Any(a => string.Equals(a.guid, f.guid, StringComparison.OrdinalIgnoreCase))).Concat(asked).ToList();
                job.asked = new List<GalleryFile>();
            }
            else job.accepted.Add(question);
            job.waiting = null; job.questionLines = new List<string>(); job.questionSummary = null;
            // Not the question's words any more: the card and Orbiters - N4N0 show what it does now.
            job.status = "Checking your project…";
            try { GalleryJournal.Save(job); }
            catch (IOException)
            {
                // Not written: it still asks, instead of a job that neither runs nor waits.
                job.accepted.Remove(question);
                (job.asked, job.agreed) = (asked, agreed);
                job.waiting = question; job.questionSummary = summary; job.questionLines = lines; job.status = status;
                GalleryJournal.Notify(job);
                throw;
            }
            _ = RunAsync(job);
        }

        internal static void Cancel(GalleryJob job)
        {
            if (job == null || job.Terminal) return;
            if (job.Waiting) { Answer(job, false); return; }
            job.cancelRequested = true;
            job.status = job.importing ? "Stopping once Unity finishes this import (Unity's importer cannot be interrupted)…" : "Cancelling…";
            GalleryJournal.Save(job);
            if (Cancellations.TryGetValue(job.id, out var source) && !job.importing) source.Cancel();
        }

        /// <summary>Forgets a finished job (its card goes back to Add, Update or Installed).</summary>
        internal static void Dismiss(GalleryJob job)
        {
            if (job == null || !job.Terminal) return;
            DeleteStaged(job);
            GalleryJournal.Remove(job);
        }

        /// <summary>
        /// Retries a failed job from the step it stopped at; nothing done before is done twice. Until the import finished,
        /// it starts over from the package (kept when its checksum still matches; a creator's test from its built file).
        /// </summary>
        internal static void Retry(GalleryJob job)
        {
            if (job == null || job.stage != GalleryJob.Failed) return;
            if (StartsOver(job)) { Dismiss(job); return; }
            // Asked again under another account: from here on it is that account's, which downloads the item itself.
            if (OtherAccount(job))
            {
                DeleteStaged(job);
                job.packagePath = null; job.context = Context(); job.accepted.Clear(); job.agreed.Clear();
            }
            // Once imported it goes on from Attach, which places only what is missing from the avatar.
            job.stage = job.placed.Count > 0 || job.imported ? GalleryJob.Attach : job.assetId > 0 ? GalleryJob.Download : GalleryJob.Validate;
            job.error = null; job.cancelRequested = false; job.again = 0;
            GalleryJournal.Save(job);
            _ = RunAsync(job);
        }

        private static string CancelledText(GalleryJob job) => job.imported && job.placed.Count == 0
            ? "Cancelled. Its files were imported but nothing was added to the avatar: Cleanup can remove them."
            : job.packages?.changed.Count > 0 ? "Cancelled. Nothing was added to the avatar; the packages already changed stay (" + string.Join(", ", job.packages.changed) + ")."
            : "Cancelled. Nothing was added to the avatar.";

        internal static async Task RunAsync(GalleryJob job)
        {
            if (job == null || job.Terminal || job.Waiting || !Running.Add(job.id)) return;
            var source = new CancellationTokenSource();
            Cancellations[job.id] = source;
            // Holds its avatar from the moment it is found until the job ends or waits (AvatarWork, shared by installations).
            IDisposable hold = null;
            try
            {
                while (!job.Terminal && !job.Waiting)
                {
                    if (job.cancelRequested && !job.importing) { Finish(job, GalleryJob.Cancelled, CancelledText(job)); break; }
                    var avatar = FindAvatar(job);
                    if (avatar) hold ??= AvatarWork.TryEnter(avatar, AvatarWork.Kind.Gallery);
                    if (avatar) Follow(job, avatar);
                    else if (EndIfGone(job)) break;
                    if (!avatar)
                    {
                        // The avatar's scene is closed: the job waits for it instead of failing.
                        job.status = "Waiting for " + job.avatarName + " (open " + (string.IsNullOrEmpty(job.scenePath) ? "its scene" : Path.GetFileNameWithoutExtension(job.scenePath)) + ")";
                        GalleryJournal.Save(job);
                        break;
                    }
                    while (EditorApplication.isCompiling || EditorApplication.isUpdating) await Task.Delay(150, source.Token);
                    if (BeforeImport(job.stage) && !SameAccount(job)) break;
                    await Step(job, avatar, source.Token);
                }
            }
            catch (OperationCanceledException) { if (!job.Terminal) Finish(job, GalleryJob.Cancelled, CancelledText(job)); }
            catch (Exception ex)
            {
                Debug.LogWarning("[My Avatar] A Gallery installation stopped (the Gallery shows which): " + ex);
                if (!job.Terminal) Fail(job, ex.Message);
            }
            finally
            {
                hold?.Dispose();
                Running.Remove(job.id);
                Cancellations.Remove(job.id);
                source.Dispose();
                AccessoryService.NotifyChanged(FindAvatar(job));
            }
        }

        // ---- The account and server a job belongs to ----

        /// <summary>What a job waits for while nobody is signed in: it goes on by itself once someone is.</summary>
        internal const string SignInQuestion = "signin";

        private static (string server, string account) Parts(string context)
        {
            // Kept by a version that did not record it: nobody's, on the server in use.
            if (string.IsNullOrEmpty(context)) return (Parts(Context()).server, Nobody);
            int bar = context.LastIndexOf('|');
            return bar < 0 ? (context, Nobody) : (context.Substring(0, bar), context.Substring(bar + 1));
        }

        private const string Nobody = "0";

        /// <summary>
        /// Until its files are imported a job talks to the server it was started with, as that account: never another by
        /// itself. One started while nobody was signed in becomes the account's that signs in on that server. False when it
        /// stopped or waits, saying what differs.
        /// </summary>
        private static bool SameAccount(GalleryJob job)
        {
            string now = Context();
            if (job.context == now) return true;
            var (server, account) = Parts(job.context);
            var (serverNow, accountNow) = Parts(now);
            if (server != serverNow)
            {
                Fail(job, "It was started on " + ServerName(server) + ", and My Avatar uses " + ServerName(serverNow) + " now. Add it again from the gallery.", report: false);
                return false;
            }
            if (account == Nobody)
            {
                job.context = now;
                GalleryJournal.Save(job);
                return true;
            }
            if (accountNow == Nobody) { AskSignIn(job); return false; }
            Fail(job, "It was started with another Orbiters account. Retry goes on with the account signed in now.", report: false);
            return false;
        }

        private static string ServerName(string server) =>
            Uri.TryCreate(server, UriKind.Absolute, out var uri) && OrbitersEnvironment.IsLoopback(uri.Host) ? "the Development server" : "Orbiters";

        private static bool NothingImported(GalleryJob job) => !job.imported && job.placed.Count == 0;

        /// <summary>Whether a failed job belongs to a server no longer in use: its card goes back to Add instead of trying again.</summary>
        internal static bool StartsOver(GalleryJob job) =>
            job != null && job.stage == GalleryJob.Failed && NothingImported(job) && Parts(job.context).server != Parts(Context()).server;

        private static bool OtherAccount(GalleryJob job)
        {
            string account = Parts(job.context).account, now = Parts(Context()).account;
            return NothingImported(job) && account != Nobody && now != Nobody && account != now;
        }

        private static void AskSignIn(GalleryJob job) => Ask(job, SignInQuestion, "Sign in to Orbiters to " + (job.updateOf != null ? "update " : "add ") + job.assetName + ".", null);

        private static void Continue(GalleryJob job)
        {
            if (EndIfOnAlready(job)) return;
            job.waiting = null; job.questionLines.Clear(); job.questionSummary = null;
            job.status = "Signed in. Going on…";
            GalleryJournal.Save(job);
            _ = RunAsync(job);
        }

        /// <summary>Someone signed in (or another project on this computer did): what waited for it goes on.</summary>
        internal static void SignedInNow()
        {
            if (!SignedIn()) return;
            foreach (var job in GalleryJournal.All.Where(j => !j.Terminal && j.waiting == SignInQuestion).ToList()) Continue(job);
        }

        private static bool BeforeImport(string stage) => stage == GalleryJob.Queued || stage == GalleryJob.Download || stage == GalleryJob.Validate ||
            stage == GalleryJob.Dependencies || stage == GalleryJob.Preview || stage == GalleryJob.Import;

        private static Task Step(GalleryJob job, MyAvatar avatar, CancellationToken cancellation)
        {
            switch (job.stage)
            {
                case GalleryJob.Queued: return Check(job, avatar);
                case GalleryJob.Download: return DownloadPackage(job, cancellation);
                case GalleryJob.Validate: return Validate(job, cancellation);
                case GalleryJob.Dependencies: return ResolveDependencies(job, cancellation);
                case GalleryJob.Preview: return PreviewImport(job, cancellation);
                case GalleryJob.Import: return ImportPackage(job, cancellation);
                case GalleryJob.Attach: Attach(job, avatar); return Task.CompletedTask;
                case GalleryJob.Verify: Verify(job, avatar); return Task.CompletedTask;
                default: Fail(job, "Unknown installation step " + job.stage + "."); return Task.CompletedTask;
            }
        }

        private static void Move(GalleryJob job, string stage, string status, float progress)
        {
            job.stage = stage; job.status = status; job.progress = progress;
            GalleryJournal.Save(job);
        }

        private static void Ask(GalleryJob job, string question, string summary, IEnumerable<string> lines)
        {
            job.waiting = question; job.questionSummary = summary;
            job.questionLines = lines?.Take(400).ToList() ?? new List<string>();
            job.status = summary;
            GalleryJournal.Save(job);
        }

        /// <param name="report">False for what is no fault (the account or server changed): the card says it, diagnostics do not.</param>
        internal static void Fail(GalleryJob job, string error, bool report = true)
        {
            job.failureStep = job.stage;
            job.error = error;
            // Shown on the item's card, not logged; diagnostics get it without the names it holds (the item's, the avatar's,
            // the creator's, the setup's and the objects placed).
            if (report) MyAvatarIssueReporter.Reporter.Shown("Gallery " + (job.updateOf != null ? "update" : "install") + " failed at " + job.stage + ": " +
                OrbitersIssueReporter.WithoutNames(error, Names(job)));
            Finish(job, GalleryJob.Failed, error);
        }

        private static void Finish(GalleryJob job, string stage, string status)
        {
            RecordEnd(job, stage);
            job.stage = stage; job.status = status; job.waiting = null; job.importing = false; job.installingDependencies = false;
            job.packages = null;
            if (stage != GalleryJob.Failed) DeleteStaged(job);
            DeleteCopy(job);
            // A journal that cannot be written stops the job here; the card still shows how it ended until Unity reloads.
            try { GalleryJournal.Save(job); }
            catch (IOException ex)
            {
                Debug.LogWarning("[My Avatar] " + job.assetName + ": " + ex.Message + ".");
                GalleryJournal.Notify(job);
            }
        }

        // The names a job's texts may hold: the item's, its version's and setup's, the avatar's, the creator's, and the
        // objects and files it placed or imported.
        internal static string[] Names(GalleryJob job)
        {
            var names = new List<string> { job.assetName, job.avatarName, job.creatorName, job.setupLabel, job.setupKey };
            foreach (string placed in job.placed ?? new List<string>())
            {
                if (string.IsNullOrEmpty(placed)) continue;
                names.Add(placed);
                names.Add(Path.GetFileNameWithoutExtension(placed.Replace('\\', '/').Split('/').Last()));
            }
            foreach (var setup in job.manifest?.setups ?? new List<GallerySetup>())
            {
                names.Add(setup?.label);
                foreach (var prefab in setup?.prefabs ?? new List<GallerySetupPrefab>())
                    if (prefab != null) { names.Add(prefab.name); if (!string.IsNullOrEmpty(prefab.path)) names.Add(Path.GetFileNameWithoutExtension(prefab.path)); }
            }
            foreach (string file in new[] { job.packagePath, job.importPath })
                if (!string.IsNullOrEmpty(file)) names.Add(Path.GetFileNameWithoutExtension(file));
            return names.ToArray();
        }

        // An install or update ended: My Avatar's diagnostics get a note of how, with the item's and release's ids, counts and
        // the time it took; never the item's, avatar's or files' names.
        private static void RecordEnd(GalleryJob job, string stage)
        {
            string what = (job.updateOf != null ? "update" : "install") + (job.assetId == 0 ? " (creator's local test)" : "");
            string how = stage == GalleryJob.Complete ? "done" : (stage == GalleryJob.Failed ? "failed" : "cancelled") + " at " + job.stage;
            double seconds = job.createdAt > 0 ? TimeSpan.FromTicks(Math.Max(0, DateTime.UtcNow.Ticks - job.createdAt)).TotalSeconds : 0;
            MyAvatarIssueReporter.Reporter.Event(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "Gallery {0} {1}: item {2}, release {3}, {4} placed, {5} files imported, {6} dependencies, {7:0.0} MB; {8:0.0} s",
                what, how, job.assetId, job.releaseId, job.placed?.Count ?? 0, job.importGuids?.Count ?? 0, job.dependencies?.Count ?? 0,
                job.sizeBytes / (1024d * 1024d), seconds));
        }

        // ---- Checks before anything is downloaded ----

        private static Task Check(GalleryJob job, MyAvatar avatar)
        {
            string platform = AvatarPlatform.Current;
            if (job.platforms.Count > 0 && !job.platforms.Contains(platform))
            {
                Fail(job, $"This package is for {string.Join(" and ", job.platforms.Select(AvatarPlatform.Label))}; the project builds for {AvatarPlatform.Label(platform)}.");
                return Task.CompletedTask;
            }
            var budget = AvatarParameterBudget.Estimate(avatar.gameObject);
            if (job.parameterBits > 0 && job.parameterBits > budget.Free && !job.accepted.Contains("budget"))
            {
                Ask(job, "budget", $"{job.assetName} needs {job.parameterBits} bits of parameter memory; this avatar has {budget.Free} of 256 left.",
                    new[] { budget.VrcFuryPresent ? budget.CompressionStatus : "Without VRCFury, the avatar cannot compress its parameters at build time.",
                        "VRChat refuses to upload an avatar whose synced parameters exceed 256 bits." });
                return Task.CompletedTask;
            }
            Move(job, GalleryJob.Download, "Downloading…", 0.02f);
            return Task.CompletedTask;
        }

        // ---- Download, staged outside Assets ----

        private static async Task DownloadPackage(GalleryJob job, CancellationToken cancellation)
        {
            Directory.CreateDirectory(GalleryApi.StagingFolder);
            string path = Path.Combine(GalleryApi.StagingFolder, job.id + ".unitypackage");
            if (File.Exists(path) && !string.IsNullOrEmpty(job.sha256) &&
                string.Equals(await Task.Run(() => UnityPackageFiles.FileHash(path), cancellation), job.sha256, StringComparison.OrdinalIgnoreCase))
            {
                job.packagePath = path;
                Move(job, GalleryJob.Validate, "Checking the package…", 0.4f);
                return;
            }
            // Every download is an account's: asked here instead of failing on the server's "Authentication required".
            if (!SignedIn()) { AskSignIn(job); return; }
            double lastSave = 0;
            var result = await Download(job, path, (bytes, total) =>
            {
                long size = total > 0 ? total : job.sizeBytes;
                job.progress = 0.02f + 0.36f * (size > 0 ? Mathf.Clamp01(bytes / (float)size) : 0f);
                job.status = "Downloading " + Toolkit.Editor.Net.OrbitersTransfer.Describe(bytes, size);
                if (EditorApplication.timeSinceStartup - lastSave > 0.1) { lastSave = EditorApplication.timeSinceStartup; GalleryJournal.Notify(job); }
            }, cancellation);
            if (result.Cancelled) throw new OperationCanceledException();
            // The saved sign-in ended (signed out on the website, expired): the same question.
            if (!result.Success && result.StatusCode == 401) { AskSignIn(job); return; }
            if (!result.Success) { Fail(job, result.Error); return; }
            // The download repeats whether the creator is trusted now: the card's answer may be older.
            string trusted = result.Header("X-Orbiters-Creator-Trusted");
            if (!string.IsNullOrEmpty(trusted)) { job.creatorTrusted = trusted == "true"; TrustRead[job.id] = DateTime.UtcNow; }
            job.packagePath = path;
            Move(job, GalleryJob.Validate, "Checking the package…", 0.4f);
        }

        // ---- Validation: structure, paths, the declared prefabs, code ----

        private static async Task Validate(GalleryJob job, CancellationToken cancellation)
        {
            if (string.IsNullOrEmpty(job.packagePath) || !File.Exists(job.packagePath)) { Move(job, GalleryJob.Download, "Downloading again…", 0.02f); return; }
            UnityPackageIndex index;
            try { index = await Task.Run(() => UnityPackageIndex.Read(job.packagePath), cancellation); }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is EndOfStreamException)
            { Fail(job, "The package is not a readable Unity package: " + ex.Message); return; }
            if (index.UnsafePaths.Count > 0) { Fail(job, "The package would write files outside Assets and Packages: nothing was imported."); return; }
            var guids = new HashSet<string>(index.Entries.Select(e => e.Guid), StringComparer.OrdinalIgnoreCase);
            var setup = job.manifest.Setup(job.setupKey);
            if (setup == null || setup.prefabs.Count == 0 || setup.prefabs.Any(p => !guids.Contains(p.guid)))
            { Fail(job, "The package does not hold the prefabs its creator declared. Ask the creator to publish it again."); return; }
            var code = ContentTrust.PackageCode(index, AssetDatabase.GUIDToAssetPath);
            // Code installs without asking only while Orbiters trusts its creator: a package kept from before (a resumed
            // job, a reload) asks again, and an answer that can't be had counts as not trusted.
            if (code.Count > 0 && job.creatorTrusted && job.assetId > 0 && (!TrustRead.TryGetValue(job.id, out var read) || DateTime.UtcNow - read > TrustLife))
            {
                job.creatorTrusted = await CreatorTrustedNow(job, cancellation) == true;
                TrustRead[job.id] = DateTime.UtcNow;
                GalleryJournal.Save(job);
            }
            bool trusted = ContentTrust.IsTrusted(job.creatorTrusted, job.creatorId, ContentTrust.SignedInUserId());
            if (code.Count > 0 && !trusted && !job.accepted.Contains("code"))
            {
                Ask(job, "code", $"{job.assetName} contains code from {(string.IsNullOrEmpty(job.creatorName) ? "its creator" : job.creatorName)}. " + ContentTrust.UntrustedCodeMessage, code);
                return;
            }
            Move(job, GalleryJob.Dependencies, "Checking what it needs…", 0.45f);
        }

        // ---- Dependencies: one plan, shown in its dialog before any package changes ----

        internal const string PackagesQuestion = "packages";

#if MYAVATAR_VPM
        /// <summary>
        /// Replaced in tests: the complete plan for the job's dependencies, for the user to approve. It may change the VRChat
        /// SDK and the tools that only work with the installed SDK (removing one only when nothing else works).
        /// </summary>
        internal static Func<GalleryJob, CancellationToken, Task<VpmDependencyPlan>> PlanPackages = async (job, cancellation) =>
        {
            var catalog = await KnownDependencies(cancellation);
            var needs = job.dependencies.Select(d => new VpmDependencyPlan.Requirement(d.id, d.range, job.assetName)).ToList();
            var plan = await VpmApprovalPlanner.PlanAsync(needs, GalleryPackages.Candidates(catalog), cancellation);
            if (plan.Blocker?.Id?.StartsWith("orbiters.", StringComparison.OrdinalIgnoreCase) != true) return plan;
            // A gallery release can arrive between catalog checks. Ask the same server to refresh
            // its approved source once, preserving supported ranges and repository approval.
            var fresh = await RefreshDependencies(cancellation);
            return await VpmApprovalPlanner.PlanAsync(needs, GalleryPackages.Candidates(fresh), cancellation);
        };
        /// <summary>Replaced in tests: applies an approved plan (without reloading), reporting each step.</summary>
        internal static Func<VpmDependencyPlan, Action<VpmApplyProgress>, Task<VpmDependencyInstallResult>> ApplyPackages =
            (plan, progress) => VpmPlanInstaller.ApplyAsync(plan, progress, reload: false);
        /// <summary>Replaced in tests: Unity takes in the changed packages and reloads its scripts.</summary>
        internal static Action ReloadPackages = VpmPlanInstaller.Reload;
#endif

        /// <summary>
        /// The user's answer in the package dialog: approve (Review), Retry (Failed) or Check again (Blocked). The plan is
        /// read again first; an approval holds for the changes it showed, anything else is shown for approval again.
        /// </summary>
        internal static void ApprovePackages(GalleryJob job)
        {
            if (job?.packages == null || job.waiting != PackagesQuestion || EndIfOnAlready(job)) return;
            var plan = job.packages;
            // Shown at once, before the plan is read again.
            if (plan.state == GalleryPackagePlan.Blocked) job.status = "Checking the packages again…";
            else
            {
                if (!job.accepted.Contains(PackagesQuestion)) job.accepted.Add(PackagesQuestion);
                plan.state = GalleryPackagePlan.Applying; plan.error = null; plan.step = plan.steps = 0;
                plan.progressText = "Checking the packages again…"; plan.progress = 0.02f;
                job.status = "Updating packages…";
            }
            job.waiting = null; job.questionLines.Clear(); job.questionSummary = null;
            GalleryJournal.Save(job);
            _ = RunAsync(job);
        }

        private static async Task ResolveDependencies(GalleryJob job, CancellationToken cancellation)
        {
            if (job.dependencies.Count == 0) { job.packages = null; Move(job, GalleryJob.Preview, "Checking your project…", 0.5f); return; }
#if MYAVATAR_VPM
            if (job.packages == null) { job.status = "Checking what it needs…"; GalleryJournal.Notify(job); }
            var plan = await PlanPackages(job, cancellation);
            if (job.installingDependencies)
            {
                // Back after the packages changed (and Unity reloaded): what the plan showed must be there now.
                job.installingDependencies = false;
                if (!plan.NothingToDo)
                {
                    PackagesFailed(job, "These are still not as the plan showed: " + string.Join(", ", plan.Steps.Where(s => s.Action != VpmStepAction.Keep).Select(VpmDependencyPlan.Describe)) +
                                        ". The VRChat Creator Companion's resolver may have chosen other versions: check the Console, then Retry.", plan);
                    return;
                }
            }
            if (plan.NothingToDo) { job.packages = null; job.accepted.Remove(PackagesQuestion); Move(job, GalleryJob.Preview, "Checking your project…", 0.5f); return; }
            bool approved = job.accepted.Contains(PackagesQuestion) && GalleryPackages.Covered(plan, job.packages);
            if (!approved)
            {
                job.accepted.Remove(PackagesQuestion);
                var changed = job.packages?.changed;
                job.packages = GalleryPackages.From(plan, job.assetName);
                if (changed != null) job.packages.changed.AddRange(changed);
                Ask(job, PackagesQuestion, job.packages.Summary(job.assetName), job.packages.Lines());
                return;
            }
            var model = job.packages;
            model.state = GalleryPackagePlan.Applying;
            model.error = null;
            job.installingDependencies = true;
            job.status = "Updating packages…";
            GalleryJournal.Save(job);
            var result = await ApplyPackages(plan, p =>
            {
                model.step = p.Step; model.steps = p.Count; model.progressText = p.Text; model.progress = p.Fraction;
                job.status = p.Text; job.progress = 0.45f + 0.05f * p.Fraction;
                GalleryJournal.Notify(job);
            });
            if (!result.Success)
            {
                job.installingDependencies = false;
                foreach (string id in result.InstalledPackageIds)
                {
                    var step = plan.Steps.FirstOrDefault(s => s.Id == id);
                    string done = (step?.DisplayName ?? id) + " " + step?.To;
                    if (!model.changed.Contains(done)) model.changed.Add(done);
                }
                PackagesFailed(job, result.ErrorMessage ?? "The packages could not be changed.", null);
                return;
            }
            // Saved before Unity reloads its scripts: the job resumes from the journal and checks the plan again (without a
            // reload it goes on here the same way).
            model.state = GalleryPackagePlan.Reloading;
            model.progressText = null; model.progress = 1f;
            job.status = "Unity is taking in the new packages…";
            GalleryJournal.Save(job);
            ReloadPackages();
#else
            await Task.Yield();
            var missing = job.dependencies.Where(d => !AssetDatabase.IsValidFolder("Packages/" + d.id)).ToList();
            if (missing.Count > 0) { Fail(job, "Add " + string.Join(", ", missing.Select(d => d.displayName ?? d.id)) + " to this project with the VRChat Creator Companion first."); return; }
            Move(job, GalleryJob.Preview, "Checking your project…", 0.5f);
#endif
        }

#if MYAVATAR_VPM
        // A failure shows in the plan's dialog, with Retry.
        private static void PackagesFailed(GalleryJob job, string error, VpmDependencyPlan plan)
        {
            var model = job.packages ?? (plan != null ? GalleryPackages.From(plan, job.assetName) : new GalleryPackagePlan());
            model.state = GalleryPackagePlan.Failed;
            model.error = error;
            model.progressText = null;
            job.packages = model;
            Ask(job, PackagesQuestion, model.Summary(job.assetName), model.Lines());
        }
#endif

        internal static void DeleteStaged(GalleryJob job)
        {
            foreach (string path in new[] { job.packagePath, job.importPath })
            {
                if (string.IsNullOrEmpty(path)) continue;
                try
                {
                    string full = Path.GetFullPath(path), root = Path.GetFullPath(GalleryApi.StagingFolder);
                    if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full)) File.Delete(full);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// Deletes the downloads no job of the journal needs any more: a failed one keeps its package for a retry, and is
        /// forgotten after a day (<see cref="GalleryJournal.Load"/>). Any thread.
        /// </summary>
        internal static void SweepDownloads(string folder, ICollection<string> jobIds)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                foreach (string file in Directory.GetFiles(folder))
                {
                    string name = Path.GetFileName(file);
                    if (jobIds.Any(id => name.StartsWith(id, StringComparison.OrdinalIgnoreCase)) || File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddDays(-1)) continue;
                    try { File.Delete(file); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        // Once per editor session.
        private const string SweptKey = "Orbiters.MyAvatar.Gallery.DownloadsSwept";
        private static void SweepDownloadsOnce()
        {
            if (SessionState.GetBool(SweptKey, false)) return;
            SessionState.SetBool(SweptKey, true);
            string folder = GalleryApi.StagingFolder;
            var ids = GalleryJournal.All.Select(j => j.id).Where(id => !string.IsNullOrEmpty(id)).ToList();
            _ = Task.Run(() => SweepDownloads(folder, ids));
        }

        // ---- Resume after a reload or restart ----

        [InitializeOnLoadMethod]
        private static void ResumeAfterReload()
        {
            EditorApplication.delayCall += Resume;
            AuthenticationService.Changed += SignedInNow;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved += _ => FollowSaved();
            // A job waiting for its avatar's scene continues when the scene opens.
            UnityEditor.SceneManagement.EditorSceneManager.sceneOpened += (scene, mode) => EditorApplication.delayCall += Resume;
        }

        internal static void Resume()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) { EditorApplication.delayCall += Resume; return; }
            // Those that wait too: in this run of the editor their avatars are other objects.
            FollowSaved();
            foreach (var job in GalleryJournal.All.Where(j => !j.Terminal && !j.Waiting).ToList())
                if (Running.Contains(job.id) || !EndIfOnAlready(job)) _ = RunAsync(job);
            SignedInNow();
            SweepDownloadsOnce();
        }
    }
}
