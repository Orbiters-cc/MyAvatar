using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.Storage;
using UnityEditor;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor
{
    // What an accessory drop contains once folders and archives are opened, and the import of what is not in the project yet.
    internal static class AccessoryImport
    {
        internal const string Folder = "Assets/Orbiters/MyAvatar/Accessories";
        internal const int MaxDocChars = 4000, MaxDocs = 6;
        // A text file larger than this is not a readme (a log, exported data): it is skipped without being read.
        internal const long MaxDocBytes = 1024 * 1024;
        // What the archives of one drop may expand to on disk: a clothing ZIP with its textures fits well within these.
        internal const int MaxArchiveEntries = 20000;
        internal const long MaxArchiveBytes = 4L * 1024 * 1024 * 1024;
        // What a package may name: its tar records (four per asset at most) and their pathnames together. An accessory with
        // its textures and variants holds a few thousand files.
        internal const int MaxPackageRecords = 40000;
        internal const long MaxPackageNameBytes = 4L * 1024 * 1024;
        private static readonly string[] Models = { ".fbx", ".obj" };
        private static readonly string[] Docs = { ".txt", ".md" };
        // What an OBJ's material libraries may bring along: images Unity imports as textures, nothing else.
        private static readonly string[] MaterialLibraries = { ".mtl" };
        private static readonly string[] MapImages = { ".png", ".jpg", ".jpeg", ".tga", ".bmp", ".tif", ".tiff", ".psd", ".gif", ".exr", ".hdr" };
        // MTL statements naming an image: every "map_…" plus the older names without the prefix.
        private static readonly string[] MapStatements = { "map_", "bump", "disp", "decal", "refl", "norm" };
        // Folders are read this deep for models and packages; below that (a texture pack's part / variant / size folders),
        // only for images, as deep as a texture drop reads.
        internal const int MaxItemDepth = 3;

        [Serializable]
        internal sealed class Doc { public string name, text; }

        /// <summary>A file an external model names and needs beside it once copied, like an OBJ's material library.</summary>
        [Serializable]
        internal sealed class Companion { public string model, path; }

        [Serializable]
        internal sealed class Drop
        {
            public List<string> packages = new List<string>(), assets = new List<string>(), models = new List<string>(), images = new List<string>();
            public List<Companion> companions = new List<Companion>();
            /// <summary>Setup scenes from outside the project: copied in to be read (<see cref="AccessoryScenes.CopyScenes"/>).</summary>
            public List<string> scenes = new List<string>();
            public List<Doc> docs = new List<Doc>();
            public List<string> refused = new List<string>();
            /// <summary>Source files that are not Unity models (.blend, .max): shown with the accessories, never with textures.</summary>
            public List<string> sources = new List<string>();
            /// <summary>The extensions of the files that are none of the above (a .blend, a Substance file): never names.</summary>
            public List<string> others = new List<string>();
            /// <summary>What a texture result of this drop also says (what a texture-only package left out).</summary>
            public List<string> notes = new List<string>();
            /// <summary>Warnings from reading setup scenes in this drop (<see cref="AccessoryScenes.Expand"/>).</summary>
            public List<string> sceneNotes = new List<string>();
            /// <summary>Links (symbolic links, junctions) inside the drop, not followed.</summary>
            public int links;
            /// <summary>More than <see cref="TextureImport.MaxEntries"/> files and folders: the rest was not read.</summary>
            public bool partial;
            /// <summary>This drop's own folder for opened archives, removed once the drop is done.</summary>
            public string staging;
        }

        /// <summary>A reviewed package: its copy in the drop's folder holding only the entries reviewed, and that copy's hash.</summary>
        [Serializable]
        internal sealed class Package { public string name, path, sha256; }

        /// <summary>What importing a package would do, read from its copy before anything is imported.</summary>
        internal sealed class Review
        {
            public string name;
            /// <summary>What to import; null when nothing is (refused, or only files for Packages/).</summary>
            public Package package;
            /// <summary>Why it is not imported at all, or what was left out of it.</summary>
            public string refused, note;
            public List<string> code = new List<string>();
            /// <summary>GUIDs of the prefabs, models and setup scenes it brings.</summary>
            public List<string> guids = new List<string>();
            /// <summary>GUIDs of the textures it brings: the drop's textures when it brings nothing to put on.</summary>
            public List<string> images = new List<string>();
            /// <summary>Those textures' GUIDs and paths in the package.</summary>
            public List<(string guid, string path)> imageEntries = new List<(string, string)>();
            /// <summary>It brings only textures (with their materials and readmes): a texture pack.</summary>
            public bool texturesOnly;
            public List<UnityPackagePreview.Change> replaced = new List<UnityPackagePreview.Change>();
            public List<Doc> docs = new List<Doc>();
        }

        // Opened archives of one drop, nested ones included, share these limits.
        private sealed class Budget : ArchiveBudget
        {
            public int archives;
            /// <summary>Setup scenes met, read up to <see cref="AccessoryScenes.MaxScenes"/>.</summary>
            public int scenes;
            /// <summary>Files and folders read, opened archives' included.</summary>
            public int walked;
            public Budget() : base(MaxArchiveEntries, MaxArchiveBytes, MaxArchiveBytes, 0, "drop") { }
        }

        /// <summary>
        /// Whether a drop holds clothes or accessories (packages, archives, prefabs, models, setup scenes), not only textures: in what was
        /// dropped, or in its folders <see cref="MaxItemDepth"/> levels deep. Read from the drop's one listing.
        /// </summary>
        internal static bool HoldsAccessory(TextureImport.Listing listing) =>
            listing.items.Any(item => (item.folders == null || item.folders.Length < MaxItemDepth) && ItemFile(item.path));

        /// <summary>The same, listing the drop first (background thread).</summary>
        internal static bool HoldsAccessory(IEnumerable<string> paths, string projectRoot) =>
            HoldsAccessory(TextureImport.List(paths.Select(p => Absolute(p, projectRoot))));

        private static bool ItemFile(string path)
        {
            string ext = Ext(path);
            return ext == ".unitypackage" || ext == ".zip" || ext == ".prefab" || ext == ".unity" || Models.Contains(ext);
        }

        // What a texture pack's package may hold besides textures: their materials, readmes, and folders.
        private static bool TexturePackFile(string path)
        {
            string ext = Ext(path);
            return ext.Length == 0 || TextureImport.Supported(path) || ext == ".mat" || ext == ".pdf" || Docs.Contains(ext);
        }

        // Background thread: no Unity API. Archives open into the drop's own staging folder.
        internal static Drop Expand(string[] paths, string projectRoot, string staging)
        {
            var drop = new Drop { staging = staging };
            var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var budget = new Budget();
            foreach (var raw in paths)
            {
                // What a model brings along must be inside what was dropped: the folder, or the folder of a dropped file.
                string path = Absolute(raw, projectRoot);
                Add(drop, path, Directory.Exists(path) ? path : Path.GetDirectoryName(path), projectRoot, staging, parents, budget, 0);
            }
            // A prefab or model dropped alone often has its README next to it or one folder up.
            foreach (var parent in parents)
            {
                var dir = parent;
                for (int level = 0; level < 2 && dir != null && (level == 0 || IsBelowAssets(dir, projectRoot)); level++, dir = Path.GetDirectoryName(dir))
                    foreach (var file in SafeFiles(dir).Where(f => Docs.Contains(Ext(f)))) AddDoc(drop.docs, Path.GetFileName(file), () => ReadDoc(file));
            }
            drop.assets = drop.assets.Distinct().ToList();
            if (drop.links > 0) drop.refused.Add($"{drop.links} link{(drop.links == 1 ? "" : "s")} to other places on the disk left out: My Avatar reads only what is really inside what you drop.");
            if (drop.partial) drop.refused.Add("Only the first " + TextureImport.MaxEntries.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " files and folders of this drop were read.");
            return drop;
        }

        private static void Add(Drop drop, string path, string root, string projectRoot, string staging, HashSet<string> parents, Budget budget, int depth)
        {
            // macOS archive metadata: "__MACOSX" folders and "._name" resource forks are not the files they are named after.
            if (Path.GetFileName(path) == "__MACOSX" || Path.GetFileName(path).StartsWith("._", StringComparison.Ordinal)) return;
            // Inside what was dropped, every entry counts against the drop's bound as it is read, and links (symbolic links,
            // junctions) lead elsewhere on the disk: they are counted and not followed.
            if (depth > 0)
            {
                if (++budget.walked > TextureImport.MaxEntries) { drop.partial = true; return; }
                if (IsLink(path)) { drop.links++; return; }
            }
            if (Directory.Exists(path))
            {
                if (depth > TextureImport.MaxDepth + 1) return;
                foreach (var entry in SafeEntries(path, TextureImport.MaxEntries - budget.walked + 1)) Add(drop, entry, root, projectRoot, staging, parents, budget, depth + 1);
                return;
            }
            if (!File.Exists(path)) return;
            string ext = Ext(path), name = Path.GetFileName(path);
            if (depth > MaxItemDepth + 1 && !TextureImport.Supported(path)) { drop.others.Add(ext); return; }
            string asset = ProjectPath(path, projectRoot);
            if (ext == ".unitypackage") drop.packages.Add(path);
            else if (ext == ".zip" && depth < 3)
            {
                var target = Path.Combine(staging, (++budget.archives).ToString());
                try { using (var zip = File.OpenRead(path)) SafeArchive.Extract(zip, target, budget: budget); }
                catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException)
                {
                    DeleteFolder(target);
                    drop.refused.Add(name + ": not opened. " + ZipProblem(ex));
                    return;
                }
                Add(drop, target, target, projectRoot, staging, parents, budget, depth + 1);
            }
            else if (ext == ".prefab")
            {
                if (asset != null) { drop.assets.Add(asset); if (depth == 0) parents.Add(Path.GetDirectoryName(path)); }
                else drop.refused.Add(name + ": a prefab outside the project needs the package it came with.");
            }
            else if (Models.Contains(ext))
            {
                if (asset != null) drop.assets.Add(asset);
                else
                {
                    drop.models.Add(path);
                    if (ext == ".obj") drop.companions.AddRange(ObjCompanions(path, root).Select(file => new Companion { model = path, path = file }));
                }
                if (depth == 0) parents.Add(Path.GetDirectoryName(path));
            }
            else if (TextureImport.Supported(path)) { if (!TextureImport.NotTexture.IsMatch(Path.GetFileNameWithoutExtension(name))) drop.images.Add(path); }
            else if (Docs.Contains(ext)) AddDoc(drop.docs, name, () => ReadDoc(path));
            else if (ext == ".blend" || ext == ".max" || ext == ".stl" || ext == ".ma" || ext == ".mb")
            {
                drop.sources.Add(name + ": a source file, not a Unity model. Export it as FBX first.");
                drop.others.Add(ext);
            }
            // A creator's setup scene: read for the items it holds once the drop is in the project (AccessoryScenes).
            else if (ext == ".unity")
            {
                if (++budget.scenes > AccessoryScenes.MaxScenes) drop.refused.Add($"{name}: left out, a drop reads {AccessoryScenes.MaxScenes} setup scenes at most.");
                else if (SafeLength(path) > AccessoryScenes.MaxSceneBytes) drop.refused.Add($"{name}: too large for a setup scene (over {AccessoryScenes.MaxSceneBytes / (1024 * 1024)} MB), not read.");
                else if (asset != null) drop.assets.Add(asset);
                else drop.scenes.Add(path);
                if (depth == 0) parents.Add(Path.GetDirectoryName(path));
            }
            else drop.others.Add(ext);
        }

        // Why a ZIP was not opened, in words that lead to the fix: a path too long for Windows says how much shorter the
        // project's folder must be; a damaged or unsafe archive says what is wrong with it; a file that can't be written
        // or read says so; only what isn't a ZIP is called that.
        internal static string ZipProblem(Exception ex) =>
            ex is PathTooLongException || ex is InvalidDataException ? ex.Message
            : ex is IOException || ex is UnauthorizedAccessException ? "It could not be extracted: " + ex.Message
            : "It is not a readable ZIP.";

        // The same for a .unitypackage: copied into the staging folder first, then read.
        internal static string PackageProblem(Exception ex) =>
            ex is PathTooLongException ? ex.Message
            : ex is IOException && !(ex is EndOfStreamException) || ex is UnauthorizedAccessException ? "It could not be read: " + ex.Message
            : "It is not a readable Unity package.";

        internal static void AddDoc(List<Doc> docs, string name, Func<string> read)
        {
            if (docs.Count >= MaxDocs || docs.Any(d => d.name == name)) return;
            try
            {
                var text = read();
                if (string.IsNullOrWhiteSpace(text)) return;
                docs.Add(new Doc { name = name, text = text.Length > MaxDocChars ? text.Substring(0, MaxDocChars) : text });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Only the part of a readme that is kept is read.
        internal static string ReadDoc(string path)
        {
            if (new FileInfo(path).Length > MaxDocBytes) return null;
            using (var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                var buffer = new char[MaxDocChars];
                int read = 0;
                for (int n; read < buffer.Length && (n = reader.Read(buffer, read, buffer.Length - read)) > 0;) read += n;
                return new string(buffer, 0, read);
            }
        }

        // Unity reads an OBJ's materials from the libraries its "mtllib" lines name, and their images from the map lines of
        // those, each relative to the file naming it. Only relative names of files inside what was dropped count, and only
        // .mtl libraries and images: a drop cannot bring anything else into the project this way.
        internal static List<string> ObjCompanions(string obj, string root)
        {
            var result = new List<string>();
            string inside = Full(root).TrimEnd('/') + "/";
            foreach (var names in Statements(obj, "mtllib"))
                foreach (var library in Named(obj, names, inside, MaterialLibraries, several: true).Where(l => !result.Contains(l)))
                {
                    result.Add(library);
                    foreach (var map in Statements(library, MapStatements))
                        result.AddRange(Named(library, map, inside, MapImages, several: false).Where(i => !result.Contains(i)));
                }
            return result;
        }

        // What follows the keyword on each line starting with one of them ("map_" stands for every keyword it begins).
        // Keywords are matched ignoring case, as exporters write them either way.
        private static List<string> Statements(string file, params string[] keywords)
        {
            var result = new List<string>();
            try
            {
                using (var reader = new StreamReader(file))
                    for (string line; (line = reader.ReadLine()) != null;)
                    {
                        int start = 0;
                        while (start < line.Length && char.IsWhiteSpace(line[start])) start++;
                        int end = start;
                        while (end < line.Length && !char.IsWhiteSpace(line[end])) end++;
                        if (end < line.Length && Starts(line, start, end - start, keywords)) result.Add(line.Substring(end).Trim());
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return result;
        }

        private static bool Starts(string line, int start, int length, string[] keywords)
        {
            foreach (var k in keywords)
                if ((k.EndsWith("_", StringComparison.Ordinal) ? length > k.Length : length == k.Length) &&
                    string.Compare(line, start, k, 0, k.Length, StringComparison.OrdinalIgnoreCase) == 0) return true;
            return false;
        }

        // The files a statement names, relative to the file holding it. Names may hold spaces: the whole text is tried first,
        // then, for "mtllib", each word as its own library, or, for a map, the longest ending after its options that exists.
        private static IEnumerable<string> Named(string from, string text, string inside, string[] extensions, bool several)
        {
            var whole = Resolve(from, text, inside, extensions);
            if (whole != null) return new[] { whole };
            var words = text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (several) return words.Select(w => Resolve(from, w, inside, extensions)).Where(p => p != null).ToList();
            for (int i = 1; i < words.Length; i++)
            {
                var file = Resolve(from, string.Join(" ", words.Skip(i)), inside, extensions);
                if (file != null) return new[] { file };
            }
            return Enumerable.Empty<string>();
        }

        private static string Resolve(string from, string name, string inside, string[] extensions)
        {
            name = name.Trim().Trim('"').Replace('\\', '/');
            try
            {
                if (name.Length == 0 || Path.IsPathRooted(name) || !extensions.Contains(Ext(name))) return null;
                string full = Full(Path.Combine(Path.GetDirectoryName(from), name));
                return full.StartsWith(inside, StringComparison.OrdinalIgnoreCase) && File.Exists(full) && !ThroughLink(inside, full) ? full : null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return null; }
        }

        // The package's entries without importing it, with the small text files kept to read its readmes.
        internal static UnityPackageIndex ReadPackage(string path) => UnityPackageIndex.Read(path, p => Docs.Contains(Ext(p)),
            maxExpandedBytes: MaxArchiveBytes, maxEntries: MaxPackageRecords, maxPathnameTotalBytes: MaxPackageNameBytes);

        /// <summary>
        /// Reads a package from a copy in <paramref name="folder"/>, and keeps for the import a copy holding only what may be
        /// imported: never its entries for Packages/ (VPM packages), which My Avatar leaves to package managers. The import
        /// checks the copy's hash, so what is imported is what the user was asked about.
        /// </summary>
        internal static async Task<Review> ReviewAsync(string source, string folder, CancellationToken cancellation, string name = null)
        {
            name = name ?? Path.GetFileName(source);
            var review = new Review { name = name };
            string copy = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".unitypackage");
            UnityPackageIndex index;
            UnityPackagePreview preview;
            try
            {
                index = await Task.Run(() => { Directory.CreateDirectory(folder); File.Copy(source, copy); return ReadPackage(copy); }, cancellation);
                if (index.UnsafePaths.Count > 0) { review.refused = name + ": not imported, it would write files outside Assets and Packages."; return review; }
                preview = await UnityPackagePreview.CreateAsync(copy, index, cancellation);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException)
            { review.refused = name + ": not imported. " + PackageProblem(ex); return review; }
            review.docs = PackageDocs(index);
            review.code = preview.CodeFiles;
            review.replaced = preview.Replaced;
            var imported = preview.Added.Concat(preview.Replaced).Concat(preview.Unchanged).ToList();
            review.guids = imported.Where(c => AccessoryCandidates.IsItem(c.PackagePath) || AccessoryScenes.IsScene(c.PackagePath)).Select(c => c.Guid).ToList();
            var images = imported.Where(c => TextureImport.Supported(c.PackagePath) && !TextureImport.NotTexture.IsMatch(Path.GetFileNameWithoutExtension(c.PackagePath))).ToList();
            review.images = images.Select(c => c.Guid).ToList();
            review.imageEntries = images.Select(c => (c.Guid, c.PackagePath)).ToList();
            review.texturesOnly = review.guids.Count == 0 && review.code.Count == 0 && images.Count > 0 && imported.All(c => TexturePackFile(c.PackagePath));
            if (preview.Skipped.Count > 0)
                review.note = $"{name}: {preview.Skipped.Count} file{(preview.Skipped.Count == 1 ? "" : "s")} for Packages/ left out. My Avatar never changes packages: install them with the VRChat Creator Companion.";
            if (imported.Count == 0) return review;
            string import = copy;
            if (preview.Skipped.Count > 0)
            {
                import = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".unitypackage");
                var keep = new HashSet<string>(imported.Select(c => c.Guid), StringComparer.OrdinalIgnoreCase);
                await Task.Run(() => UnityPackageFiles.CopyEntries(copy, import, keep), cancellation);
            }
            review.package = new Package { name = name, path = import, sha256 = await Task.Run(() => UnityPackageFiles.FileHash(import), cancellation) };
            return review;
        }

        /// <summary>
        /// For a texture pack's package in a drop that puts nothing on: keeps for the import only the textures the drop will use
        /// (<see cref="TextureImport.Select"/>: one size, format and variant of each map, <see cref="TextureImport.MaxFiles"/> at
        /// most), so the rest is never imported. Package entries carry no sizes, so the 1 GB bound is not applied here; the
        /// package itself is bounded by <see cref="MaxArchiveBytes"/>. Says in the drop's notes what was left out.
        /// </summary>
        internal static async Task KeepTexturesAsync(Review review, Drop drop, Func<string, bool> namesPart, CancellationToken cancellation)
        {
            if (!review.texturesOnly || review.package == null || review.imageEntries.Count == 0) return;
            var listing = new TextureImport.Listing();
            foreach (var (_, path) in review.imageEntries) listing.items.Add(new TextureImport.Listing.Item { path = path });
            TextureImport.TextureSet set;
            try { set = TextureImport.Select(listing, namesPart); }
            catch (DropRefused) { return; }
            var byPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (guid, path) in review.imageEntries) byPath[Path.GetFullPath(path)] = guid;
            var keep = new HashSet<string>(set.files.Select(f => byPath[f]), StringComparer.OrdinalIgnoreCase);
            if (keep.Count == review.imageEntries.Count) return;
            string source = review.package.path, reduced = Path.Combine(Path.GetDirectoryName(source), Guid.NewGuid().ToString("N") + ".unitypackage");
            await Task.Run(() => UnityPackageFiles.CopyEntries(source, reduced, keep), cancellation);
            review.package = new Package { name = review.package.name, path = reduced, sha256 = await Task.Run(() => UnityPackageFiles.FileHash(reduced), cancellation) };
            review.images = keep.ToList();
            review.imageEntries = review.imageEntries.Where(e => keep.Contains(e.guid)).ToList();
            string summary = set.Summary();
            if (summary != null) drop.notes.Add(review.name + ": only the textures used were imported. " + summary);
        }

        /// <summary>Whether the package to import is still the file the user was asked about.</summary>
        internal static async Task<bool> UnchangedAsync(Package package, CancellationToken cancellation)
        {
            if (package == null || !File.Exists(package.path)) return false;
            string hash;
            try { hash = await Task.Run(() => UnityPackageFiles.FileHash(package.path), cancellation); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
            return string.Equals(hash, package.sha256, StringComparison.OrdinalIgnoreCase);
        }

        internal static List<Doc> PackageDocs(UnityPackageIndex index)
        {
            var docs = new List<Doc>();
            foreach (var entry in index.Entries.Where(e => e.Content != null)) AddDoc(docs, Path.GetFileName(entry.Path), () => Encoding.UTF8.GetString(entry.Content));
            return docs;
        }

        /// <summary>Removes a drop's opened archives. Only folders inside the staging folder are ever deleted.</summary>
        internal static void DeleteStaging(string staging)
        {
            if (string.IsNullOrEmpty(staging)) return;
            string root = Path.GetFullPath(Staging).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, full;
            try { full = Path.GetFullPath(staging); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return; }
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && full.Length > root.Length) DeleteFolder(full);
        }

        // Background thread. Leftovers of drops that never finished (Unity closed, no Inspector after a resumed drop), except
        // those a pending choice still offers.
        internal static void SweepStaging(string staging, ICollection<string> keep)
        {
            foreach (var dir in SafeDirectories(staging))
                if (!keep.Contains(Path.GetFullPath(dir)) && Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow.AddDays(-7)) DeleteFolder(dir);
        }

        private static void DeleteFolder(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Imports share a gate with other Orbiters tools; the caller persists its job before a script can reload Unity.
        internal static Task ImportPackageAsync(string path, CancellationToken cancellation, Action starting = null) =>
            UnityPackageImport.ImportAsync(path, cancellation, starting);

        /// <summary>
        /// The drop is over (put on, dismissed, failed): the items it saved from setup scenes that were never put on
        /// (<paramref name="added"/> were) go now; the models it copied, and the items put on and since undone, go once
        /// nothing uses them, those worn stay as long as they are (<see cref="GeneratedAssets"/>).
        /// </summary>
        internal static void ReleaseCopies(string batch, ICollection<string> added)
        {
            string folder = Folder + "/" + batch;
            if (string.IsNullOrEmpty(batch) || !AssetDatabase.IsValidFolder(folder)) return;
            AccessoryScenes.RemoveUnused(batch, added ?? new string[0]);
            GeneratedAssets.Track(AssetDatabase.FindAssets("", new[] { folder }).Select(AssetDatabase.GUIDToAssetPath).Append(folder));
            GeneratedAssets.SweepSoon();
        }

        // External models are copied with the files they name, laid out as they were relative to each other, so Unity finds
        // an OBJ's material libraries and their images. A model whose files would land on another model's different files gets
        // a folder of its own; files two models share are copied once. Those files import first, for the models to find them.
        internal static List<string> CopyModels(Drop drop, string batch)
        {
            var models = new List<string>();
            if (drop.models.Count == 0) return models;
            string folder = Folder + "/" + batch;
            // Asset path → the file copied there.
            var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var model in drop.models)
            {
                var files = new[] { model }.Concat(drop.companions.Where(c => c.model == model).Select(c => c.path)).Select(Full).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string common = CommonFolder(files), destination = folder;
                for (int i = 1; files.Any(f => copies.TryGetValue(destination + "/" + f.Substring(common.Length), out var copied) && !string.Equals(copied, f, StringComparison.OrdinalIgnoreCase)); i++)
                    destination = folder + "/" + Path.GetFileNameWithoutExtension(model) + (i == 1 ? "" : " " + i);
                foreach (var file in files) copies[destination + "/" + file.Substring(common.Length)] = file;
                models.Add(destination + "/" + files[0].Substring(common.Length));
            }
            models = models.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var target in copies.Keys) TextureImport.EnsureFolder(Path.GetDirectoryName(target).Replace('\\', '/'));
            Copy(copies.Where(c => !models.Contains(c.Key, StringComparer.OrdinalIgnoreCase)));
            Copy(copies.Where(c => models.Contains(c.Key, StringComparer.OrdinalIgnoreCase)));
            return models;
        }

        private static void Copy(IEnumerable<KeyValuePair<string, string>> files)
        {
            var copies = files.ToList();
            if (copies.Count == 0) return;
            string project = ProjectRoot + "/";
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var copy in copies)
                {
                    File.Copy(copy.Value, project + copy.Key);
                    AssetDatabase.ImportAsset(copy.Key);
                }
            }
            finally { AssetDatabase.StopAssetEditing(); }
        }

        // The deepest folder holding all the files, ending with "/".
        private static string CommonFolder(List<string> files)
        {
            string common = files[0].Substring(0, files[0].LastIndexOf('/') + 1);
            foreach (var file in files)
                while (common.Length > 0 && !file.StartsWith(common, StringComparison.OrdinalIgnoreCase))
                    common = common.Length < 2 ? "" : common.Substring(0, common.LastIndexOf('/', common.Length - 2) + 1);
            return common;
        }

        internal static string ProjectRoot => Path.GetDirectoryName(Application.dataPath).Replace('\\', '/');
        internal static string Staging => Path.Combine(LibraryStore.Folder, "Staging");

        // A project path dragged from the Project window, on disk. A read-only package's "Packages/<name>/..." is not under
        // Packages/ but in Library/PackageCache/<name>@<version>: looked up there without Unity's API (background thread).
        private static string Absolute(string path, string projectRoot)
        {
            if (Path.IsPathRooted(path)) return Full(path);
            string full = Full(Path.Combine(projectRoot, path));
            var parts = path.Replace('\\', '/').Split('/');
            if (parts.Length < 2 || !parts[0].Equals("Packages", StringComparison.OrdinalIgnoreCase) || File.Exists(full) || Directory.Exists(full)) return full;
            string cache = PackageCache(projectRoot, parts[1]);
            return cache != null ? Full(Path.Combine(new[] { cache }.Concat(parts.Skip(2)).ToArray())) : full;
        }

        private static string PackageCache(string projectRoot, string name)
        {
            if (name.Length == 0 || name.Any(c => !(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_'))) return null;
            try { return Directory.GetDirectories(Path.Combine(projectRoot, "Library", "PackageCache"), name + "@*").OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { return null; }
        }

        private static string Full(string path) => Path.GetFullPath(path).Replace('\\', '/');

        // "Assets/..." or "Packages/..." when the file is inside the project (a read-only package's files in
        // Library/PackageCache included), else null.
        private static string ProjectPath(string full, string projectRoot)
        {
            string prefix = projectRoot.TrimEnd('/') + "/";
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            string relative = full.Substring(prefix.Length);
            const string cache = "Library/PackageCache/";
            if (relative.StartsWith(cache, StringComparison.OrdinalIgnoreCase))
            {
                var parts = relative.Substring(cache.Length).Split('/');
                int at = parts[0].IndexOf('@');
                return parts.Length > 1 && at > 0 ? "Packages/" + parts[0].Substring(0, at) + "/" + string.Join("/", parts.Skip(1)) : null;
            }
            return relative.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase) ? relative : null;
        }

        private static bool IsBelowAssets(string dir, string projectRoot) =>
            dir.Replace('\\', '/').StartsWith(projectRoot.TrimEnd('/') + "/Assets/", StringComparison.OrdinalIgnoreCase);

        // At most `limit` entries, listed as they are read: a folder of a million files is never listed whole.
        private static IEnumerable<string> SafeEntries(string dir, int limit)
        {
            var entries = new List<string>();
            try { foreach (var entry in Directory.EnumerateFileSystemEntries(dir)) { if (entries.Count >= Math.Max(0, limit)) break; entries.Add(entry.Replace('\\', '/')); } }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return entries;
        }

        // A symbolic link or junction (or an entry whose kind can't be read): never followed.
        private static bool IsLink(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException) { return true; }
        }

        // Whether a file inside a dropped folder is reached through a link between that folder and it.
        private static bool ThroughLink(string inside, string full)
        {
            string top = inside.TrimEnd('/');
            for (string current = full.TrimEnd('/'); current != null && current.Length > top.Length; current = Path.GetDirectoryName(current)?.Replace('\\', '/'))
                if (IsLink(current)) return true;
            return false;
        }

        private static IEnumerable<string> SafeDirectories(string dir)
        {
            try { return Directory.Exists(dir) ? Directory.EnumerateDirectories(dir).ToList() : Enumerable.Empty<string>(); }
            catch (IOException) { return Enumerable.Empty<string>(); }
            catch (UnauthorizedAccessException) { return Enumerable.Empty<string>(); }
        }

        private static IEnumerable<string> SafeFiles(string dir)
        {
            try { return Directory.EnumerateFiles(dir).Take(TextureImport.MaxEntries).Where(f => !IsLink(f)).ToList(); }
            catch (IOException) { return Enumerable.Empty<string>(); }
            catch (UnauthorizedAccessException) { return Enumerable.Empty<string>(); }
        }

        private static string Ext(string path) => Path.GetExtension(path).ToLowerInvariant();

        private static long SafeLength(string path)
        {
            try { return new FileInfo(path).Length; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return long.MaxValue; }
        }
    }
}
