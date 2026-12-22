using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Orbiters.Toolkit.Editor.VRChat;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace Orbiters.MyAvatar.Editor.FaceTracking
{
    /// <summary>
    /// Replaces a face tracking setup made for another body with native face tracking made for this one, in one Undo step:
    /// the old setup stays in the scene, left out of uploads (<see cref="AvatarLeftOut"/>), and Remove brings it back. When
    /// Pawlygon must be downloaded first, the replace finishes by itself once it is imported.
    /// </summary>
    internal static class FaceTrackingReplace
    {
        internal const string MadeWayFor = "face tracking";
        private const string PendingKey = "Orbiters.MyAvatar.FaceTracking.ReplacePending.";

        /// <summary>
        /// The object to leave out for a setup found on <paramref name="found"/>: the highest object from it up to the avatar
        /// that brings the tracked values (<see cref="FaceTrackingSetups"/>), else <paramref name="found"/>.
        /// </summary>
        internal static GameObject Carrier(GameObject found, Transform root)
        {
            if (found == null || root == null || found.transform == root || !found.transform.IsChildOf(root)) return found;
            var bringing = new HashSet<GameObject>(FaceTrackingSetups.Find(root).Where(s => s.Object != root.gameObject).Select(s => s.Object));
            var carrier = found;
            for (var t = found.transform; t != null && t != root; t = t.parent)
                if (bringing.Contains(t.gameObject)) carrier = t.gameObject;
            return carrier;
        }

        /// <summary>
        /// Every other face tracking setup on the avatar (not My Avatar's), by the object to leave out for it (<see
        /// cref="Carrier"/>): several under one parent that carries nothing else (a template made of parts) are that parent.
        /// The avatar's root object when the avatar itself brings one (it can't be left out: <see cref="AlsoCarried"/> says why).
        /// </summary>
        internal static List<GameObject> Others(Transform root)
        {
            var found = new List<GameObject>();
            if (root == null) return found;
            var ours = AvatarScope.Components<MyAvatarFaceTracking>(root).FirstOrDefault(m => m != null && !AvatarScope.LeftOut(m.transform, root));
            foreach (var setup in FaceTrackingDetection.Setups(root, ours))
            {
                if (setup.Native && setup.By is VRCAvatarDescriptor) continue;
                var carrier = Carrier(setup.Object, root);
                if (!found.Contains(carrier)) found.Add(carrier);
            }
            bool Below(GameObject o) => o != root.gameObject;
            found.RemoveAll(o => Below(o) && found.Any(p => p != o && Below(p) && o.transform.IsChildOf(p.transform)));
            var parts = found.Where(Below).ToList();
            if (parts.Count < 2) return found;
            var shared = parts[0].transform.parent;
            while (shared != null && shared != root && !parts.All(p => p.transform.IsChildOf(shared))) shared = shared.parent;
            if (shared == null || shared == root || AlsoCarried(shared.gameObject, root) != null) return found;
            found.RemoveAll(parts.Contains);
            found.Insert(0, shared.gameObject);
            return found;
        }

        /// <summary>The objects as a sentence names them: "“A”", "“A” and “B”".</summary>
        internal static string Named(IEnumerable<GameObject> objects) => AvatarLeftOut.And(objects.Where(o => o != null).Select(o => "“" + o.name + "”").ToList());

        /// <summary>Why one of <paramref name="others"/> can't be left out of uploads (<see cref="AlsoCarried"/>), or null.</summary>
        internal static string AlsoCarried(IReadOnlyList<GameObject> others, Transform root)
        {
            if (others == null || others.Count == 0) return "The other face tracking setup is no longer on the avatar.";
            return others.Select(o => AlsoCarried(o, root)).FirstOrDefault(t => t != null);
        }

        // VRCFury features that only serve what the setup brings: linking its debug display to the armature or the face,
        // keeping it at upload, the icon of its menu.
        private static readonly HashSet<string> Plumbing = new HashSet<string>(StringComparer.Ordinal) { "ArmatureLink", "BlendShapeLink", "ApplyDuringUpload", "SetIcon" };

        /// <summary>
        /// Why <paramref name="old"/> cannot be left out of uploads without taking something else with it, or null: the avatar
        /// itself, its face, its armature, or anything on it or under it that is not the face tracking (<see
        /// cref="AvatarLeftOut.AlsoCarried"/>): a VRCFury feature of another kind (a Toggle), a controller that isn't face
        /// tracking (even in the same Full Controller), an Animator or Modular Avatar merge of something else, a mesh, a light
        /// or any other component the setup's controllers don't animate. The setup's own debug display goes with it: the
        /// components its controllers animate (its mesh, the constraints placing it), nothing added beside them.
        /// </summary>
        internal static string AlsoCarried(GameObject old, Transform root)
        {
            if (old == null) return "The other face tracking setup is no longer on the avatar.";
            var part = FaceTrackingFit.Part(old, root);
            if (root == null || !old.transform.IsChildOf(root)) return "The other face tracking setup is no longer on this avatar.";
            if (old.transform == root) return OnTheAvatar(root);
            var face = FaceTrackingFit.Face(root);
            if (face != null && face.transform.IsChildOf(old.transform))
                return "“" + old.name + "” also holds the avatar's face mesh, so leaving it out would leave the face out too.";
            var animator = root.GetComponent<Animator>();
            if (animator != null && animator.isHuman)
                foreach (HumanBodyBones bone in Enum.GetValues(typeof(HumanBodyBones)))
                {
                    if (bone == HumanBodyBones.LastBone) continue;
                    var t = animator.GetBoneTransform(bone);
                    if (t != null && t.IsChildOf(old.transform)) return "“" + old.name + "” also holds the avatar's armature, so it can't be left out of uploads.";
                }
            if (old.GetComponentsInChildren<MyAvatarFaceTracking>(true).Length > 0)
                return "“" + old.name + "” holds face tracking My Avatar added; remove that one first.";
            if (WholeTemplate(old)) return null;

            // What the setup's own controllers animate (its debug display: the mesh, the constraints placing it) is part of it,
            // component by component: anything else added there is not.
            var animated = new HashSet<(Transform, Type)>();
            // The parameters the setup's controllers use: its Modular Avatar parameters and menus name only those.
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (controller, moved, by) in FaceTrackingFit.Controllers(old, root))
            {
                if (!part(controller)) continue;
                foreach (var p in controller.parameters ?? Array.Empty<AnimatorControllerParameter>()) used.Add(p.name);
                foreach (var clip in controller.animationClips.Distinct())
                    foreach (var binding in AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip)))
                    {
                        string path = moved(binding.path);
                        if (path == null) continue;
                        var target = path.Length == 0 ? root : root.Find(path);
                        if (target == null && by != null) target = by.transform.Find(binding.path);
                        if (target != null) animated.Add((target, binding.type));
                    }
            }
            bool Belongs(Component component)
            {
                if (component is Animator a) return a.runtimeAnimatorController == null || a.runtimeAnimatorController is AnimatorController c && part(c);
                if (component is MonoBehaviour m && ModularAvatar.IsComponent(m))
                {
                    // A merge of the setup's controllers; parameters and menus naming only what they use (or tracked values);
                    // what places or links the setup's own parts (a Bone Proxy, a Blendshape Sync), as VRCFury's plumbing.
                    var controllers = FaceTrackingFit.References(m).OfType<AnimatorController>().ToList();
                    if (controllers.Count > 0) return controllers.All(part);
                    var named = ModularAvatar.NamedParameters(m);
                    if (named != null)
                        return named.All(n => used.Contains(n) || FaceTrackingSetups.Value(n) != null || FaceTrackingSetups.IsState(n));
                    return ModularAvatar.Placement(m);
                }
                if (component is MeshFilter && component.GetComponent<MeshRenderer>() is MeshRenderer shown) return Animated(shown);
                return Animated(component);
            }
            bool Animated(Component component) => animated.Any(a => a.Item1 == component.transform && a.Item2 != null && a.Item2.IsInstanceOfType(component));
            string Feature(Component component, object feature, string kind)
            {
                if (Plumbing.Contains(kind)) return null;
                if (kind != "FullController") return "its VRCFury " + ObjectNames.NicifyVariableName(kind);
                var others = FaceTrackingFit.FullControllers(feature).Where(c => !part(c)).Select(c => "“" + c.name + "”").Distinct().ToList();
                if (others.Count == 0) return null;
                return "the " + AvatarLeftOut.And(others) + " controller" + (others.Count == 1 ? "" : "s") + " in its VRCFury Full Controller, which " +
                       (others.Count == 1 ? "isn't" : "aren't") + " face tracking";
            }
            string also = AvatarLeftOut.AlsoCarried(old, root, Belongs, Feature, lookUnder: true);
            return also == null ? null
                : "“" + old.name + "” carries face tracking but also " + also + ". Leaving it out of uploads would leave all of that out too, so My Avatar does not. " +
                  "Move what isn't face tracking out of it first.";
        }

        // One of the template packages' own prefabs (Adjerry91's "UE Advance": its parts, menu, state control and debug
        // display), nothing added to it: all of it is face tracking.
        private static bool WholeTemplate(GameObject old)
        {
            if (PrefabUtility.GetNearestPrefabInstanceRoot(old) != old) return false;
            string path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(old);
            return FaceTrackingDetection.IsTemplateAsset(path) &&
                   old.GetComponentsInChildren<Component>(true).All(c => c != null && PrefabUtility.GetCorrespondingObjectFromSourceAtPath(c, path) != null);
        }

        /// <summary>
        /// The components on the avatar's own root object that bring face tracking (a VRCFury Full Controller, a Modular
        /// Avatar merge), with the controllers each brings: leaving them out would leave out the whole avatar, so each must be
        /// removed by hand.
        /// </summary>
        internal static List<(Component component, List<AnimatorController> controllers)> OnTheRoot(Transform root) =>
            FaceTrackingFit.Brought(root != null ? root.gameObject : null, root).Where(s => !(s.By is VRCAvatarDescriptor))
                .Select(s => (s.By, s.Controllers.ToList())).ToList();

        /// <summary>The avatar's own controllers (its playable layers) reading the tracked values its own parameters declare.</summary>
        internal static List<AnimatorController> InTheAvatarsControllers(Transform root) =>
            FaceTrackingFit.Brought(root != null ? root.gameObject : null, root).Where(s => s.By is VRCAvatarDescriptor).SelectMany(s => s.Controllers).Distinct().ToList();

        // Why face tracking on the avatar itself can't be left out, and what to do instead.
        private static string OnTheAvatar(Transform root)
        {
            var components = OnTheRoot(root);
            if (components.Count > 0)
                return "This face tracking is brought by " + AvatarLeftOut.And(components.Select(c => "the " + Said(c.component) + " with " +
                       AvatarLeftOut.And(c.controllers.Select(x => "“" + x.name + "”").ToList())).ToList()) + " on “" + root.name +
                       "” itself, so leaving it out would leave out the whole avatar. Remove " + (components.Count == 1 ? "that component" : "those components") +
                       " from “" + root.name + "” (Select shows it), then add face tracking here.";
            var own = InTheAvatarsControllers(root);
            return "This face tracking is in the avatar's own " + (own.Count > 0 ? AvatarLeftOut.And(own.Select(c => "“" + c.name + "”").ToList()) + " controller" + (own.Count == 1 ? "" : "s") : "controllers") +
                   ", so it can't be left out on its own. Review & switch to VRChat face tracking takes its layers out of a copy of the controller, after you review them.";
        }

        private static string Said(Component component)
        {
            var kind = VrcFury.Features(component.gameObject).Where(f => f.component == component).Select(f => f.kind).FirstOrDefault();
            return kind != null ? "VRCFury " + ObjectNames.NicifyVariableName(kind) : ObjectNames.NicifyVariableName(component.GetType().Name);
        }

        /// <summary>What My Avatar left out of uploads for its face tracking, still left out.</summary>
        internal static List<GameObject> LeftOut(Transform root) => AvatarLeftOut.Of(root, MadeWayFor);

        /// <summary>
        /// Replaces the <paramref name="old"/> setups (<see cref="Others"/>: every one on the avatar) with native face tracking
        /// for this body in one Undo step: each left out of uploads, native added (My Avatar's legacy template switched to
        /// native, My Avatar's native kept). Null when done, else why not, naming the one that can't be left out; nothing
        /// changes then. <paramref name="native"/> false only leaves them out (My Avatar's own face tracking stays as it is).
        /// </summary>
        internal static string Replace(Transform root, IReadOnlyList<GameObject> old, bool native = true)
        {
            if (root == null) return "The avatar is no longer open.";
            string carried = AlsoCarried(old, root);
            if (carried != null) return carried;
            var report = FaceTrackingDetection.Inspect(root);
            // Native goes on, or stays: My Avatar's own legacy template switches to native in the same step.
            bool addNative = native && (report.Ours == null || report.IsLegacy);
            if (addNative)
            {
                if (!report.NativeReady) return "No native tracking keys match this avatar's face.";
                if (!FaceTrackingNative.SdkSupported) return FaceTrackingNative.SdkRequirementMessage();
                if (FaceTrackingSetup.MissingNative().Count > 0) return "Download " + string.Join(" and ", FaceTrackingSetup.MissingNative()) + " first.";
            }
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Replace face tracking");
            string problem = null;
            try
            {
                FaceTrackingTest.StopAll();
                foreach (var other in old) AvatarLeftOut.Mark(other, MadeWayFor, "Replace face tracking");
                if (addNative && report.Ours == null) problem = FaceTrackingSetup.ApplyNative(root, FaceTrackingDetection.Inspect(root), nestedUndo: true);
                else if (addNative)
                {
                    // The old one is out of uploads now, so it no longer stands in the way of taking the template apart.
                    var migration = FaceTrackingMigration.Inspect(root);
                    problem = migration.Blockers.Count > 0 ? string.Join(" ", migration.Blockers)
                        : FaceTrackingMigration.Execute(root, migration, addNative: true, nestedUndo: true);
                }
            }
            catch (Exception ex) { problem = "Could not replace face tracking. " + ex.Message; }
            if (problem != null)
            {
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(group);
                return problem;
            }
            Undo.CollapseUndoOperations(group);
            return null;
        }

        /// <summary>
        /// The setups a replace of <paramref name="fit"/> leaves out (<see cref="Others"/>: every other one goes with it, or
        /// one left in would still bring face tracking twice), its own object first when none of them holds it.
        /// </summary>
        internal static List<GameObject> Old(Transform root, FaceTrackingFit fit)
        {
            var old = root != null ? Others(root) : new List<GameObject>();
            if (fit != null && !old.Any(o => o == fit.Setup || fit.Setup.transform.IsChildOf(o.transform) && o != root.gameObject)) old.Insert(0, fit.Setup);
            return old;
        }

        /// <summary>
        /// Replaces face tracking made for another body (<see cref="FaceTrackingFit.Of"/>) with native face tracking for this
        /// one when nothing needs the person's say, as another tool asks it (MCB after a version swap; on an avatar with no
        /// face tracking at all, after a migration took an older release's out, native simply goes on): Pawlygon and the SDK
        /// are there, the old setups carry nothing else, and none is in the avatar's own controllers (those are reviewed
        /// first). Null when replaced (<paramref name="old"/> left out of uploads), else why the card must ask; nothing
        /// changes then.
        /// </summary>
        internal static string ReplaceWithoutAsking(Transform root, out List<GameObject> old)
        {
            old = new List<GameObject>();
            if (root == null) return "The avatar is no longer open.";
            var report = FaceTrackingDetection.Inspect(root);
            var fit = report.Fit;
            // No face tracking at all (an older release's setup came out with it, MCB says): native for this body goes on.
            if (fit == null && report.Ours == null && Orbiters.Toolkit.Editor.VRChat.FaceTrackingSetups.Find(root).Count == 0)
                return Ready(report) ?? FaceTrackingSetup.ApplyNative(root, report);
            if (fit == null || !fit.ForAnotherBody) return "This avatar's face tracking already fits its body.";
            if (fit.Setup == root.gameObject) return "This face tracking is part of the avatar's own controllers, so what is taken out needs a review first.";
            old = Old(root, fit);
            string carried = AlsoCarried(old, root);
            if (carried != null) return carried;
            return Ready(report) ?? Replace(root, old);
        }

        // Why native face tracking cannot go on without the person's say (no matching shape, an SDK update, a download); null when it can.
        private static string Ready(FaceTrackingReport report)
        {
            if (!report.NativeReady) return "None of VRChat's face tracking expressions matches a shape of this face.";
            if (!FaceTrackingNative.SdkSupported) return FaceTrackingNative.SdkRequirementMessage();
            if (FaceTrackingSetup.MissingNative().Count > 0) return "Pawlygon VRC Facetracking needs downloading first.";
            return null;
        }

        /// <summary>The replace asked for on <paramref name="root"/> waits for Pawlygon's download; it finishes by itself once imported.</summary>
        internal static void Pending(Transform root, IReadOnlyList<GameObject> old)
        {
            if (root != null && old != null && old.Count > 0)
                SessionState.SetString(PendingKey + root.gameObject.GetInstanceID(), string.Join(",", old.Where(o => o != null).Select(o => o.GetInstanceID())));
        }

        internal static void Forget(Transform root)
        {
            if (root != null) SessionState.EraseString(PendingKey + root.gameObject.GetInstanceID());
        }

        /// <summary>The setups a replace waits to leave out on <paramref name="root"/>: empty when none does.</summary>
        internal static List<GameObject> TakePending(Transform root)
        {
            if (root == null) return new List<GameObject>();
            string key = PendingKey + root.gameObject.GetInstanceID();
            string ids = SessionState.GetString(key, "");
            SessionState.EraseString(key);
            return ids.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(id => int.TryParse(id, out int n) ? EditorUtility.InstanceIDToObject(n) as GameObject : null)
                .Where(o => o != null).ToList();
        }
    }
}
