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

        [SetUp] public void SetUp()
        {
            folder = "Assets/MyAvatarSetupEndsTest-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            temp = Path.Combine(Path.GetTempPath(), "MyAvatarSetupEnds-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            LibraryStore.Override = Path.Combine(temp, "Library");
            GalleryJournal.ResetForTests();
            download = GalleryInstaller.Download; context = GalleryInstaller.Context; signedIn = GalleryInstaller.SignedIn;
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
            GalleryInstaller.Download = download; GalleryInstaller.Context = context; GalleryInstaller.SignedIn = signedIn;
            foreach (string token in tokens) SessionState.EraseString(Pending + token);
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
        private (string[] packages, string prefab, string texture) Item(string name, params Color32[] versions)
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
                packages.Add(Path.Combine(temp, name + packages.Count + ".unitypackage"));
                AssetDatabase.SaveAssets();
                TestPackages.Export(new[] { prefab, texture }, packages.Last());
            }
            string guid = AssetDatabase.AssetPathToGUID(prefab);
            AssetDatabase.DeleteAsset(prefab); AssetDatabase.DeleteAsset(texture);
            return (packages.ToArray(), guid, texture);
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
