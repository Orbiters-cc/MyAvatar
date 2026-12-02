using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor
{
    internal static class TextureImport
    {
        // A whole avatar's set (body, hair, eyes, clothes: about ten materials of four to six maps) fits; Orbiters AI is asked
        // about TextureAi.MaxTextures of them at most.
        internal const int MaxFiles = 64;
        // How many folder levels below a dropped folder are read: pack / part / variant / resolution / format, and one more.
        internal const int MaxDepth = 6;
        // Files and folders a drop may hold before the rest is not looked at (a whole Downloads folder dropped by mistake).
        internal const int MaxEntries = 10000;
        internal const long MaxFileBytes = 256L * 1024 * 1024, MaxSetBytes = 1024L * 1024 * 1024;
        private const string CacheFile = "texture-cache.json";
        // Where drops copy their images, one folder per drop.
        internal const string DropFolder = "Assets/Orbiters/MyAvatar/Textures/";
        // Images Unity's texture importer reads as plain 8-bit textures, the same way whatever the format (every later step
        // samples the imported texture, not the file). Best first when one image comes in several formats: the flat export
        // before the layered PSD it was made from. HDR images (EXR, HDR) stay out: avatars use 8-bit textures and
        // optimization never compresses them. GIF is an animation, of which Unity keeps the first frame.
        internal static readonly string[] Formats = { ".png", ".tga", ".jpg", ".jpeg", ".tif", ".tiff", ".bmp", ".psd" };
        internal const string FormatNames = "PNG, JPG, TGA, PSD, TIFF or BMP";
        internal static bool Supported(string path) => Array.IndexOf(Formats, Extension(path)) >= 0;
        private static string Extension(string path) => Path.GetExtension(path ?? "").ToLowerInvariant();
        // Pictures shipped for people, not materials: setting screenshots, previews, guides.
        internal static readonly Regex NotTexture = new Regex(
            "settings|screenshot|preview|thumbnail|promo|banner|guide|credits|readme|instructions|showcase", RegexOptions.IgnoreCase);

        /// <summary>An image a drop copied into the project: wherever it is shown, a drop put it there.</summary>
        internal static bool Dropped(string assetPath) => assetPath != null && assetPath.StartsWith(DropFolder, StringComparison.Ordinal);

        // The material copies a drop makes, in its batch folder ("Assets/Orbiters/MyAvatar/<batch>/Materials/").
        private static readonly System.Text.RegularExpressions.Regex DropMaterialPath =
            new System.Text.RegularExpressions.Regex(@"^Assets/Orbiters/MyAvatar/[0-9a-f]{32}/Materials/", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        internal static bool DropMaterial(Material material) => material != null && DropMaterialPath.IsMatch(AssetDatabase.GetAssetPath(material));

        // Paths on disk for a drop: the Project window drags project paths, and a read-only package's "Packages/..." lives in
        // Library/PackageCache. Runs on the main thread, where Unity resolves package paths.
        internal static string[] Physical(IEnumerable<string> paths)
        {
            string root = Path.GetDirectoryName(Application.dataPath);
            return paths.Where(p => !string.IsNullOrEmpty(p)).Select(p => Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(root, FileUtil.GetPhysicalPath(p)))).ToArray();
        }

        // ---- What a drop holds -------------------------------------------------------------------------------

        /// <summary>
        /// What a drop holds, counted: folders, files per kind, how deep its folders go, links not followed. No names: it is
        /// sent with My Avatar's diagnostics.
        /// </summary>
        internal sealed class Census
        {
            public int folders, files, depth, links;
            /// <summary>Not everything was read: folders deeper than <see cref="MaxDepth"/>, more than <see cref="MaxEntries"/> entries, or unreadable folders.</summary>
            public bool partial;
            /// <summary>Files per extension, only for the kinds in <see cref="Known"/>; any other is "other", one without "none".</summary>
            public readonly SortedDictionary<string, int> extensions = new SortedDictionary<string, int>(StringComparer.Ordinal);

            // The kinds a drop is described by in diagnostics. Any other extension could be part of a name (".miraclub").
            internal static readonly HashSet<string> Known = new HashSet<string>(Formats.Concat(new[] {
                ".exr", ".hdr", ".gif", ".webp", ".psb", ".kra", ".xcf", ".clip", ".svg", ".dds",
                ".blend", ".blend1", ".fbx", ".obj", ".mtl", ".dae", ".glb", ".gltf", ".vrm", ".stl", ".max", ".ma", ".mb", ".ztl", ".zpr",
                ".spp", ".sbsar", ".sbs", ".spsm", ".unitypackage", ".zip", ".rar", ".7z", ".prefab", ".mat", ".asset", ".unity", ".anim",
                ".controller", ".overridecontroller", ".shader", ".cginc", ".hlsl", ".cs", ".dll", ".meta", ".txt", ".md", ".pdf", ".rtf",
                ".html", ".url", ".json", ".mp4", ".mov", ".wav", ".mp3", ".ogg", ".ini", ".lnk" }), StringComparer.Ordinal);

            internal void Add(string path)
            {
                files++;
                string extension = Extension(path);
                extension = extension.Length == 0 ? "none" : Known.Contains(extension) ? extension : "other";
                extensions.TryGetValue(extension, out int count);
                extensions[extension] = count + 1;
            }

            // For the drop field: an extension as it is when it is a short run of letters and digits.
            internal static void Count(IDictionary<string, int> counts, string path)
            {
                string extension = Extension(path);
                if (extension.Length == 0) extension = "(none)";
                else if (extension.Length > 10 || extension.Skip(1).Any(c => !(c >= 'a' && c <= 'z' || c >= '0' && c <= '9'))) extension = "(other)";
                counts.TryGetValue(extension, out int count);
                counts[extension] = count + 1;
            }

            /// <summary>"6 .blend, 2 .spp and 1 .txt": the most common kinds first, at most <paramref name="kinds"/> of them.</summary>
            internal static string Describe(IEnumerable<KeyValuePair<string, int>> counts, int kinds = 4)
            {
                var sorted = counts.Where(p => p.Value > 0).OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
                var parts = sorted.Take(kinds).Select(p => p.Value + " " + (p.Key == "(none)" ? "extensionless" : p.Key == "(other)" ? "other" : p.Key)).ToList();
                int rest = sorted.Skip(kinds).Sum(p => p.Value);
                if (rest > 0) parts.Add(rest + " other" + (rest == 1 ? "" : "s"));
                return Join(parts);
            }

            /// <summary>"2 folders, 4 files (.blend 1, .png 2, other 1), 1 level deep, 1 link skipped, partly read".</summary>
            public override string ToString()
            {
                string S(int count) => count == 1 ? "" : "s";
                string kinds = string.Join(", ", extensions.Select(p => p.Key + " " + p.Value));
                return $"{folders} folder{S(folders)}, {files} file{S(files)}" + (kinds.Length > 0 ? " (" + kinds + ")" : "") +
                       $", {depth} level{S(depth)} deep" + (links > 0 ? $", {links} link{S(links)} skipped" : "") + (partial ? ", partly read" : "");
            }
        }

        // "a", "a and b", "a, b and c".
        internal static string Join(IList<string> parts) =>
            parts.Count == 0 ? "" : parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[parts.Count - 1];

        /// <summary>
        /// One reading of a drop, shared by its census, its routing (AccessoryImport.HoldsAccessory) and its texture selection
        /// (<see cref="Select"/>).
        /// </summary>
        internal sealed class Listing
        {
            internal sealed class Item
            {
                public string path;
                /// <summary>The folders between the dropped folder and the file; null for a file dropped on its own.</summary>
                public string[] folders;
                /// <summary>Bytes; -1 when the file could not be read.</summary>
                public long length;
            }
            public readonly List<Item> items = new List<Item>();
            public readonly Census census = new Census();
            /// <summary>Whether one folder was dropped (the field then speaks of "this folder").</summary>
            public bool oneFolder;
        }

        // A symbolic link or junction: it leads out of what was dropped, and is never followed.
        internal static bool Linked(FileSystemInfo info)
        {
            try { return (info.Attributes & FileAttributes.ReparsePoint) != 0; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return true; }
        }

        /// <summary>
        /// Every file of a drop, with the folders between the dropped folder and it, <see cref="MaxDepth"/> folder levels deep, in
        /// name order. Every entry counts against <see cref="MaxEntries"/> as it is listed, hidden ones too, and listing stops
        /// there. Links (symbolic links, junctions) inside are counted and not followed; hidden entries (".git", ".DS_Store",
        /// macOS "._" forks) and "__MACOSX" folders are skipped. Background thread: no Unity API.
        /// </summary>
        internal static Listing List(IEnumerable<string> paths)
        {
            var listing = new Listing();
            var census = listing.census;
            var list = paths.Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            listing.oneFolder = list.Count == 1 && Directory.Exists(list[0]);
            int entries = 0;
            bool Take() { if (entries < MaxEntries) { entries++; return true; } census.partial = true; return false; }
            long Length(FileInfo file)
            {
                try { return file.Length; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return -1; }
            }
            void Visit(DirectoryInfo dir, string[] folders)
            {
                census.depth = Math.Max(census.depth, folders.Length);
                var children = new List<FileSystemInfo>();
                try { foreach (var child in dir.EnumerateFileSystemInfos()) { if (!Take()) break; children.Add(child); } }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException) { census.partial = true; }
                foreach (var child in children.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (child.Name.StartsWith(".", StringComparison.Ordinal) || child.Name == "__MACOSX") continue;
                    if (Linked(child)) { census.links++; continue; }
                    if (child is DirectoryInfo folder)
                    {
                        census.folders++;
                        if (folders.Length >= MaxDepth) census.partial = true;
                        else Visit(folder, folders.Append(child.Name).ToArray());
                    }
                    else if (child is FileInfo file)
                    {
                        census.Add(file.Name);
                        listing.items.Add(new Listing.Item { path = file.FullName, folders = folders, length = Length(file) });
                    }
                }
            }
            // What was dropped itself is read even when it is a link: it is what the user chose.
            foreach (var path in list)
            {
                if (!Take()) break;
                if (Directory.Exists(path)) { census.folders++; Visit(new DirectoryInfo(path), Array.Empty<string>()); }
                else if (File.Exists(path))
                {
                    census.Add(path);
                    listing.items.Add(new Listing.Item { path = Path.GetFullPath(path), length = Length(new FileInfo(path)) });
                }
            }
            return listing;
        }

        /// <summary>The textures of a drop, and what was left out of it, counted for the drop field and the log.</summary>
        internal sealed class TextureSet
        {
            public readonly List<string> files = new List<string>();
            /// <summary>
            /// For each file, the folders it was found in below the dropped folder ("Hair/2K"), "" when none: shown with its
            /// name and read by the matcher as part of it.
            /// </summary>
            public readonly List<string> folders = new List<string>();
            public Census census = new Census();
            /// <summary>
            /// Left out: the other sizes of a map kept in one size, the same image in another format (or a second copy), the
            /// images of variants not used, previews, unreadable files, files over the size limits and images past
            /// <see cref="MaxFiles"/> or <see cref="MaxSetBytes"/>.
            /// </summary>
            public int sizes, copies, variants, previews, unreadable, tooLarge, overLimit;
            /// <summary>Files that are not images My Avatar reads, per extension.</summary>
            public readonly SortedDictionary<string, int> others = new SortedDictionary<string, int>(StringComparer.Ordinal);
            /// <summary>The sizes kept where several were given ("2K"), and the variant folders used and left out.</summary>
            public readonly List<string> keptSizes = new List<string>(), keptVariants = new List<string>(), otherVariants = new List<string>();
            /// <summary>Whether one folder was dropped (the field then speaks of "this folder").</summary>
            public bool oneFolder;

            public int Ignored => sizes + copies + variants + previews + unreadable + tooLarge + overLimit + others.Values.Sum() + census.links;

            /// <summary>What was left out and why, in plain words for the drop field; null when everything was used.</summary>
            internal string Summary()
            {
                var sentences = new List<string>();
                if (sizes > 0)
                    sentences.Add($"Used the {Join(keptSizes)} version where a texture came in several sizes ({sizes} other size{S(sizes)} left out).");
                if (variants > 0)
                    sentences.Add($"Used {Join(keptVariants.Select(v => v.Length == 0 ? "the textures outside the variant folders" : "the “" + v + "” variant").ToList())}; " +
                                  $"{Join(otherVariants.Select(v => "“" + v + "”").ToList())} left out ({variants} image{S(variants)}): drop {(otherVariants.Count == 1 ? "that folder" : "one of those folders")} on its own to use it instead.");
                var left = new List<string>();
                if (copies > 0) left.Add($"{copies} cop{(copies == 1 ? "y" : "ies")} of an image already used (another format, or the same file twice)");
                if (previews > 0) left.Add($"{previews} preview or screenshot image{S(previews)}");
                if (tooLarge > 0) left.Add($"{tooLarge} image{S(tooLarge)} over {MaxFileBytes / (1024 * 1024)} MB");
                if (overLimit > 0) left.Add($"{overLimit} image{S(overLimit)} past the limit of {MaxFiles} textures or 1 GB per drop (drop their folder on its own)");
                if (unreadable > 0) left.Add($"{unreadable} file{S(unreadable)} that could not be read");
                if (census.links > 0) left.Add(Links(census.links));
                int other = others.Values.Sum();
                if (other > 0) left.Add($"{other} file{S(other)} that {(other == 1 ? "is not a texture" : "are not textures")} ({Census.Describe(others)})");
                if (left.Count > 0) sentences.Add("Left out " + Join(left) + ".");
                if (census.partial) sentences.Add(PartlyRead);
                return sentences.Count == 0 ? null : string.Join(" ", sentences);
            }

            /// <summary>Why nothing of the drop can be used, naming what it holds instead, with its reason code (<see cref="DropLog.Reasons"/>).</summary>
            internal (string reason, string text) Refusal()
            {
                string subject = oneFolder ? "This folder" : "This drop";
                string partial = census.partial ? " " + PartlyRead : "";
                if (census.files == 0)
                {
                    if (census.links > 0) return ("only-links", $"{subject} holds only {Links(census.links)}: My Avatar reads only what is really inside what you drop.{partial}");
                    return ("no-files", (census.folders > 0 ? subject + " holds no files." : "Nothing was found at the dropped location.") + partial);
                }
                int other = others.Values.Sum();
                if (other == census.files)
                {
                    string archives = others.ContainsKey(".zip") || others.ContainsKey(".rar") || others.ContainsKey(".7z") ? " Unzip it first, or" :
                        others.ContainsKey(".unitypackage") ? " Import the package first, or" : "";
                    return ("no-images", $"{subject} holds {Census.Describe(others)} file{S(other)} and no {FormatNames} image.{archives}{(archives.Length > 0 ? " e" : " E")}xport the textures as PNG, then drop them again.{partial}");
                }
                var images = new List<string>();
                if (previews > 0) images.Add($"{previews} preview or screenshot image{S(previews)}");
                if (tooLarge > 0) images.Add($"{tooLarge} image{S(tooLarge)} over {MaxFileBytes / (1024 * 1024)} MB");
                if (unreadable > 0) images.Add($"{unreadable} image{S(unreadable)} that could not be read");
                return ("only-unusable-images", $"{subject} holds no texture My Avatar can use: its only images are {Join(images)}.{partial}");
            }

            private static string S(int count) => count == 1 ? "" : "s";
            private static string Links(int count) => $"{count} link{S(count)} to other places on the disk (shortcut{S(count)} My Avatar does not follow)";
            private static readonly string PartlyRead =
                $"Only the first {MaxEntries.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} files and folders, {MaxDepth} folder levels deep, were read.";
        }

        private sealed class Candidate
        {
            public string path, shownFolders, place, key, role;
            public string[] folders;
            public long length;
            public int size, format;
        }

        // Sizes named in a file name ("Body_2K", "Body_4096") or by a folder ("4K", "2048", "2048x2048", "4096px").
        private static readonly Regex SizeWord = new Regex(@"(?<![a-z0-9])(?:(\d{1,2})k|(256|512|1024|2048|4096|8192)(?:px)?|(\d{3,4})x\d{3,4})(?![a-z0-9])",
            RegexOptions.CultureInvariant);
        private static readonly Regex Separators = new Regex(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant);
        // Variant folder names that mean "the default one".
        private static readonly Regex DefaultVariant = new Regex(@"(?<![a-z])(default|original|standard|main|base)(?![a-z])", RegexOptions.CultureInvariant);

        private static int Size(string lowerName)
        {
            var match = SizeWord.Match(lowerName);
            if (!match.Success) return 0;
            if (match.Groups[1].Success) return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 1024;
            return int.Parse((match.Groups[2].Success ? match.Groups[2] : match.Groups[3]).Value, System.Globalization.CultureInfo.InvariantCulture);
        }

        // A folder that only sorts the same textures by size or format ("4K", "PNG").
        private static bool SortingFolder(string name)
        {
            string lower = name.ToLowerInvariant().Trim();
            return Array.IndexOf(Formats, "." + lower) >= 0 || SizeWord.Match(lower) is var m && m.Success && m.Index == 0 && m.Length == lower.Length;
        }

        /// <summary>
        /// The role of a dropped file: the one its name gives, or else that of the deepest of its folders named only by a role
        /// ("Normal/Body.png", "Albedo/Body.png").
        /// </summary>
        internal static string Role(string fileName, IEnumerable<string> folders)
        {
            string role = TextureMatching.FileRole(fileName);
            if (role != "unknown" || folders == null) return role;
            foreach (var folder in folders.Reverse()) if (RoleFolder(folder)) return TextureMatching.FileRole(folder);
            return role;
        }

        // A folder named only by a map's role; "Base" (a role word) more often names the default variant, and stays a place.
        private static bool RoleFolder(string name) => TextureMatching.RoleOnly(name) && !DefaultVariant.IsMatch(name.ToLowerInvariant());

        // 2048 px first: Unity imports textures at 2048 px at most unless told otherwise, so a larger file only costs copying
        // time and disk. Then the closest larger size (kept sharper if the user raises the import size), then smaller ones.
        // A size no name gives ranks right after 2048.
        private static double SizeRank(int size) => size == 0 ? .5 : size == 2048 ? 0 : size > 2048 ? 1 + Math.Log(size / 2048.0, 2) : 10 + Math.Log(2048.0 / size, 2);

        private static string SizeName(int size) => size == 0 ? "unnamed size" : size % 1024 == 0 ? size / 1024 + "K" : size + " px";

        // A file's folder as "C:/Pack/Hair/": compared with a trailing "/", so "C:/Pack/" is never above "C:/Pack 2/".
        private static string FolderOf(string file) => (Path.GetDirectoryName(Path.GetFullPath(file)) ?? "").Replace('\\', '/').TrimEnd('/') + "/";

        // The folder all these files are in, as FolderOf writes it; "" when they have none in common.
        private static string CommonFolder(List<string> files)
        {
            string common = FolderOf(files[0]);
            foreach (var file in files)
                while (common.Length > 0 && !FolderOf(file).StartsWith(common, StringComparison.OrdinalIgnoreCase))
                    common = common.Substring(0, common.LastIndexOf('/', Math.Max(0, common.Length - 2)) + 1);
            return common;
        }

        /// <summary>The textures in <paramref name="paths"/> (<see cref="List"/>, then <see cref="Select"/>).</summary>
        internal static TextureSet Expand(IEnumerable<string> paths, Func<string, bool> namesPart = null) => Select(List(paths), namesPart);

        /// <summary>
        /// The textures of a drop's listing, whatever is beside them (models, PSD sources, Substance files, readmes are counted
        /// and left out). Only files of the same role compete: "Albedo/Body.png" and "Normal/Body.png" are two maps. When one
        /// map comes in several sizes ("2K" and "4K" folders, "Body_4K.png") the 2K one is kept (see <see cref="SizeRank"/>); in
        /// several formats, the flat one (<see cref="Formats"/>). When sibling folders hold the same maps, they are parts of the
        /// avatar if a folder's name names one (<paramref name="namesPart"/>: "Hair", "Body"), and all are kept; otherwise they
        /// are variants ("Red", "Blue"): the one named like a default, or else the first by name, is kept and the others left
        /// out whole. Previews and screenshots inside folders are left out; then the first <see cref="MaxFiles"/> textures
        /// within <see cref="MaxSetBytes"/>. Throws <see cref="DropRefused"/>, saying what the drop holds instead, when nothing
        /// can be used. Any thread: no Unity API and no file access.
        /// </summary>
        internal static TextureSet Select(Listing listing, Func<string, bool> namesPart = null)
        {
            var set = new TextureSet { census = listing.census, oneFolder = listing.oneFolder };
            // Files dropped on their own (or opened from an archive) from several folders: those below the folder they share
            // are named as in a dropped folder.
            var loose = listing.items.Where(f => f.folders == null).Select(f => f.path).ToList();
            string common = loose.Count > 1 ? CommonFolder(loose) : null;
            string[] Below(string file)
            {
                string folder = FolderOf(file);
                if (string.IsNullOrEmpty(common) || !folder.StartsWith(common, StringComparison.OrdinalIgnoreCase)) return Array.Empty<string>();
                var parts = folder.Substring(common.Length).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                return parts.Skip(Math.Max(0, parts.Length - MaxDepth)).ToArray();
            }
            var candidates = new List<Candidate>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in listing.items)
            {
                string path = item.path;
                if (!Supported(path)) { Census.Count(set.others, path); continue; }
                // A file dropped on its own and inside a dropped folder too is one file.
                if (!seen.Add(Path.GetFullPath(path))) { set.copies++; continue; }
                string name = Path.GetFileNameWithoutExtension(path);
                if (item.folders != null && NotTexture.IsMatch(name)) { set.previews++; continue; }
                if (item.length < 0) { set.unreadable++; continue; }
                if (item.length > MaxFileBytes) { set.tooLarge++; continue; }
                var folders = item.folders ?? Below(path);
                string lower = name.ToLowerInvariant();
                int size = Size(lower);
                for (int i = folders.Length - 1; size == 0 && i >= 0; i--) if (SortingFolder(folders[i])) size = Size(folders[i].ToLowerInvariant());
                candidates.Add(new Candidate
                {
                    path = Path.GetFullPath(path), length = item.length, folders = folders, size = size, format = Array.IndexOf(Formats, Extension(path)),
                    role = Role(Path.GetFileName(path), folders),
                    shownFolders = string.Join("/", folders),
                    // Folders that only sort by size, format or role make no place of their own.
                    place = string.Join("/", folders.Where(f => !SortingFolder(f) && !RoleFolder(f))),
                    key = Separators.Replace(SizeWord.Replace(lower, " "), " ").Trim(),
                });
            }

            // One file per map, role and place: the best size, then the best format, then the first path.
            var kept = new List<Candidate>();
            var sizesKept = new HashSet<int>();
            foreach (var same in candidates.GroupBy(c => (c.key, c.role, place: c.place.ToLowerInvariant())))
            {
                var ordered = same.OrderBy(c => SizeRank(c.size)).ThenBy(c => c.format).ThenBy(c => c.path, StringComparer.OrdinalIgnoreCase).ToList();
                var best = ordered[0];
                kept.Add(best);
                foreach (var other in ordered.Skip(1))
                {
                    if (other.size != best.size) { set.sizes++; sizesKept.Add(best.size); }
                    else set.copies++;
                }
            }
            set.keptSizes.AddRange(sizesKept.OrderBy(SizeRank).Select(SizeName));

            // Sibling folders holding the same maps (same name and role): parts, or variants of which one is used.
            string Parent(string place) { int slash = place.LastIndexOf('/'); return slash < 0 ? "" : place.Substring(0, slash); }
            string Leaf(string place) => place.Substring(place.LastIndexOf('/') + 1);
            var variantLeaves = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var map in kept.GroupBy(c => (c.key, c.role)))
                foreach (var siblings in map.GroupBy(c => c.place.Length == 0 ? "" : Parent(c.place), StringComparer.OrdinalIgnoreCase))
                {
                    // A file outside the folders sits beside them as the "" variant.
                    var leaves = siblings.Select(c => c.place.Length == 0 ? "" : Leaf(c.place)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (leaves.Count < 2 || namesPart != null && leaves.Any(l => l.Length > 0 && namesPart(l))) continue;
                    if (!variantLeaves.TryGetValue(siblings.Key, out var known)) variantLeaves[siblings.Key] = known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    known.UnionWith(leaves);
                }
            var leftOutPlaces = new List<string>();
            foreach (var pair in variantLeaves.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                // A folder named like a default first, then the files beside the folders, then the first by name. Files beside the
                // folders ("") are never left out: they are the pack's own, not a variant folder.
                var order = pair.Value.OrderBy(l => l.Length > 0 && DefaultVariant.IsMatch(l.ToLowerInvariant()) ? 0 : l.Length == 0 ? 1 : 2)
                    .ThenBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
                string Place(string leaf) => pair.Key.Length == 0 ? leaf : leaf.Length == 0 ? pair.Key : pair.Key + "/" + leaf;
                set.keptVariants.Add(Place(order[0]));
                foreach (var leaf in order.Skip(1).Where(l => l.Length > 0)) { leftOutPlaces.Add(Place(leaf)); set.otherVariants.Add(Place(leaf)); }
            }
            bool InLeftOut(string place) => leftOutPlaces.Any(p => p.Length > 0 && (place.Equals(p, StringComparison.OrdinalIgnoreCase) ||
                place.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase)));
            // A variant kept as "" (files beside the folders) leaves the folders' files out, not those of other places.
            set.variants = kept.RemoveAll(c => InLeftOut(c.place));

            // The textures within the limits, in folder order so whole sets stay together.
            long bytes = 0;
            foreach (var candidate in kept.OrderBy(c => c.shownFolders, StringComparer.OrdinalIgnoreCase).ThenBy(c => Path.GetFileName(c.path), StringComparer.OrdinalIgnoreCase))
            {
                if (set.files.Count >= MaxFiles || bytes + candidate.length > MaxSetBytes) { set.overLimit++; continue; }
                bytes += candidate.length;
                set.files.Add(candidate.path); set.folders.Add(candidate.shownFolders);
            }
            if (set.files.Count == 0) { var (reason, text) = set.Refusal(); throw new DropRefused(reason, text); }
            return set;
        }

        /// <summary>Called with each asset path just before a drop moves its file into the project (tests make it fail).</summary>
        internal static Action<string> BeforeMove;

        /// <summary>
        /// An asset path in <paramref name="folder"/> for a copy of <paramref name="name"/> whose file and .meta fit Windows'
        /// limit (SafePaths.MaxPathLength) below <paramref name="projectRoot"/>: numbered when the name is
        /// <paramref name="taken"/>, and a long name shortened, ending with a short hash of it so shortened names stay apart.
        /// Null when the folder leaves no room even for a short name.
        /// </summary>
        internal static string FitName(string projectRoot, string folder, string name, Func<string, bool> taken)
        {
            int rootLength = projectRoot.TrimEnd('/', '\\').Length + 1;
            if (rootLength + folder.Length > Orbiters.Toolkit.Storage.SafePaths.MaxFolderPathLength) return null;
            string extension = Path.GetExtension(name), stem = Path.GetFileNameWithoutExtension(name);
            int room = Orbiters.Toolkit.Storage.SafePaths.MaxPathLength - rootLength - folder.Length - 1 - extension.Length - ".meta".Length;
            string hash = Orbiters.Toolkit.Hashing.Sha256(stem).Substring(0, 6);
            for (int n = 0; n < 10000; n++)
            {
                string suffix = n == 0 ? "" : " " + n, shown = stem;
                if (shown.Length + suffix.Length > room)
                {
                    int keep = room - suffix.Length - hash.Length - 1;
                    if (keep < 1) return null;
                    shown = stem.Substring(0, Math.Min(keep, stem.Length)).TrimEnd(' ', '.') + "_" + hash;
                }
                string asset = folder + "/" + shown + suffix + extension;
                if (!taken(asset)) return asset;
            }
            return null;
        }

        // Removes what a failed batch put in the project: its files, and its folder when the batch made it.
        private static void RemoveBatch(string root, IEnumerable<string> assets, string createdFolder)
        {
            foreach (var asset in assets)
            {
                if (!string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(asset)) && AssetDatabase.DeleteAsset(asset)) continue;
                foreach (var file in new[] { Path.Combine(root, asset), Path.Combine(root, asset) + ".meta" })
                    try { if (File.Exists(file)) File.Delete(file); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            if (createdFolder != null && AssetDatabase.IsValidFolder(createdFolder) && AssetDatabase.FindAssets("", new[] { createdFolder }).Length == 0)
                AssetDatabase.DeleteAsset(createdFolder);
        }

        internal static async Task<List<TextureEntry>> ImportAsync(string[] paths, string folder, Action<float, string> progress, CancellationToken token, string[] folders = null)
        {
            string root = Path.GetDirectoryName(Application.dataPath).Replace('\\', '/') + "/";
            var resolved = new string[paths.Length];
            string Hint(int i) => folders != null && i < folders.Length ? folders[i] ?? "" : "";
            var roles = paths.Select((p, i) => Role(Path.GetFileName(p), Hint(i).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))).ToArray();
            for (int i = 0; i < paths.Length; i++)
            {
                string full = paths[i].Replace('\\', '/');
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                string asset = full.Substring(root.Length);
                if (!asset.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !asset.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase) ||
                    !AssetDatabase.LoadAssetAtPath<Texture2D>(asset)) continue;
                var importer = AssetImporter.GetAtPath(asset) as TextureImporter;
                // A texture already set up as a normal map is one, even when its name does not say so.
                if (roles[i] == "unknown" && importer != null && importer.textureType == TextureImporterType.NormalMap) roles[i] = "normal";
                // A project texture is used as it is when its import settings suit its role; otherwise it is copied with
                // the settings an external file of that role gets, and the original stays untouched.
                if (Suits(importer, roles[i])) resolved[i] = asset;
            }
            var cache = await Task.Run(() => LibraryStore.Read<Dictionary<string, CachedFile>>(CacheFile), token);
            var pending = new List<PendingFile>();
            string staging = Path.Combine(LibraryStore.Folder, Guid.NewGuid().ToString("N"));
            // One owned folder per drop; the source path, size and time identify repeat drops, so no content hash is needed.
            string textures = DropFolder + Path.GetFileName(folder);
            try
            {
                for (int i = 0; i < paths.Length; i++)
                {
                    if (resolved[i] != null) continue;
                    var source = new FileInfo(paths[i]);
                    if (cache.TryGetValue(source.FullName, out var cached) && Valid(cached, source, root)) { resolved[i] = cached.asset; continue; }
                    // Every destination is checked before the first file moves: a path too long for Windows gets a shorter
                    // name, and a folder too long for any name stops the drop with nothing changed.
                    string destination = FitName(root, textures, Path.GetFileName(paths[i]), asset => pending.Any(p => string.Equals(p.asset, asset, StringComparison.OrdinalIgnoreCase)));
                    if (destination == null) Orbiters.Toolkit.Storage.SafePaths.RequireLength(Path.Combine(root, textures, Path.GetFileName(paths[i])) + ".meta");
                    if (destination == null) throw new PathTooLongException("The project's folder path is too long for Windows to hold this texture.");
                    pending.Add(new PendingFile { source = source.FullName, length = source.Length, modified = source.LastWriteTimeUtc.Ticks,
                        asset = destination, staged = Path.Combine(staging, pending.Count.ToString()), role = roles[i] });
                    resolved[i] = destination;
                }
                if (pending.Count > 0)
                {
                    progress(.15f, $"Copying {pending.Count} new texture{(pending.Count == 1 ? "" : "s")}…");
                    Directory.CreateDirectory(staging);
                    // Copies are I/O-bound; a few in parallel keeps the disk busy without oversubscribing it.
                    await Task.Run(() => Parallel.ForEach(pending, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token }, file => {
                        File.Copy(file.source, file.staged);
                        var source = new FileInfo(file.source);
                        if (source.Length != file.length || source.LastWriteTimeUtc.Ticks != file.modified)
                            throw new IOException("A texture changed while being copied. Drop the set again.");
                    }), token);
                    token.ThrowIfCancellationRequested();
                    progress(.35f, $"Importing {pending.Count} new texture{(pending.Count == 1 ? "" : "s")}…");
                    await Task.Yield();
                    token.ThrowIfCancellationRequested();
                }
                // What this batch puts in the project goes again when the batch fails midway: no half-imported set.
                var moved = new List<string>();
                string createdFolder = pending.Count > 0 && !AssetDatabase.IsValidFolder(textures) ? textures : null;
                var result = new List<TextureEntry>();
                try
                {
                    if (pending.Count > 0)
                    {
                        EnsureFolder(textures);
                        // Targeted imports rather than a project Refresh, which could also start unrelated imports or script compilation.
                        AssetDatabase.StartAssetEditing();
                        try
                        {
                            foreach (var file in pending)
                            {
                                BeforeMove?.Invoke(file.asset);
                                File.Move(file.staged, Path.Combine(root, file.asset));
                                moved.Add(file.asset);
                                // Settings are written before the first import, so each texture is imported exactly once.
                                File.WriteAllText(Path.Combine(root, file.asset) + ".meta", Meta(file.role == "normal", Srgb(file.role)));
                                AssetDatabase.ImportAsset(file.asset);
                            }
                        }
                        finally { AssetDatabase.StopAssetEditing(); }
                    }
                    for (int i = 0; i < paths.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(resolved[i]);
                        if (!texture) throw new InvalidOperationException("Unity could not load " + Path.GetFileName(paths[i]));
                        result.Add(new TextureEntry { texture = texture, sourceKey = TextureMemory.SourceKey(paths[i]), fileName = Path.GetFileName(paths[i]), folder = Hint(i), role = roles[i] });
                    }
                }
                catch
                {
                    RemoveBatch(root, moved, createdFolder);
                    throw;
                }
                foreach (var file in pending) cache[file.source] = new CachedFile { asset = file.asset, length = file.length, modified = file.modified };
                var written = pending.Select(p => p.asset).ToArray();
                await Task.Run(() => {
                    foreach (var pair in cache.Where(p => p.Value != null && written.Contains(p.Value.asset)))
                    {
                        string asset = Path.Combine(root, pair.Value.asset);
                        pair.Value.assetModified = File.GetLastWriteTimeUtc(asset).Ticks; pair.Value.metaModified = File.GetLastWriteTimeUtc(asset + ".meta").Ticks;
                    }
                    // The files of this drop last: the oldest entries go first (an updated entry keeps its old place in the dictionary).
                    var recent = new HashSet<string>(pending.Select(p => p.source));
                    var ordered = cache.Where(p => !recent.Contains(p.Key)).Concat(cache.Where(p => recent.Contains(p.Key))).ToList();
                    LibraryStore.Write(CacheFile, ordered.Skip(Math.Max(0, ordered.Count - 2048)).ToDictionary(p => p.Key, p => p.Value));
                });
                progress(.7f, pending.Count > 0 ? $"Imported {pending.Count} new texture{(pending.Count == 1 ? "" : "s")}" : "Textures ready");
                return result;
            }
            finally
            {
                // Only this operation's staging directory; never remove project assets on cancellation.
                if (Directory.Exists(staging)) await Task.Run(() => Directory.Delete(staging, true));
            }
        }

        private static bool Valid(CachedFile cached, FileInfo source, string root)
        {
            if (cached == null || string.IsNullOrEmpty(cached.asset) || cached.length != source.Length || cached.modified != source.LastWriteTimeUtc.Ticks ||
                !Dropped(cached.asset) || cached.asset.Split('/').Contains("..")) return false;
            string asset = Path.Combine(root, cached.asset);
            return File.Exists(asset) && cached.assetModified == File.GetLastWriteTimeUtc(asset).Ticks && cached.metaModified == File.GetLastWriteTimeUtc(asset + ".meta").Ticks;
        }

        // Colour images are sRGB; metallic, roughness, occlusion, masks and other data are read as linear values.
        private static bool Srgb(string role) => role == "color" || role == "emission" || role == "unknown";

        // An image whose name gives no role suits any plain import: the slot it lands in decides (see ForSlots).
        internal static bool Suits(TextureImporter importer, string role) => importer != null &&
            (role == "normal" ? importer.textureType == TextureImporterType.NormalMap :
                importer.textureType == TextureImporterType.Default && (role == "unknown" || importer.sRGBTexture == Srgb(role)));

        // Unity fills omitted importer fields with its defaults; only the settings My Avatar owns are specified.
        private static string Meta(bool normal, bool srgb)
        {
            return "fileFormatVersion: 2\nguid: " + Guid.NewGuid().ToString("N") + "\nTextureImporter:\n  serializedVersion: 12\n  mipmaps:\n    sRGBTexture: " +
                (srgb ? 1 : 0) + "\n  isReadable: 0\n  textureType: " + (normal ? 1 : 0) + "\n";
        }

        /// <summary>
        /// The import settings of a copy of a project texture: every setting of the original (max size, compression, wrap,
        /// filter, alpha, mipmaps, each platform's size), read another way only (normal map or not, sRGB or not), under a new
        /// GUID. A platform's chosen format goes back to automatic: one picked for the other reading (BC5 for a normal map)
        /// would lose channels. Null when the original's settings can't be read that way (the copy then gets <see cref="Meta"/>).
        /// </summary>
        internal static string CopyMeta(string original, bool normal, bool srgb)
        {
            if (string.IsNullOrEmpty(original) || !original.Contains("TextureImporter:")) return null;
            var guid = new Regex(@"(?m)^guid: [0-9a-fA-F]{32}[ \t]*\r?$");
            var type = new Regex(@"(?m)^(  textureType: )-?\d+");
            var color = new Regex(@"(?m)^(    sRGBTexture: )\d+");
            if (!guid.IsMatch(original) || !type.IsMatch(original) || !color.IsMatch(original)) return null;
            string meta = guid.Replace(original, "guid: " + Guid.NewGuid().ToString("N"), 1);
            meta = type.Replace(meta, "${1}" + (normal ? 1 : 0), 1);
            meta = Regex.Replace(meta, @"(?m)^(    textureFormat: )-?\d+", "${1}-1");
            return color.Replace(meta, "${1}" + (srgb ? 1 : 0), 1);
        }

        // ---- The slot an image lands in ---------------------------------------------------------------------

        // How a slot reads its image: "normal", "color" (sRGB) or linear "data" (metallic, smoothness, roughness, occlusion,
        // masks, height); null when its role says nothing.
        internal static string Reading(string slotRole) => slotRole == "normal" ? "normal" : slotRole == "color" || slotRole == "emission" ? "color" :
            slotRole == "unknown" || slotRole == "specular" ? null : "data";

        private static bool Reads(TextureImporter importer, string reading) => importer != null && (reading == "normal"
            ? importer.textureType == TextureImporterType.NormalMap
            : importer.textureType == TextureImporterType.Default && importer.sRGBTexture == (reading == "color"));

        /// <summary>
        /// The image each slot gets, imported the way that slot reads it (a normal map, sRGB colour or linear data). An image
        /// this batch copied in is changed in place when the batch shows it nowhere else; any other image (a project texture
        /// used as it is, one the batch already shows, or one wanted two ways) gets a copy in the batch folder, so nothing
        /// else that uses it changes. Undo and Redo follow: the batch's materials hold the image they show.
        /// </summary>
        internal static Dictionary<(Texture2D texture, string reading), Texture2D> ForSlots(IEnumerable<(Texture2D texture, string reading)> uses,
            ICollection<Texture2D> shown, string folder)
        {
            var result = new Dictionary<(Texture2D, string), Texture2D>();
            var needed = uses.Where(u => u.texture && u.reading != null).Distinct().ToList();
            string root = Path.GetDirectoryName(Application.dataPath), own = DropFolder + Path.GetFileName(folder) + "/";
            var inPlace = new List<TextureImporter>();
            var copies = new List<(Texture2D texture, string reading, string path)>();
            foreach (var (texture, reading) in needed)
            {
                string path = AssetDatabase.GetAssetPath(texture);
                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer == null || Reads(importer, reading)) { result[(texture, reading)] = texture; continue; }
                if (path.StartsWith(own, StringComparison.Ordinal) && !shown.Contains(texture) && needed.Count(u => u.texture == texture) == 1)
                {
                    importer.textureType = reading == "normal" ? TextureImporterType.NormalMap : TextureImporterType.Default;
                    if (reading != "normal") importer.sRGBTexture = reading == "color";
                    inPlace.Add(importer); result[(texture, reading)] = texture;
                    continue;
                }
                string name = Path.GetFileNameWithoutExtension(path) + " (" + reading + ")" + Path.GetExtension(path);
                string copy = FitName(root, folder + "/Textures", name, asset => File.Exists(Path.Combine(root, asset)) || copies.Any(c => string.Equals(c.path, asset, StringComparison.OrdinalIgnoreCase)));
                if (copy == null) throw new PathTooLongException("The project's folder path is too long for Windows to hold a copy of " + texture.name + ".");
                copies.Add((texture, reading, copy));
            }
            if (inPlace.Count + copies.Count == 0) return result;
            if (copies.Count > 0) EnsureFolder(folder + "/Textures");
            // One import pass; copies keep the original's settings but how they are read (CopyMeta).
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var importer in inPlace) importer.SaveAndReimport();
                foreach (var (texture, reading, copy) in copies)
                {
                    string source = Path.Combine(root, FileUtil.GetPhysicalPath(AssetDatabase.GetAssetPath(texture)));
                    File.Copy(source, Path.Combine(root, copy));
                    string original = File.Exists(source + ".meta") ? File.ReadAllText(source + ".meta") : null;
                    File.WriteAllText(Path.Combine(root, copy) + ".meta",
                        CopyMeta(original, reading == "normal", reading == "color") ?? Meta(reading == "normal", reading == "color"));
                    AssetDatabase.ImportAsset(copy);
                }
            }
            finally { AssetDatabase.StopAssetEditing(); }
            foreach (var (texture, reading, copy) in copies)
                result[(texture, reading)] = AssetDatabase.LoadAssetAtPath<Texture2D>(copy) ?? throw new InvalidOperationException("Unity could not load the copy of " + texture.name);
            return result;
        }

        private sealed class PendingFile { internal string source, asset, staged, role; internal long length, modified; }
        private sealed class CachedFile
        {
            public string asset;
            public long length, modified, assetModified, metaModified;
        }

        internal static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }
    }
}
