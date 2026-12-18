using System;
using System.Collections.Generic;
using System.Linq;
using Orbiters.Toolkit.Editor.VRChat;
using UnityEditor;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor
{
    /// <summary>
    /// Objects My Avatar left out of uploads for a tool it added in their place (another locomotion for GoGoLoco, face
    /// tracking made for another body): tagged EditorOnly, each with a <see cref="MyAvatarLeftOut"/> mark keeping its own
    /// tag, so taking the tool off gives back exactly what was left out and nothing the person tagged themselves.
    /// </summary>
    internal static class AvatarLeftOut
    {
        /// <summary>Leaves <paramref name="other"/> out of uploads for <paramref name="madeWayFor"/>, recorded in the current Undo step.</summary>
        internal static void Mark(GameObject other, string madeWayFor, string undoName)
        {
            if (other == null || other.CompareTag("EditorOnly")) return;
            string previous = other.tag;
            Undo.RecordObject(other, undoName);
            other.tag = "EditorOnly";
            // Not ?? : in the editor a missing component reads as a fake null.
            var mark = other.GetComponent<MyAvatarLeftOut>();
            if (mark == null) mark = Undo.AddComponent<MyAvatarLeftOut>(other);
            Undo.RecordObject(mark, undoName);
            mark.madeWayFor = madeWayFor;
            mark.previousTag = previous;
            PrefabUtility.RecordPrefabInstancePropertyModifications(other);
            PrefabUtility.RecordPrefabInstancePropertyModifications(mark);
        }

        /// <summary>
        /// What leaving <paramref name="host"/> out of uploads would take out besides the setup a tool replaces, said for a
        /// sentence ("its VRCFury Toggle and the object “Hat” under it"), or null when it carries only that setup. EditorOnly
        /// leaves out a whole object with all it carries and everything under it, so the avatar itself never qualifies.
        /// </summary>
        /// <param name="belongs">Whether a component that is not VRCFury's is part of the setup.</param>
        /// <param name="feature">How a VRCFury feature on the object (its component, feature, kind) is said when it is not part
        /// of the setup ("its VRCFury Toggle"), or null when it is.</param>
        /// <param name="lookUnder">Whether objects under it may be part of the setup too (each judged the same way); otherwise
        /// any object under it is something else.</param>
        internal static string AlsoCarried(GameObject host, Transform root, Func<Component, bool> belongs, Func<Component, object, string, string> feature, bool lookUnder)
        {
            if (host == null) return null;
            if (root != null && host.transform == root) return "everything on the avatar, since it is on the avatar itself";
            var parts = Carried(host, belongs, feature);
            if (lookUnder)
                foreach (var under in host.GetComponentsInChildren<Transform>(true))
                {
                    if (under == host.transform) continue;
                    var its = Carried(under.gameObject, belongs, feature);
                    if (its.Count > 0) parts.Add("“" + under.name + "” under it (" + And(its.Select(p => p.StartsWith("its ", StringComparison.Ordinal) ? p.Substring(4) : p).ToList()) + ")");
                }
            else
            {
                int children = host.transform.childCount;
                if (children > 0)
                {
                    var names = Enumerable.Range(0, Math.Min(children, 3)).Select(i => "“" + host.transform.GetChild(i).name + "”").ToList();
                    parts.Add(children == 1 ? "the object " + names[0] + " under it"
                        : children + " objects under it (" + string.Join(", ", names) + (children > 3 ? "…" : "") + ")");
                }
            }
            return parts.Count == 0 ? null : And(parts);
        }

        // What one object carries that is not part of the setup.
        private static List<string> Carried(GameObject gameObject, Func<Component, bool> belongs, Func<Component, object, string, string> feature)
        {
            var parts = new List<string>();
            var vrcFury = VrcFury.Component;
            foreach (var component in gameObject.GetComponents<Component>())
            {
                // A missing script is never built.
                if (component == null || component is Transform || component is MyAvatarLeftOut) continue;
                if (vrcFury != null && vrcFury.IsInstanceOfType(component)) continue;
                if (belongs == null || !belongs(component)) parts.Add("its " + ObjectNames.NicifyVariableName(component.GetType().Name));
            }
            foreach (var (component, found, kind) in VrcFury.Features(gameObject))
            {
                if (component.gameObject != gameObject) continue;
                string said = feature?.Invoke(component, found, kind);
                if (said != null && !parts.Contains(said)) parts.Add(said);
            }
            return parts;
        }

        internal static string And(IReadOnlyList<string> words) =>
            words.Count == 0 ? "" : words.Count == 1 ? words[0] : string.Join(", ", words.Take(words.Count - 1)) + " and " + words[words.Count - 1];

        /// <summary>What was left out for <paramref name="madeWayFor"/> on the avatar of <paramref name="root"/>, still left out.</summary>
        internal static List<GameObject> Of(Transform root, string madeWayFor) =>
            root == null ? new List<GameObject>()
                : AvatarScope.Components<MyAvatarLeftOut>(root)
                    .Where(m => m != null && m.madeWayFor == madeWayFor && m.CompareTag("EditorOnly")).Select(m => m.gameObject).ToList();

        /// <summary>
        /// Puts back into uploads what was left out for <paramref name="madeWayFor"/> (its own tag, the mark removed), in the
        /// current Undo step. An object the person tagged EditorOnly themselves has no mark and stays.
        /// </summary>
        internal static void BringBack(Transform root, string madeWayFor, string undoName)
        {
            if (root == null) return;
            foreach (var mark in AvatarScope.Components<MyAvatarLeftOut>(root).ToList())
            {
                if (mark == null || mark.madeWayFor != madeWayFor) continue;
                var other = mark.gameObject;
                Undo.RecordObject(other, undoName);
                if (other.CompareTag("EditorOnly")) other.tag = string.IsNullOrEmpty(mark.previousTag) ? "Untagged" : mark.previousTag;
                Undo.DestroyObjectImmediate(mark);
                PrefabUtility.RecordPrefabInstancePropertyModifications(other);
            }
        }
    }
}
