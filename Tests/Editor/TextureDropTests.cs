using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Orbiters.MyAvatar.Editor.Tests
{
    // A dropped texture pack, however its creator laid it out: nested folders, files that are not textures, the same map in
    // several sizes, formats or variants, archives holding only textures, and what the drop field and the log say about it.
    public sealed class TextureDropTests
    {
        private string temp;

        [SetUp] public void SetUp()
        {
            temp = Path.Combine(Path.GetTempPath(), "MyAvatarTextureDrop-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
        }

        [TearDown] public void TearDown()
        {
            if (!Directory.Exists(temp)) return;
            // A junction is removed as the link it is (not through it) before the folder goes.
            foreach (string dir in Directory.GetDirectories(temp, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
                if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) Directory.Delete(dir, false);
            Directory.Delete(temp, true);
        }

        // Creates the files (relative to the temp folder) with a few bytes each; returns the first one's folder.
        private string Files(params string[] names)
        {
            foreach (var name in names)
            {
                string path = Path.Combine(temp, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });
            }
            return temp;
        }

        private static List<string> Used(TextureImport.TextureSet set) =>
            set.files.Select((f, i) => (set.folders[i].Length > 0 ? set.folders[i] + "/" : "") + Path.GetFileName(f)).ToList();

        [Test] public void NestedFoldersAreReadAndOtherFilesLeftOut()
        {
            Files("Pack/Body/Body_BaseColor.png", "Pack/Body/Maps/Body_Normal.tga", "Pack/Hair/Hair_BaseColor.jpg", "Pack/Body.blend", "Pack/Body.spp",
                "Pack/Body2.spp", "Pack/readme.txt", "Pack/.DS_Store", "Pack/__MACOSX/Body/._Body_BaseColor.png");
            var set = TextureImport.Expand(new[] { Path.Combine(temp, "Pack") });
            CollectionAssert.AreEquivalent(new[] { "Body/Body_BaseColor.png", "Body/Maps/Body_Normal.tga", "Hair/Hair_BaseColor.jpg" }, Used(set));
            Assert.AreEqual(2, set.others[".spp"]);
            Assert.AreEqual(1, set.others[".blend"]);
            Assert.AreEqual(1, set.others[".txt"]);
            Assert.That(set.census.depth, Is.EqualTo(2));
            Assert.That(set.census.files, Is.EqualTo(7), "hidden files and macOS folders are not counted");
            StringAssert.Contains("4 files that are not textures (2 .spp, 1 .blend and 1 .txt)", set.Summary());
        }

        [Test] public void PsdTiffAndBmpAreTexturesAndTheFlatCopyOfAnImageWins()
        {
            Files("Pack/Body_BaseColor.psd", "Pack/Body_BaseColor.png", "Pack/Body_Normal.tif", "Pack/Eyes.bmp", "Pack/Glow.exr");
            var set = TextureImport.Expand(new[] { Path.Combine(temp, "Pack") });
            CollectionAssert.AreEquivalent(new[] { "Body_BaseColor.png", "Body_Normal.tif", "Eyes.bmp" }, Used(set));
            Assert.AreEqual(1, set.copies);
            Assert.AreEqual(1, set.others[".exr"], "HDR images are not read");
        }

        // 2K is kept (what Unity imports by default), else the closest size above, else the largest below.
        [Test] public void OneSizeOfEachMapIsKept()
        {
            Files("Pack/2K/Body_BaseColor.png", "Pack/4K/Body_BaseColor.png", "Pack/8K/Body_BaseColor.png",
                "Pack/Body_Normal_4K.png", "Pack/Body_Normal_1K.png", "Pack/Eyes_512.png", "Pack/Eyes_256.png");
            var set = TextureImport.Expand(new[] { Path.Combine(temp, "Pack") });
            CollectionAssert.AreEquivalent(new[] { "2K/Body_BaseColor.png", "Body_Normal_4K.png", "Eyes_512.png" }, Used(set));
            Assert.AreEqual(4, set.sizes);
            StringAssert.Contains("Used the 2K, 4K and 512 px version where a texture came in several sizes (4 other sizes left out).", set.Summary());
        }

        [Test] public void OneVariantIsUsedWholeAndTheOthersAreNamed()
        {
            Files("Pack/Red/Body_BaseColor.png", "Pack/Red/Body_Emission.png", "Pack/Blue/Body_BaseColor.png", "Pack/Blue/Body_Normal.png",
                "Pack/Default/Body_BaseColor.png", "Pack/Body_Normal.png");
            var set = TextureImport.Expand(new[] { Path.Combine(temp, "Pack") });
            // The variant named like a default is used; the others are left out whole, their own maps included.
            CollectionAssert.AreEquivalent(new[] { "Default/Body_BaseColor.png", "Body_Normal.png" }, Used(set));
            Assert.AreEqual(4, set.variants);
            StringAssert.Contains("“Blue” and “Red” left out", set.Summary());
            StringAssert.Contains("drop one of those folders on its own", set.Summary());
        }

        [Test] public void WithoutADefaultTheFirstVariantByNameIsUsed()
        {
            Files("Pack/Green/Fur.png", "Pack/Blue/Fur.png");
            var set = TextureImport.Expand(new[] { Path.Combine(temp, "Pack") });
            CollectionAssert.AreEquivalent(new[] { "Blue/Fur.png" }, Used(set));
            StringAssert.Contains("Used the “Blue” variant; “Green” left out (1 image)", set.Summary());
        }

        // "Hair/BaseColor.png" and "Body/BaseColor.png" are the textures of two parts, not variants of one.
        [Test] public void FoldersNamedAfterPartsAreAllKept()
        {
            Files("Pack/Hair/BaseColor.png", "Pack/Body/BaseColor.png", "Pack/Tentacles/BaseColor.png");
            var namesPart = TextureMatching.NamesPart(new List<TextureSlot> { new TextureSlot { materialName = "Tentacle_Mat", renderers = new List<string> { "Tentacles" } } });
            var set = TextureImport.Expand(new[] { Path.Combine(temp, "Pack") }, namesPart);
            Assert.AreEqual(3, set.files.Count, string.Join(", ", Used(set)));
            Assert.That(namesPart("Red"), Is.False);
            Assert.That(namesPart("Hair 4K"), Is.True, "common part names count without the avatar naming them");
        }

        [Test] public void ImagesPastTheLimitAreLeftOutAndSaid()
        {
            Files(Enumerable.Range(0, TextureImport.MaxFiles + 6).Select(i => "Pack/Part" + i.ToString("00") + "_BaseColor.png").ToArray());
            var set = TextureImport.Expand(new[] { Path.Combine(temp, "Pack") });
            Assert.AreEqual(TextureImport.MaxFiles, set.files.Count);
            Assert.AreEqual(6, set.overLimit);
            StringAssert.Contains("6 images past the limit of " + TextureImport.MaxFiles + " textures", set.Summary());
        }

        [Test] public void FoldersTooDeepAreNotReadAndThatIsSaid()
        {
            Files("Pack/a/b/c/d/e/f/g/Deep.png", "Pack/Shallow.png");
            var set = TextureImport.Expand(new[] { Path.Combine(temp, "Pack") });
            CollectionAssert.AreEquivalent(new[] { "Shallow.png" }, Used(set));
            Assert.That(set.census.partial, Is.True);
            StringAssert.Contains(TextureImport.MaxDepth + " folder levels deep", set.Summary());
        }

        [Test] public void PreviewsInAFolderAreLeftOutButNotWhenDroppedOnTheirOwn()
        {
            Files("Pack/Body.png", "Pack/Preview.png", "Pack/Screenshot 1.jpg");
            var set = TextureImport.Expand(new[] { Path.Combine(temp, "Pack") });
            CollectionAssert.AreEquivalent(new[] { "Body.png" }, Used(set));
            Assert.AreEqual(2, set.previews);
            var alone = TextureImport.Expand(new[] { Path.Combine(temp, "Pack", "Preview.png") });
            Assert.AreEqual(1, alone.files.Count);
        }

        // Files dropped one by one (or opened from an archive) from several folders are named by the folders below the one
        // they share, as if that folder had been dropped.
        [Test] public void LooseFilesFromSeveralFoldersKeepTheirFolderNames()
        {
            Files("Pack/Hair/BaseColor.png", "Pack/Body/BaseColor.png");
            var set = TextureImport.Expand(new[] { Path.Combine(temp, "Pack", "Hair", "BaseColor.png"), Path.Combine(temp, "Pack", "Body", "BaseColor.png") },
                name => name == "Hair" || name == "Body");
            CollectionAssert.AreEquivalent(new[] { "Hair/BaseColor.png", "Body/BaseColor.png" }, Used(set));
        }

        [Test] public void AFolderWithoutTexturesSaysWhatItHolds()
        {
            Files("Pack/Body.blend", "Pack/Body.spp", "Pack/Hair.spp", "Pack/Hair.sbsar");
            var error = Assert.Throws<DropRefused>(() => TextureImport.Expand(new[] { Path.Combine(temp, "Pack") }));
            Assert.AreEqual("This folder holds 2 .spp, 1 .blend and 1 .sbsar files and no " + TextureImport.FormatNames + " image. Export the textures as PNG, then drop them again.",
                error.Message);
        }

        [Test] public void AFolderWithOnlyAZipSaysToUnzipIt()
        {
            Files("Pack/Textures.zip");
            var error = Assert.Throws<DropRefused>(() => TextureImport.Expand(new[] { Path.Combine(temp, "Pack") }));
            StringAssert.Contains("1 .zip file and no", error.Message);
            StringAssert.Contains("Unzip it first, or export the textures as PNG", error.Message);
        }

        [Test] public void AFolderWithOnlyPreviewsOrNothingSaysSo()
        {
            Files("Pack/Preview.png");
            Directory.CreateDirectory(Path.Combine(temp, "Empty"));
            var previews = Assert.Throws<DropRefused>(() => TextureImport.Expand(new[] { Path.Combine(temp, "Pack") }));
            Assert.AreEqual("This folder holds no texture My Avatar can use: its only images are 1 preview or screenshot image.", previews.Message);
            var empty = Assert.Throws<DropRefused>(() => TextureImport.Expand(new[] { Path.Combine(temp, "Empty") }));
            Assert.AreEqual("This folder holds no files.", empty.Message);
        }

        // A ZIP of a texture pack goes the accessory way (it may hold a model): nested folders deeper than models are looked
        // for still give their images, and what is neither is counted by extension for the field.
        [Test] public void AZipOfNestedTexturesGivesItsImages()
        {
            string zip = Path.Combine(temp, "Pack.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
                foreach (var name in new[] { "Pack/Textures/Body/2K/PNG/Body_BaseColor.png", "Pack/Textures/Body/2K/PNG/Body_Normal.png", "Pack/Source/Body.spp", "Pack/preview.jpg" })
                    using (var stream = archive.CreateEntry(name).Open()) stream.Write(new byte[] { 1, 2, 3, 4 }, 0, 4);
            string staging = Path.Combine(AccessoryImport.Staging, "texture-drop-" + Guid.NewGuid().ToString("N"));
            try
            {
                Assert.That(AccessoryImport.HoldsAccessory(new[] { zip }, AccessoryImport.ProjectRoot), Is.True);
                var drop = AccessoryImport.Expand(new[] { zip }, AccessoryImport.ProjectRoot, staging);
                CollectionAssert.AreEquivalent(new[] { "Body_BaseColor.png", "Body_Normal.png" }, drop.images.Select(Path.GetFileName));
                CollectionAssert.AreEquivalent(new[] { ".spp" }, drop.others);
                Assert.That(drop.models.Count + drop.assets.Count + drop.packages.Count, Is.Zero);
                StringAssert.Contains("only 1 .spp file.", AccessoryService.NothingToPutOn(drop));
                // The images then make a texture set named by their folders inside the archive.
                var set = TextureImport.Expand(drop.images);
                CollectionAssert.AreEquivalent(new[] { "Body_BaseColor.png", "Body_Normal.png" }, set.files.Select(Path.GetFileName));
            }
            finally { AccessoryImport.DeleteStaging(staging); }
        }

        // A texture folder with a Blender source beside it stays a texture drop; one with an FBX goes the accessory way.
        [Test] public void ABlendBesideTexturesKeepsTheTextureRoute()
        {
            Files("Pack/Body.png", "Pack/Body.blend", "Other/Body.png", "Other/Body.fbx");
            Assert.That(AccessoryImport.HoldsAccessory(new[] { Path.Combine(temp, "Pack") }, AccessoryImport.ProjectRoot), Is.False);
            Assert.That(AccessoryImport.HoldsAccessory(new[] { Path.Combine(temp, "Other") }, AccessoryImport.ProjectRoot), Is.True);
        }

        // The event names kinds from a closed list and a reason code, never what a file or a message is called.
        [Test] public void TheDropEventCarriesNoNames()
        {
            Files("Pack/Hair/Hair_BaseColor.png", "Pack/Body_BaseColor.png", "Pack/Secret Name.blend", "Pack/odd.My Long Name", "Pack/Mira.miraclub", "Pack/Mira Commission.png");
            var listing = TextureImport.List(new[] { Path.Combine(temp, "Pack") });
            Assert.AreEqual("2 folders, 6 files (.blend 1, .png 3, other 2), 1 level deep", listing.census.ToString());
            var record = new DropRecord { census = listing.census.ToString(), applied = 1, unmatched = 1, ignored = 2,
                reason = DropLog.ReasonOf(new InvalidOperationException("Unity could not load 'Mira Commission.png'")) };
            string line = DropLog.Write(record);
            StringAssert.Contains("route: textures · 1 applied, 1 unmatched, 2 ignored · reason: error", line);
            foreach (var name in new[] { "Mira", "miraclub", "Secret", "Long Name", "Hair_BaseColor", temp })
                StringAssert.DoesNotContain(name, line);
            Assert.IsNull(DropLog.Write(record), "a drop's event is sent once");
            var free = new DropRecord { census = "1 folder", reason = "Mira Commission.png could not load" };
            StringAssert.EndsWith("reason: other", DropLog.Write(free), "free text is never sent as a reason");
            Assert.AreEqual("no-images", DropLog.ReasonOf(new DropRefused("no-images", "This folder holds 2 .mira files")));
        }

        // A link (junction) inside a dropped folder leads elsewhere on the disk: neither walker follows it, and it is said.
        [Test] public void LinksInsideADropAreNotFollowed()
        {
            Files("Pack/Body.png", "Elsewhere/Secret.png", "Elsewhere/Library.mtl");
            File.WriteAllText(Path.Combine(temp, "Elsewhere", "Library.mtl"), "map_Kd Secret.png\n");
            if (!Junction(Path.Combine(temp, "Pack", "Linked"), Path.Combine(temp, "Elsewhere"))) Assert.Ignore("No junction could be made here.");
            File.WriteAllText(Path.Combine(temp, "Pack", "Model.obj"), "mtllib Linked/Library.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
            var set = TextureImport.Expand(new[] { Path.Combine(temp, "Pack") });
            CollectionAssert.AreEquivalent(new[] { "Body.png" }, Used(set));
            Assert.AreEqual(1, set.census.links);
            StringAssert.Contains("1 link to other places on the disk", set.Summary());
            string staging = Path.Combine(AccessoryImport.Staging, "texture-drop-" + Guid.NewGuid().ToString("N"));
            try
            {
                var drop = AccessoryImport.Expand(new[] { Path.Combine(temp, "Pack") }, AccessoryImport.ProjectRoot, staging);
                CollectionAssert.AreEquivalent(new[] { "Body.png" }, drop.images.Select(Path.GetFileName));
                Assert.AreEqual(1, drop.links);
                Assert.That(drop.companions, Is.Empty, "an OBJ's library reached through a link is not brought along");
            }
            finally { AccessoryImport.DeleteStaging(staging); }
        }

        private static bool Junction(string link, string target)
        {
            try
            {
                using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                    { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }))
                    process.WaitForExit(10000);
                return Directory.Exists(link) && (File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0;
            }
            catch (Exception) { return false; }
        }

        // Every entry counts against the bound as it is listed, hidden ones too: a folder of more entries is read in part.
        [Test] public void HiddenEntriesCountAgainstTheBound()
        {
            string pack = Path.Combine(temp, "Pack");
            Directory.CreateDirectory(pack);
            for (int i = 0; i < TextureImport.MaxEntries + 10; i++) File.WriteAllBytes(Path.Combine(pack, ".cache" + i.ToString("00000")), new byte[0]);
            var listing = TextureImport.List(new[] { pack });
            Assert.That(listing.census.partial, Is.True);
            string staging = Path.Combine(AccessoryImport.Staging, "texture-drop-" + Guid.NewGuid().ToString("N"));
            try
            {
                Files(Enumerable.Range(0, 30).Select(i => "Many/Part" + i.ToString("00") + ".txt").ToArray());
                for (int i = 0; i < TextureImport.MaxEntries; i++) File.WriteAllBytes(Path.Combine(temp, "Many", "f" + i.ToString("00000") + ".dat"), new byte[0]);
                var drop = AccessoryImport.Expand(new[] { Path.Combine(temp, "Many") }, AccessoryImport.ProjectRoot, staging);
                Assert.That(drop.partial, Is.True, "the accessory route stops at the same bound");
                Assert.That(drop.others.Count, Is.LessThanOrEqualTo(TextureImport.MaxEntries));
            }
            finally { AccessoryImport.DeleteStaging(staging); }
        }

        // The listing made once for the census also routes the drop.
        [Test] public void OneListingRoutesTheDrop()
        {
            Files("Pack/Body.png", "Pack/Body.blend", "Other/Hat/Hat.fbx");
            Assert.That(AccessoryImport.HoldsAccessory(TextureImport.List(new[] { Path.Combine(temp, "Pack") })), Is.False);
            Assert.That(AccessoryImport.HoldsAccessory(TextureImport.List(new[] { Path.Combine(temp, "Other") })), Is.True);
        }

        // Sibling folders named by a map's role are two maps of one texture, not variants of it.
        [Test] public void RoleFoldersAreTwoMapsNotVariants()
        {
            Files("Pack/Albedo/Body.png", "Pack/Normal/Body.png");
            var set = TextureImport.Expand(new[] { Path.Combine(temp, "Pack") });
            CollectionAssert.AreEquivalent(new[] { "Albedo/Body.png", "Normal/Body.png" }, Used(set));
            Assert.AreEqual(0, set.variants + set.copies + set.sizes);
            Assert.AreEqual("normal", TextureImport.Role("Body.png", new[] { "Normal" }));
            Assert.AreEqual("color", TextureImport.Role("Body.png", new[] { "Albedo" }));
            Assert.AreEqual("unknown", TextureImport.Role("Body.png", new[] { "HairColor" }), "a part named with a role word is not a role folder");
        }

        [Test] public void LongNamesAreShortenedToFitWindows()
        {
            string root = "C:/" + new string('p', 120);
            const string folder = "Assets/Orbiters/MyAvatar/Textures/0123456789abcdef0123456789abcdef";
            string name = new string('n', 150) + "_BaseColor.png", other = new string('n', 150) + "_Normal.png";
            var taken = new HashSet<string>();
            string first = TextureImport.FitName(root, folder, name, taken.Contains); taken.Add(first);
            string second = TextureImport.FitName(root, folder, other, taken.Contains);
            string again = TextureImport.FitName(root, folder, name, taken.Contains);
            foreach (var asset in new[] { first, second, again })
            {
                Assert.That(root.Length + 1 + asset.Length + ".meta".Length, Is.LessThanOrEqualTo(259), asset);
                StringAssert.StartsWith(folder + "/nnnn", asset);
                StringAssert.EndsWith(".png", asset);
            }
            Assert.That(new[] { first, second, again }.Distinct().Count(), Is.EqualTo(3));
            Assert.AreEqual(folder + "/Body.png", TextureImport.FitName(root, folder, "Body.png", taken.Contains), "a short name stays as it is");
            Assert.IsNull(TextureImport.FitName("C:/" + new string('p', 230), folder, "Body.png", taken.Contains), "no room for any name");
        }

        // A drop that fails midway takes back what it moved into the project.
        [UnityTest] public IEnumerator AFailedImportLeavesNothingBehind()
        {
            Files("Pack/Body_BaseColor.png", "Pack/Body_Normal.png");
            foreach (var file in Directory.GetFiles(Path.Combine(temp, "Pack"))) File.WriteAllBytes(file, new UnityEngine.Texture2D(2, 2).EncodeToPNG());
            string batch = Guid.NewGuid().ToString("N"), folder = TextureImport.DropFolder + batch;
            int moves = 0;
            TextureImport.BeforeMove = _ => { if (++moves == 2) throw new IOException("disk full"); };
            try
            {
                var import = TextureImport.ImportAsync(Directory.GetFiles(Path.Combine(temp, "Pack")).OrderBy(f => f).ToArray(), "Assets/Orbiters/MyAvatar/" + batch, (_, __) => { }, CancellationToken.None);
                while (!import.IsCompleted) yield return null;
                Assert.That(import.IsFaulted, Is.True);
                Assert.That(UnityEditor.AssetDatabase.IsValidFolder(folder), Is.False, "the batch's folder and its first texture are gone");
                Assert.That(File.Exists(Path.Combine(AccessoryImport.ProjectRoot, folder, "Body_BaseColor.png")), Is.False);
            }
            finally
            {
                TextureImport.BeforeMove = null;
                if (UnityEditor.AssetDatabase.IsValidFolder(folder)) UnityEditor.AssetDatabase.DeleteAsset(folder);
            }
        }

        // A texture pack's package brings only the textures the drop uses: one size of each map, the rest never imported.
        [UnityTest] public IEnumerator ATexturePackageImportsOnlyWhatIsUsed()
        {
            string file = Package("Pack", ("Assets/Pack/2K/Body_BaseColor.png", "a"), ("Assets/Pack/4K/Body_BaseColor.png", "b"), ("Assets/Pack/Body_Normal.png", "c"),
                ("Assets/Pack/Readme.txt", "Thanks"));
            var review = AccessoryImport.ReviewAsync(file, Path.Combine(temp, "review"), CancellationToken.None);
            while (!review.IsCompleted) yield return null;
            Assert.That(review.IsFaulted, Is.False, review.Exception?.ToString());
            Assert.That(review.Result.texturesOnly, Is.True);
            var drop = new AccessoryImport.Drop();
            var keep = AccessoryImport.KeepTexturesAsync(review.Result, drop, null, CancellationToken.None);
            while (!keep.IsCompleted) yield return null;
            Assert.That(keep.IsFaulted, Is.False, keep.Exception?.ToString());
            var kept = AccessoryImport.ReadPackage(review.Result.package.path).Entries.Select(e => e.Path).ToList();
            CollectionAssert.AreEquivalent(new[] { "Assets/Pack/2K/Body_BaseColor.png", "Assets/Pack/Body_Normal.png" }, kept);
            Assert.AreEqual(2, review.Result.images.Count);
            StringAssert.Contains("only the textures used were imported", drop.notes.Single());
        }

        // Found on a real avatar (MasculineCanine): a locked Poiyomi material whose tags another tool had rewritten failed the
        // whole drop. Its locked shader's name still says where it came from; and a material that really can't be edited
        // keeps its textures waiting, saying why, while the drop's other materials are applied.
        [Test] public void ALockedMaterialNeitherBlocksTheDropNorHidesWhy()
        {
            string folder = "Assets/MyAvatarLockedTest-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            UnityEditor.AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            var root = new GameObject("Locked avatar");
            try
            {
                Shader Locked(string name, string file)
                {
                    File.WriteAllText(Path.Combine(AccessoryImport.ProjectRoot, folder, file),
                        "Shader \"" + name + "\" { Properties { _MainTex (\"Texture\", 2D) = \"white\" {} } SubShader { Pass { } } }");
                    UnityEditor.AssetDatabase.ImportAsset(folder + "/" + file);
                    return UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>(folder + "/" + file);
                }
                var fromStandard = new Material(Locked("Hidden/Locked/Standard/0456", "Recoverable.shader"));
                Assert.AreEqual(Shader.Find("Standard"), Orbiters.Toolkit.Editor.MaterialSurfaceMaps.OriginalShader(fromStandard), "the locked shader's name gives its original");
                UnityEngine.Object.DestroyImmediate(fromStandard);

                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
                Material Part(string name, Shader shader)
                {
                    var part = GameObject.CreatePrimitive(PrimitiveType.Quad); part.name = name; part.transform.SetParent(root.transform, false);
                    var material = new Material(shader) { name = name };
                    UnityEditor.AssetDatabase.CreateAsset(material, folder + "/" + name + ".mat");
                    part.GetComponent<Renderer>().sharedMaterial = material;
                    return material;
                }
                var hair = Part("Hair", Shader.Find("Standard"));
                var body = Part("Body", Locked("Hidden/Locked/Nowhere Shader/0123", "Lost.shader"));
                var avatar = root.AddComponent<MyAvatar>();
                File.WriteAllBytes(Path.Combine(AccessoryImport.ProjectRoot, folder, "Color.png"), new Texture2D(2, 2).EncodeToPNG());
                UnityEditor.AssetDatabase.ImportAsset(folder + "/Color.png");
                var texture = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(folder + "/Color.png");
                var onHair = new TextureEntry { texture = texture, fileName = "Hair.png", role = "color", material = hair, property = "_MainTex" };
                var onBody = new TextureEntry { texture = texture, fileName = "Body.png", role = "color", material = body, property = "_MainTex" };
                int applied = TextureChanges.Apply(avatar, new List<TextureEntry> { onHair, onBody }, folder + "/Batch");
                Assert.AreEqual(1, applied);
                Assert.That(onHair.applied, Is.True);
                Assert.That(onBody.applied, Is.False);
                StringAssert.Contains("Body uses a locked (optimized) shader whose original can't be found", onBody.reason);
                Assert.AreEqual("Body", onBody.suggestedMaterialName, "it stays listed under its material, to place once unlocked");
            }
            finally
            {
                foreach (var c in root.GetComponentsInChildren<Component>(true)) UnityEditor.Undo.ClearUndo(c);
                UnityEngine.Object.DestroyImmediate(root);
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
                UnityEditor.AssetDatabase.DeleteAsset(folder);
            }
        }

        // A .unitypackage: a gzipped tar of <guid>/pathname and <guid>/asset entries.
        private string Package(string name, params (string path, string content)[] assets)
        {
            string file = Path.Combine(temp, name + ".unitypackage");
            using (var stream = new GZipStream(File.Create(file), CompressionMode.Compress))
            {
                foreach (var (path, content) in assets)
                {
                    string guid = Guid.NewGuid().ToString("N");
                    Entry(stream, guid + "/pathname", Encoding.UTF8.GetBytes(path));
                    Entry(stream, guid + "/asset", Encoding.UTF8.GetBytes(content));
                }
                stream.Write(new byte[1024], 0, 1024);
            }
            return file;
        }

        private static void Entry(Stream stream, string name, byte[] data)
        {
            var header = new byte[512];
            Encoding.ASCII.GetBytes(name).CopyTo(header, 0);
            Encoding.ASCII.GetBytes(Convert.ToString(data.Length, 8).PadLeft(11, '0')).CopyTo(header, 124);
            header[156] = (byte)'0';
            for (int i = 148; i < 156; i++) header[i] = 32;
            Encoding.ASCII.GetBytes(Convert.ToString(header.Sum(b => (int)b), 8).PadLeft(6, '0') + "\0 ").CopyTo(header, 148);
            stream.Write(header, 0, 512);
            stream.Write(data, 0, data.Length);
            int pad = (512 - data.Length % 512) % 512;
            stream.Write(new byte[pad], 0, pad);
        }

        // Only the model the avatar is made from is left out of a drop, by its bytes, not by its name: another "Model.obj" stays.
        [UnityTest] public IEnumerator OnlyTheAvatarsOwnModelIsLeftOut()
        {
            const string obj = "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n";
            string folder = "Assets/MyAvatarOwnModel-" + Guid.NewGuid().ToString("N").Substring(0, 8), model = folder + "/Model.obj";
            UnityEditor.AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
            File.WriteAllText(Path.Combine(AccessoryImport.ProjectRoot, model), obj);
            UnityEditor.AssetDatabase.ImportAsset(model);
            var instance = (GameObject)UnityEditor.PrefabUtility.InstantiatePrefab(UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(model));
            try
            {
                var avatar = instance.AddComponent<MyAvatar>();
                CollectionAssert.AreEqual(new[] { model }, AccessoryService.OwnModels(avatar));
                Files("Copy/Model.obj", "Other/Model.obj");
                File.WriteAllText(Path.Combine(temp, "Copy", "Model.obj"), obj);
                File.WriteAllText(Path.Combine(temp, "Other", "Model.obj"), obj + "v 0 0 1\n");
                string copy = Path.Combine(temp, "Copy", "Model.obj").Replace('\\', '/'), other = Path.Combine(temp, "Other", "Model.obj").Replace('\\', '/');
                var drop = new AccessoryImport.Drop { models = new List<string> { copy, other }, assets = new List<string> { model } };
                var task = AccessoryService.LeaveOutOwnModelAsync(avatar, drop, CancellationToken.None);
                while (!task.IsCompleted) yield return null;
                Assert.That(task.IsFaulted, Is.False, task.Exception?.ToString());
                CollectionAssert.AreEqual(new[] { other }, drop.models, "a different creator's Model.obj is kept");
                Assert.That(drop.assets, Is.Empty, "the avatar's own asset is left out");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(instance);
                UnityEditor.AssetDatabase.DeleteAsset(folder);
            }
        }

        // A texture-only archive whose textures fail to import ends with its own outcome, not the previous drop's.
        [UnityTest] public IEnumerator ATextureOnlyArchiveReportsItsOwnOutcome()
        {
            string zip = Path.Combine(temp, "Pack.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
                using (var stream = archive.CreateEntry("Pack/Body_BaseColor.png").Open()) stream.Write(new byte[] { 1, 2, 3, 4 }, 0, 4);
            var root = new GameObject("Drop avatar");
            var lines = new List<string>();
            Action<string> listen = lines.Add;
            DropLog.Written += listen;
            try
            {
                var avatar = root.AddComponent<MyAvatar>();
                // What an earlier drop left on the avatar must not be counted for this one.
                avatar.textures.Add(new TextureEntry { fileName = "Earlier.png", sourceKey = "earlier", applied = true });
                var zone = new DropZone(DropZone.Anything, _ => { }, new UnityEngine.UIElements.VisualElement[0], _ => { });
                var section = new AccessoriesSection(avatar, new AccessoriesSection.Host
                {
                    Run = work => work(), AiOn = () => false, SetAi = _ => { }, Background = _ => { }, Zone = zone,
                    ApplyTextures = (_, __, ___) => Task.FromException<TextureDrops.Result>(new InvalidOperationException("Unity could not load Mira.png")),
                });
                try
                {
                    var record = new DropRecord { census = "1 folder", route = "accessory" };
                    var drop = section.Drop(new[] { zip }, record);
                    while (!drop.IsCompleted) yield return null;
                    Assert.That(lines.Count, Is.EqualTo(1), string.Join("\n", lines));
                    StringAssert.Contains("route: accessory, then textures · 0 applied, 0 unmatched", lines[0]);
                    StringAssert.EndsWith("reason: texture-import-failed", lines[0]);
                }
                finally { section.Detach(); }
            }
            finally { DropLog.Written -= listen; UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test] public void KindsAreDescribedMostCommonFirst()
        {
            var counts = new Dictionary<string, int> { [".txt"] = 1, [".spp"] = 6, [".blend"] = 2, [".a"] = 1, [".b"] = 1, [".c"] = 1 };
            Assert.AreEqual("6 .spp, 2 .blend, 1 .a, 1 .b and 2 others", TextureImport.Census.Describe(counts));
        }
    }
}
