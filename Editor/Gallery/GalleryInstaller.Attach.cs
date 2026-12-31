using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.VRChat.Attachments;
using Orbiters.Toolkit.VRChat;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor.Gallery
{
    internal static partial class GalleryInstaller
    {
        // ---- What the import would change ----

        // The files each job's import writes, and what they were like when they were last checked (this run of the editor's: after
        // a reload they are checked again). Compared at the last moment before Unity replaces them.
        private static readonly Dictionary<string, (List<(string guid, string path)> files, List<string> stamp)> Checked = new Dictionary<string, (List<(string guid, string path)> files, List<string> stamp)>();
        private const int MostAgain = 5;
        private sealed class ChangedSinceChecked : Exception { public List<string> paths; }

        // (Of a file deleted since, Unity may still say where it was.)
        private static List<string> Places(string root, List<(string guid, string path)> files) =>
            files.Select(f => AssetDatabase.GUIDToAssetPath(f.guid) is string path && path.Length > 0 &&
                (System.IO.File.Exists(Path.Combine(root, path)) || Directory.Exists(Path.Combine(root, path))) ? path : f.path)
                .Where(p => p.StartsWith("Assets/", StringComparison.Ordinal)).ToList();

        /// <summary>
        /// What the person changed in Unity and did not save yet (a material's colour), by path: it is not in the file, which looks
        /// untouched, and the import would lose it. Never saved here: they may not want it. Each further edit changes the value.
        /// Unity's mark alone says little: it marks some by itself (shaders, custom render textures), so what is loaded is compared
        /// with the file. What Unity never writes from memory (a shader's source, a model's or picture's parts) has no such edits.
        /// </summary>
        internal static Dictionary<string, string> Unsaved(List<string> places)
        {
            var unsaved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // (A scene's objects are not loaded this way.)
            foreach (string path in places.Where(p => !p.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) && AssetDatabase.IsMainAssetAtPathLoaded(p)))
            {
                var main = AssetDatabase.LoadMainAssetAtPath(path);
                bool prefab = path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) && main is GameObject;
                if (!prefab && !(main && AssetDatabase.IsNativeAsset(main))) continue;
                var loaded = AssetDatabase.LoadAllAssetsAtPath(path).Where(o => o).ToList();
                if (loaded.Any(EditorUtility.IsDirty) && Edited(path, main, prefab, loaded) is string edits) unsaved[path] = edits;
            }
            return unsaved;
        }

        // A hash of what is loaded, or null when it is what the file holds: read a second time, apart from the project's assets. Where the
        // two cannot be told to be the same (an animator controller's states name each other; a file that cannot be read) it counts as edited.
        private static string Edited(string path, UnityEngine.Object main, bool prefab, List<UnityEngine.Object> loaded)
        {
            List<UnityEngine.Object> Parts(GameObject root) => root.GetComponentsInChildren<Transform>(true)
                .SelectMany(t => new UnityEngine.Object[] { t.gameObject }.Concat(t.GetComponents<Component>())).Where(o => o).ToList();
            string guid = AssetDatabase.AssetPathToGUID(path);
            long Id(UnityEngine.Object o) => AssetDatabase.TryGetGUIDAndLocalFileIdentifier(o, out string _, out long id) ? id : 0;
            // As text, with the objects' references to each other by their place in the list.
            List<string> Texts(List<UnityEngine.Object> objects)
            {
                var instances = objects.Select((o, i) => (key: o.GetInstanceID().ToString(), i)).ToDictionary(p => p.key, p => p.i);
                var ids = objects.Select((o, i) => (key: Id(o).ToString(), i)).GroupBy(p => p.key).ToDictionary(g => g.Key, g => g.First().i);
                string Named(string text, string pattern, Dictionary<string, int> known) =>
                    System.Text.RegularExpressions.Regex.Replace(text, pattern, m => known.TryGetValue(m.Groups[1].Value, out int i) ? "#" + i : m.Value);
                return objects.Select(o => Named(Named(EditorJsonUtility.ToJson(o), "\\{\"instanceID\":(-?\\d+)\\}", instances),
                    "\\{\"fileID\":(-?\\d+),\"guid\":\"" + guid + "\",\"type\":\\d+\\}", ids)).ToList();
            }
            string Token(List<string> texts) => Hash128.Compute(string.Join("\n", texts)).ToString();
            GameObject contents = null;
            var file = new List<UnityEngine.Object>();
            List<string> now = null;
            try
            {
                if (prefab)
                {
                    // A mesh or material kept inside the prefab is none of its objects: marked, it counts as edited.
                    var inside = loaded.Where(o => !(o is GameObject) && !(o is Component)).ToList();
                    now = Texts(Parts((GameObject)main).Concat(inside).ToList());
                    if (inside.Any(EditorUtility.IsDirty)) return Token(now);
                    now = Texts(Parts((GameObject)main));
                    file = Parts(contents = PrefabUtility.LoadPrefabContents(path));
                }
                else
                {
                    // In the file's order, as they are read from it. (Line by line: baked data can be large, or not text at all.)
                    var order = new Dictionary<string, int>();
                    if (loaded.Count > 1)
                        foreach (string line in System.IO.File.ReadLines(path))
                        {
                            if (order.Count == 0 && !line.StartsWith("%", StringComparison.Ordinal) && !line.StartsWith("---", StringComparison.Ordinal)) break;
                            if (!line.StartsWith("--- !u!", StringComparison.Ordinal)) continue;
                            string id = line.Substring(line.IndexOf('&') + 1).Split(' ')[0];
                            if (!order.ContainsKey(id)) order[id] = order.Count;
                        }
                    now = Texts(loaded.OrderBy(o => order.TryGetValue(Id(o).ToString(), out int at) ? at : int.MaxValue).ToList());
                    file = UnityEditorInternal.InternalEditorUtility.LoadSerializedFileAndForget(Path.GetFullPath(path)).Where(o => o).ToList();
                }
                if (Texts(file).SequenceEqual(now)) return null;
            }
            catch (Exception) { }
            finally
            {
                if (contents) PrefabUtility.UnloadPrefabContents(contents);
                else foreach (var o in file) if (o && !EditorUtility.IsPersistent(o)) UnityEngine.Object.DestroyImmediate(o);
            }
            return now != null ? Token(now) : Session + " " + loaded.Where(EditorUtility.IsDirty).Sum(o => (long)EditorUtility.GetDirtyCount(o));
        }

        // A line for each file. Every save changes it; whether the content differs is for the check to say.
        private static List<string> Stamp(string root, List<string> places, Dictionary<string, string> unsaved)
        {
            string Of(string path) { var file = new FileInfo(Path.Combine(root, path)); return file.Exists ? file.Length + " " + file.LastWriteTimeUtc.Ticks : "-"; }
            return places.Select(p => p + "|" + Of(p) + "|" + Of(p + ".meta") + "|" + (unsaved.TryGetValue(p, out string edits) ? edits : "")).ToList();
        }

        // Files changed after they were checked, or after the yes for them: checked, and asked about, again. Not for good, when
        // something keeps writing them. False when the job ended for it.
        private static bool Again(GalleryJob job, IEnumerable<string> paths)
        {
            if (++job.again <= MostAgain) return true;
            var names = paths.Take(3).ToList();
            Fail(job, string.Join(", ", names) + $" kept changing while {job.assetName} was being installed. They were not replaced. Retry once nothing changes them any more.", report: false);
            return false;
        }

        private static async Task PreviewImport(GalleryJob job, CancellationToken cancellation)
        {
            var index = await Task.Run(() => UnityPackageIndex.Read(job.packagePath), cancellation);
            string project = GalleryLedger.ProjectRoot;
            var files = index.Entries.Where(e => e.Path.StartsWith("Assets/", StringComparison.Ordinal)).Select(e => (e.Guid, e.Path)).ToList();
            var places = Places(project, files);
            var unsaved = Unsaved(places);
            Checked[job.id] = (files, await Task.Run(() => Stamp(project, places, unsaved), cancellation));
            var preview = await UnityPackagePreview.CreateAsync(job.packagePath, index, cancellation);
            string root = GalleryLedger.ProjectRoot;
            // What the project had before: kept by Cleanup whatever the gallery does to it. Files another gallery
            // installation brought (an earlier version of this one) stay the gallery's: this installation owns them too.
            var entries = GalleryLedger.Entries;
            var galleryOwned = new HashSet<string>(entries.SelectMany(e => e.files).Select(f => f.guid), StringComparer.OrdinalIgnoreCase);
            job.preexisting = await Task.Run(() => preview.Unchanged.Concat(preview.Replaced).Where(c => !galleryOwned.Contains(c.Guid))
                .Select(c => FileRecord(root, c.Guid, c.ProjectPath)).Where(f => f != null).ToList(), cancellation);
            job.importGuids = preview.ImportGuids.ToList();
            // What each file holds in the package: the import is done once the project's files are these.
            var hashes = await Task.Run(() => UnityPackageFiles.AssetHashes(job.packagePath), cancellation);
            var settings = preview.HasConflicts ? await Task.Run(() => UnityPackageFiles.ImportSettingsHashes(job.packagePath), cancellation) : new Dictionary<string, string>();
            job.expected = job.importGuids.Where(hashes.ContainsKey)
                .Select(g => new GalleryFile { guid = g, hash = hashes[g], settings = settings.TryGetValue(g, out string s) ? s : null }).ToList();
            job.unchanged = preview.Unchanged.Select(c => c.Guid).ToList();
            job.settled = !preview.HasConflicts;
            var brought = Brought(job, entries);
            job.found = preview.Unchanged.Where(c => !brought[c.Guid].Any(b => hashes.TryGetValue(c.Guid, out string hash) && string.Equals(b.file.hash, hash, StringComparison.OrdinalIgnoreCase)))
                .Select(c => c.Guid).ToList();
            var changed = new List<(UnityPackagePreview.Change change, GalleryFile now)>();
            if (preview.HasConflicts)
            {
                bool fixes = OrbitersFeatures.IsEnabled(VrchatImportSettings.Feature);
                changed = await Task.Run(() => ChangedByThePerson(job, preview, root, brought, unsaved, fixes), cancellation);
            }
            if (changed.Count > 0)
            {
                if (job.agreed.Count > 0 && !Again(job, changed.Select(c => c.change.ProjectPath))) return;
                job.asked = changed.Where(c => c.now != null).Select(c => c.now).ToList();
                Ask(job, "conflicts", $"Adding {job.assetName} replaces {UnityPackagePreview.Summary(changed.Select(c => c.change))} your project already has, for every avatar and scene using them.",
                    changed.Select(c => c.change).Select(c => c.ProjectPath + (c.Moved ? "  (the package names it " + c.PackagePath + ")" : "")));
                return;
            }
            // Never imported: entries outside Assets/ (copies of VPM packages), and what the project has already as the package has it
            // (an edit of it that is not saved yet stays). A copy of the package holds the rest, each where the project keeps it: by
            // itself Unity follows no moved file, it writes another one at the package's path.
            DeleteCopy(job);
            var write = preview.Added.Concat(preview.Replaced).ToList();
            if (write.Count == 0) { Imported(job); return; }
            var moved = preview.Replaced.Where(c => c.Moved).ToDictionary(c => c.Guid, c => c.ProjectPath, StringComparer.OrdinalIgnoreCase);
            if (preview.Skipped.Count + preview.Unchanged.Count + moved.Count > 0)
            {
                job.importPath = CopyPath(job);
                var keep = new HashSet<string>(write.Select(c => c.Guid), StringComparer.OrdinalIgnoreCase);
                await Task.Run(() => CopyPackage(job.packagePath, job.importPath, keep, moved, cancellation), cancellation);
            }
            else job.importPath = job.packagePath;
            Move(job, GalleryJob.Import, "Importing…", 0.55f);
        }

        private static string CopyPath(GalleryJob job) => Path.Combine(GalleryApi.StagingFolder, job.id + "-assets.unitypackage");

        // Needed for its import only: a retry makes it again.
        private static void DeleteCopy(GalleryJob job)
        {
            foreach (string path in new[] { CopyPath(job), CopyPath(job) + ".tmp" })
                try { System.IO.File.Delete(path); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        /// <summary>
        /// Writes a package of the entries of <paramref name="keep"/>, those of <paramref name="paths"/> naming another path. It has
        /// its name only once it is whole; what a failure leaves goes with <see cref="DeleteCopy"/>, when the job ends.
        /// </summary>
        private static void CopyPackage(string source, string destination, ISet<string> keep, IReadOnlyDictionary<string, string> paths, CancellationToken cancellation)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            var buffer = new byte[81920];
            using (var output = new System.IO.Compression.GZipStream(System.IO.File.Create(destination + ".tmp"), System.IO.Compression.CompressionLevel.Fastest))
            {
                UnityPackageReader.Read(source, null, record =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!keep.Contains(record.Guid)) return;
                    var (header, content, size) = (record.Header, record.Content, record.Size);
                    if (record.Part == UnityPackageReader.Part.Pathname && paths.TryGetValue(record.Guid, out string path))
                    {
                        byte[] text = System.Text.Encoding.UTF8.GetBytes(path);
                        header = (byte[])header.Clone();
                        (content, size) = (new MemoryStream(text, false), text.Length);
                        // The tar header (the last 512 bytes): the size, and the checksum, counted with its own field as spaces.
                        int at = header.Length - 512;
                        System.Text.Encoding.ASCII.GetBytes(Convert.ToString(size, 8).PadLeft(11, '0') + "\0", 0, 12, header, at + 124);
                        System.Text.Encoding.ASCII.GetBytes("        ", 0, 8, header, at + 148);
                        System.Text.Encoding.ASCII.GetBytes(Convert.ToString(header.Skip(at).Sum(b => b), 8).PadLeft(6, '0') + "\0 ", 0, 8, header, at + 148);
                    }
                    output.Write(header, 0, header.Length);
                    for (int read; (read = content.Read(buffer, 0, buffer.Length)) > 0;)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, read);
                    }
                    int padding = (int)((512 - size % 512) % 512);
                    output.Write(new byte[padding], 0, padding);
                });
                output.Write(new byte[1024], 0, 1024);
            }
            System.IO.File.Move(destination + ".tmp", destination);
        }

        /// <summary>
        /// Of the files the import replaces, those that are not for certain this item's own, as it brought them: with a content
        /// no installation of it brought (<paramref name="brought"/>), or import settings that neither the last one to bring that
        /// content left nor this package has: an older version's may be what the person set again. The
        /// settings My Avatar changes by itself for VRChat (<paramref name="fixes"/>: it does; <see cref="VrchatImportSettings"/>)
        /// are nobody's work: it changes them again. Nor those a yes was given for, while they are as they were then.
        /// One with edits that are not saved (<paramref name="unsaved"/>) is asked about whatever its file holds.
        /// </summary>
        private static List<(UnityPackagePreview.Change change, GalleryFile now)> ChangedByThePerson(GalleryJob job, UnityPackagePreview preview, string root, ILookup<string, (GalleryFile file, long at)> brought, Dictionary<string, string> unsaved, bool fixes)
        {
            var packaged = job.expected.ToLookup(f => f.guid, f => f.settings, StringComparer.OrdinalIgnoreCase);
            return preview.Replaced.Select(change => (change, now: FileRecord(root, change.Guid, change.ProjectPath))).Where(file =>
            {
                var (change, now) = file;
                if (now == null) return true;
                now.unsaved = unsaved.TryGetValue(change.ProjectPath, out string edits) ? edits : null;
                bool Same(string hash) => string.Equals(hash, now.hash, StringComparison.OrdinalIgnoreCase);
                var yes = job.agreed.Where(f => string.Equals(f.guid, change.Guid, StringComparison.OrdinalIgnoreCase) && Same(f.hash)).ToList();
                if (now.unsaved != null) return !yes.Any(f => f.settings == now.settings && f.unsaved == now.unsaved);
                if (yes.Any(f => f.settings == now.settings)) return false;
                if (now.settings == null) return true;
                var same = yes.Select(f => f.settings).Concat(brought[change.Guid].Where(b => Same(b.file.hash)).OrderByDescending(b => b.at).Select(b => b.file.settings)).ToList();
                if (same.Count == 0) return true;
                var known = new HashSet<string>(same.Where(s => s != null).Take(1).Concat(packaged[change.Guid]).Where(s => s != null));
                if (known.Contains(now.settings)) return false;
                if (!fixes) return true;
                try { return !VrchatImportSettings.Undone(System.IO.File.ReadAllText(Path.Combine(root, change.ProjectPath) + ".meta")).Any(meta => known.Contains(UnityPackageFiles.ImportSettingsHash(meta))); }
                catch (IOException) { return true; }
                catch (UnauthorizedAccessException) { return true; }
            }).ToList();
        }

        // What the job's item brought to the project, by GUID, and when: not what an installation of it only found there the same,
        // which stays another's. An entry of an earlier version (without that list) counts for nothing: it took what the file held at
        // that moment, perhaps painted meanwhile, and did not say what it only found. Nothing tells afterwards.
        private static ILookup<string, (GalleryFile file, long at)> Brought(GalleryJob job, List<GalleryLedger.Entry> entries) =>
            entries.Where(e => e.found != null && SameItem(job, e)).SelectMany(e =>
            {
                var found = new HashSet<string>(e.found, StringComparer.OrdinalIgnoreCase);
                return e.files.Where(f => !found.Contains(f.guid)).Concat(e.replaced).Select(f => (file: f, at: e.installedAt));
            }).ToLookup(b => b.file.guid, StringComparer.OrdinalIgnoreCase);

        // Whether an installation in the ledger is of the job's item: asset ids are their server's, which an earlier version did not
        // record (the item's name tells then). A creator's test has none.
        private static bool SameItem(GalleryJob job, GalleryLedger.Entry entry) => job.assetId > 0 && entry.assetId == job.assetId &&
            (string.IsNullOrEmpty(entry.server) ? entry.assetName == job.assetName : entry.server == Parts(job.context).server);

        internal static GalleryFile FileRecord(string root, string guid, string path)
        {
            try
            {
                string full = Path.Combine(root, path);
                if (!System.IO.File.Exists(full)) return null;
                string meta = full + ".meta";
                return new GalleryFile
                {
                    guid = guid, path = path, hash = UnityPackageFiles.FileHash(full), bytes = new FileInfo(full).Length,
                    settings = System.IO.File.Exists(meta) ? UnityPackageFiles.ImportSettingsHash(System.IO.File.ReadAllText(meta)) : null,
                };
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        // ---- Import (Unity's native importer: it runs to the end once started) ----

        private static async Task ImportPackage(GalleryJob job, CancellationToken cancellation)
        {
            if (job.importing)
            {
                // A reload or restart interrupted the wait: done only when every file is the package's (an update finds
                // the older version's files under the same GUIDs); otherwise it imports again.
                job.importing = false;
                if ((await Mismatched(job, cancellation)).Count == 0) { Imported(job); return; }
                // What Unity wrote before is the item's; the rest is checked again, as it may have changed since.
                RecordFiles(job, onAvatar: false);
            }
            if (string.IsNullOrEmpty(job.importPath) || !System.IO.File.Exists(job.importPath)) { Move(job, GalleryJob.Preview, "Checking your project…", 0.5f); return; }
            if (job.importGuids.Count == 0) { Imported(job); return; }
            if (!Checked.TryGetValue(job.id, out var check)) { Move(job, GalleryJob.Preview, "Checking your project…", 0.5f); return; }
            Checked.Remove(job.id);
            string root = GalleryLedger.ProjectRoot;
            var readOnly = new List<string>();
            job.status = "Importing " + job.assetName + "…"; job.progress = 0.6f;
            GalleryJournal.Save(job);
            // Cancelling while another package imports stops this one before it starts; once Unity's importer started,
            // only once it has finished.
            try
            {
                await UnityPackageImport.ImportAsync(job.importPath, cancellation, () =>
                {
                    job.importing = true; GalleryJournal.Save(job);
                    // Last: other imports may have gone first, and the person works on meanwhile.
                    var places = Places(root, check.files);
                    var changed = Stamp(root, places, Unsaved(places)).Except(check.stamp).Select(line => line.Split('|')[0]).ToList();
                    if (changed.Count > 0) throw new ChangedSinceChecked { paths = changed };
                    readOnly = places.SelectMany(p => new[] { Path.Combine(root, p), Path.Combine(root, p) + ".meta" }).Where(p => System.IO.File.Exists(p) && new FileInfo(p).IsReadOnly).ToList();
                });
            }
            catch (ChangedSinceChecked since)
            {
                job.importing = false;
                if (Again(job, since.paths)) Move(job, GalleryJob.Preview, "Checking your project…", 0.5f);
                return;
            }
            catch (OperationCanceledException) when (job.importing)
            {
                job.importing = false;
                job.imported = true;
                RecordFiles(job, onAvatar: false);
                throw;
            }
            finally
            {
                // Unity replaces a read-only file and leaves it writable.
                foreach (string path in readOnly)
                    try { if (System.IO.File.Exists(path)) System.IO.File.SetAttributes(path, System.IO.File.GetAttributes(path) | FileAttributes.ReadOnly); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            job.importing = false;
            while (EditorApplication.isCompiling || EditorApplication.isUpdating) await Task.Delay(150);
            var wrong = await Mismatched(job, CancellationToken.None);
            if (wrong.Count > 0)
            {
                // Whatever Unity wrote is the gallery's (Cleanup knows it); Retry imports the package again.
                job.imported = false;
                RecordFiles(job, onAvatar: false);
                Fail(job, $"Unity did not import every file of {job.assetName} ({string.Join(", ", wrong.Take(3))}{(wrong.Count > 3 ? $" and {wrong.Count - 3} more" : "")}). Retry imports it again.");
                return;
            }
            job.imported = job.settled = true;
            RecordFiles(job, onAvatar: false);
            if (job.cancelRequested) { Finish(job, GalleryJob.Cancelled, CancelledText(job)); return; }
            Move(job, GalleryJob.Attach, "Adding it to the avatar…", 0.85f);
        }

        private static void Imported(GalleryJob job)
        {
            job.imported = true;
            RecordFiles(job, onAvatar: false);
            Move(job, GalleryJob.Attach, "Adding it to the avatar…", 0.85f);
        }

        /// <summary>The package's files the project does not hold as the package has them (missing, or imported with other content).</summary>
        internal static async Task<List<string>> Mismatched(GalleryJob job, CancellationToken cancellation)
        {
            string root = GalleryLedger.ProjectRoot;
            var unchanged = new HashSet<string>(job.unchanged, StringComparer.OrdinalIgnoreCase);
            var files = job.expected.Select(f => (f.hash, path: AssetDatabase.GUIDToAssetPath(f.guid), f.guid)).ToList();
            return await Task.Run(() => files.Where(f =>
            {
                cancellation.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(f.path)) return true;
                string full = Path.Combine(root, f.path);
                if (Directory.Exists(full)) return false;
                try { return !System.IO.File.Exists(full) || !unchanged.Contains(f.guid) && !string.Equals(UnityPackageFiles.FileHash(full), f.hash, StringComparison.OrdinalIgnoreCase); }
                catch (IOException) { return true; }
                catch (UnauthorizedAccessException) { return true; }
            }).Select(f => string.IsNullOrEmpty(f.path) ? f.guid : f.path).ToList(), cancellation);
        }

        /// <summary>
        /// Records the files the import brought in the ledger as soon as they are in the project, also when nothing ends up
        /// on the avatar (a failed or cancelled installation): Cleanup can find them. <paramref name="onAvatar"/>: the
        /// installation is on its avatar now (its files are in use). Only files that hold what the package has: one an import
        /// stopped before is still the project's own, and so is one that was there with settings the package does not have.
        /// </summary>
        internal static void RecordFiles(GalleryJob job, bool onAvatar)
        {
            string root = GalleryLedger.ProjectRoot;
            var package = job.expected.GroupBy(f => f.guid, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var preexisting = new HashSet<string>(job.preexisting.Select(f => f.guid), StringComparer.OrdinalIgnoreCase);
            var before = new HashSet<string>(GalleryLedger.Entries.Where(e => e.installId != job.id).SelectMany(e => e.files).Select(f => f.guid).Concat(preexisting), StringComparer.OrdinalIgnoreCase);
            var found = new HashSet<string>(job.found ?? preexisting.ToList(), StringComparer.OrdinalIgnoreCase);
            List<GalleryFile> Records(IEnumerable<string> guids)
            {
                var records = new List<GalleryFile>();
                foreach (string guid in guids)
                {
                    var file = FileRecord(root, guid, AssetDatabase.GUIDToAssetPath(guid));
                    if (file == null || !package.TryGetValue(guid, out var its) || !string.Equals(file.hash, its.hash, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!job.settled && file.settings != its.settings)
                    {
                        if (before.Contains(guid)) continue;
                        file.settings = null;
                    }
                    records.Add(file);
                }
                return records;
            }
            GalleryLedger.Record(new GalleryLedger.Entry
            {
                installId = job.id, avatar = job.avatar, avatarName = job.avatarName, assetId = job.assetId, assetName = job.assetName, version = job.version,
                server = Parts(job.context).server, releaseId = job.releaseId, variantId = job.variantId, installedAt = DateTime.UtcNow.Ticks, removedAt = onAvatar ? 0 : DateTime.UtcNow.Ticks,
                preexisting = job.preexisting, found = found.ToList(),
                files = Records(job.importGuids.Where(g => !preexisting.Contains(g))), replaced = Records(job.importGuids.Where(g => preexisting.Contains(g) && !found.Contains(g))),
            });
        }

        // ---- Attach exactly what the manifest declares ----

        private static void Attach(GalleryJob job, MyAvatar avatar)
        {
            // A retry finds what an earlier run placed: never a second copy, only the prefabs missing from it are placed.
            var existing = Of(avatar, job.id);
            var setup = job.manifest.Setup(job.setupKey);
            var unplaced = Unplaced(setup, existing);
            if (unplaced.Count == 0) { job.placed = existing.Select(a => GlobalObjectId.GetGlobalObjectIdSlow(a).ToString()).ToList(); Move(job, GalleryJob.Verify, "Checking it…", 0.95f); return; }
            var prefabs = unplaced.Select(p => (item: p, asset: AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(p.guid)))).ToList();
            var missing = prefabs.Where(p => p.asset == null).Select(p => p.item.name).ToList();
            if (missing.Count > 0)
            {
                // Retry imports the package again instead of looking for the same files once more.
                job.imported = false;
                Fail(job, $"Unity did not import {string.Join(", ", missing)}. Retry imports it again; Cleanup removes the files it brought.");
                return;
            }
            // The bones the creator put its prefabs on: an avatar without one of them gets nothing.
            var bones = new Dictionary<GallerySetupPrefab, Transform>();
            Orbiters.Toolkit.Armature.AvatarBoneIndex index = null;
            foreach (var (item, _) in prefabs)
            {
                if (item.attach?.mode != "parent" || string.IsNullOrEmpty(item.attach.bone)) continue;
                index = index ?? Orbiters.Toolkit.Armature.AvatarBoneIndex.Build(avatar.transform,
                    Orbiters.Toolkit.Editor.Posing.AvatarSkeleton.Bones(avatar.transform, AttachmentPlanner.Body(avatar.transform)));
                var target = Enum.TryParse(item.attach.bone, true, out HumanBodyBones bone) && bone != HumanBodyBones.LastBone ? index.Humanoid(bone) : null;
                if (target == null) { Fail(job, $"{item.name} goes on the avatar's {ObjectNames.NicifyVariableName(item.attach.bone)}, which {job.avatarName} does not have. Nothing was added to the avatar."); return; }
                bones[item] = target;
            }

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("My Avatar: add " + job.assetName);
            var placed = new List<OrbitersAttachment>();
            try
            {
                foreach (var (item, asset) in prefabs)
                {
                    var instance = AccessoryPlacement.Instantiate(asset, avatar.transform, item.name);
                    var attachment = AccessoryPlacement.Install(instance, avatar.transform, item.guid, AssetDatabase.GetAssetPath(asset), out var plan);
                    if (attachment == null) { Undo.DestroyObjectImmediate(instance); throw new InvalidOperationException(item.name + " has nothing to show on the avatar."); }
                    if (bones.TryGetValue(item, out var target)) AttachmentInstaller.Retarget(attachment, target, snap: false);
                    else if (AccessoryPlacement.Fitted(plan) && item.attach?.mode != "configured")
                        AttachmentFit.Fit(attachment, avatar.transform);
                    attachment.gallery = Receipt(job, setup);
                    // Its creator says it is not worn on the body, or it is a prop this Toolkit fits itself (N4N0, the drawing
                    // pen): never asked about a refit, also once later Toolkit versions no longer recognise this version of it.
                    attachment.neverRefit = item.attach?.refit == false || AttachmentHooks.Fits(instance);
                    EditorUtility.SetDirty(attachment);
                    placed.Add(attachment);
                }
            }
            catch (Exception ex)
            {
                // Scene changes of a failed attach are rolled back; imported files stay for Cleanup.
                Undo.CollapseUndoOperations(group);
                Undo.RevertAllDownToGroup(group);
                Fail(job, ex.Message + " Nothing was added to the avatar; its files are in the project (Cleanup removes them).");
                return;
            }
            Undo.CollapseUndoOperations(group);
            Undo.IncrementCurrentGroup();
            job.placed = existing.Concat(placed).Select(a => GlobalObjectId.GetGlobalObjectIdSlow(a).ToString()).ToList();
            EditorSceneManager.MarkSceneDirty(avatar.gameObject.scene);
            Move(job, GalleryJob.Verify, "Checking it…", 0.95f);
        }

        private static OrbitersAttachment.GalleryReceipt Receipt(GalleryJob job, GallerySetup setup) => new OrbitersAttachment.GalleryReceipt
        {
            assetId = job.assetId, releaseId = job.releaseId, variantId = job.variantId, assetName = job.assetName, version = job.version,
            setup = setup?.key, sha256 = job.sha256, creatorName = job.creatorName, installId = job.id, installedAtTicks = DateTime.UtcNow.Ticks,
        };

        // ---- Verify: the avatar wears it; only then is it "Installed" ----

        private static List<OrbitersAttachment> Of(MyAvatar avatar, string installId) =>
            AttachmentInstaller.Installed(avatar.transform).Where(a => a && a.gallery != null && a.gallery.installId == installId).ToList();

        /// <summary>The setup's prefabs that none of <paramref name="placed"/> is a copy of (each copy counts once).</summary>
        internal static List<GallerySetupPrefab> Unplaced(GallerySetup setup, IEnumerable<OrbitersAttachment> placed)
        {
            var left = placed.ToList();
            var unplaced = new List<GallerySetupPrefab>();
            foreach (var prefab in setup?.prefabs ?? new List<GallerySetupPrefab>())
            {
                var copy = left.FirstOrDefault(a => string.Equals(a.source, prefab.guid, StringComparison.OrdinalIgnoreCase));
                if (copy != null) left.Remove(copy); else unplaced.Add(prefab);
            }
            return unplaced;
        }

        /// <summary>
        /// The older copies and the new ones of an update, each with the one of the same prefab (its source), else of the
        /// same name (a version built into a folder of its own has new GUIDs), else in their order.
        /// </summary>
        internal static List<(OrbitersAttachment old, OrbitersAttachment now)> Pairs(List<OrbitersAttachment> olds, List<OrbitersAttachment> news)
        {
            var pairs = new List<(OrbitersAttachment, OrbitersAttachment)>();
            var left = news.ToList();
            var unmatched = olds.ToList();
            void Match(Func<OrbitersAttachment, OrbitersAttachment, bool> same)
            {
                foreach (var old in unmatched.ToList())
                {
                    var now = left.FirstOrDefault(n => same(old, n));
                    if (now == null) continue;
                    left.Remove(now); unmatched.Remove(old);
                    pairs.Add((old, now));
                }
            }
            Match((old, now) => !string.IsNullOrEmpty(old.source) && string.Equals(now.source, old.source, StringComparison.OrdinalIgnoreCase));
            Match((old, now) => old.name == now.name);
            for (int i = 0; i < unmatched.Count && i < left.Count; i++) pairs.Add((unmatched[i], left[i]));
            return pairs;
        }

        /// <summary>
        /// The new copy where the older one was: put on the same bone, at the same place (one attached to a bone keeps where
        /// it was moved), shown or hidden as it was, with the name it was given on its card. A fitted garment is fitted again
        /// (its fit follows the new version's meshes) and keeps only whether it shows and its name.
        /// </summary>
        internal static void CarryPlacement(OrbitersAttachment old, OrbitersAttachment now)
        {
            if (!old || !now) return;
            if (old.mode == OrbitersAttachment.AttachMode.Parent && now.mode == OrbitersAttachment.AttachMode.Parent && old.parent != null)
            {
                if (now.parent != old.parent) AttachmentInstaller.Retarget(now, old.parent, snap: false);
                if (now.transform.parent == old.transform.parent)
                {
                    Undo.RecordObject(now.transform, "Keep " + now.name + "'s place");
                    now.transform.localPosition = old.transform.localPosition;
                    now.transform.localRotation = old.transform.localRotation;
                    now.transform.localScale = old.transform.localScale;
                }
            }
            if (now.gameObject.activeSelf != old.gameObject.activeSelf)
            {
                Undo.RecordObject(now.gameObject, "Keep " + now.name + " shown or hidden");
                now.gameObject.SetActive(old.gameObject.activeSelf);
            }
            if (!string.IsNullOrEmpty(old.displayName) && old.displayNameFor == old.name && string.IsNullOrEmpty(now.displayName))
            {
                Undo.RecordObject(now, "Keep " + now.name + "'s name");
                now.displayName = old.displayName;
                now.displayNameFor = now.name;
            }
            EditorUtility.SetDirty(now);
        }

        private static void Verify(GalleryJob job, MyAvatar avatar)
        {
            var attachments = Of(avatar, job.id);
            if (attachments.Count == 0) { Fail(job, "It was imported but is not on the avatar any more (removed or undone). Retry adds it again."); return; }
            // Every prefab its setup declares, not some of them.
            var absent = Unplaced(job.manifest.Setup(job.setupKey), attachments);
            if (absent.Count > 0) { Fail(job, $"{string.Join(", ", absent.Select(p => p.name))} {(absent.Count == 1 ? "is" : "are")} not on the avatar any more (removed or undone). Retry adds {(absent.Count == 1 ? "it" : "them")} again."); return; }
            if (attachments.Any(a => !a.GetComponentsInChildren<Renderer>(true).Any())) { Fail(job, "It is on the avatar but shows nothing: check its materials and meshes."); return; }
            var loose = attachments.FirstOrDefault(a => a.mode == OrbitersAttachment.AttachMode.Parent && (a.parent == null || !a.parent.IsChildOf(avatar.transform)));
            if (loose != null) { Fail(job, $"{loose.name} is not on a bone of {job.avatarName}. Retry adds it again."); return; }
            // An update replaces the previous installation only once the new one is in place.
            if (!string.IsNullOrEmpty(job.updateOf))
            {
                var olds = AttachmentInstaller.Installed(avatar.transform).Where(a => a && a.gallery?.installId == job.updateOf).ToList();
                // Each new copy keeps what was chosen for the older copy of the same prefab: its card's settings (N4N0's
                // text slots, an item's switches), the bone it was put on and where, whether it shows, the name it was given.
                foreach (var (old, now) in Pairs(olds, attachments))
                {
                    try { AttachmentHooks.CarryOptions(old.gameObject, now.gameObject); }
                    catch (Exception ex) { Debug.LogWarning("[My Avatar] " + job.assetName + " was updated without its earlier settings (set them again on its card): " + ex.Message); }
                    try { CarryPlacement(old, now); }
                    catch (Exception ex) { Debug.LogWarning("[My Avatar] " + job.assetName + " was updated without its earlier place (put it back with Bone ▾): " + ex.Message); }
                }
                foreach (var old in olds) AttachmentInstaller.Remove(old);
                GalleryLedger.MarkRemoved(job.updateOf);
            }
            RecordFiles(job, onAvatar: true);
            // Another installation of it that still asks something (up to 0.11.21 Add could begin a second one) has nothing left to do.
            // Ended first: the last to change is the one the card shows.
            foreach (var other in GalleryJournal.All.Where(j => j.Waiting && !j.Terminal && job.assetId > 0 && j.assetId == job.assetId && OnServer(j, job.context) && FindAvatar(j) == avatar &&
                         GalleryUI.CompareVersions(j.version, job.version) <= 0).ToList()) Drop(other);
            Finish(job, GalleryJob.Complete, job.updateOf != null ? $"Updated to {job.version}." : $"{job.assetName} {job.version} is on {job.avatarName}.");
            AccessoryService.NotifyChanged(avatar);
        }

        // ---- Installed gallery assets ----

        /// <summary>The gallery assets on the avatar: one receipt per installation, with its attachments.</summary>
        internal static List<(OrbitersAttachment.GalleryReceipt receipt, List<OrbitersAttachment> attachments)> Installed(MyAvatar avatar)
        {
            if (!avatar) return new List<(OrbitersAttachment.GalleryReceipt, List<OrbitersAttachment>)>();
            return AttachmentInstaller.Installed(avatar.transform).Where(a => a && a.gallery != null && a.gallery.Installed)
                .GroupBy(a => a.gallery.installId ?? a.gallery.assetId.ToString())
                .Select(g => (g.First().gallery, g.ToList())).ToList();
        }

        /// <summary>
        /// Takes an installation off the avatar (one Undo step). Its files stay in the project: other avatars may use them,
        /// and Cleanup removes them once nothing does.
        /// </summary>
        internal static void Remove(MyAvatar avatar, string installId)
        {
            var attachments = AttachmentInstaller.Installed(avatar.transform).Where(a => a && a.gallery?.installId == installId).ToList();
            if (attachments.Count == 0) return;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("My Avatar: remove " + attachments[0].gallery.assetName);
            foreach (var attachment in attachments) AttachmentInstaller.Remove(attachment);
            Undo.CollapseUndoOperations(group);
            // Not saved: Cleanup still counts it as installed and keeps its files.
            try { GalleryLedger.MarkRemoved(installId); }
            catch (IOException ex) { Debug.LogWarning("[My Avatar] " + ex.Message + ": Cleanup keeps " + attachments[0].gallery.assetName + "'s files."); }
            foreach (var job in GalleryJournal.All.Where(j => j.id == installId && j.Terminal).ToList()) GalleryJournal.Remove(job);
            AccessoryService.NotifyChanged(avatar);
        }
    }
}
