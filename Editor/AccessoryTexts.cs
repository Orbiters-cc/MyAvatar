using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Orbiters.MyAvatar.Editor
{
    /// <summary>
    /// Which text files of a drop belong to the accessory: they go to Orbiters AI with its names, so a file of the person's
    /// that merely lies nearby never counts. Those dropped themselves, those inside an opened archive, and those in the
    /// accessory's own folder do. Beside a model dropped from outside the project, in a shared place (Downloads, Desktop,
    /// Documents, a drive's root, the project's) or when in doubt: none; the placement works from the names alone.
    /// Background thread: no Unity API.
    /// </summary>
    internal sealed class AccessoryTexts
    {
        // Folders that hold everything a person has, by the names they have in English and French on Windows and macOS, wherever
        // they were moved to.
        private static readonly HashSet<string> SharedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "downloads", "download", "téléchargements", "desktop", "bureau", "documents", "my documents", "mes documents",
            "onedrive", "dropbox", "google drive", "my drive", "icloud drive", "temp", "tmp", "users", "home"
        };

        // Words a folder of any accessories may have: they do not make it one accessory's.
        private static readonly HashSet<string> Common = new HashSet<string>(TextureMatching.Tokens(
            "prefab model fbx obj asset accessory clothes clothing cloth item prop avatar vrchat vrc unity package file folder stuff misc " +
            "new old test final version material texture mesh pack import export project work download the and for my v pc quest"));

        // What a creator calls the texts that come with an item.
        private static readonly string[] ReadmeWords =
        {
            "readme", "readmefirst", "instruction", "install", "installation", "setup", "howto", "manual", "guide", "license", "licence",
            "credit", "changelog", "lisezmoi", "説明", "説明書", "利用規約", "はじめに"
        };

        private sealed class Found { public string path, root; public bool dropped; }

        private readonly string assets;
        private readonly List<string> places;
        private readonly List<Found> texts = new List<Found>(), items = new List<Found>();
        private readonly HashSet<string> opened = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal AccessoryTexts(string projectRoot)
        {
            string project = Folder(projectRoot);
            assets = project + "/Assets";
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            places = new[]
                {
                    project, assets, home, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                }.Where(p => !string.IsNullOrEmpty(p)).Select(Folder).ToList();
        }

        /// <summary>An archive of the drop was opened there: everything in it came with the accessory.</summary>
        internal AccessoryTexts Opened(string folder)
        {
            opened.Add(Folder(folder));
            return this;
        }

        /// <summary>A model, prefab, package, archive or scene; <paramref name="alone"/> when it was dropped itself, not in a folder.</summary>
        internal void Item(string path, string root, bool alone, bool inProject)
        {
            path = Folder(path);
            items.Add(new Found { path = path, root = alone ? null : Folder(root), dropped = alone });
            if (!alone || !inProject) return;
            // A prefab or model dragged from the Project window: its readme is in its own folder, or one up ("Hat/Prefabs").
            string dir = Parent(path);
            for (int level = 0; level < 2 && dir != null; level++, dir = Parent(dir))
            {
                if (level > 0 && !dir.StartsWith(assets + "/", StringComparison.OrdinalIgnoreCase)) break;
                if (!Shared(dir) && NamedAfter(dir, path))
                    foreach (var file in AccessoryImport.SafeFiles(dir).Where(f => AccessoryImport.Docs.Contains(Path.GetExtension(f).ToLowerInvariant())))
                        texts.Add(new Found { path = Folder(file), dropped = true });
            }
        }

        /// <summary>A text file met in the drop; <paramref name="dropped"/> when the person dropped that very file.</summary>
        internal void Text(string path, string root, bool dropped) =>
            texts.Add(new Found { path = Folder(path), root = Folder(root), dropped = dropped });

        /// <summary>The texts that belong to the accessory, in the order met: once the whole drop is read.</summary>
        internal IEnumerable<string> Belonging() =>
            texts.Where(t => t.dropped || opened.Contains(t.root) || InOwnFolder(t)).Select(t => t.path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // In a dropped folder: one of the folders around the text, up to the dropped one, is named after an item it holds, or
        // the text is called a readme and its folder holds an item. Never when one of them is a shared place.
        private bool InOwnFolder(Found text)
        {
            var around = new List<string>();
            for (string dir = Parent(text.path); dir != null; dir = Parent(dir))
            {
                around.Add(dir);
                if (string.Equals(dir, text.root, StringComparison.OrdinalIgnoreCase)) break;
            }
            if (around.Any(Shared)) return false;
            bool Holds(string dir, Found item) => item.path.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase);
            if (around.Any(dir => items.Any(item => Holds(dir, item) && NamedAfter(dir, item.path)))) return true;
            return Readme(text.path) && items.Any(item => Holds(around[0], item));
        }

        private bool Shared(string dir) =>
            Parent(dir) == null || SharedNames.Contains(Path.GetFileName(dir)) ||
            // The place itself, or a folder that holds it ("C:/Users").
            places.Any(p => (p + "/").StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase));

        private static bool NamedAfter(string dir, string item)
        {
            var words = Words(Path.GetFileName(dir));
            return words.Count > 0 && Words(Path.GetFileNameWithoutExtension(item)).Any(words.Contains);
        }

        private static HashSet<string> Words(string name) =>
            new HashSet<string>(TextureMatching.Tokens(name).Where(w => !Common.Contains(w) && (w.Length > 2 || w.Any(c => c > 0x2E7F))));

        private static bool Readme(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            string joined = string.Concat(TextureMatching.Tokens(name, stem: false));
            return joined.StartsWith("readme", StringComparison.Ordinal) || joined.StartsWith("howto", StringComparison.Ordinal) ||
                   TextureMatching.Tokens(name, stem: false).Any(w => ReadmeWords.Contains(w) || w.EndsWith("s", StringComparison.Ordinal) && ReadmeWords.Contains(w.Substring(0, w.Length - 1)));
        }

        private static string Parent(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash <= 0 ? null : path.Substring(0, slash);
        }

        // "C:/Hats", never with a slash at its end: a drive's root is "C:".
        private static string Folder(string path) => Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');
    }
}
