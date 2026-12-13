using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Orbiters.Toolkit.Editor.VRChat;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace Orbiters.MyAvatar.Editor.Locomotion
{
    /// <summary>What an avatar has of GoGoLoco: its prefab, or a setup made another way.</summary>
    internal sealed class GoGoLocoReport
    {
        /// <summary>The GoGoLoco prefab on the avatar (added here or from GoGoLoco's own window), if any.</summary>
        public GameObject Prefab;
        /// <summary>The version of GoGoLoco that prefab is (All, Beyond...), null when it is not one of the installed package's.</summary>
        public GoGoLocoVariant Variant;
        /// <summary>GoGoLoco set up another way (what it is), or null.</summary>
        public string Existing;
        public GameObject ExistingObject;
        /// <summary>
        /// GoGoLoco set up on the avatar other than through <see cref="Prefab"/>, with what gave it away (its layers merged
        /// into the avatar's controllers, its Go/ parameters, its menu); empty when none. Beside <see cref="Prefab"/>, the
        /// avatar has GoGoLoco twice.
        /// </summary>
        public ForeignSetup Foreign = new ForeignSetup();
        /// <summary>
        /// Another locomotion VRCFury builds in place of the avatar's own (<see cref="GoGoLoco.OtherLocomotion"/>): Rexouium
        /// 1.7's “LocomotionReplace”. VRCFury builds only one, so beside GoGoLoco the upload stops. Empty when none.
        /// </summary>
        public List<GameObject> OtherLocomotion = new List<GameObject>();
        /// <summary>
        /// Why <see cref="OtherLocomotion"/> cannot be left out of uploads on its own (its object carries more than that
        /// locomotion: other features, objects under it, or it is the avatar), or null when it can.
        /// </summary>
        public string Shared;
        /// <summary>What My Avatar left out of uploads for GoGoLoco (tagged EditorOnly, with its mark), still out.</summary>
        public List<GameObject> LeftOut = new List<GameObject>();

        public bool SetUp => Prefab != null || Existing != null;
    }

    /// <summary>
    /// GoGoLoco, Franada's locomotion system, in one click: when it is missing (with VRCFury when the project has neither
    /// VRCFury nor Modular Avatar), what would be downloaded is shown first and comes through VPM once accepted
    /// (<see cref="Downloads"/>), then its prefab goes on the avatar, as GoGoLoco's own Tools &gt; GoGoLoco &gt; Add Prefabs
    /// window does. Its files stay as they are.
    /// </summary>
    internal static class GoGoLoco
    {
        internal const string PackageId = "gogoloco";
        internal const string PackageFolder = "Packages/" + PackageId;
        /// <summary>Where its author asks to be found (GoGoLoco's readme), and its VPM listing.</summary>
        internal const string Author = "https://linktr.ee/franada", Listing = "https://spokeek.github.io/goloco/";
        private const string Prefabs = PackageFolder + "/Runtime/GoGo/GoLoco/Prefabs/";
        // The standard GoGoLoco, for VRCFury or Modular Avatar ("Beyond" adds its own FX layer and more parameters).
        internal const string VrcFuryPrefab = Prefabs + "VRCFury/GogoLoco All (VRCFury).prefab";
        internal const string ModularAvatarPrefab = Prefabs + "Modular Avatar/GogoLoco All (Modular Avatar).prefab";
        private const string VrcFuryId = Toolkit.Editor.InstalledTools.VrcFuryId;

        /// <summary>The downloads GoGoLoco needs, and the avatars waiting for them.</summary>
        internal static readonly PackageSetup Downloads = new PackageSetup("GoGoLoco", "GoGoLoco", "VRCFury or GoGoLoco",
            () => Installed && (VrcFury.Installed || ModularAvatarInstalled), Finish);

        internal static bool Installed => AssetDatabase.IsValidFolder(PackageFolder);
        /// <summary>The installed GoGoLoco's version, or null.</summary>
        internal static string Version => UnityEditor.PackageManager.PackageInfo.FindForAssetPath(PackageFolder)?.version;
        private static bool ModularAvatarInstalled => Toolkit.Editor.InstalledTools.ModularAvatar;
        /// <summary>Modular Avatar's prefab in a project that has it and not VRCFury; VRCFury's otherwise.</summary>
        internal static bool UsesModularAvatar => !VrcFury.Installed && ModularAvatarInstalled;

        /// <summary>Whether GoGoLoco fits <paramref name="root"/>: a humanoid avatar, whose locomotion it replaces.</summary>
        internal static bool Fits(Transform root)
        {
            if (root == null || root.GetComponent<VRCAvatarDescriptor>() == null) return false;
            var animator = root.GetComponent<Animator>();
            return animator != null && animator.isHuman;
        }

        public static GoGoLocoReport Inspect(Transform root)
        {
            var report = new GoGoLocoReport();
            if (root == null) return report;
            report.Prefab = PackageUse.Prefab(root, IsGoGoLocoAsset);
            report.Foreign = DuplicateSetups.Find(root, DuplicateSetups.GoGoLoco, report.Prefab != null ? report.Prefab.transform : null);
            report.OtherLocomotion = OtherLocomotion(root, report.Prefab != null ? report.Prefab.transform : null);
            report.Shared = Shared(report.OtherLocomotion, root);
            report.LeftOut = LeftOut(root);
            if (report.Prefab != null) { report.Variant = VariantOf(report.Prefab); return report; }
            var component = PackageUse.Component(root, IsGoGoLocoAsset);
            if (component != null) { report.ExistingObject = component.gameObject; report.Existing = "GoGoLoco on “" + component.name + "”"; return report; }
            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            if (descriptor != null && (descriptor.baseAnimationLayers ?? Array.Empty<VRCAvatarDescriptor.CustomAnimLayer>())
                    .Concat(descriptor.specialAnimationLayers ?? Array.Empty<VRCAvatarDescriptor.CustomAnimLayer>())
                    .Any(layer => !layer.isDefault && layer.animatorController != null && IsGoGoLocoAsset(AssetDatabase.GetAssetPath(layer.animatorController))))
            { report.ExistingObject = root.gameObject; report.Existing = "GoGoLoco's controllers in the avatar descriptor's playable layers"; }
            return report;
        }

        // The playable layers VRCFury lets one Full Controller replace ("multiple locomotion implementations" otherwise).
        private static readonly VRCAvatarDescriptor.AnimLayerType[] LocomotionLayers =
        {
            VRCAvatarDescriptor.AnimLayerType.Base, VRCAvatarDescriptor.AnimLayerType.Sitting, VRCAvatarDescriptor.AnimLayerType.TPose,
            VRCAvatarDescriptor.AnimLayerType.IKPose
        };

        /// <summary>
        /// Another locomotion on the avatar of <paramref name="root"/> that VRCFury builds in place of the avatar's own: a VRCFury
        /// Full Controller replacing a locomotion layer (Base, Sitting, T-Pose, IK Pose) with a controller that is not
        /// GoGoLoco's, outside <paramref name="ours"/>. Rexouium 1.7 ships one, “LocomotionReplace” (its own walking and AFK
        /// animations): it has no Go/ parameter, so <see cref="DuplicateSetups"/> does not see it, and VRCFury stops every
        /// upload with GoGoLoco beside it ("multiple locomotion implementations"). Objects tagged EditorOnly are left out of
        /// uploads: listed only when <paramref name="leftOut"/>.
        /// </summary>
        internal static List<GameObject> OtherLocomotion(Transform root, Transform ours, bool leftOut = false)
        {
            var found = new List<GameObject>();
            if (root == null || VrcFury.Component == null) return found;
            foreach (var (component, feature, kind) in VrcFury.Features(root.gameObject))
            {
                if (kind != "FullController" || found.Contains(component.gameObject)) continue;
                if (ours != null && component.transform.IsChildOf(ours)) continue;
                if (EditorOnly(component.transform, root) != leftOut) continue;
                if (ReplacesLocomotion(feature, out _, out _)) found.Add(component.gameObject);
            }
            return found;
        }

        /// <summary>
        /// Whether a VRCFury Full Controller (its feature) replaces a locomotion layer with a controller that is not
        /// GoGoLoco's, with the locomotion layers it replaces and the other layers it adds to (FX, Gesture...).
        /// </summary>
        private static bool ReplacesLocomotion(object feature, out List<string> locomotion, out List<string> others)
        {
            locomotion = new List<string>(); others = new List<string>();
            // A Full Controller set to add to the locomotion rather than replace it builds beside GoGoLoco.
            if (VrcFury.Field(feature, "overwriteLocomotion") is bool overwrite && !overwrite) return false;
            bool gogoLoco = false;
            foreach (var entry in VrcFury.Field(feature, "controllers") as IEnumerable ?? Array.Empty<object>())
            {
                var controller = VrcFury.ObjectReference(VrcFury.Field(entry, "controller"));
                if (controller == null) continue;
                if (IsGoGoLocoAsset(AssetDatabase.GetAssetPath(controller))) gogoLoco = true;
                var type = VrcFury.Field(entry, "type");
                if (type == null) continue;
                var layer = (VRCAvatarDescriptor.AnimLayerType)Convert.ToInt32(type);
                var list = LocomotionLayers.Contains(layer) ? locomotion : others;
                string name = LayerName(layer);
                if (!list.Contains(name)) list.Add(name);
            }
            return locomotion.Count > 0 && !gogoLoco;
        }

        private static string LayerName(VRCAvatarDescriptor.AnimLayerType layer) =>
            layer == VRCAvatarDescriptor.AnimLayerType.TPose ? "T-Pose" : layer == VRCAvatarDescriptor.AnimLayerType.IKPose ? "IK Pose" : layer.ToString();

        private static string And(IReadOnlyList<string> words) =>
            words.Count == 0 ? "" : words.Count == 1 ? words[0] : string.Join(", ", words.Take(words.Count - 1)) + " and " + words[words.Count - 1];

        /// <summary>What the locomotion on <paramref name="host"/> replaces, as the frame says it: “its VRCFury Full Controller for Base and Sitting”.</summary>
        internal static string Replaces(GameObject host)
        {
            var layers = new List<string>();
            if (host != null)
                foreach (var (component, feature, kind) in VrcFury.Features(host))
                    if (component.gameObject == host && kind == "FullController" && ReplacesLocomotion(feature, out var locomotion, out _))
                        layers.AddRange(locomotion.Where(l => !layers.Contains(l)));
            return "its VRCFury Full Controller for " + (layers.Count > 0 ? And(layers) : "the locomotion");
        }

        /// <summary>
        /// What leaving <paramref name="host"/> out of uploads would take out besides its other locomotion, said for the
        /// frame ("its VRCFury Toggle and the object “Hat” under it"), or null when it carries only that locomotion: an
        /// object of its own, not the avatar, with nothing under it, no other component, and Full Controllers that replace
        /// locomotion layers only. EditorOnly leaves out a whole object with all it carries and everything under it.
        /// </summary>
        internal static string AlsoCarried(GameObject host, Transform root)
        {
            if (host == null) return null;
            if (root != null && host.transform == root) return "everything on the avatar, since it is on the avatar itself";
            var parts = new List<string>();
            var vrcFury = VrcFury.Component;
            foreach (var component in host.GetComponents<Component>())
            {
                // A missing script is never built.
                if (component == null || component is Transform || component is MyAvatarLeftOut) continue;
                if (vrcFury != null && vrcFury.IsInstanceOfType(component)) continue;
                parts.Add("its " + ObjectNames.NicifyVariableName(component.GetType().Name));
            }
            foreach (var (component, feature, kind) in VrcFury.Features(host))
            {
                if (component.gameObject != host) continue;
                if (kind != "FullController") { parts.Add("its VRCFury " + ObjectNames.NicifyVariableName(kind)); continue; }
                if (!ReplacesLocomotion(feature, out _, out var others)) { parts.Add("another VRCFury Full Controller of its own"); continue; }
                if (others.Count > 0) parts.Add("the " + And(others) + " controller" + (others.Count == 1 ? "" : "s") + " in that same Full Controller");
            }
            int children = host.transform.childCount;
            if (children > 0)
            {
                var names = Enumerable.Range(0, Math.Min(children, 3)).Select(i => "“" + host.transform.GetChild(i).name + "”").ToList();
                parts.Add(children == 1 ? "the object " + names[0] + " under it"
                    : children + " objects under it (" + string.Join(", ", names) + (children > 3 ? "…" : "") + ")");
            }
            return parts.Count == 0 ? null : And(parts);
        }

        /// <summary>
        /// Why <paramref name="others"/> cannot be left out of uploads without taking something else out with them (the first
        /// that cannot, what it also carries, and what to do), or null when each is an object of its own.
        /// </summary>
        internal static string Shared(IReadOnlyList<GameObject> others, Transform root)
        {
            foreach (var other in others ?? (IReadOnlyList<GameObject>)Array.Empty<GameObject>())
            {
                string also = AlsoCarried(other, root);
                if (also == null) continue;
                return "“" + other.name + "” replaces this avatar's locomotion (" + Replaces(other) + "), but it also carries " + also +
                       ". Leaving it out of uploads would leave all of that out too, so My Avatar does not. Move that Full Controller " +
                       "onto an object of its own (Add Component > VRCFury on an empty object, with the same controllers), then add GoGoLoco.";
            }
            return null;
        }

        /// <summary>What My Avatar left out of uploads for GoGoLoco on the avatar of <paramref name="root"/>, still left out.</summary>
        internal static List<GameObject> LeftOut(Transform root)
        {
            if (root == null) return new List<GameObject>();
            return root.GetComponentsInChildren<MyAvatarLeftOut>(true)
                .Where(m => m != null && m.madeWayFor == "GoGoLoco" && m.CompareTag("EditorOnly")).Select(m => m.gameObject).ToList();
        }

        /// <summary>What the frame says of what was left out of uploads for GoGoLoco: “LocomotionReplace” (its VRCFury Full Controller for Base).</summary>
        internal static string Describe(IEnumerable<GameObject> leftOut) =>
            string.Join(" and ", leftOut.Where(o => o != null).Select(o => "“" + o.name + "” (" + Replaces(o) + ")"));

        private static bool EditorOnly(Transform transform, Transform root)
        {
            for (var t = transform; t != null; t = t.parent)
            {
                if (t.CompareTag("EditorOnly")) return true;
                if (t == root) break;
            }
            return false;
        }

        /// <summary>
        /// Leaves <paramref name="others"/> out of uploads (tagged EditorOnly, recorded in the current Undo step): GoGoLoco takes
        /// their place. Each keeps a <see cref="MyAvatarLeftOut"/> mark with its own tag, which <see cref="Remove"/> gives back.
        /// Only an object that carries nothing but that locomotion (<see cref="Shared"/>): otherwise nothing changes and the
        /// reason is returned.
        /// </summary>
        internal static string LeaveOut(Transform root, IReadOnlyList<GameObject> others)
        {
            string shared = Shared(others, root);
            if (shared != null) return shared;
            foreach (var other in others ?? (IReadOnlyList<GameObject>)Array.Empty<GameObject>())
            {
                if (other == null || other.CompareTag("EditorOnly")) continue;
                string previous = other.tag;
                Undo.RecordObject(other, "Add GoGoLoco");
                other.tag = "EditorOnly";
                // Not ?? : in the editor a missing component reads as a fake null.
                var mark = other.GetComponent<MyAvatarLeftOut>();
                if (mark == null) mark = Undo.AddComponent<MyAvatarLeftOut>(other);
                Undo.RecordObject(mark, "Add GoGoLoco");
                mark.madeWayFor = "GoGoLoco";
                mark.previousTag = previous;
            }
            return null;
        }

        /// <summary>
        /// Puts back into uploads what <see cref="LeaveOut"/> left out on the avatar of <paramref name="root"/> (its own tag,
        /// the mark removed, in the current Undo step). An object the person tagged EditorOnly themselves has no mark and stays.
        /// </summary>
        internal static void BringBack(Transform root)
        {
            if (root == null) return;
            foreach (var mark in root.GetComponentsInChildren<MyAvatarLeftOut>(true))
            {
                if (mark == null || mark.madeWayFor != "GoGoLoco") continue;
                var other = mark.gameObject;
                Undo.RecordObject(other, "Remove GoGoLoco");
                if (other.CompareTag("EditorOnly")) other.tag = string.IsNullOrEmpty(mark.previousTag) ? "Untagged" : mark.previousTag;
                Undo.DestroyObjectImmediate(mark);
            }
        }

        /// <summary>What the frame says of <see cref="OtherLocomotion"/>: before GoGoLoco goes on, or once it is on beside it (<paramref name="installed"/>).</summary>
        internal static string OtherLocomotionWarning(IReadOnlyList<GameObject> others, bool installed)
        {
            string described = Describe(others), names = string.Join(" and ", others.Select(o => "“" + o.name + "”"));
            bool one = others.Count == 1;
            return installed
                ? described + (one ? " replaces" : " replace") + " this avatar's locomotion too, and VRCFury builds only one: " +
                  "every upload stops while both are on. Leave " + (one ? "it" : "them") + " out of uploads to keep GoGoLoco, or remove GoGoLoco."
                : described + (one ? " is" : " are") + " this avatar's own locomotion (its walking, sitting and AFK animations), and VRCFury builds only " +
                  "one: with GoGoLoco beside " + (one ? "it" : "them") + ", every upload would stop. Adding GoGoLoco puts it in " +
                  (one ? "its" : "their") + " place: " + names + (one ? " stays" : " stay") + " in the scene but " +
                  (one ? "is" : "are") + " left out of uploads (tagged EditorOnly), and removing GoGoLoco brings " + (one ? "it" : "them") + " back. Nothing else on the avatar changes.";
        }

        /// <summary>One of GoGoLoco's files: in its package, or from its older unitypackage (Assets/GoGo).</summary>
        internal static bool IsGoGoLocoAsset(string path) => !string.IsNullOrEmpty(path) &&
            (path.StartsWith(PackageFolder + "/", StringComparison.Ordinal) || path.StartsWith("Assets/GoGo/", StringComparison.Ordinal));

        /// <summary>The packages to download before GoGoLoco can go on an avatar (package ids), empty when none.</summary>
        internal static List<string> Missing()
        {
            var missing = new List<string>();
            if (!VrcFury.Installed && !ModularAvatarInstalled) missing.Add(VrcFuryId);
            if (!Installed) missing.Add(PackageId);
            return missing;
        }

        /// <summary>
        /// Adds GoGoLoco to <paramref name="root"/> once nothing is missing (<see cref="Missing"/>; the section downloads it
        /// first). Returns a note for the user, or null.
        /// </summary>
        /// <param name="shown">The other locomotion the frame showed would be left out, when it showed any: if it is not what
        /// would be left out now, nothing changes and the frame is to be looked at again.</param>
        internal static string Start(MyAvatar avatar, Transform root, IReadOnlyCollection<GameObject> shown = null)
        {
            if (!Fits(root)) return "GoGoLoco goes on a humanoid avatar with an avatar descriptor.";
            if (Inspect(root).SetUp) return "GoGoLoco is already on this avatar.";
            var missing = Missing();
            if (missing.Count > 0) return "Download " + string.Join(" and ", missing) + " first.";
            Downloads.Forget(avatar);
            return Apply(root, shown);
        }

        /// <summary>
        /// Puts GoGoLoco's prefab on the avatar (one Undo step), and leaves the avatar's other locomotion out of uploads when it
        /// is an object of its own. Null when done, else why not, with nothing changed: the other locomotion shares its object
        /// with other features (<see cref="Shared"/>), or it is not what <paramref name="shown"/> said.
        /// </summary>
        internal static string Apply(Transform root, IReadOnlyCollection<GameObject> shown = null)
        {
            string path = UsesModularAvatar ? ModularAvatarPrefab : VrcFuryPrefab;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) return "The installed GoGoLoco has no “" + Path.GetFileNameWithoutExtension(path) + "”: update GoGoLoco in the Creator Companion.";
            var others = OtherLocomotion(root, null);
            string shared = Shared(others, root);
            if (shared != null) return shared;
            if (shown != null && !(others.Count == shown.Count && others.All(shown.Contains)))
                return "The avatar's other locomotion changed since this was shown" + (others.Count > 0 ? ": " + Describe(others) + " would be left out of uploads now" : "") +
                       ". Nothing was changed: look at the frame again before adding GoGoLoco.";
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root);
            Undo.RegisterCreatedObjectUndo(instance, "Add GoGoLoco");
            // In the same Undo step: the avatar's other locomotion makes way (VRCFury would stop every upload with both).
            LeaveOut(root, others);
            Undo.SetCurrentGroupName("Add GoGoLoco");
            Undo.CollapseUndoOperations(group);
            return null;
        }

        /// <summary>Whether <paramref name="prefab"/> can be taken off: not part of the avatar's own prefab.</summary>
        internal static bool Removable(GameObject prefab) => prefab != null &&
            (PrefabUtility.GetOutermostPrefabInstanceRoot(prefab) == prefab || PrefabUtility.IsAddedGameObjectOverride(prefab));

        // ---- Versions ----------------------------------------------------------------------------------------

        /// <summary>
        /// The versions of the installed GoGoLoco for VRCFury, or for Modular Avatar: All first, then Beyond, then any other a
        /// newer GoGoLoco brings, read from its prefabs.
        /// </summary>
        internal static List<GoGoLocoVariant> Variants(bool modularAvatar)
        {
            string folder = Prefabs + (modularAvatar ? "Modular Avatar" : "VRCFury");
            if (!AssetDatabase.IsValidFolder(folder)) return new List<GoGoLocoVariant>();
            return AssetDatabase.FindAssets("t:Prefab", new[] { folder }).Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => Path.GetDirectoryName(p).Replace('\\', '/') == folder)
                .Select(p => GoGoLocoVariant.Read(p)).Where(v => v != null)
                .OrderBy(v => v.Name == "All" ? 0 : v.Name == "Beyond" ? 1 : 2).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>The version <paramref name="prefab"/> on an avatar is, or null.</summary>
        internal static GoGoLocoVariant VariantOf(GameObject prefab)
        {
            string path = prefab != null ? PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(prefab) : null;
            return string.IsNullOrEmpty(path) ? null : GoGoLocoVariant.Read(path);
        }

        /// <summary>
        /// Puts <paramref name="target"/> in place of the GoGoLoco prefab <paramref name="current"/> (one Undo step): where it
        /// was, with its name if you renamed it, its position and whether it is active; the old one goes with everything it
        /// carried. The menu's saved values are VRChat's, by parameter name: both versions share theirs. False with a reason
        /// in <paramref name="note"/>; true with a note when changes made to the old prefab were not carried over.
        /// </summary>
        internal static bool Switch(GameObject current, GoGoLocoVariant target, out string note)
        {
            note = null;
            if (current == null || target == null) { note = "GoGoLoco is no longer on this avatar."; return false; }
            if (!Removable(current)) { note = "GoGoLoco is part of this avatar's own prefab: change its version in that prefab."; return false; }
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(target.Path);
            if (prefab == null) { note = "The installed GoGoLoco has no “" + Path.GetFileNameWithoutExtension(target.Path) + "”."; return false; }
            var old = VariantOf(current);
            if (old != null && old.Path == target.Path) return true;
            string oldPrefab = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(current);
            bool renamed = oldPrefab != null && current.name != Path.GetFileNameWithoutExtension(oldPrefab);
            bool changed = PrefabUtility.HasPrefabInstanceAnyOverrides(current, false);
            var place = current.transform;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            // Set up before it is recorded, so Redo brings it back exactly so.
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, place.parent);
            instance.transform.SetSiblingIndex(place.GetSiblingIndex());
            instance.transform.localPosition = place.localPosition; instance.transform.localRotation = place.localRotation; instance.transform.localScale = place.localScale;
            if (renamed) instance.name = current.name;
            instance.SetActive(current.activeSelf);
            Undo.RegisterCreatedObjectUndo(instance, "Switch GoGoLoco");
            Undo.DestroyObjectImmediate(current);
            Undo.SetCurrentGroupName("Switch GoGoLoco to " + target.Name);
            Undo.CollapseUndoOperations(group);
            Debug.Log("[My Avatar] GoGoLoco " + (old != null ? old.Name + " " : "") + "switched to " + target.Name + " (" + target.Path + ").");
            if (changed) note = "Changes made to GoGoLoco " + (old != null ? old.Name : "") + "'s own components were not carried over; Undo brings them back.";
            return true;
        }

        /// <summary>Takes GoGoLoco's prefab off the avatar (one Undo step). The package stays installed.</summary>
        internal static void Remove(GameObject prefab)
        {
            if (!Removable(prefab)) return;
            var root = prefab.GetComponentInParent<VRCAvatarDescriptor>(true)?.transform;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.DestroyObjectImmediate(prefab);
            // The locomotion GoGoLoco took the place of goes back into uploads, as it was tagged before.
            BringBack(root);
            Undo.SetCurrentGroupName("Remove GoGoLoco");
            Undo.CollapseUndoOperations(group);
        }

        // After the download reloaded Unity's scripts: finish what was asked for.
        [InitializeOnLoadMethod]
        private static void Resume() => Downloads.Resume();

        private static string Finish(GameObject root)
        {
            string problem = !Fits(root.transform) ? "it is no longer a humanoid avatar" : Inspect(root.transform).SetUp ? null : Apply(root.transform);
            if (problem == null)
            {
                var leftOut = LeftOut(root.transform);
                Debug.Log("[My Avatar] GoGoLoco added to " + root.name + "." + (leftOut.Count > 0 ? " Left out of uploads in its place: " + Describe(leftOut) + "." : ""));
            }
            return problem;
        }
    }
}

namespace Orbiters.MyAvatar.Editor.Locomotion
{
    /// <summary>
    /// One version of GoGoLoco, as its prefab sets it up: the playable layers and synced parameters it adds, with what it
    /// does for the versions known (All, Beyond) and what can be read for one a newer GoGoLoco brings.
    /// </summary>
    internal sealed class GoGoLocoVariant
    {
        private const string Icons = GoGoLoco.PackageFolder + "/Runtime/GoGo/GoLoco/Icons/";
        public string Name, Path, Tagline, Description;
        public bool ModularAvatar;
        public VRCExpressionParameters Parameters;
        /// <summary>The playable layers it adds (Base, Action, FX, Sitting...), when its prefab says so (VRCFury's do).</summary>
        public readonly List<string> Layers = new List<string>();

        /// <summary>Synced parameter bits it adds on an avatar without any of them.</summary>
        public int Bits => Parameters != null ? Parameters.CalcTotalCost() : 0;

        public string IconPath => Icons + (Name == "Beyond" ? "icon_fly.png" : Name == "All" ? "icon_person_pose.png" : "icon_Go_Loco.png");

        /// <summary>The synced bits it adds on the avatar of <paramref name="root"/>: parameters the avatar already syncs (VRCEmote) are shared.</summary>
        public int BitsOn(Transform root)
        {
            if (Parameters == null || Parameters.parameters == null) return 0;
            var descriptor = root != null ? root.GetComponent<VRCAvatarDescriptor>() : null;
            var own = new HashSet<string>((descriptor != null && descriptor.expressionParameters != null && descriptor.expressionParameters.parameters != null
                ? descriptor.expressionParameters.parameters : Array.Empty<VRCExpressionParameters.Parameter>()).Where(p => p != null && p.networkSynced).Select(p => p.name));
            return Parameters.parameters.Where(p => p != null && p.networkSynced && !string.IsNullOrEmpty(p.name) && !own.Contains(p.name))
                .GroupBy(p => p.name).Sum(g => ParameterBits.Of(g.First().valueType));
        }

        // GoGoLoco's prefabs name their version and how they go on: "GogoLoco Beyond (VRCFury).prefab".
        private static readonly Regex PrefabName = new Regex(@"^GogoLoco (?<name>.+) \((?<with>VRCFury|Modular Avatar)\)$", RegexOptions.CultureInvariant);

        /// <summary>The version the GoGoLoco prefab at <paramref name="path"/> is, or null for another file.</summary>
        internal static GoGoLocoVariant Read(string path)
        {
            if (!GoGoLoco.IsGoGoLocoAsset(path)) return null;
            var match = PrefabName.Match(System.IO.Path.GetFileNameWithoutExtension(path) ?? "");
            if (!match.Success) return null;
            var variant = new GoGoLocoVariant { Name = match.Groups["name"].Value, Path = path, ModularAvatar = match.Groups["with"].Value == "Modular Avatar" };
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            foreach (var (_, feature, kind) in prefab != null ? VrcFury.Features(prefab) : Enumerable.Empty<(Component, object, string)>())
            {
                if (kind != "FullController") continue;
                if (VrcFury.Field(feature, "controllers") is IEnumerable controllers)
                    foreach (var entry in controllers)
                    {
                        string layer = entry?.GetType().GetField("type")?.GetValue(entry)?.ToString();
                        if (!string.IsNullOrEmpty(layer) && !variant.Layers.Contains(layer)) variant.Layers.Add(layer);
                    }
                if (variant.Parameters == null && VrcFury.Field(feature, "prms") is IEnumerable parameters)
                    foreach (var entry in parameters)
                        if (VrcFury.ObjectReference(entry?.GetType().GetField("parameters")?.GetValue(entry)) is VRCExpressionParameters asset) { variant.Parameters = asset; break; }
            }
            // Modular Avatar's prefabs list their parameters on their own components: both kinds share GoGoLoco's menu parameters.
            if (variant.Parameters == null)
                variant.Parameters = AssetDatabase.LoadAssetAtPath<VRCExpressionParameters>(GoGoLoco.PackageFolder + "/Runtime/GoGo/GoLoco/MainMenu/Go" + variant.Name + "Parameters.asset");
            Describe(variant);
            return variant;
        }

        private static void Describe(GoGoLocoVariant v)
        {
            string layers = v.Layers.Count == 0 ? "" : " Its layers: " + (v.Layers.Count == 1 ? v.Layers[0]
                : string.Join(", ", v.Layers.Take(v.Layers.Count - 1)) + " and " + v.Layers[v.Layers.Count - 1]) + ".";
            switch (v.Name)
            {
                case "All":
                    v.Tagline = "Locomotion, poses, emotes";
                    v.Description = "Sit, lie down and pose anywhere, stay in place, swap idles, hover, change height and emotes, from the Action Menu." + layers;
                    break;
                case "Beyond":
                    v.Tagline = "All, plus flying";
                    v.Description = "Everything in All, plus flying in any world from seats it carries on the avatar (linked to the head and hips), " +
                                    "its angle and a dash." + layers;
                    break;
                default:
                    v.Tagline = v.Layers.Count > 0 ? string.Join(", ", v.Layers) : "Another version";
                    v.Description = "GoGoLoco " + v.Name + ", as this version of GoGoLoco ships it." + layers;
                    break;
            }
        }
    }
}
