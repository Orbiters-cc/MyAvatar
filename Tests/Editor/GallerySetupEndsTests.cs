using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Orbiters.MyAvatar.Editor.Gallery;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Orbiters.MyAvatar.Editor.Tests
{
    // "N4N0's set-up never finishes although I answered the question and pressed Add in Unity" (a report, 2026-12): an
    // installation that waits for an answer while the avatar's scene is saved, added a second time, asked about the
    // gallery's own files. In a saved scene of the test's own, as the avatar's id changes there with the save.
    public sealed class GallerySetupEndsTests
    {
        private const string Pending = "Orbiters.MyAvatar.SetupRequest.";
        private string folder, temp;
        private Scene scene;
        private readonly List<string> tokens = new List<string>();
        private Func<GalleryJob, string, OrbitersTransfer.Progress, CancellationToken, Task<OrbitersTransfer.Result>> download;
        private Func<string> context;
        private Func<bool> signedIn;
        private Func<int, Task<GalleryAsset>> detail;

        [SetUp] public void SetUp()
        {
            folder = "Assets/MyAvatarSetupEndsTest-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            temp = Path.Combine(Path.GetTempPath(), "MyAvatarSetupEnds-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            LibraryStore.Override = Path.Combine(temp, "Library");
            GalleryJournal.ResetForTests();
            download = GalleryInstaller.Download; context = GalleryInstaller.Context; signedIn = GalleryInstaller.SignedIn; detail = GallerySetupRequests.Detail;
            GalleryInstaller.Context = () => "https://api.orbiters.cc/|11";
            GalleryInstaller.SignedIn = () => true;
            // From an empty file: Unity adds no new scene beside one that was never saved.
            string path = folder + "/Avatar.unity";
            File.WriteAllText(path, "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n--- !u!29 &1\nOcclusionCullingSettings:\n  m_ObjectHideFlags: 0\n");
            AssetDatabase.ImportAsset(path);
            scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
        }

        [TearDown] public void TearDown()
        {
            GalleryInstaller.Download = download; GalleryInstaller.Context = context; GalleryInstaller.SignedIn = signedIn; GallerySetupRequests.Detail = detail;
            foreach (string token in tokens) { SessionState.EraseString(Pending + token); SessionState.EraseString(Pending + token + ".wanted"); }
            tokens.Clear();
            if (scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
            if (AssetDatabase.IsValidFolder(folder)) AssetDatabase.DeleteAsset(folder);
            LibraryStore.Override = null;
            typeof(GalleryJournal).GetField("jobs", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).SetValue(null, null);
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }

        // As a set-up request does it: the avatar was saved without My Avatar, which is added now.
        private MyAvatar Avatar(string name = "Avatar")
        {
            var root = new GameObject(name);
            SceneManager.MoveGameObjectToScene(root, scene);
            EditorSceneManager.SaveScene(scene);
            return root.AddComponent<MyAvatar>();
        }

        // An item of a prefab and a texture, one package per colour: its versions, under the same GUIDs. Gone from the project after.
        private (string[] packages, string prefab, string texture) Item(string name, params Color32[] versions) => Item(name, null, versions);

        private (string[] packages, string prefab, string texture) Item(string name, int[] sizes, params Color32[] versions)
        {
            var source = GameObject.CreatePrimitive(PrimitiveType.Cube);
            source.name = name;
            UnityEngine.Object.DestroyImmediate(source.GetComponent<Collider>());
            string prefab = folder + "/" + name + ".prefab", texture = folder + "/" + name + ".png";
            PrefabUtility.SaveAsPrefabAsset(source, prefab);
            UnityEngine.Object.DestroyImmediate(source);
            var packages = new List<string>();
            foreach (var colour in versions)
            {
                Paint(texture, colour);
                if (sizes != null) Size(texture, sizes[packages.Count]);
                packages.Add(Path.Combine(temp, name + packages.Count + ".unitypackage"));
                AssetDatabase.SaveAssets();
                TestPackages.Export(new[] { prefab, texture }, packages.Last());
            }
            string guid = AssetDatabase.AssetPathToGUID(prefab);
            AssetDatabase.DeleteAsset(prefab); AssetDatabase.DeleteAsset(texture);
            return (packages.ToArray(), guid, texture);
        }

        private static void Size(string path, int size)
        {
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.maxTextureSize = size; importer.SaveAndReimport();
        }

        private static void Paint(string path, Color32 colour)
        {
            var picture = new Texture2D(4, 4);
            picture.SetPixels32(Enumerable.Repeat(colour, 16).ToArray());
            File.WriteAllBytes(path, picture.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(picture);
            AssetDatabase.ImportAsset(path);
        }

        private static GalleryAsset Asset(string package, string prefab, string version = "1.0.0")
        {
            GalleryInstaller.Download = (job, path, progress, cancellation) => { File.Copy(package, path, true); return Task.FromResult(new OrbitersTransfer.Result { Success = true }); };
            var variant = new GalleryVariant
            {
                id = 1, label = "Default", platforms = new List<string> { AvatarPlatform.Current }, sha256 = UnityPackageFiles.FileHash(package), sizeBytes = new FileInfo(package).Length,
                manifest = new GalleryManifest { defaultSetup = "default", setups = { new GallerySetup { key = "default", label = "Default", prefabs = { new GallerySetupPrefab { guid = prefab, name = "Item" } } } } },
            };
            return new GalleryAsset
            {
                id = 9401, name = "Gallery Item", creator = new GalleryCreator { id = 99999, username = "Creator", trusted = true }, access = new GalleryAccess { state = "free" },
                fit = new GalleryFit { state = "compatible", release = new GalleryRelease { id = version.GetHashCode(), version = version, scope = "public" }, variants = { variant } },
            };
        }

        private static GalleryJob Start(MyAvatar avatar, GalleryAsset asset) => GalleryInstaller.Start(avatar, asset, asset.fit.release, asset.fit.variants[0], null);

        private static IEnumerator Until(Func<bool> done, double seconds = 40)
        {
            double deadline = EditorApplication.timeSinceStartup + seconds;
            while (!done() && EditorApplication.timeSinceStartup < deadline) yield return null;
        }

        private static readonly Color32 Red = new Color32(255, 0, 0, 255), Green = new Color32(0, 255, 0, 255), Blue = new Color32(0, 0, 255, 255);

        // The question waits, the scene is saved under another name (the avatar's id names the scene's file), and only then is
        // it answered: it used to say "Waiting for Avatar (open Avatar)" for good, its card offering Add again meanwhile.
        [UnityTest] public IEnumerator AnsweredAfterTheSceneWasSavedAsAnotherItGoesOn()
        {
            var (packages, prefab, texture) = Item("Hat", Red, Green);
            Paint(texture, Blue);
            // Another file under the package's GUID, as the project has it.
            File.WriteAllText(texture + ".meta", MetaOf(packages[0], texture));
            AssetDatabase.Refresh();
            var avatar = Avatar();
            string before = GalleryInstaller.AvatarId(avatar);
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Waiting || job.Terminal);
            Assert.AreEqual("conflicts", job.waiting, job.error);
            EditorSceneManager.SaveScene(scene, folder + "/Another.unity");
            Assert.AreNotEqual(before, GalleryInstaller.AvatarId(avatar), "the case this covers");
            Assert.AreSame(job, GalleryJournal.For(GalleryInstaller.AvatarId(avatar), 9401), "its question still shows on the avatar's card");
            GalleryInstaller.Answer(job, true);
            yield return Until(() => job.Terminal);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error ?? job.status);
            Assert.AreEqual(1, GalleryInstaller.Installed(avatar).Count);

            // Asked once: the texture is the gallery's content now, though the project had a file there before it.
            job = GalleryInstaller.Update(avatar, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(avatar).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
        }

        // Pressed Add as well while the request's installation waits: one installation, one question, one copy.
        [UnityTest] public IEnumerator AddedAgainWhileItWaitsItIsTheSameInstallation()
        {
            var (packages, prefab, texture) = Item("Scarf", Red);
            Paint(texture, Blue);
            File.WriteAllText(texture + ".meta", MetaOf(packages[0], texture));
            AssetDatabase.Refresh();
            var avatar = Avatar();
            var asset = Asset(packages[0], prefab);
            var job = Start(avatar, asset);
            yield return Until(() => job.Waiting || job.Terminal);
            Assert.AreEqual("conflicts", job.waiting, job.error);
            var again = Start(avatar, asset);
            yield return Until(() => again.Waiting || again.Terminal);
            Assert.AreEqual(1, GalleryJournal.All.Count(j => !j.Terminal), "no second question");
            // An answer that cannot be written is not lost: it neither ran nor asked any more.
            string library = LibraryStore.Override;
            LibraryStore.Override = packages[0];
            Assert.Throws<IOException>(() => GalleryInstaller.Answer(again, true));
            LibraryStore.Override = library;
            Assert.AreEqual("conflicts", again.waiting);
            Assert.IsEmpty(again.accepted);
            GalleryInstaller.Answer(again, true);
            yield return Until(() => GalleryJournal.All.All(j => j.Terminal));
            Assert.IsTrue(GalleryJournal.All.All(j => j.stage == GalleryJob.Complete), "nothing is left waiting");
            Assert.AreEqual(1, GalleryInstaller.Installed(avatar).Count);
        }

        // Toolkit asks how its request goes: done once the avatar has the item, though the request's own installation still asks
        // (one from an earlier My Avatar), and known by the job alone after the editor restarted; ended once nobody can answer.
        [UnityTest] public IEnumerator ARequestEndsWithTheAvatarWhoeverAddedTheItem()
        {
            var (packages, prefab, _) = Item("Gem", Red);
            var avatar = Avatar();
            GalleryJob Asking() => new GalleryJob
            {
                id = Guid.NewGuid().ToString("N"), request = "request-" + Guid.NewGuid().ToString("N"), avatar = GalleryInstaller.AvatarId(avatar), instance = avatar.GetInstanceID(),
                session = GalleryInstaller.Session, avatarName = avatar.name, scenePath = scene.path, assetId = 9401, assetName = "Gem", version = "1.0.0", stage = GalleryJob.Preview, waiting = "conflicts",
            };
            var requests = new GallerySetupRequests();
            var asking = Asking();
            GalleryJournal.Save(asking);
            Assert.AreEqual("running", requests.Status(asking.request).state);
            // Not Start, which would go on with the one that asks.
            var asset = Asset(packages[0], prefab);
            asking.assetId = 0;
            var job = Start(avatar, asset);
            asking.assetId = 9401;
            string request = asking.request;
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);
            Assert.IsTrue(asking.Terminal, "nothing is left to answer");
            Assert.AreSame(job, GalleryJournal.For(job.avatar, 9401), "the card says it is on");
            Assert.AreEqual(("done", "Gem 1.0.0", "1.0.0"), requests.Status(request));

            GalleryInstaller.Remove(avatar, job.id);
            asking = Asking();
            GalleryJournal.Save(asking);
            Assert.AreEqual("running", requests.Status(asking.request).state);
            UnityEngine.Object.DestroyImmediate(avatar);
            Assert.AreEqual("failed", requests.Status(asking.request).state, "its question has no panel any more");
        }

        // The report: the avatar is in the project twice, Orbiters - N4N0's request is for both, one after the other. While the
        // person looks at Orbiters - N4N0, My Avatar gives the first one's textures the streaming mip maps VRChat asks for; the
        // second then asked the question answered a moment ago, on another avatar's panel.
        [UnityTest] public IEnumerator TheSecondCopyOfAnAvatarDoesNotAskTheSameQuestionAgain()
        {
            var (packages, prefab, texture) = Item("Bow", Red);
            Paint(texture, Blue);
            File.WriteAllText(texture + ".meta", MetaOf(packages[0], texture));
            AssetDatabase.Refresh();
            MyAvatar first = Avatar(), second = Avatar();
            var job = Start(first, Asset(packages[0], prefab));
            yield return Until(() => job.Waiting || job.Terminal);
            Assert.AreEqual("conflicts", job.waiting, job.error);
            GalleryInstaller.Answer(job, true);
            yield return Until(() => job.Terminal);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);

            var plan = new VrchatImportSettings.Plan();
            plan.StreamingMips.Add(texture);
            Assert.AreEqual(1, VrchatImportSettings.Fix(plan).StreamingMips.Count);
            job = Start(second, Asset(packages[0], prefab));
            yield return Until(() => job.Waiting || job.Terminal);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
        }

        // An earlier version's own texture, as it brought it: replaced without a question, also once My Avatar gave it the
        // streaming mip maps VRChat asks for. One the person painted, or whose size they set, is asked about.
        [UnityTest] public IEnumerator OnlyAFileThePersonChangedIsAskedAbout()
        {
            var (packages, prefab, texture) = Item("Cap", Red, Green, Blue);
            var avatar = Avatar();
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);

            var importer = (TextureImporter)AssetImporter.GetAtPath(texture);
            importer.streamingMipmaps = true; importer.SaveAndReimport();
            job = GalleryInstaller.Update(avatar, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(avatar).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);

            // The same version on another avatar: only the setting My Avatar changed itself differs.
            importer = (TextureImporter)AssetImporter.GetAtPath(texture);
            importer.streamingMipmaps = true; importer.SaveAndReimport();
            var other = Avatar("Second");
            job = Start(other, Asset(packages[1], prefab, "1.0.1"));
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);

            importer = (TextureImporter)AssetImporter.GetAtPath(texture);
            importer.maxTextureSize = 64; importer.SaveAndReimport();
            job = GalleryInstaller.Update(avatar, Asset(packages[2], prefab, "1.0.2"), GalleryInstaller.Installed(avatar).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual("conflicts", job.waiting, "the size the person set");
            GalleryInstaller.Answer(job, true);
            yield return Until(() => job.Terminal);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);

            Paint(texture, new Color32(9, 9, 9, 255));
            job = GalleryInstaller.Update(avatar, Asset(packages[1], prefab, "1.0.3"), GalleryInstaller.Installed(avatar).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual("conflicts", job.waiting, "the texture the person painted");
            Assert.AreEqual(1, job.questionLines.Count);
        }

        // What is not this item's own, as it brought it, is asked about: another item's file (or the same number's on the other
        // server), the project's own of the same content with other settings, and what an import that stopped never replaced.
        [UnityTest] public IEnumerator AFileThatIsNotTheItemsOwnIsAskedAbout()
        {
            var (packages, prefab, texture) = Item("Bag", Red, Green);
            var avatar = Avatar();
            GalleryJob job = null;
            IEnumerator Asks(GalleryAsset asset, string why)
            {
                job = Start(avatar, asset);
                yield return Until(() => job.Terminal || job.Waiting);
                Assert.AreEqual("conflicts", job.waiting, why + ": " + job.stage + " " + job.error);
            }
            bool Recorded() => GalleryLedger.Entries.Any(e => e.installId == job.id && e.files.Concat(e.replaced).Any(f => f.path == texture));
            // The project's own, never installed: the package's content, with a setting of the person's.
            Paint(texture, Red);
            File.WriteAllText(texture + ".meta", MetaOf(packages[0], texture));
            AssetDatabase.Refresh();
            var importer = (TextureImporter)AssetImporter.GetAtPath(texture);
            importer.streamingMipmaps = true; importer.SaveAndReimport();
            yield return Asks(Asset(packages[0], prefab), "its settings");

            // Stopped before Unity replaced anything: neither those settings nor a painting become the item's own.
            GalleryInstaller.RecordFiles(job, onAvatar: false);
            Assert.IsFalse(Recorded(), "its settings are the person's");
            GalleryInstaller.Answer(job, false);
            yield return Asks(Asset(packages[0], prefab), "its settings, after an import that stopped");
            GalleryInstaller.Answer(job, false);
            Paint(texture, Blue);
            yield return Asks(Asset(packages[0], prefab), "a painting");
            GalleryInstaller.RecordFiles(job, onAvatar: false);
            Assert.IsFalse(Recorded(), "it is the person's still");
            GalleryInstaller.Answer(job, false);
            yield return Asks(Asset(packages[0], prefab), "a painting, after an import that stopped");
            GalleryInstaller.Answer(job, true);
            yield return Until(() => job.Terminal);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);

            var other = Asset(packages[1], prefab);
            other.id = 9402;
            yield return Asks(other, "another item's");
            GalleryInstaller.Answer(job, false);
            GalleryInstaller.Remove(avatar, GalleryInstaller.Installed(avatar).Single().receipt.installId);
            GalleryInstaller.Context = () => "http://127.0.0.1:4100/|11";
            yield return Asks(Asset(packages[1], prefab), "the other server's under the same number");
        }

        // The same file as the package's was there already, the project's own or another item's: not asked about, as nothing changed,
        // and not the item's either, so a version that changes it asks. The item's own on a second avatar is, also once the first
        // installation is forgotten.
        [UnityTest] public IEnumerator AFileTheItemOnlyFoundThereIsAskedAboutOnceItChanges([Values(false, true)] bool anotherItems)
        {
            var (packages, prefab, texture) = Item("Pin", Red, Green, Blue);
            var avatar = Avatar();
            GalleryJob job = null;
            IEnumerator Ends(GalleryJob started) { job = started; yield return Until(() => job.Terminal || job.Waiting); }
            GalleryJob Update(MyAvatar on, int version) => GalleryInstaller.Update(on, Asset(packages[version], prefab, "1.0." + version), GalleryInstaller.Installed(on).Single(i => i.receipt.assetId == 9401).receipt);
            if (anotherItems)
            {
                var other = Asset(packages[0], prefab);
                other.id = 9402; other.name = "Another item";
                yield return Ends(Start(avatar, other));
                Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);
            }
            else
            {
                Paint(texture, Red);
                File.WriteAllText(texture + ".meta", MetaOf(packages[0], texture));
                AssetDatabase.Refresh();
            }
            yield return Ends(Start(avatar, Asset(packages[0], prefab)));
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
            yield return Ends(Update(avatar, 1));
            Assert.AreEqual("conflicts", job.waiting, job.stage + " " + job.error);
            GalleryInstaller.Answer(job, true);
            yield return Until(() => job.Terminal);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);

            var second = Avatar("Second");
            yield return Ends(Start(second, Asset(packages[1], prefab, "1.0.1")));
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
            GalleryLedger.Forget(GalleryLedger.Entries.Where(e => e.installId != job.id).Select(e => e.installId).ToList());
            yield return Ends(Update(second, 2));
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
        }

        // A setting an older version had, which the person set again on the version after it: theirs.
        [UnityTest] public IEnumerator AnOlderVersionsSettingSetAgainIsAskedAbout()
        {
            var (packages, prefab, texture) = Item("Coat", new[] { 2048, 512, 256 }, Red, Green, Blue);
            var avatar = Avatar();
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            job = GalleryInstaller.Update(avatar, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(avatar).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
            // (In the file: Unity's importer object may still say what it was.)
            string meta = File.ReadAllText(texture + ".meta");
            StringAssert.Contains("maxTextureSize: 512", meta);
            File.WriteAllText(texture + ".meta", meta.Replace("maxTextureSize: 512", "maxTextureSize: 2048"));
            AssetDatabase.Refresh();
            job = GalleryInstaller.Update(avatar, Asset(packages[2], prefab, "1.0.2"), GalleryInstaller.Installed(avatar).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual("conflicts", job.waiting, job.stage + " " + job.error);
        }

        // An update waits for its answer while a newer version comes out and is asked for: that one is installed, for the request too.
        [UnityTest] public IEnumerator AWaitingUpdateMakesRoomForANewerVersion()
        {
            var (packages, prefab, texture) = Item("Sock", Red, Green, Blue);
            var avatar = Avatar();
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);
            Paint(texture, new Color32(9, 9, 9, 255));
            var receipt = GalleryInstaller.Installed(avatar).Single().receipt;
            var older = GalleryUpdates.Start(avatar, Asset(packages[1], prefab, "1.0.1"), receipt);
            older.request = "request-1";
            yield return Until(() => older.Terminal || older.Waiting);
            Assert.AreEqual("conflicts", older.waiting, older.error);
            Assert.AreSame(older, GalleryUpdates.Start(avatar, Asset(packages[1], prefab, "1.0.1"), receipt), "the same is asked once");
            job = GalleryUpdates.Start(avatar, Asset(packages[2], prefab, "1.0.2"), receipt);
            Assert.AreEqual(("1.0.2", "request-1"), (job.version, job.request));
            Assert.IsTrue(older.Terminal);
            yield return Until(() => job.Terminal || job.Waiting);
            GalleryInstaller.Answer(job, true);
            yield return Until(() => job.Terminal);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);
            Assert.AreEqual("1.0.2", GalleryInstaller.Installed(avatar).Single().receipt.version);
        }

        // An update at work with an older version, being cancelled, or of the other server is not taken for the one asked for; the new
        // one begins once it has ended.
        [UnityTest] public IEnumerator AnUpdateAtWorkMakesRoomForTheOneAskedFor([Values("older", "cancelled", "other server")] string which)
        {
            var (packages, prefab, _) = Item("Lock", Red, Green);
            var avatar = Avatar();
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            var receipt = GalleryInstaller.Installed(avatar).Single().receipt;
            string first = which == "older" ? "1.0.1" : "1.0.2";
            var offered = Asset(packages[1], prefab, first);
            bool ended = false, together = false;
            GalleryInstaller.Download = async (_, __, ___, cancellation) =>
            {
                try { await Task.Delay(-1, cancellation); }
                catch (OperationCanceledException) { await Task.Delay(500); ended = true; throw; }
                return null;
            };
            if (which == "other server") GalleryInstaller.Context = () => "http://127.0.0.1:4100/|11";
            var before = GalleryUpdates.Start(avatar, offered, receipt);
            yield return Until(() => before.stage == GalleryJob.Download);
            GalleryInstaller.Context = () => "https://api.orbiters.cc/|11";
            if (which == "cancelled") GalleryInstaller.Cancel(before);
            offered = Asset(packages[1], prefab, "1.0.2");
            var download = GalleryInstaller.Download;
            GalleryInstaller.Download = (j, path, progress, cancellation) => { together |= !ended; return download(j, path, progress, cancellation); };
            job = GalleryUpdates.Start(avatar, offered, receipt);
            Assert.AreNotSame(before, job);
            Assert.AreEqual("1.0.2", job?.version);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
            Assert.AreEqual(GalleryJob.Cancelled, before.stage);
            Assert.IsFalse(together, "one after the other");
            Assert.AreEqual("1.0.2", GalleryInstaller.Installed(avatar).Single().receipt.version);
        }

        // Painted by the person between the check, their yes and Unity's import (a trial on Windows, 2026-12): a yes is for the files
        // it named, as they were then. Asked again for the others, but never for good.
        [UnityTest] public IEnumerator AYesIsOnlyForTheFilesItNamed()
        {
            var (packages, prefab, texture) = Item("Glove", Red, Green);
            var avatar = Avatar();
            GalleryJob job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            string item = AssetDatabase.GUIDToAssetPath(prefab);
            void Resize(float size)
            {
                var root = PrefabUtility.LoadPrefabContents(item);
                root.transform.localScale = Vector3.one * size;
                PrefabUtility.SaveAsPrefabAsset(root, item); PrefabUtility.UnloadPrefabContents(root);
            }
            Resize(2);
            job = GalleryInstaller.Update(avatar, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(avatar).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            CollectionAssert.AreEqual(new[] { item }, job.questionLines, job.error);
            Paint(texture, Blue);
            GalleryInstaller.Answer(job, true);
            yield return Until(() => job.Terminal || job.Waiting);
            CollectionAssert.AreEqual(new[] { texture }, job.questionLines, job.stage);

            int yeses = 0;
            for (; job.Waiting && yeses < 20; yeses++)
            {
                Resize(3 + yeses);
                GalleryInstaller.Answer(job, true);
                yield return Until(() => job.Terminal || job.Waiting);
            }
            Assert.AreEqual(GalleryJob.Failed, job.stage, "something that keeps writing it ends it");
            Assert.Less(yeses, 10);
            GalleryInstaller.Retry(job);
            yield return Until(() => job.Terminal || job.Waiting);
            CollectionAssert.AreEqual(new[] { item }, job.questionLines, job.stage + " " + job.error);
            GalleryInstaller.Answer(job, true);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
        }

        // At the last moment before Unity's import, or while Unity unpacks it.
        [UnityTest] public IEnumerator AFilePaintedAsTheImportStartsIsNotReplaced([Values(false, true)] bool aFrameLater)
        {
            var (packages, prefab, texture) = Item("Boot", Red, Green);
            var avatar = Avatar();
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            byte[] painting = null;
            bool begun = false;
            void Now(GalleryJob changed)
            {
                if (begun || !changed.importing) return;
                begun = true;
                if (aFrameLater) EditorApplication.delayCall += Painted; else Painted();
            }
            void Painted() { Paint(texture, Blue); painting = File.ReadAllBytes(texture); }
            GalleryJournal.Changed += Now;
            try
            {
                job = GalleryInstaller.Update(avatar, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(avatar).Single().receipt);
                yield return Until(() => painting != null && (job.Terminal || job.Waiting));
            }
            finally { GalleryJournal.Changed -= Now; }
            if (!aFrameLater) Assert.AreEqual("conflicts", job.waiting, job.stage + " " + job.error);
            CollectionAssert.AreEqual(painting, File.ReadAllBytes(texture));
        }

        // Another file of the person's at the item's path, under its own GUID: Unity writes over it as well.
        [UnityTest] public IEnumerator AnotherFileAtTheSamePathIsAskedAbout()
        {
            var (packages, prefab, texture) = Item("Veil", Red);
            // (The GUID is one the project never had: of a deleted file Unity still knows where it was.)
            string brooch = folder + "/Brooch.prefab", package = Path.Combine(temp, "Brooch.unitypackage");
            var made = GameObject.CreatePrimitive(PrimitiveType.Cube);
            PrefabUtility.SaveAsPrefabAsset(made, brooch); UnityEngine.Object.DestroyImmediate(made);
            Paint(texture, Red);
            var packed = File.ReadAllBytes(texture);
            TestPackages.Export(new[] { brooch, texture }, package, unknown: texture);
            prefab = AssetDatabase.AssetPathToGUID(brooch);
            Paint(texture, Blue);
            var painting = File.ReadAllBytes(texture);
            var avatar = Avatar();
            var job = Start(avatar, Asset(package, prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual("conflicts", job.waiting, job.stage + " " + job.error);
            CollectionAssert.AreEqual(new[] { texture }, job.questionLines);
            CollectionAssert.AreEqual(painting, File.ReadAllBytes(texture));
            GalleryInstaller.Answer(job, true);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
            CollectionAssert.AreEqual(packed, File.ReadAllBytes(texture), "Unity did write over it");
        }

        // An item of files made for each version, whatever they are. Gone from the project after.
        private string[] Versions(string name, int count, string[] files, Action<int> make)
        {
            var packages = new List<string>();
            for (int i = 0; i < count; i++)
            {
                make(i);
                AssetDatabase.SaveAssets(); AssetDatabase.Refresh();
                packages.Add(Path.Combine(temp, name + i + ".unitypackage"));
                TestPackages.Export(files, packages.Last());
            }
            foreach (string file in files) AssetDatabase.DeleteAsset(file);
            return packages.ToArray();
        }

        // A creator's test of a package downloads nothing, so nothing made the folder yet that the copy to import goes to. The copy
        // is gone when the import fails, and a retry makes it again.
        [UnityTest] public IEnumerator ALocalPackageIsImportedWithoutADownloadFolder()
        {
            var (packages, prefab, texture) = Item("Scarf", Red);
            MyAvatar first = Avatar(), second = Avatar("Second");
            GalleryJob Local(MyAvatar avatar) => GalleryInstaller.StartLocal(avatar, "Scarf", packages[0], UnityPackageFiles.FileHash(packages[0]), Asset(packages[0], prefab).fit.variants[0].manifest, "default", null, 0);
            var job = Local(first);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
            Assert.IsTrue(AssetDatabase.DeleteAsset(texture));
            DirectoryAssert.DoesNotExist(GalleryApi.StagingFolder);
            void Stop(GalleryJob changed) { if (changed.importing) throw new IOException("Stopped by the test"); }
            GalleryJournal.Changed += Stop;
            try
            {
                job = Local(second);
                yield return Until(() => job.Terminal || job.Waiting);
            }
            finally { GalleryJournal.Changed -= Stop; }
            Assert.AreEqual((GalleryJob.Failed, "Stopped by the test"), (job.stage, job.error));
            CollectionAssert.IsEmpty(Directory.GetFiles(GalleryApi.StagingFolder));
            GalleryInstaller.Retry(job);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
            FileAssert.Exists(texture);
            CollectionAssert.IsEmpty(Directory.GetFiles(GalleryApi.StagingFolder));
        }

        // Changed in Unity's Inspector and not saved, on the prefab or on a material kept inside it: the file on disk is still the item's.
        [UnityTest] public IEnumerator AnEditThatIsNotSavedYetIsAskedAbout([Values(false, true)] bool inside)
        {
            string item = folder + "/Cuff.prefab", prefab = null;
            var packages = Versions("Cuff", 2, new[] { item }, version =>
            {
                var made = GameObject.CreatePrimitive(PrimitiveType.Cube);
                made.transform.localPosition = Vector3.up * version;
                PrefabUtility.SaveAsPrefabAsset(made, item); UnityEngine.Object.DestroyImmediate(made);
                prefab = AssetDatabase.AssetPathToGUID(item);
                if (inside && !AssetDatabase.LoadAssetAtPath<Material>(item)) AssetDatabase.AddObjectToAsset(new Material(Shader.Find("Standard")), item);
            });
            Vector3 Value() => inside ? (Vector3)AssetDatabase.LoadAssetAtPath<Material>(item).mainTextureScale : AssetDatabase.LoadAssetAtPath<GameObject>(item).transform.localScale;
            var avatar = Avatar();
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            var before = Value();
            var transform = AssetDatabase.LoadAssetAtPath<GameObject>(item).transform; var material = AssetDatabase.LoadAssetAtPath<Material>(item);
            if (inside) material.mainTextureScale *= 2; else transform.localScale *= 2;
            EditorUtility.SetDirty(inside ? (UnityEngine.Object)material : transform);
            var onDisk = File.ReadAllBytes(item);
            job = GalleryInstaller.Update(avatar, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(avatar).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual("conflicts", job.waiting, job.stage + " " + job.error);
            CollectionAssert.AreEqual(new[] { item }, job.questionLines);
            GalleryInstaller.Answer(job, false);
            Assert.AreEqual(before * 2, Value());
            CollectionAssert.AreEqual(onDisk, File.ReadAllBytes(item), "nothing was changed");
            job = GalleryInstaller.Update(avatar, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(avatar).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            GalleryInstaller.Answer(job, true);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
            Assert.AreEqual((before, Vector3.up), (Value(), AssetDatabase.LoadAssetAtPath<GameObject>(item).transform.localPosition));
        }

        // Unity marks some files as edited by itself (a trial with N4N0, 2026-12: its shader and custom render textures), before the
        // check or right before the import: no edit, no question. Nor is there one about a file the package leaves as it is, on an update
        // or for another avatar: an edit of it that is not saved stays.
        [UnityTest] public IEnumerator AMarkWithoutAnEditIsNoQuestion([Values(false, true)] bool onAnother)
        {
            string item = folder + "/Wand.prefab", shader = folder + "/Wand.shader", pictures = folder + "/Wand.asset", texture = folder + "/Wand.png", prefab = null;
            var packages = Versions("Wand", 2, new[] { item, shader, pictures, texture }, version =>
            {
                File.WriteAllText(shader, "Shader \"Hidden/Test/Wand\" { SubShader { Pass { } } } // " + version);
                Paint(texture, version == 0 ? Red : Green);
                if (version == 0)
                {
                    var made = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    PrefabUtility.SaveAsPrefabAsset(made, item); UnityEngine.Object.DestroyImmediate(made);
                    prefab = AssetDatabase.AssetPathToGUID(item);
                    AssetDatabase.CreateAsset(new CustomRenderTexture(16, 16), pictures);
                }
                var picture = AssetDatabase.LoadAssetAtPath<CustomRenderTexture>(pictures);
                picture.updatePeriod = version; EditorUtility.SetDirty(picture);
            });
            void Mark() { foreach (string path in new[] { shader, pictures, texture }) EditorUtility.SetDirty(AssetDatabase.LoadMainAssetAtPath(path)); }
            void Now(GalleryJob changed) { if (changed.importing) Mark(); }
            MyAvatar first = Avatar(), second = Avatar("Second");
            var job = Start(first, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);

            Mark();
            var edited = AssetDatabase.LoadAssetAtPath<GameObject>(item).transform;
            edited.localScale = Vector3.one * 2; EditorUtility.SetDirty(edited);
            GalleryJournal.Changed += Now;
            try
            {
                job = onAnother ? Start(second, Asset(packages[0], prefab))
                    : GalleryInstaller.Update(first, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(first).Single().receipt);
                yield return Until(() => job.Terminal || job.Waiting);
            }
            finally { GalleryJournal.Changed -= Now; }
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionLines.FirstOrDefault() ?? job.error);
            Assert.AreEqual(0, job.again, "checked once");
            Assert.AreEqual(onAnother ? 0f : 1f, AssetDatabase.LoadAssetAtPath<CustomRenderTexture>(pictures).updatePeriod);
            Assert.AreEqual(Vector3.one * 2, AssetDatabase.LoadAssetAtPath<GameObject>(item).transform.localScale);
        }

        // The person keeps the item's texture elsewhere, perhaps with a file of their own at its old place: updated where it is.
        [UnityTest] public IEnumerator AMovedFileIsUpdatedWhereItIs([Values(false, true)] bool ownFileThere)
        {
            var (packages, prefab, texture) = Item("Kite", Red, Green);
            var avatar = Avatar();
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            string moved = folder + "/Moved.png";
            Assert.AreEqual("", AssetDatabase.MoveAsset(texture, moved));
            byte[] own = null;
            if (ownFileThere) { Paint(texture, Blue); own = File.ReadAllBytes(texture); }
            job = GalleryInstaller.Update(avatar, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(avatar).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionLines.FirstOrDefault() ?? job.error);
            Assert.AreEqual(UnityPackageFiles.AssetHashes(packages[1])[AssetDatabase.AssetPathToGUID(moved)], UnityPackageFiles.FileHash(moved));
            Assert.AreEqual(ownFileThere, File.Exists(texture));
            if (ownFileThere) CollectionAssert.AreEqual(own, File.ReadAllBytes(texture));
        }

        // Something writes it again and again: the end says which file.
        [UnityTest] public IEnumerator AFileThatKeepsBeingWrittenIsNamed()
        {
            var (packages, prefab, texture) = Item("Fan", Red, Green);
            var avatar = Avatar();
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            int writes = 0;
            void Now(GalleryJob changed) { if (changed.importing) File.SetLastWriteTimeUtc(texture, DateTime.UtcNow.AddMinutes(++writes)); }
            GalleryJournal.Changed += Now;
            try
            {
                job = GalleryInstaller.Update(avatar, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(avatar).Single().receipt);
                yield return Until(() => job.Terminal || job.Waiting);
            }
            finally { GalleryJournal.Changed -= Now; }
            Assert.AreEqual(GalleryJob.Failed, job.stage, job.questionSummary);
            StringAssert.StartsWith(texture + " kept changing", job.error);
        }

        // Unity in the background: the settings VRChat asks for wait while an installation is at work, not while one asks.
        [UnityTest] public IEnumerator NoSettingsAreFixedWhileAnInstallationIsAtWork()
        {
            var (packages, prefab, _) = Item("Pearl", Red);
            string skin = folder + "/Skin.png";
            Paint(skin, Blue);
            var avatar = Avatar();
            var material = new Material(Shader.Find("Standard")) { mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(skin) };
            var body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            body.transform.SetParent(avatar.transform);
            body.GetComponent<Renderer>().sharedMaterial = material;
            var feature = OrbitersFeatures.Find(VrchatImportSettings.Feature);
            string choice = feature.PrefKey;
            var waiting = SessionState.GetIntArray(VrchatImportSettings.WaitingKey, Array.Empty<int>());
            feature.PrefKey = "Orbiters.MyAvatar.Tests.NoChoice";
            SessionState.SetIntArray(VrchatImportSettings.WaitingKey, Array.Empty<int>());
            try
            {
                Assert.IsTrue(VrchatImportSettings.Await(avatar, VrchatImportSettings.Inspect(avatar.gameObject)));
                var asset = Asset(packages[0], prefab);
                GalleryInstaller.Download = async (_, __, ___, cancellation) => { await Task.Delay(-1, cancellation); return null; };
                var job = Start(avatar, asset);
                yield return Until(() => job.stage == GalleryJob.Download || job.Terminal || job.Waiting);
                VrchatImportSettings.FixInBackground(100, active: true);
                VrchatImportSettings.FixInBackground(100, active: false);
                Assert.IsFalse(VrchatImportSettings.FixInBackground(110, active: false));
                CollectionAssert.AreEqual(new[] { skin }, VrchatImportSettings.Inspect(avatar.gameObject).StreamingMips);
                GalleryInstaller.Cancel(job);
                yield return Until(() => job.Terminal);
                Assert.IsTrue(VrchatImportSettings.FixInBackground(120, active: false));
            }
            finally
            {
                VrchatImportSettings.FixInBackground(0, active: true);
                SessionState.SetIntArray(VrchatImportSettings.WaitingKey, waiting);
                feature.PrefKey = choice;
                UnityEngine.Object.DestroyImmediate(material);
            }
        }

        // An earlier version's record lists a file it only found there; the same version on a second avatar makes no proof of it.
        [UnityTest] public IEnumerator AnEarlierVersionsRecordIsNoProofForASecondAvatar()
        {
            var (packages, prefab, texture) = Item("Mitt", Red, Green);
            Paint(texture, Red);
            File.WriteAllText(texture + ".meta", MetaOf(packages[0], texture));
            AssetDatabase.Refresh();
            var job = Start(Avatar(), Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
            var fields = Newtonsoft.Json.Linq.JObject.FromObject(GalleryLedger.Entries.Single());
            fields["preexisting"] = new Newtonsoft.Json.Linq.JArray();
            ((Newtonsoft.Json.Linq.JArray)fields["files"]).Add(Newtonsoft.Json.Linq.JObject.FromObject(GalleryInstaller.FileRecord(GalleryLedger.ProjectRoot, AssetDatabase.AssetPathToGUID(texture), texture)));
            fields.Remove("found"); fields.Remove("server");
            GalleryLedger.Record(fields.ToObject<GalleryLedger.Entry>());
            var second = Avatar("Second");
            job = Start(second, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
            job = GalleryInstaller.Update(second, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(second).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual("conflicts", job.waiting, job.stage + " " + job.error);
        }

        // Unity was closed at the import, before it wrote a file: checked again, not gone on with.
        [UnityTest] public IEnumerator AFilePaintedWhileUnityWasClosedAtTheImportIsAskedAbout([Values(false, true)] bool begun)
        {
            var (packages, prefab, texture) = Item("Mask", Red, Green);
            var avatar = Avatar();
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            // Another import is under way: this one comes to its import and waits.
            const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var queue = typeof(UnityPackageImport).GetField("Imports", Any).GetValue(null);
            var gate = (SemaphoreSlim)queue.GetType().GetField("gate", Any).GetValue(queue);
            string saved, staged = Path.Combine(temp, "staged.unitypackage");
            Assert.IsTrue(gate.Wait(0));
            try
            {
                job = GalleryInstaller.Update(avatar, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(avatar).Single().receipt);
                yield return Until(() => job.stage == GalleryJob.Import || job.Terminal || job.Waiting);
                Assert.AreEqual(GalleryJob.Import, job.stage, job.questionSummary ?? job.error);
                saved = Newtonsoft.Json.JsonConvert.SerializeObject(job);
                File.Copy(job.packagePath, staged);
                GalleryInstaller.Cancel(job);
                yield return Until(() => job.Terminal);
            }
            finally { gate.Release(); }
            Paint(texture, Blue);
            var painting = File.ReadAllBytes(texture);
            job = Newtonsoft.Json.JsonConvert.DeserializeObject<GalleryJob>(saved);
            job.packagePath = job.importPath = staged; job.importing = begun; job.session = "an earlier one";
            GalleryJournal.Save(job);
            GalleryInstaller.Resume();
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual("conflicts", job.waiting, job.stage + " " + job.error);
            GalleryInstaller.Answer(job, false);
            Assert.AreEqual(GalleryJob.Cancelled, job.stage);
            CollectionAssert.AreEqual(painting, File.ReadAllBytes(texture));
        }

        // Released versions recorded what a file held at that moment, painted or not: no proof that it is the item's own.
        [UnityTest] public IEnumerator AnEarlierVersionsRecordOfAPaintingIsNoProof()
        {
            var (packages, prefab, texture) = Item("Ruff", Red, Green, new Color32(9, 9, 9, 255));
            var avatar = Avatar();
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            Paint(texture, Blue);
            var entry = GalleryLedger.Entries.Single();
            foreach (var file in entry.files.Concat(entry.replaced)) { file.settings = null; if (file.path == texture) file.hash = UnityPackageFiles.FileHash(texture); }
            string record = Newtonsoft.Json.JsonConvert.SerializeObject(entry);
            var fields = Newtonsoft.Json.Linq.JObject.Parse(record);
            fields.Remove("found"); fields.Remove("server");
            GalleryLedger.Record(fields.ToObject<GalleryLedger.Entry>());
            job = GalleryInstaller.Update(avatar, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(avatar).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual("conflicts", job.waiting, job.stage + " " + job.error);
            var painting = File.ReadAllBytes(texture);
            GalleryInstaller.Answer(job, false);
            Assert.AreEqual(GalleryJob.Cancelled, job.stage);
            CollectionAssert.AreEqual(painting, File.ReadAllBytes(texture), "no keeps it");
            job = GalleryInstaller.Update(avatar, Asset(packages[1], prefab, "1.0.1"), GalleryInstaller.Installed(avatar).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            CollectionAssert.AreEqual(new[] { texture }, job.questionLines, job.stage + " " + job.error);
            // One yes settles it. (Read-only stays so.)
            string[] both = { texture, texture + ".meta" };
            foreach (string path in both) File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
            try
            {
                GalleryInstaller.Answer(job, true);
                yield return Until(() => job.Terminal || job.Waiting);
                Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
                foreach (string path in both) Assert.IsTrue(new FileInfo(path).IsReadOnly, path);
            }
            finally { foreach (string path in both) File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly); }
            // From here on the record is one to go by.
            job = GalleryInstaller.Update(avatar, Asset(packages[2], prefab, "1.0.2"), GalleryInstaller.Installed(avatar).Single().receipt);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
        }

        // Started again while one is under way: gone on with only when it is the same, else it makes room; never the one being
        // cancelled, nor another server's.
        [UnityTest] public IEnumerator AnotherVersionIsNotTakenForTheOneUnderWay()
        {
            var (packages, prefab, _) = Item("Ring", Red, Green);
            var avatar = Avatar();
            GalleryJob Downloading(string version)
            {
                var asset = Asset(packages[0], prefab, version);
                GalleryInstaller.Download = async (_, __, ___, cancellation) => { await Task.Delay(-1, cancellation); return null; };
                return Start(avatar, asset);
            }
            var older = Downloading("1.0.0");
            older.request = "request-1";
            var newer = Downloading("1.0.1");
            Assert.AreNotSame(older, newer);
            Assert.AreEqual(("1.0.1", "request-1"), (newer.version, newer.request), "the request goes on with it");
            yield return Until(() => older.Terminal);
            Assert.AreEqual(GalleryJob.Cancelled, older.stage);
            Assert.AreSame(newer, GalleryJournal.For(newer.avatar, 9401), "the card shows the one under way");

            GalleryInstaller.Context = () => "http://127.0.0.1:4100/|11";
            var elsewhere = Downloading("1.0.1");
            Assert.AreNotSame(newer, elsewhere, "another item, on the other server");
            Assert.IsFalse(newer.cancelRequested);
            GalleryInstaller.Cancel(elsewhere);
            GalleryInstaller.Context = () => "https://api.orbiters.cc/|11";

            GalleryInstaller.Cancel(newer);
            var last = Start(avatar, Asset(packages[1], prefab, "1.0.1"));
            Assert.AreNotSame(newer, last);
            yield return Until(() => GalleryJournal.All.All(j => j.Terminal || j.Waiting));
            Assert.AreEqual(GalleryJob.Complete, last.stage, last.questionSummary ?? last.error);
            Assert.AreEqual(1, GalleryInstaller.Installed(avatar).Count);
        }

        // Its question left open, the item put on by hand, and the question answered days later: no second copy, and the request
        // is done. Asked for beside one put on by hand, it is added.
        [UnityTest] public IEnumerator AQuestionAnsweredLaterAddsNoSecondCopy()
        {
            var (packages, prefab, texture) = Item("Star", Red);
            var asset = Asset(packages[0], prefab);
            var job = Start(Avatar("First"), asset);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);
            Paint(texture, Blue);
            var avatar = Avatar("Second");
            job = Start(avatar, asset);
            job.request = "request-" + Guid.NewGuid().ToString("N");
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual("conflicts", job.waiting, job.error);
            var requests = new GallerySetupRequests();
            Assert.AreEqual("running", requests.Status(job.request).state);
            PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(prefab)), avatar.transform);
            GalleryInstaller.Answer(job, true);
            Assert.AreEqual(GalleryJob.Cancelled, job.stage, "it is on already");
            Assert.AreEqual(1, avatar.transform.childCount);
            Assert.AreEqual(("done", "Gallery Item", ""), requests.Status(job.request));

            job = Start(avatar, asset);
            yield return Until(() => job.Terminal || job.Waiting);
            GalleryInstaller.Answer(job, true);
            yield return Until(() => job.Terminal);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);
        }

        // The copies of an item of one mesh on the avatar, whoever put them there.
        private static int Copies(MyAvatar avatar) => avatar.GetComponentsInChildren<MeshRenderer>(true).Length;

        private static void DragIn(string prefab, MyAvatar avatar) =>
            PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(prefab)), avatar.transform);

        // An update asks about a painted texture. Meanwhile the person deletes the old copy and drags the new one in, then answers, or Orbiters -
        // N4N0 looks or asks again: one copy. With the old one still there it is updated, and with none there the new one is added.
        [UnityTest] public IEnumerator AnUpdateAnsweredLaterAddsNoSecondCopy([Values("answered", "looked at", "asked again", "the old one kept", "none by hand")] string how)
        {
            var (packages, prefab, texture) = Item("Crown", Red, Green);
            var avatar = Avatar();
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);
            Paint(texture, Blue);
            var painting = File.ReadAllBytes(texture);
            var offered = Asset(packages[1], prefab, "1.0.1");
            job = GalleryInstaller.Update(avatar, offered, GalleryInstaller.Installed(avatar).Single().receipt);
            tokens.Add(job.request = "request-" + Guid.NewGuid().ToString("N"));
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual("conflicts", job.waiting, job.error);
            bool kept = how == "the old one kept", none = how == "none by hand";
            if (!kept) foreach (var old in GalleryInstaller.Installed(avatar).Single().attachments) UnityEngine.Object.DestroyImmediate(old.gameObject);
            if (!none) DragIn(prefab, avatar);
            Assert.AreEqual(kept ? 2 : none ? 0 : 1, Copies(avatar));
            var requests = new GallerySetupRequests();
            if (how == "looked at") Assert.AreEqual(("done", "Gallery Item", ""), requests.Status(job.request));
            else if (how == "asked again")
            {
                GallerySetupRequests.Detail = _ => Task.FromResult(offered);
                string token = requests.Start(avatar.gameObject, 9401, null); tokens.Add(token);
                yield return Until(() => requests.Status(token).state != "running");
                Assert.AreEqual(("done", "Gallery Item", ""), requests.Status(token));
            }
            else GalleryInstaller.Answer(job, true);
            yield return Until(() => GalleryJournal.All.All(j => j.Terminal));
            Assert.AreEqual(kept || none ? GalleryJob.Complete : GalleryJob.Cancelled, job.stage, job.error ?? job.status);
            Assert.AreEqual(kept ? 2 : 1, Copies(avatar));
            Assert.AreEqual(kept || none ? 1 : 0, GalleryInstaller.Installed(avatar).Count(i => i.receipt.version == "1.0.1"));
            if (!kept && !none) CollectionAssert.AreEqual(painting, File.ReadAllBytes(texture), "nothing was imported");
        }

        // Orbiters - N4N0 asks for an item the avatar has by hand: done. A second copy is the gallery's Add, which still adds it, also
        // when it is answered after such a request.
        [UnityTest] public IEnumerator ARequestForAnItemPutOnByHandIsDoneAndASecondCopyIsTheGallerysAdd()
        {
            var (packages, prefab, texture) = Item("Cape", Red);
            var asset = Asset(packages[0], prefab);
            var job = Start(Avatar("First"), asset);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);
            Paint(texture, Blue);
            var avatar = Avatar("Second");
            DragIn(prefab, avatar);
            GallerySetupRequests.Detail = _ => Task.FromResult(asset);
            var requests = new GallerySetupRequests();
            IEnumerator Requested()
            {
                string token = requests.Start(avatar.gameObject, 9401, null); tokens.Add(token);
                yield return Until(() => requests.Status(token).state != "running");
                Assert.AreEqual(("done", "Gallery Item", ""), requests.Status(token));
                Assert.AreEqual(1, Copies(avatar));
            }
            yield return Requested();
            Assert.IsTrue(GalleryJournal.All.All(j => j.Terminal), "nothing was begun");

            job = Start(avatar, asset);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual("conflicts", job.waiting, job.error);
            yield return Requested();
            Assert.AreEqual("conflicts", job.waiting, "the second copy is still to be had");
            GalleryInstaller.Answer(job, true);
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
            Assert.AreEqual(2, Copies(avatar));
        }

        // Unity started again since the question: its avatar is another object now, followed all the same.
        [UnityTest] public IEnumerator AQuestionFromBeforeUnityStartedAgainFollowsItsScene()
        {
            var (packages, prefab, texture) = Item("Tie", Red);
            Paint(texture, Blue);
            File.WriteAllText(texture + ".meta", MetaOf(packages[0], texture));
            AssetDatabase.Refresh();
            var avatar = Avatar();
            EditorSceneManager.SaveScene(scene);
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Waiting || job.Terminal);
            Assert.AreEqual("conflicts", job.waiting, job.error);
            job.session = "an earlier one"; job.instance = 0;
            GalleryInstaller.Resume();
            yield return Until(() => job.session == GalleryInstaller.Session, 10);
            EditorSceneManager.SaveScene(scene, folder + "/Another.unity");
            GalleryInstaller.Answer(job, true);
            yield return Until(() => job.Terminal || job.status.StartsWith("Waiting for "));
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error ?? job.status);
        }

        // An update that failed, of a version since replaced by a newer one or on the other server, is begun anew.
        [UnityTest] public IEnumerator AFailedUpdateOfAnOlderVersionStartsAnew()
        {
            var (packages, prefab, _) = Item("Belt", Red, Green);
            var avatar = Avatar();
            var job = Start(avatar, Asset(packages[0], prefab));
            yield return Until(() => job.Terminal || job.Waiting);
            Assert.AreEqual(GalleryJob.Complete, job.stage, job.error);
            foreach (var (version, server) in new[] { ("1.0.1", "https://api.orbiters.cc/|11"), ("1.0.2", "http://127.0.0.1:4100/|11") })
            {
                var receipt = GalleryInstaller.Installed(avatar).Single().receipt;
                GalleryJournal.Save(new GalleryJob
                {
                    id = Guid.NewGuid().ToString("N"), avatar = GalleryInstaller.AvatarId(avatar), instance = avatar.GetInstanceID(), session = GalleryInstaller.Session, avatarName = avatar.name,
                    scenePath = scene.path, assetId = 9401, assetName = "Gallery Item", version = version, updateOf = receipt.installId, stage = GalleryJob.Failed, context = server,
                });
                string offered = version == "1.0.1" ? "1.0.2" : "1.0.3";
                job = GalleryUpdates.Start(avatar, Asset(packages[1], prefab, offered), receipt);
                Assert.AreEqual(offered, job?.version);
                yield return Until(() => job.Terminal || job.Waiting);
                Assert.AreEqual(GalleryJob.Complete, job.stage, job.questionSummary ?? job.error);
            }
        }

        // The .meta a package has for a file: the project's file gets its GUID.
        private static string MetaOf(string package, string path)
        {
            string guid = UnityPackageIndex.Read(package).Entries.Single(e => e.Path == path).Guid, meta = null;
            UnityPackageReader.Read(package, null, record => { if (record.Guid == guid && record.Part == UnityPackageReader.Part.Meta) meta = System.Text.Encoding.UTF8.GetString(record.ReadAll()); });
            return meta;
        }
    }
}
