using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Orbiters.Toolkit.Storage;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;

namespace Orbiters.MyAvatar.Editor
{
    // A creator's setup scene ("drag it into the hierarchy"): read in a preview scene, never in the user's Hierarchy, and
    // each item in it offered as if the creator had shipped it as a prefab. An item the scene changed (materials assigned
    // there, PhysBones added) is saved as a prefab variant of what it is made of, in the drop's own folder, with the objects
    // of the scene it refers to; one the scene left as it is, is that prefab or model itself. What only stages the item is
    // left out by what it is: objects that draw nothing (lights, cameras, empties), guide boards and floors (Unity's
    // built-in meshes), EditorOnly objects, and whole avatars (a demo avatar, a copy of the base), of which only what they
    // wear is offered. Objects that only organise the scene ("Setup" holding all of it) are looked into.
    internal static class AccessoryScenes
    {
        /// <summary>The route of a drop that read a setup scene (<see cref="DropLog"/>).</summary>
        internal const string Route = "accessory, from a setup scene";
        /// <summary>A setup scene larger than this is not read: a creator's setup is a few objects, kilobytes.</summary>
        internal const long MaxSceneBytes = 64L * 1024 * 1024;
        /// <summary>The setup scenes one drop reads, and the items one scene offers: each item read is a prefab saved.</summary>
        internal const int MaxScenes = 4, MaxItems = 12;
        internal const string Nothing = ": no clothes or accessories found in this setup scene.";

        // Unity opens a scene file apart from the open ones only through this (what Prefab Mode uses for prefabs).
        private static readonly MethodInfo OpenPreview = typeof(EditorSceneManager).GetMethod("OpenPreviewScene",
            BindingFlags.Static | BindingFlags.NonPublic, null, new[] { typeof(string) }, null);

        internal static bool IsScene(string path) => !string.IsNullOrEmpty(path) && path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// <paramref name="assets"/> with each setup scene replaced by the items it holds (<see cref="Items"/>). Main thread.
        /// </summary>
        internal static List<string> Expand(IEnumerable<string> assets, string folder, ICollection<string> ownModels, List<string> notes)
        {
            var result = new List<string>();
            foreach (var path in assets)
                if (IsScene(path)) result.AddRange(Items(path, folder, ownModels, notes));
                else result.Add(path);
            return result.Distinct().ToList();
        }

        /// <summary>
        /// The items of a setup scene, as prefab or model paths: the scene is read in a preview scene, the open scenes are
        /// neither changed nor dirtied. Variants are saved in <paramref name="folder"/>. <paramref name="ownModels"/>: the
        /// avatar's own model files, left out with a note. What could not be read or saved is said in <paramref name="notes"/>.
        /// </summary>
        internal static List<string> Items(string scenePath, string folder, ICollection<string> ownModels, List<string> notes)
        {
            string name = Path.GetFileName(scenePath);
            Scene scene;
            try { scene = Open(scenePath); }
            catch (Exception ex) when (ex is InvalidOperationException || ex is TargetInvocationException || ex is ArgumentException)
            {
                notes.Add(name + ": this setup scene could not be read. " + (ex.InnerException ?? ex).Message);
                return new List<string>();
            }
            try { return Items(scene, name, folder, ownModels, notes); }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        internal static Scene Open(string path)
        {
            if (OpenPreview == null) throw new InvalidOperationException("This version of Unity cannot read a scene apart from the open ones.");
            var scene = (Scene)OpenPreview.Invoke(null, new object[] { path });
            if (!scene.IsValid()) throw new InvalidOperationException("It is not a readable scene.");
            return scene;
        }

        private sealed class Reading
        {
            public readonly List<GameObject> found = new List<GameObject>();
            public int missing;
            public bool own;
        }

        /// <summary>The items of a scene already read (<paramref name="name"/>: its file name, for the notes). It is changed: it is thrown away after.</summary>
        internal static List<string> Items(Scene scene, string name, string folder, ICollection<string> ownModels, List<string> notes)
        {
            var reading = new Reading();
            foreach (var root in scene.GetRootGameObjects()) Visit(root, ownModels, reading);
            // An item made of files the project does not have (a material, a mesh, a script) is not offered as if it were whole.
            var whole = reading.found.Where(item => { bool ok = !Missing(item); if (!ok) reading.missing++; return ok; }).ToList();
            int over = Math.Max(0, whole.Count - MaxItems);
            var items = new List<string>();
            var failures = new List<string>();
            // Each item takes along the objects of the scene it refers to, before any is saved: an item is never another's part.
            var kept = whole.Take(MaxItems).ToList();
            var without = new Dictionary<GameObject, int>();
            foreach (var item in kept) without[item] = BringAlong(item, kept);
            foreach (var item in kept)
            {
                try
                {
                    string path = Save(item, folder);
                    if (path == null) { failures.Add(item.name.Trim()); continue; }
                    items.Add(path);
                    if (without[item] > 0)
                        notes.Add($"{item.name.Trim()} refers to {without[item]} object{(without[item] == 1 ? "" : "s")} of {name} that could not come with it (on a demo avatar or inside another model): check its PhysBones and constraints once it is on.");
                }
                catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
                { failures.Add(item.name.Trim() + " (" + ex.Message + ")"); }
            }
            if (reading.own) notes.Add(name + ": holds this avatar's own model, left out.");
            if (reading.missing > 0)
                notes.Add($"{name}: {reading.missing} object{(reading.missing == 1 ? " is" : "s are")} made of files this project does not have, left out. Import the package this scene came with first.");
            if (failures.Count > 0)
                notes.Add($"{name}: {failures.Count} item{(failures.Count == 1 ? "" : "s")} could not be saved as a prefab: {string.Join(", ", failures)}.");
            if (over > 0) notes.Add($"{name}: only the first {MaxItems} items are offered, {over} more left out.");
            if (reading.found.Count == 0 && !reading.own && reading.missing == 0) notes.Add(name + Nothing);
            return items.Distinct().ToList();
        }

        // Through what only organises the scene, down to the items: an EditorOnly object is never one, a missing prefab is
        // counted, a whole avatar gives what it wears, an object drawing nothing of its own (light, camera, empty, guide) is
        // skipped. A prefab or model instance, an object drawing itself, or an object holding a mesh with its bones is an item
        // whole; one that holds other items or staging beside them is looked into.
        private static void Visit(GameObject go, ICollection<string> ownModels, Reading reading)
        {
            if (go.CompareTag("EditorOnly")) return;
            if (PrefabUtility.IsPrefabAssetMissing(go)) { reading.missing++; return; }
            bool own = Owned(go, ownModels);
            if (own || go.GetComponent<VRCAvatarDescriptor>() != null)
            {
                reading.own |= own;
                reading.found.AddRange(Worn(go).Where(w => !Staging(w)));
                return;
            }
            if (!Draws(go)) return;
            if (PrefabUtility.IsOutermostPrefabInstanceRoot(go) || DrawsItself(go) || !Organizes(go)) { reading.found.Add(go); return; }
            foreach (Transform child in go.transform) Visit(child.gameObject, ownModels, reading);
        }

        // An object holding items or staging beside them, not parts of one item.
        private static bool Organizes(GameObject go) => go.transform.Cast<Transform>().Select(t => t.gameObject).Any(child =>
            child.CompareTag("EditorOnly") || PrefabUtility.IsPrefabAssetMissing(child) || PrefabUtility.IsOutermostPrefabInstanceRoot(child) ||
            child.GetComponent<VRCAvatarDescriptor>() != null || child.GetComponentInChildren<Renderer>(true) != null && !Draws(child) ||
            !Draws(child) && (child.GetComponentInChildren<Light>(true) != null || child.GetComponentInChildren<Camera>(true) != null));

        // Shown only while setting up: objects marked EditorOnly never reach an upload, and boards, floors and backdrops are
        // Unity's own planes, quads and cubes with a picture on them.
        internal static bool Staging(GameObject go) => go.CompareTag("EditorOnly") || !Draws(go);

        /// <summary>Whether an object shows something: a renderer drawing a mesh that is not one of Unity's built-in ones, or an effect.</summary>
        internal static bool Draws(GameObject go) => go.GetComponentsInChildren<Renderer>(true).Any(Draws);

        private static bool DrawsItself(GameObject go) => go.TryGetComponent(out Renderer renderer) && Draws(renderer);

        private static bool Draws(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skinned) return Real(skinned.sharedMesh);
            if (renderer is MeshRenderer) return renderer.TryGetComponent(out MeshFilter filter) && Real(filter.sharedMesh);
            return true;
        }

        private static bool Real(Mesh mesh)
        {
            if (!mesh) return false;
            string path = AssetDatabase.GetAssetPath(mesh);
            return !path.StartsWith("Library/unity default resources", StringComparison.Ordinal) && !path.StartsWith("Resources/unity_builtin_extra", StringComparison.Ordinal);
        }

        private static bool Owned(GameObject root, ICollection<string> ownModels)
        {
            string origin = AccessoryCandidates.Origin(root);
            return origin != null && ownModels != null && ownModels.Contains(origin, StringComparer.OrdinalIgnoreCase);
        }

        // What a whole avatar of the scene wears: the objects added to its model or prefab, or, on an avatar not linked to
        // one, the prefabs and models placed inside it. Its own body parts are never items.
        private static IEnumerable<GameObject> Worn(GameObject avatar)
        {
            if (PrefabUtility.IsOutermostPrefabInstanceRoot(avatar))
                return PrefabUtility.GetAddedGameObjects(avatar).Select(a => a.instanceGameObject).Where(g => g && Draws(g));
            return avatar.GetComponentsInChildren<Transform>(true).Select(t => t.gameObject)
                .Where(g => g != avatar && PrefabUtility.IsOutermostPrefabInstanceRoot(g) && Draws(g));
        }

        /// <summary>
        /// Whether an object refers to a file the project does not have: a missing script, or a material, mesh or other asset
        /// whose file is gone (a reference that is set but leads nowhere).
        /// </summary>
        internal static bool Missing(GameObject item)
        {
            foreach (var component in item.GetComponentsInChildren<Component>(true))
            {
                if (!component) return true;
                if (component is Transform) continue;
                var property = new SerializedObject(component).GetIterator();
                while (property.Next(true))
                    if (property.propertyType == SerializedPropertyType.ObjectReference && !property.objectReferenceValue && property.objectReferenceInstanceIDValue != 0) return true;
            }
            return false;
        }

        // The scene objects an item's components refer to outside it (PhysBone colliders and root transforms, constraint
        // sources under another root) are moved under it, keeping where they are, so the saved item keeps them. Objects on a
        // whole avatar, inside a model or prefab, in another item, or holding the item cannot come: their count is returned.
        private static int BringAlong(GameObject item, List<GameObject> items)
        {
            var outside = new List<Transform>();
            foreach (var component in item.GetComponentsInChildren<Component>(true))
            {
                if (!component || component is Transform) continue;
                var property = new SerializedObject(component).GetIterator();
                while (property.Next(true))
                {
                    if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                    var target = property.objectReferenceValue is GameObject go ? go.transform : property.objectReferenceValue is Component c ? c.transform : null;
                    if (target && target.gameObject.scene == item.scene && !target.IsChildOf(item.transform) && !outside.Contains(target)) outside.Add(target);
                }
            }
            int left = 0;
            foreach (var target in outside)
            {
                if (target.IsChildOf(item.transform)) continue;
                bool movable = !item.transform.IsChildOf(target) && target.GetComponentInParent<VRCAvatarDescriptor>(true) == null &&
                               (!PrefabUtility.IsPartOfPrefabInstance(target) || PrefabUtility.IsOutermostPrefabInstanceRoot(target.gameObject)) &&
                               !items.Any(other => other != item && target.IsChildOf(other.transform));
                if (movable) target.SetParent(item.transform, true);
                else left++;
            }
            return left;
        }

        // An instance the scene left as it is is the file it is made of; anything else is saved as it is in the scene: a
        // prefab variant of what it is an instance of (its overrides kept), else a prefab. Hidden in the scene (a variant to
        // pick), it is saved shown. Null when Unity could not save it.
        private static string Save(GameObject item, string folder)
        {
            if (PrefabUtility.IsOutermostPrefabInstanceRoot(item) && item.activeSelf && !PrefabUtility.HasPrefabInstanceAnyOverrides(item, false))
            {
                string source = AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(item));
                if (AccessoryCandidates.IsItem(source)) return source;
            }
            if (!item.activeSelf) item.SetActive(true);
            // The parent stays behind: what the item is placed on in the scene is not part of it.
            if (item.transform.parent) item.transform.SetParent(null, true);
            TextureImport.EnsureFolder(folder);
            string path = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + SafePaths.FileName(item.name, "Item") + ".prefab");
            SafePaths.RequireLength(Path.GetFullPath(path));
            var saved = PrefabUtility.SaveAsPrefabAsset(item, path, out bool success);
            return success && saved ? path : null;
        }

        /// <summary>Whether a path is an item saved from a setup scene (a prefab in a drop's own folder).</summary>
        internal static bool Saved(string path) => !string.IsNullOrEmpty(path) && path.StartsWith(AccessoryImport.Folder + "/", StringComparison.Ordinal) &&
            path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Once a drop's choice is over: the items it saved from setup scenes that were not put on (<paramref name="used"/>
        /// are) are removed. Only prefabs in the drop's own folder.
        /// </summary>
        internal static void RemoveUnused(string batch, ICollection<string> used)
        {
            string folder = AccessoryImport.Folder + "/" + batch;
            if (string.IsNullOrEmpty(batch) || !AssetDatabase.IsValidFolder(folder)) return;
            foreach (var path in AssetDatabase.FindAssets("t:Prefab", new[] { folder }).Select(AssetDatabase.GUIDToAssetPath).Distinct().ToList())
                if (path.StartsWith(folder + "/", StringComparison.Ordinal) && !used.Contains(path)) AssetDatabase.DeleteAsset(path);
        }

        /// <summary>
        /// Setup scenes from outside the project, copied into the drop's folder to be read there: what they refer to must be in
        /// the project already (the package they came with imported), or those items are said missing. Main thread.
        /// </summary>
        internal static List<string> CopyScenes(AccessoryImport.Drop drop, string batch)
        {
            var copies = new List<string>();
            if (drop.scenes.Count == 0) return copies;
            string folder = AccessoryImport.Folder + "/" + batch;
            TextureImport.EnsureFolder(folder);
            foreach (var scene in drop.scenes)
            {
                string target = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + SafePaths.FileName(Path.GetFileNameWithoutExtension(scene), "Setup") + ".unity");
                File.Copy(scene, AccessoryImport.ProjectRoot + "/" + target);
                AssetDatabase.ImportAsset(target, ImportAssetOptions.ForceSynchronousImport);
                copies.Add(target);
            }
            return copies;
        }
    }
}
