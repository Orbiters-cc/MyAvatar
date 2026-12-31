using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Orbiters.MyAvatar.Editor.Gallery;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.Net;
using Orbiters.Toolkit.VRChat;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Orbiters.MyAvatar.Editor.Tests
{
    // Gallery installations end to end, from a package the test exports (the download is replaced by a copy): the declared
    // prefab is imported and attached, recorded on its attachment and in the ledger, never placed twice, removed with
    // its files left for Cleanup; code and replaced files wait for the user's answer. The journal and ledger files of
    // the project are kept aside while the tests run.
    public sealed class GalleryInstallerTests
    {
        private Scene scene;
        private string folder, temp;
        private readonly List<GameObject> owned = new List<GameObject>();
        private readonly Dictionary<string, byte[]> saved = new Dictionary<string, byte[]>();
        private Func<GalleryJob, string, OrbitersTransfer.Progress, System.Threading.CancellationToken, Task<OrbitersTransfer.Result>> download;
        private Func<System.Threading.CancellationToken, Task<KnownCatalog>> known;
        private Func<GalleryJob, System.Threading.CancellationToken, Task<bool?>> trustedNow;
        private Func<string> context;
        private Func<bool> signedIn;
        private static readonly string[] Stores = { "gallery-jobs.json", "gallery-ledger.json" };

        // A failed job keeps its download for a retry; once the journal forgot the job, nothing deleted it.
        [Test] public void DownloadsOfForgottenJobsAreDeletedTheOthersStay()
        {
            string folder = Path.Combine(Path.GetTempPath(), "MyAvatarDownloads-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string Make(string name, int daysOld)
                {
                    string path = Path.Combine(folder, name);
                    File.WriteAllText(path, "package"); File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-daysOld));
                    return path;
                }
                string forgotten = Make("aaa.unitypackage", 3), assets = Make("aaa-assets.unitypackage", 3), unfinished = Make("aaa-assets.unitypackage.tmp", 3), kept = Make("bbb.unitypackage", 3), copy = Make("bbb-assets.unitypackage", 3), recent = Make("ccc.unitypackage", 0);
                GalleryInstaller.SweepDownloads(folder, new[] { "bbb" });
                Assert.That(File.Exists(forgotten) || File.Exists(assets) || File.Exists(unfinished), Is.False);
                Assert.That(File.Exists(kept) && File.Exists(copy), Is.True, "its job may still be retried, or waits for an answer");
                Assert.That(File.Exists(recent), Is.True, "just downloaded");
            }
            finally { Directory.Delete(folder, true); }
        }

        [SetUp] public void SetUp()
        {
            scene = EditorSceneManager.NewPreviewScene();
            folder = "Assets/MyAvatarGalleryTest-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            temp = Path.Combine(Path.GetTempPath(), "MyAvatarGallery-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            foreach (string name in Stores)
            {
                string path = Path.Combine(LibraryStore.Folder, name);
                if (File.Exists(path)) { saved[name] = File.ReadAllBytes(path); File.Delete(path); }
            }
            GalleryJournal.ResetForTests();
            download = GalleryInstaller.Download;
            known = GalleryInstaller.KnownDependencies;
            trustedNow = GalleryInstaller.CreatorTrustedNow;
            GalleryInstaller.KnownDependencies = _ => Task.FromResult(new KnownCatalog());
            GalleryInstaller.RefreshDependencies = GalleryInstaller.KnownDependencies;
            GalleryInstaller.CreatorTrustedNow = (job, cancellation) => Task.FromResult<bool?>(true);
            context = GalleryInstaller.Context;
            signedIn = GalleryInstaller.SignedIn;
            Account(Ann);
        }

        // The account signed in, on which server; Nobody when signed out.
        private const string Ann = "11", Bob = "22", Nobody = "0", Production = "https://api.orbiters.cc/", Local = "http://127.0.0.1:4100/";
        private static void Account(string id, string server = Production)
        {
            GalleryInstaller.Context = () => server + "|" + id;
            GalleryInstaller.SignedIn = () => id != Nobody;
        }

        [TearDown] public void TearDown()
        {
            GalleryInstaller.Download = download;
            GalleryInstaller.KnownDependencies = known;
            GalleryInstaller.RefreshDependencies = GalleryApi.FreshDependenciesAsync;
            GalleryInstaller.CreatorTrustedNow = trustedNow;
            GalleryInstaller.Context = context;
            GalleryInstaller.SignedIn = signedIn;
            LibraryStore.Override = null;
            foreach (var go in owned) if (go) { Undo.ClearUndo(go); UnityEngine.Object.DestroyImmediate(go); }
            owned.Clear();
            EditorSceneManager.ClosePreviewScene(scene);
            if (folder.StartsWith("Assets/MyAvatarGalleryTest-", StringComparison.Ordinal) && AssetDatabase.IsValidFolder(folder)) AssetDatabase.DeleteAsset(folder);
            foreach (string name in Stores)
            {
                string path = Path.Combine(LibraryStore.Folder, name);
                if (saved.TryGetValue(name, out var bytes)) File.WriteAllBytes(path, bytes); else if (File.Exists(path)) File.Delete(path);
            }
            saved.Clear();
            GalleryJournal.ResetForTests();
            typeof(GalleryJournal).GetField("jobs", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).SetValue(null, null);
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }

        private MyAvatar Avatar()
        {
            var root = new GameObject("Avatar"); owned.Add(root);
            SceneManager.MoveGameObjectToScene(root, scene);
            return root.AddComponent<MyAvatar>();
        }

        // A prefab with a visible mesh, exported to a package, then removed from the project so the gallery imports it.
        private (string package, string guid, string path) Package(string name, bool keepInProject = false, string code = null)
        {
            var source = GameObject.CreatePrimitive(PrimitiveType.Cube);
            source.name = name;
            UnityEngine.Object.DestroyImmediate(source.GetComponent<Collider>());
            string path = folder + "/" + name + ".prefab";
            PrefabUtility.SaveAsPrefabAsset(source, path);
            UnityEngine.Object.DestroyImmediate(source);
            var paths = new List<string> { path };
            if (code != null)
            {
                // Code Unity does not compile in the editor (a WebGL plugin): a .cs file would start a compilation the
                // installer must wait for, which never ends while tests run.
                string script = folder + "/" + name + "Setup.jslib";
                File.WriteAllText(script, code);
                AssetDatabase.ImportAsset(script);
                paths.Add(script);
            }
            string guid = AssetDatabase.AssetPathToGUID(path);
            string package = Path.Combine(temp, name + ".unitypackage");
            TestPackages.Export(paths.ToArray(), package);
            if (!keepInProject) foreach (string file in paths) AssetDatabase.DeleteAsset(file);
            return (package, guid, path);
        }

        private GalleryAsset Asset(int id, string package, string guid, bool trusted = true)
        {
            string sha = UnityPackageFiles.FileHash(package);
            var variant = new GalleryVariant
            {
                id = id * 10, label = "Default", platforms = new List<string> { AvatarPlatform.Current }, sha256 = sha, sizeBytes = new FileInfo(package).Length,
                manifest = new GalleryManifest { defaultSetup = "default", setups = { new GallerySetup { key = "default", label = "Default", prefabs = { new GallerySetupPrefab { guid = guid, name = "Item" } } } } },
            };
            GalleryInstaller.Download = (job, path, progress, cancellation) => { File.Copy(package, path, true); return Task.FromResult(new OrbitersTransfer.Result { Success = true }); };
            return new GalleryAsset
            {
                id = id, name = "Gallery Item " + id, creator = new GalleryCreator { id = 99999, username = "Creator", trusted = trusted },
                access = new GalleryAccess { state = "free" }, fit = new GalleryFit { state = "compatible", release = new GalleryRelease { id = id, version = "1.0.0", scope = "public" }, variants = { variant } },
            };
        }

        private static IEnumerator Until(Func<bool> done, double seconds = 60)
        {
            double deadline = EditorApplication.timeSinceStartup + seconds;
            while (!done() && EditorApplication.timeSinceStartup < deadline) yield return null;
            Assert.That(done(), Is.True, "Timed out.");
        }

        private static GalleryJob Job(string id) => GalleryJournal.All.First(j => j.id == id);

        [UnityTest] public IEnumerator InstallsTheDeclaredPrefabOnceAndRemovesIt()
        {
            var avatar = Avatar();
            var (package, guid, path) = Package("Hat");
            Assert.That(AssetDatabase.GUIDToAssetPath(guid), Is.Empty.Or.Not.EqualTo(path).Or.EqualTo(path));
            var asset = Asset(9101, package, guid);
            // Its creator says it is not worn on the body: the attachment never gets a fit question.
            asset.fit.variants[0].manifest.setups[0].prefabs[0].attach = new GalleryAttach { refit = false };
            var job = GalleryInstaller.Start(avatar, asset, asset.fit.release, asset.fit.variants[0], null);
            yield return Until(() => Job(job.id).Terminal);
            Assert.That(Job(job.id).stage, Is.EqualTo(GalleryJob.Complete), Job(job.id).error);
            Assert.That(avatar.GetComponentInChildren<OrbitersAttachment>(true).neverRefit, Is.True, "Never refit, as its gallery setup says.");

            var installed = GalleryInstaller.Installed(avatar);
            Assert.That(installed.Count, Is.EqualTo(1));
            Assert.That(installed[0].receipt.assetId, Is.EqualTo(9101));
            Assert.That(installed[0].receipt.installId, Is.EqualTo(job.id));
            Assert.That(installed[0].receipt.version, Is.EqualTo("1.0.0"));
            var entry = GalleryLedger.Entries.Single(e => e.installId == job.id);
            Assert.That(entry.files.Any(f => f.guid == guid), Is.True, "The imported prefab is the gallery's file.");
            Assert.That(entry.preexisting, Is.Empty);
            Assert.That(File.Exists(Path.Combine(GalleryApi.StagingFolder, job.id + ".unitypackage")), Is.False, "The staged download is removed once installed.");

            // Running the attach step again (a retry after a reload) finds what it placed: no second copy.
            var again = Job(job.id);
            again.stage = GalleryJob.Attach;
            yield return Until(() => { _ = GalleryInstaller.RunAsync(again); return true; });
            yield return Until(() => Job(job.id).Terminal);
            Assert.That(avatar.GetComponentsInChildren<OrbitersAttachment>(true).Length, Is.EqualTo(1));

            GalleryInstaller.Remove(avatar, job.id);
            Assert.That(GalleryInstaller.Installed(avatar), Is.Empty);
            Assert.That(GalleryLedger.Entries.Single(e => e.installId == job.id).removedAt, Is.GreaterThan(0));
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid)), Is.Not.Null, "Removal keeps the project's files.");
        }

        // Added while signed out, an item asked nobody to sign in, failed, and could never be retried once someone had
        // (production reports, 2026-12): it asks, and goes on as the account that signs in.
        [UnityTest] public IEnumerator AddedWhileSignedOutItGoesOnOnceSignedIn()
        {
            var avatar = Avatar();
            var (package, guid, _) = Package("Cap");
            var asset = Asset(9110, package, guid);
            int downloads = 0;
            var real = GalleryInstaller.Download;
            GalleryInstaller.Download = (j, path, progress, cancellation) => { downloads++; return real(j, path, progress, cancellation); };
            Account(Nobody);
            var job = GalleryInstaller.Start(avatar, asset, asset.fit.release, asset.fit.variants[0], null);
            yield return Until(() => Job(job.id).Waiting || Job(job.id).Terminal);
            Assert.That(Job(job.id).waiting, Is.EqualTo(GalleryInstaller.SignInQuestion), Job(job.id).error);
            StringAssert.Contains("Sign in to Orbiters", Job(job.id).questionSummary);
            Assert.That(GallerySheets.ActionOf(Job(job.id)), Is.EqualTo("Sign in"));
            Assert.That(downloads, Is.Zero, "Nothing is asked of the server for nobody.");
            GalleryInstaller.SignedInNow();
            GalleryInstaller.Answer(Job(job.id), true);
            yield return null;
            Assert.That(Job(job.id).waiting, Is.EqualTo(GalleryInstaller.SignInQuestion), "Only signing in answers it.");

            Account(Ann);
            GalleryInstaller.SignedInNow();
            yield return Until(() => Job(job.id).Terminal);
            Assert.That(Job(job.id).stage, Is.EqualTo(GalleryJob.Complete), Job(job.id).error);
            Assert.That(Job(job.id).context, Is.EqualTo(Production + "|" + Ann), "It is the account's that signed in.");
            Assert.That(downloads, Is.EqualTo(1));
            Assert.That(GalleryInstaller.Installed(avatar).Count, Is.EqualTo(1));
        }

        // The jobs older versions left failed: started for nobody, retried by the account signed in since.
        [UnityTest] public IEnumerator AnInstallThatFailedWhileSignedOutIsRetriedAfterSigningIn()
        {
            var avatar = Avatar();
            var (package, guid, _) = Package("Beret");
            var asset = Asset(9111, package, guid);
            Account(Nobody);
            var job = GalleryInstaller.Start(avatar, asset, asset.fit.release, asset.fit.variants[0], null);
            yield return Until(() => Job(job.id).Waiting);
            Job(job.id).waiting = null;
            GalleryInstaller.Fail(Job(job.id), "Authentication required", report: false);
            Account(Ann);
            Assert.That(GallerySheets.ActionOf(Job(job.id)), Is.EqualTo("Retry"));
            GalleryInstaller.Retry(Job(job.id));
            yield return Until(() => Job(job.id).Terminal && Job(job.id).stage != GalleryJob.Failed || Job(job.id).stage == GalleryJob.Failed);
            Assert.That(Job(job.id).stage, Is.EqualTo(GalleryJob.Complete), Job(job.id).error);
        }

        // The sign-in ended meanwhile (signed out elsewhere, expired): the server's 401 is the same question.
        [UnityTest] public IEnumerator ASignInThatEndedIsAskedForAgain()
        {
            var avatar = Avatar();
            var (package, guid, _) = Package("Bonnet");
            var asset = Asset(9112, package, guid);
            var real = GalleryInstaller.Download;
            bool ended = true;
            GalleryInstaller.Download = (j, path, progress, cancellation) => ended
                ? Task.FromResult(new OrbitersTransfer.Result { StatusCode = 401, Error = "Authentication required" }) : real(j, path, progress, cancellation);
            var job = GalleryInstaller.Start(avatar, asset, asset.fit.release, asset.fit.variants[0], null);
            yield return Until(() => Job(job.id).Waiting || Job(job.id).Terminal);
            Assert.That(Job(job.id).waiting, Is.EqualTo(GalleryInstaller.SignInQuestion), Job(job.id).error);
            ended = false;
            GalleryInstaller.SignedInNow();
            yield return Until(() => Job(job.id).Terminal);
            Assert.That(Job(job.id).stage, Is.EqualTo(GalleryJob.Complete), Job(job.id).error);
        }

        [UnityTest] public IEnumerator AnotherAccountOrServerIsNamedAndRetryKnowsWhatToDo()
        {
            var avatar = Avatar();
            var (package, guid, _) = Package("Crown");
            var asset = Asset(9113, package, guid);
            var real = GalleryInstaller.Download;
            GalleryInstaller.Download = (j, path, progress, cancellation) => Task.FromResult(new OrbitersTransfer.Result { Error = "Offline" });
            var job = GalleryInstaller.Start(avatar, asset, asset.fit.release, asset.fit.variants[0], null);
            yield return Until(() => Job(job.id).Terminal);
            GalleryInstaller.Download = real;

            // Another account: never by itself, but it may be asked to go on as this one.
            Account(Bob);
            var kept = Job(job.id);
            kept.stage = GalleryJob.Download; kept.error = null;
            _ = GalleryInstaller.RunAsync(kept);
            yield return Until(() => Job(job.id).Terminal);
            StringAssert.Contains("another Orbiters account", Job(job.id).error);
            StringAssert.DoesNotContain("server", Job(job.id).error, "The server is the same.");

            // Another server: the item is another server's.
            Account(Bob, Local);
            Assert.That(GallerySheets.ActionOf(Job(job.id)), Is.EqualTo("Start over"));
            kept = Job(job.id);
            kept.stage = GalleryJob.Download; kept.error = null;
            _ = GalleryInstaller.RunAsync(kept);
            yield return Until(() => Job(job.id).Terminal);
            StringAssert.Contains("on Orbiters", Job(job.id).error);
            StringAssert.Contains("the Development server", Job(job.id).error);
            StringAssert.DoesNotContain("account", Job(job.id).error);

            Account(Bob);
            Assert.That(GallerySheets.ActionOf(Job(job.id)), Is.EqualTo("Retry"));
            GalleryInstaller.Retry(Job(job.id));
            yield return Until(() => Job(job.id).Terminal);
            Assert.That(Job(job.id).stage, Is.EqualTo(GalleryJob.Complete), Job(job.id).error);
            Assert.That(Job(job.id).context, Is.EqualTo(Production + "|" + Bob));
        }

        [UnityTest] public IEnumerator CodeFromAnUntrustedCreatorWaitsForTheUser()
        {
            var avatar = Avatar();
            var (package, guid, path) = Package("Gadget", code: "mergeInto(LibraryManager.library, {});");
            var asset = Asset(9102, package, guid, trusted: false);
            var job = GalleryInstaller.Start(avatar, asset, asset.fit.release, asset.fit.variants[0], null);
            yield return Until(() => Job(job.id).Waiting || Job(job.id).Terminal);
            Assert.That(Job(job.id).waiting, Is.EqualTo("code"));
            Assert.That(Job(job.id).questionLines.Any(l => l.EndsWith("GadgetSetup.jslib", StringComparison.Ordinal)), Is.True);
            GalleryInstaller.Answer(Job(job.id), false);
            Assert.That(Job(job.id).stage, Is.EqualTo(GalleryJob.Cancelled));
            Assert.That(File.Exists(path), Is.False, "Nothing was imported.");
            Assert.That(avatar.GetComponentsInChildren<OrbitersAttachment>(true), Is.Empty);
        }

        [UnityTest] public IEnumerator ReplacedProjectFilesAreListedBeforeImporting()
        {
            var avatar = Avatar();
            var (package, guid, path) = Package("Scarf", keepInProject: true);
            // The project's copy changes after the export: importing would overwrite it.
            var prefab = PrefabUtility.LoadPrefabContents(path);
            prefab.transform.localScale = Vector3.one * 2f;
            PrefabUtility.SaveAsPrefabAsset(prefab, path);
            PrefabUtility.UnloadPrefabContents(prefab);
            string before = UnityPackageFiles.FileHash(path);
            var asset = Asset(9103, package, guid);
            var job = GalleryInstaller.Start(avatar, asset, asset.fit.release, asset.fit.variants[0], null);
            yield return Until(() => Job(job.id).Waiting || Job(job.id).Terminal);
            Assert.That(Job(job.id).waiting, Is.EqualTo("conflicts"));
            Assert.That(Job(job.id).questionLines.Single(), Does.StartWith(path));
            GalleryInstaller.Answer(Job(job.id), false);
            Assert.That(UnityPackageFiles.FileHash(path), Is.EqualTo(before), "Cancel keeps the project's file.");
            Assert.That(avatar.GetComponentsInChildren<OrbitersAttachment>(true), Is.Empty);
        }

        [Test] public void HierarchyUpdateDistinguishesAQuestionFromWorkAndNeverDuplicatesIt()
        {
            int starts = 0, details = 0;
            var job = new GalleryJob { id = Guid.NewGuid().ToString("N"), assetName = "N4N0", version = "1.0.31", stage = GalleryJob.Dependencies };
            AvatarObjectUpdate State() => MyAvatarObjectTool.UpdateState(job.assetName, "1.0.28", job.version, job, () => starts++, () => details++);
            Assert.IsTrue(State().Running);
            int changes = 0;
            void Changed() => changes++;
            AvatarObjectTools.Changed += Changed;
            try
            {
                GalleryJournal.Save(job);
                changes = 0;
                job.waiting = GalleryInstaller.PackagesQuestion;
                job.packages = new GalleryPackagePlan { state = GalleryPackagePlan.Blocked, rows = {
                    new GalleryPackageRow { name = "Orbiters Toolkit", id = "orbiters.toolkit", kind = GalleryPackageRow.Blocked, why = "Needs >=0.5.22" } } };
                GalleryJournal.Save(job);
                Assert.That(changes, Is.GreaterThan(0), "the question is still in the dependencies stage");
                var blocked = State();
                Assert.IsTrue(blocked.Failed && blocked.Waiting && !blocked.Running);
                StringAssert.Contains("Toolkit", blocked.Reason);
                StringAssert.Contains("0.5.22", blocked.Status);
                blocked.Start();
                Assert.AreEqual(1, details);
                Assert.AreEqual(0, starts);
                job.packages.state = GalleryPackagePlan.Review;
                Assert.IsTrue(State().Waiting && !State().Failed && !State().Running);
                job.packages.state = GalleryPackagePlan.Failed;
                job.packages.error = "Timed out";
                Assert.AreEqual("Timed out", State().Status);
                GalleryInstaller.Answer(job, false);
                Assert.IsFalse(State().Waiting || State().Failed || State().Running);
                job.stage = GalleryJob.Failed; job.failureStep = GalleryJob.Download; job.error = "Offline";
                Assert.AreEqual("Download failed", State().Reason);
                Assert.AreEqual("Offline", State().Status);
                State().Start();
                Assert.AreEqual(1, starts);
            }
            finally { AvatarObjectTools.Changed -= Changed; }
        }

        [Test] public void RetryImportsAgainUntilTheImportFinished()
        {
            // Jobs of an avatar that is not open: Retry picks the step, the run then waits for the avatar.
            GalleryJob Failed(int assetId, bool imported, int placed = 0) => new GalleryJob
            {
                id = Guid.NewGuid().ToString("N"), avatar = "not-an-avatar", avatarName = "Avatar", assetId = assetId, stage = GalleryJob.Failed,
                importGuids = new List<string> { "0123456789abcdef0123456789abcdef" }, imported = imported, placed = Enumerable.Repeat("placed", placed).ToList(),
            };
            var previewed = Failed(9201, imported: false);
            GalleryInstaller.Retry(previewed);
            Assert.That(previewed.stage, Is.EqualTo(GalleryJob.Download), "Known files to import are not an import.");
            var test = Failed(0, imported: false);
            GalleryInstaller.Retry(test);
            Assert.That(test.stage, Is.EqualTo(GalleryJob.Validate), "A creator's test starts again from its built package.");
            var imported = Failed(9202, imported: true);
            GalleryInstaller.Retry(imported);
            Assert.That(imported.stage, Is.EqualTo(GalleryJob.Attach));
            // Placed before: Attach finds what is on the avatar and places only what is missing.
            var placed = Failed(9203, imported: true, placed: 1);
            GalleryInstaller.Retry(placed);
            Assert.That(placed.stage, Is.EqualTo(GalleryJob.Attach));
        }

        [Test] public void CardStatesFollowTheJobThenTheAvatarThenAccess()
        {
            var asset = new GalleryAsset { access = new GalleryAccess { state = "purchase" }, fit = new GalleryFit { state = "compatible", release = new GalleryRelease { version = "1.2.0" }, variants = { new GalleryVariant() } } };
            Assert.That(GalleryUI.StateOf(asset, null, null, out _), Is.EqualTo(GalleryUI.State.Buy));
            asset.access.state = "included";
            Assert.That(GalleryUI.StateOf(asset, null, null, out _), Is.EqualTo(GalleryUI.State.Add));
            var receipt = new OrbitersAttachment.GalleryReceipt { assetId = 1, version = "1.1.0" };
            Assert.That(GalleryUI.StateOf(asset, receipt, null, out string note), Is.EqualTo(GalleryUI.State.Update));
            Assert.That(note, Is.EqualTo("1.1.0 → 1.2.0"));
            receipt.version = "1.2.0";
            Assert.That(GalleryUI.StateOf(asset, receipt, null, out _), Is.EqualTo(GalleryUI.State.Installed));
            Assert.That(GalleryUI.StateOf(asset, receipt, new GalleryJob { stage = GalleryJob.Import }, out _), Is.EqualTo(GalleryUI.State.Working));
            Assert.That(GalleryUI.StateOf(asset, null, new GalleryJob { stage = GalleryJob.Validate, waiting = "code" }, out _), Is.EqualTo(GalleryUI.State.Question));
            asset.fit = new GalleryFit { state = "platform", platforms = { "android" } };
            Assert.That(GalleryUI.StateOf(asset, null, null, out string why), Is.EqualTo(GalleryUI.State.Unavailable));
            Assert.That(why, Is.EqualTo("Quest only"));
            Assert.That(GalleryUI.CompareVersions("1.10.0", "1.9.2"), Is.GreaterThan(0));
            Assert.That(GalleryCreatorPage.NextVersion("1.4.9"), Is.EqualTo("1.4.10"));
        }

        // An update's new copy takes the older copy's place: the bone it was moved to, where, hidden, its card's name;
        // copies are paired by their prefab, whatever their order.
        [Test] public void AnUpdateKeepsTheBoneThePlaceTheVisibilityAndTheName()
        {
            var avatar = Avatar();
            var head = new GameObject("Head").transform; head.SetParent(avatar.transform, false);
            var chest = new GameObject("Chest").transform; chest.SetParent(avatar.transform, false);
            OrbitersAttachment Copy(string name, string source, Transform bone)
            {
                var go = new GameObject(name); go.transform.SetParent(avatar.transform, false);
                var a = go.AddComponent<OrbitersAttachment>();
                a.mode = OrbitersAttachment.AttachMode.Parent; a.parent = bone; a.source = source;
                return a;
            }
            var oldHat = Copy("Hat", "aaa", head);
            var oldPin = Copy("Pin", "bbb", chest);
            oldHat.transform.localPosition = new Vector3(0.1f, 1.7f, 0.05f);
            oldHat.transform.localRotation = Quaternion.Euler(0, 30, 0);
            oldHat.transform.localScale = Vector3.one * 1.2f;
            oldHat.displayName = "Party hat"; oldHat.displayNameFor = "Hat";
            oldPin.gameObject.SetActive(false);
            // The update's copies come in another order, the hat back on the prefab's own bone.
            var newPin = Copy("Pin", "bbb", chest);
            var newHat = Copy("Hat", "aaa", chest);

            var pairs = GalleryInstaller.Pairs(new List<OrbitersAttachment> { oldHat, oldPin }, new List<OrbitersAttachment> { newPin, newHat });
            Assert.That(pairs.Select(p => (p.old, p.now)), Is.EqualTo(new[] { (oldHat, newHat), (oldPin, newPin) }));
            foreach (var (old, now) in pairs) GalleryInstaller.CarryPlacement(old, now);

            Assert.That(newHat.parent, Is.EqualTo(head), "the bone it was moved to");
            Assert.That(Vector3.Distance(newHat.transform.localPosition, oldHat.transform.localPosition), Is.LessThan(1e-5f), "where it was");
            Assert.That(Quaternion.Angle(newHat.transform.localRotation, oldHat.transform.localRotation), Is.LessThan(0.01f));
            Assert.That(newHat.transform.localScale.x, Is.EqualTo(1.2f).Within(1e-5f));
            Assert.That(newHat.DisplayName, Is.EqualTo("Party hat"));
            Assert.That(newPin.gameObject.activeSelf, Is.False, "hidden as it was");
            Assert.That(newHat.gameObject.activeSelf, Is.True);
        }

        // A jacket with item settings (a switch, a choice of objects, of materials and of a blendshape) in a folder of its
        // own, as each version is built, with a texture every version shares (one GUID); exported, then removed from the
        // project so the gallery imports it.
        private const string JacketSettings = @"{
    ""schema"": 1,
    ""settings"": [
        { ""label"": ""Hood"", ""type"": ""toggle"", ""on"": { ""show"": [""Hood""] } },
        { ""label"": ""Colour"", ""type"": ""choice"", ""choices"": [
            { ""label"": ""Red"", ""materials"": [{ ""renderer"": ""Body"", ""slot"": 0, ""material"": ""Red.mat"" }] },
            { ""label"": ""Blue"", ""materials"": [{ ""renderer"": ""Body"", ""slot"": 0, ""material"": ""Blue.mat"" }] }
        ] },
        { ""label"": ""Fit"", ""type"": ""choice"", ""choices"": [
            { ""label"": ""Regular"", ""blendshapes"": [{ ""renderer"": ""Skin"", ""name"": ""Slim"", ""weight"": 0 }] },
            { ""label"": ""Slim"", ""blendshapes"": [{ ""renderer"": ""Skin"", ""name"": ""Slim"", ""weight"": 100 }] }
        ] }
    ]
}";

        private (string package, string guid, string folder) Jacket(string version)
        {
            string shared = folder + "/Shared.png";
            if (!File.Exists(shared))
            {
                var texture = new Texture2D(4, 4);
                File.WriteAllBytes(shared, texture.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(texture);
                AssetDatabase.ImportAsset(shared);
            }
            string dir = folder + "/Jacket " + version;
            AssetDatabase.CreateFolder(folder, "Jacket " + version);
            var shader = Shader.Find("Standard");
            var red = new Material(shader) { mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(shared) };
            var blue = new Material(shader) { mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(shared), color = Color.blue };
            AssetDatabase.CreateAsset(red, dir + "/Red.mat");
            AssetDatabase.CreateAsset(blue, dir + "/Blue.mat");
            var mesh = new Mesh { name = "Skin", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            mesh.AddBlendShapeFrame("Slim", 100f, new[] { Vector3.zero, Vector3.left * .1f, Vector3.zero }, null, null);
            AssetDatabase.CreateAsset(mesh, dir + "/Skin.asset");
            var root = new GameObject("Jacket");
            new GameObject("Hood").transform.SetParent(root.transform);
            var body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.name = "Body";
            UnityEngine.Object.DestroyImmediate(body.GetComponent<Collider>());
            body.GetComponent<Renderer>().sharedMaterial = red;
            body.transform.SetParent(root.transform);
            var skin = new GameObject("Skin");
            skin.transform.SetParent(root.transform);
            skin.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
            string path = dir + "/Jacket.prefab";
            PrefabUtility.SaveAsPrefabAsset(root, path);
            UnityEngine.Object.DestroyImmediate(root);
            File.WriteAllText(Orbiters.Toolkit.Editor.VRChat.Attachments.ItemSettings.PathFor(path), JacketSettings);
            AssetDatabase.ImportAsset(Orbiters.Toolkit.Editor.VRChat.Attachments.ItemSettings.PathFor(path));
            string package = Path.Combine(temp, "Jacket " + version + ".unitypackage");
            TestPackages.Export(AssetDatabase.FindAssets("", new[] { dir }).Select(AssetDatabase.GUIDToAssetPath).Where(p => !AssetDatabase.IsValidFolder(p)).Distinct().Append(shared).ToArray(), package);
            return (package, AssetDatabase.AssetPathToGUID(path), dir);
        }

        private static Orbiters.Toolkit.Editor.VRChat.Attachments.AttachmentOption Option(OrbitersAttachment item, string label) =>
            Orbiters.Toolkit.Editor.VRChat.Attachments.AttachmentHooks.Options(item.gameObject).Single(o => o.Label == label);

        // Enzo's ask: an item installed from the gallery keeps what was set on it when it is updated. Two versions built
        // into folders of their own (new GUIDs): the card's settings (a switch, a material, a blendshape), the name it was
        // given and whether it shows carry over to the new version's own files; the update owns the files both share.
        [UnityTest] public IEnumerator AnUpdateKeepsTheItemsSettingsNameAndVisibility()
        {
            var avatar = Avatar();
            var v1 = Jacket("1.0.0");
            var v2 = Jacket("1.1.0");
            string sharedGuid = AssetDatabase.AssetPathToGUID(folder + "/Shared.png");
            AssetDatabase.DeleteAsset(v1.folder);
            AssetDatabase.DeleteAsset(v2.folder);
            AssetDatabase.DeleteAsset(folder + "/Shared.png");

            var first = Asset(9301, v1.package, v1.guid);
            first.fit.variants[0].manifest.setups[0].prefabs[0].attach = new GalleryAttach { mode = "configured", refit = false };
            var install = GalleryInstaller.Start(avatar, first, first.fit.release, first.fit.variants[0], null);
            yield return Until(() => Job(install.id).Terminal);
            Assert.That(Job(install.id).stage, Is.EqualTo(GalleryJob.Complete), Job(install.id).error);
            var old = avatar.GetComponentsInChildren<OrbitersAttachment>(true).Single();
            Option(old, "Hood").Choose(0);
            Option(old, "Colour").Choose(1);
            Option(old, "Fit").Choose(1);
            old.displayName = "Rain jacket"; old.displayNameFor = old.name;
            old.gameObject.SetActive(false);

            var second = Asset(9301, v2.package, v2.guid);
            second.fit.release.version = "1.1.0";
            second.fit.variants[0].manifest.setups[0].prefabs[0].attach = new GalleryAttach { mode = "configured", refit = false };
            var update = GalleryInstaller.Update(avatar, second, old.gallery);
            yield return Until(() => Job(update.id).Terminal);
            Assert.That(Job(update.id).stage, Is.EqualTo(GalleryJob.Complete), Job(update.id).error);

            var now = avatar.GetComponentsInChildren<OrbitersAttachment>(true).Single();
            Assert.That(now.gallery.version, Is.EqualTo("1.1.0"));
            Assert.That(now.variant, Does.StartWith(v2.folder), "the new version's own prefab");
            Assert.That(Option(now, "Hood").Current, Is.EqualTo(0), "the switch");
            Assert.That(now.transform.Find("Body").GetComponent<Renderer>().sharedMaterial, Is.EqualTo(AssetDatabase.LoadAssetAtPath<Material>(v2.folder + "/Blue.mat")), "the new version's own Blue");
            Assert.That(now.transform.Find("Skin").GetComponent<SkinnedMeshRenderer>().GetBlendShapeWeight(0), Is.EqualTo(100f), "the blendshape");
            Assert.That(now.DisplayName, Is.EqualTo("Rain jacket"));
            Assert.That(now.gameObject.activeSelf, Is.False, "hidden as it was");

            // The texture both versions bring stays the gallery's: the update owns it, it is not a file of the project's own.
            var entry = GalleryLedger.Entries.Single(e => e.installId == update.id);
            Assert.That(entry.files.Any(f => f.guid == sharedGuid), Is.True);
            Assert.That(entry.preexisting.Any(f => f.guid == sharedGuid), Is.False);
            Assert.That(GalleryLedger.Entries.Single(e => e.installId == install.id).removedAt, Is.GreaterThan(0));
        }

        // Code from a creator Orbiters trusted when the card was read: asked again before the package is checked (a job
        // resumed with its package already downloaded never asked), and an answer that cannot be had counts as untrusted.
        [UnityTest] public IEnumerator CodeAsksWhenTheCreatorsTrustCannotBeReadAgain()
        {
            var avatar = Avatar();
            var (package, guid, _) = Package("Widget", code: "mergeInto(LibraryManager.library, {});");
            var asset = Asset(9305, package, guid, trusted: true);
            int asked = 0;
            GalleryInstaller.CreatorTrustedNow = (j, c) => { asked++; return Task.FromResult<bool?>(null); };
            var job = GalleryInstaller.Start(avatar, asset, asset.fit.release, asset.fit.variants[0], null);
            yield return Until(() => Job(job.id).Waiting || Job(job.id).Terminal);
            Assert.That(Job(job.id).waiting, Is.EqualTo("code"));
            Assert.That(asked, Is.EqualTo(1));
            GalleryInstaller.Answer(Job(job.id), false);
            Assert.That(avatar.GetComponentsInChildren<OrbitersAttachment>(true), Is.Empty);
        }

        // An import a reload interrupted is done only when the project's files are the package's: an update finds the
        // older version's file under the same GUID, and imports again.
        [UnityTest] public IEnumerator AnInterruptedImportOfOtherContentImportsAgain()
        {
            var avatar = Avatar();
            var (package, guid, path) = Package("Boot", keepInProject: true);
            var prefab = PrefabUtility.LoadPrefabContents(path);
            prefab.transform.localScale = Vector3.one * 3f;
            PrefabUtility.SaveAsPrefabAsset(prefab, path);
            PrefabUtility.UnloadPrefabContents(prefab);
            string expected = UnityPackageFiles.AssetHashes(package)[guid];
            Assert.That(UnityPackageFiles.FileHash(path), Is.Not.EqualTo(expected));
            var asset = Asset(9304, package, guid);
            string import = Path.Combine(temp, "Boot-import.unitypackage");
            File.Copy(package, import);
            var job = new GalleryJob
            {
                id = Guid.NewGuid().ToString("N"), avatar = GalleryInstaller.AvatarId(avatar), instance = avatar.GetInstanceID(), avatarName = "Avatar",
                assetId = 9304, assetName = "Boot", version = "1.0.0", manifest = asset.fit.variants[0].manifest, setupKey = "default",
                stage = GalleryJob.Import, importing = true, packagePath = import, importPath = import, importGuids = new List<string> { guid },
                expected = new List<GalleryFile> { new GalleryFile { guid = guid, hash = expected } }, context = GalleryInstaller.Context(),
            };
            var wrong = GalleryInstaller.Mismatched(job, System.Threading.CancellationToken.None);
            yield return Until(() => wrong.IsCompleted);
            Assert.That(wrong.Result, Is.EqualTo(new[] { path }));
            GalleryLedger.Record(new GalleryLedger.Entry
            {
                installId = "older", assetId = 9304, assetName = "Boot", found = new List<string>(),
                files = new List<GalleryFile> { GalleryInstaller.FileRecord(GalleryLedger.ProjectRoot, guid, path) },
            });
            GalleryJournal.Save(job);
            _ = GalleryInstaller.RunAsync(job);
            yield return Until(() => Job(job.id).Terminal || Job(job.id).Waiting);
            Assert.That(Job(job.id).stage, Is.EqualTo(GalleryJob.Complete), Job(job.id).questionSummary ?? Job(job.id).error);
            Assert.That(UnityPackageFiles.FileHash(path), Is.EqualTo(expected), "imported again");
        }

        // A prefab its creator put on a bone this avatar does not have: nothing is placed, and the files the import brought
        // are in the ledger for Cleanup all the same.
        [UnityTest] public IEnumerator AMissingBoneFailsAndCleanupStillKnowsTheFiles()
        {
            var avatar = Avatar();
            var (package, guid, _) = Package("Crown");
            var asset = Asset(9306, package, guid);
            asset.fit.variants[0].manifest.setups[0].prefabs[0].attach = new GalleryAttach { mode = "parent", bone = "Head" };
            var job = GalleryInstaller.Start(avatar, asset, asset.fit.release, asset.fit.variants[0], null);
            yield return Until(() => Job(job.id).Terminal);
            Assert.That(Job(job.id).stage, Is.EqualTo(GalleryJob.Failed));
            Assert.That(Job(job.id).error, Does.Contain("Head"));
            Assert.That(avatar.GetComponentsInChildren<OrbitersAttachment>(true), Is.Empty);
            var entry = GalleryLedger.Entries.Single(e => e.installId == job.id);
            Assert.That(entry.files.Any(f => f.guid == guid), Is.True);
            Assert.That(entry.removedAt, Is.GreaterThan(0), "on no avatar: Cleanup may free them");
        }

        // Every declared prefab must be on the avatar (two copies of one count twice); an update's copies pair by prefab,
        // then by name (each version is built with new GUIDs).
        [Test] public void EveryDeclaredPrefabIsCheckedAndCopiesPairByName()
        {
            var avatar = Avatar();
            OrbitersAttachment Copy(string name, string source)
            {
                var go = new GameObject(name); go.transform.SetParent(avatar.transform, false);
                var a = go.AddComponent<OrbitersAttachment>(); a.source = source;
                return a;
            }
            var setup = new GallerySetup { key = "default", prefabs = { new GallerySetupPrefab { guid = "aa", name = "Glove" }, new GallerySetupPrefab { guid = "aa", name = "Glove" }, new GallerySetupPrefab { guid = "bb", name = "Belt" } } };
            var glove = Copy("Glove", "aa");
            var belt = Copy("Belt", "bb");
            Assert.That(GalleryInstaller.Unplaced(setup, new[] { glove, belt }).Select(p => p.name), Is.EqualTo(new[] { "Glove" }));
            Assert.That(GalleryInstaller.Unplaced(setup, new[] { glove, belt, Copy("Glove", "aa") }), Is.Empty);

            var oldHat = Copy("Hat", "v1-hat");
            var oldPin = Copy("Pin", "v1-pin");
            var newPin = Copy("Pin", "v2-pin");
            var newHat = Copy("Hat", "v2-hat");
            var pairs = GalleryInstaller.Pairs(new List<OrbitersAttachment> { oldHat, oldPin }, new List<OrbitersAttachment> { newPin, newHat });
            Assert.That(pairs.Select(p => (p.old, p.now)), Is.EquivalentTo(new[] { (oldHat, newHat), (oldPin, newPin) }));
        }

        // The journal is what a resumed installation trusts: when it cannot be saved the job stops; a cache never stops anything.
        [Test] public void AJournalThatCannotBeSavedSaysSo()
        {
            string blocker = Path.Combine(temp, "a file, not a folder");
            File.WriteAllText(blocker, "");
            LibraryStore.Override = blocker;
            Assert.Throws<IOException>(() => GalleryJournal.Save(new GalleryJob { id = Guid.NewGuid().ToString("N") }));
            Assert.DoesNotThrow(() => LibraryStore.Write("a-cache.json", new List<int> { 1 }));
        }

#if MYAVATAR_VPM
        // ---- Packages the installation changes first: approved in their dialog, applied, resumed after Unity reloads ----

        private static readonly System.Reflection.FieldInfo JournalJobs = typeof(GalleryJournal).GetField("jobs", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);

        // What a reload leaves: the journal on disk.
        private static void ForgetJournalInMemory() => JournalJobs.SetValue(null, null);

        private sealed class PackageHooks : IDisposable
        {
            private readonly Func<GalleryJob, System.Threading.CancellationToken, Task<Orbiters.Toolkit.Editor.Vpm.VpmDependencyPlan>> plan = GalleryInstaller.PlanPackages;
            private readonly Func<Orbiters.Toolkit.Editor.Vpm.VpmDependencyPlan, Action<Orbiters.Toolkit.Editor.Vpm.VpmApplyProgress>, Task<Orbiters.Toolkit.Editor.Vpm.VpmDependencyInstallResult>> apply = GalleryInstaller.ApplyPackages;
            private readonly Action reload = GalleryInstaller.ReloadPackages;
            public void Dispose() { GalleryInstaller.PlanPackages = plan; GalleryInstaller.ApplyPackages = apply; GalleryInstaller.ReloadPackages = reload; }
        }

        private GalleryAsset AssetNeedingTheNewSdk(int id, TestVpmCatalog catalog)
        {
            var (package, guid, _) = Package("Visor" + id);
            var asset = Asset(id, package, guid);
            asset.fit.variants[0].dependencies = new List<GalleryDependency> { new GalleryDependency { id = "com.vrchat.avatars", range = ">=3.10.3", displayName = "VRChat SDK - Avatars" } };
            GalleryInstaller.PlanPackages = (job, cancellation) => Task.FromResult(Orbiters.Toolkit.Editor.Vpm.VpmDependencyPlan.ResolveForApproval(TestVpmCatalog.N4N0, catalog));
            return asset;
        }

        private static void Install(TestVpmCatalog catalog, Orbiters.Toolkit.Editor.Vpm.VpmDependencyPlan plan)
        {
            foreach (var step in plan.Changes)
                if (step.Action == Orbiters.Toolkit.Editor.Vpm.VpmStepAction.Remove) catalog.installed.Remove(step.Id); else catalog.installed[step.Id] = step.To;
        }

        [UnityTest] public IEnumerator ThePackagePlanIsApprovedAppliedRetriedAndResumedAfterTheReload()
        {
            using (new PackageHooks())
            {
                var avatar = Avatar();
                var catalog = TestVpmCatalog.SampleProject();
                var asset = AssetNeedingTheNewSdk(9120, catalog);
                int applies = 0;
                Orbiters.Toolkit.Editor.Vpm.VpmDependencyPlan retried = null;
                GalleryJob atReload = null;
                GalleryInstaller.ApplyPackages = (plan, progress) =>
                {
                    applies++;
                    progress(new Orbiters.Toolkit.Editor.Vpm.VpmApplyProgress { Step = 1, Count = 3, Text = "Update VRChat SDK - Base 3.7.5 → 3.10.6…", Fraction = 0.3f });
                    if (applies == 1)
                    {
                        // The SDK's base changed, then VRCFury's download failed.
                        catalog.installed["com.vrchat.base"] = "3.10.6";
                        return Task.FromResult(new Orbiters.Toolkit.Editor.Vpm.VpmDependencyInstallResult { Errors = { "VPM could not install VRCFury 1.1436.0." }, InstalledPackageIds = { "com.vrchat.base" } });
                    }
                    retried = plan;
                    Install(catalog, plan);
                    return Task.FromResult(new Orbiters.Toolkit.Editor.Vpm.VpmDependencyInstallResult { Success = true });
                };
                string id = null;
                GalleryInstaller.ReloadPackages = () => { ForgetJournalInMemory(); atReload = GalleryJournal.All.First(j => j.id == id); };

                var job = GalleryInstaller.Start(avatar, asset, asset.fit.release, asset.fit.variants[0], null);
                id = job.id;
                yield return Until(() => Job(id).Waiting || Job(id).Terminal);
                var waiting = Job(id);
                Assert.That(waiting.waiting, Is.EqualTo(GalleryInstaller.PackagesQuestion), waiting.error);
                Assert.That(GalleryPackagesDialog.Shows(waiting), Is.True);
                Assert.That(waiting.packages.state, Is.EqualTo(GalleryPackagePlan.Review));
                Assert.That(waiting.packages.rows.Single(r => r.id == "com.vrchat.avatars").Versions, Is.EqualTo("3.7.5 → 3.10.6"));
                Assert.That(waiting.questionSummary, Is.EqualTo(waiting.packages.Title(waiting.assetName) + "."));
                Assert.That(GalleryUI.StateOf(asset, null, waiting, out _), Is.EqualTo(GalleryUI.State.Question), "the card asks, it does not fail");

                GalleryInstaller.Answer(waiting, true);
                yield return Until(() => Job(id).Waiting || Job(id).Terminal);
                var failed = Job(id);
                Assert.That(failed.stage, Is.EqualTo(GalleryJob.Dependencies), "a failure stays in the dialog");
                Assert.That(failed.packages.state, Is.EqualTo(GalleryPackagePlan.Failed));
                Assert.That(failed.packages.error, Is.EqualTo("VPM could not install VRCFury 1.1436.0."));
                Assert.That(failed.packages.changed, Is.EqualTo(new[] { "VRChat SDK - Base 3.10.6" }));
                Assert.That(failed.packages.Primary, Is.EqualTo("Retry"));

                GalleryInstaller.ApprovePackages(failed);
                yield return Until(() => Job(id).Terminal);
                Assert.That(Job(id).stage, Is.EqualTo(GalleryJob.Complete), Job(id).error);
                Assert.That(applies, Is.EqualTo(2));
                Assert.That(retried.Changes.Any(s => s.Id == "com.vrchat.base"), Is.False, "Retry goes on from what was already changed, without asking again");
                Assert.That(atReload, Is.Not.Null, "Unity was asked to take in the packages");
                Assert.That(atReload.stage, Is.EqualTo(GalleryJob.Dependencies));
                Assert.That(atReload.installingDependencies, Is.True, "saved before the reload: the resumed job checks the plan again");
                Assert.That(atReload.packages.state, Is.EqualTo(GalleryPackagePlan.Reloading));
                Assert.That(GalleryPackagesDialog.Shows(atReload), Is.True, "the dialog comes back after the reload");
                Assert.That(Job(id).packages, Is.Null);
                Assert.That(avatar.GetComponentsInChildren<OrbitersAttachment>(true).Length, Is.EqualTo(1));
            }
        }

        [UnityTest] public IEnumerator AJobSavedBeforeTheReloadResumesFromTheJournal()
        {
            using (new PackageHooks())
            {
                var avatar = Avatar();
                var catalog = TestVpmCatalog.SampleProject();
                var asset = AssetNeedingTheNewSdk(9121, catalog);
                GalleryInstaller.ApplyPackages = (plan, progress) => { Install(catalog, plan); return Task.FromResult(new Orbiters.Toolkit.Editor.Vpm.VpmDependencyInstallResult { Success = true }); };
                GalleryInstaller.ReloadPackages = () => { };
                var job = GalleryInstaller.Start(avatar, asset, asset.fit.release, asset.fit.variants[0], null);
                string id = job.id;
                yield return Until(() => Job(id).Waiting || Job(id).Terminal);
                // As the journal is when Unity reloads after applying (the packages did not all come).
                var saved = Job(id);
                saved.waiting = null; saved.questionLines.Clear(); saved.installingDependencies = true;
                saved.accepted.Add(GalleryInstaller.PackagesQuestion);
                saved.packages.state = GalleryPackagePlan.Reloading;
                GalleryJournal.Save(saved);
                ForgetJournalInMemory();

                var loaded = Job(id);
                Assert.That(loaded, Is.Not.SameAs(saved));
                Assert.That(loaded.packages.rows.Count, Is.EqualTo(saved.packages.rows.Count), "the plan survives the reload");
                Assert.That(GalleryPackagesDialog.Shows(loaded), Is.True);
                GalleryInstaller.Resume();
                yield return Until(() => Job(id).Waiting || Job(id).Terminal);
                Assert.That(Job(id).packages.state, Is.EqualTo(GalleryPackagePlan.Failed), "what the plan showed is not there");
                Assert.That(Job(id).packages.error, Does.StartWith("These are still not as the plan showed: "));

                // Retry applies what is still missing and the installation goes on.
                GalleryInstaller.ApprovePackages(Job(id));
                yield return Until(() => Job(id).Terminal);
                Assert.That(Job(id).stage, Is.EqualTo(GalleryJob.Complete), Job(id).error);
                Assert.That(catalog.installed["com.vrchat.avatars"], Is.EqualTo("3.10.6"));
            }
        }

        [UnityTest] public IEnumerator CancelInThePackageDialogChangesNothing()
        {
            using (new PackageHooks())
            {
                var avatar = Avatar();
                var catalog = TestVpmCatalog.SampleProject();
                var asset = AssetNeedingTheNewSdk(9122, catalog);
                bool applied = false;
                GalleryInstaller.ApplyPackages = (plan, progress) => { applied = true; return Task.FromResult(new Orbiters.Toolkit.Editor.Vpm.VpmDependencyInstallResult { Success = true }); };
                var job = GalleryInstaller.Start(avatar, asset, asset.fit.release, asset.fit.variants[0], null);
                yield return Until(() => Job(job.id).Waiting || Job(job.id).Terminal);
                GalleryInstaller.Answer(Job(job.id), false);
                Assert.That(Job(job.id).stage, Is.EqualTo(GalleryJob.Cancelled));
                Assert.That(Job(job.id).status, Is.EqualTo("Cancelled. Nothing was added to the avatar."));
                Assert.That(applied, Is.False);
                Assert.That(GalleryPackagesDialog.Shows(Job(job.id)), Is.False);
            }
        }
#endif
    }
}
