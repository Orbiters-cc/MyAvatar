using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Orbiters.Toolkit.Editor.VRChat;
using UnityEditor;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor.FaceTracking
{
    /// <summary>
    /// Sets up face tracking in one click: VRChat's native face tracking via Pawlygon VRC Facetracking by default (0
    /// synced parameter bits, <see cref="StartNative"/> / <see cref="DownloadsNative"/>), or the legacy Adjerry91 OSC
    /// template as a secondary option (<see cref="Start"/> / <see cref="Downloads"/>). Both download missing packages
    /// through VPM once the plan is accepted, keep package files untouched, and apply My Avatar's face matching,
    /// Rexouium adjustments, and non-destructive gesture/blink guards at build time.
    /// </summary>
    internal static class FaceTrackingSetup
    {
        private const string VrcFuryId = "com.vrcfury.vrcfury";
        // The legacy template animates a mesh named "Body" at the avatar's root.
        internal const string TemplateFace = "Body";
        /// <summary>The downloads legacy face tracking needs, and the avatars waiting for them.</summary>
        internal static readonly PackageSetup Downloads = new PackageSetup("FaceTracking", "face tracking", "VRCFury or Adjerry91’s Face Tracking Templates",
            () => VrcFury.Installed && FaceTrackingDetection.TemplatesInstalled, FinishLegacy);
        /// <summary>The downloads native face tracking needs (Pawlygon VRC Facetracking and SDK 3.10.6+), and avatars waiting for them.</summary>
        internal static readonly PackageSetup DownloadsNative = new PackageSetup("FaceTrackingNative", "native face tracking", "Pawlygon VRC Facetracking",
            // Its script too: right after a download the prefab is there before Unity compiled the script it uses.
            () => !FaceTrackingNative.PackagesNeedChange && FaceTrackingNative.TemplateProblem() == null, FinishNative,
            () => FaceTrackingNative.SdkRequirementMessage() ?? FaceTrackingNative.TemplateProblem());

        /// <summary>The packages to download before legacy face tracking can be set up (package ids), empty when none.</summary>
        internal static List<string> Missing()
        {
            var missing = new List<string>();
            if (!VrcFury.Installed) missing.Add(VrcFuryId);
            if (!FaceTrackingDetection.TemplatesInstalled) missing.Add(FaceTrackingDetection.PackageId);
            return missing;
        }

        /// <summary>The packages to download before native face tracking can be set up (package ids), empty when none.</summary>
        internal static List<string> MissingNative() => FaceTrackingNative.Missing();

        /// <summary>Sets up native face tracking on <paramref name="root"/> once SDK 3.10.6+ and Pawlygon are installed.</summary>
        internal static string StartNative(MyAvatar avatar, Transform root)
        {
            var report = FaceTrackingDetection.Inspect(root);
            if (report.SetUp) return "Face tracking is already set up on this avatar.";
            if (!report.NativeReady) return "No native tracking keys match this avatar's face.";
            if (!FaceTrackingNative.SdkSupported) return FaceTrackingNative.SdkRequirementMessage();
            var missing = MissingNative();
            if (missing.Count > 0) return "Download " + string.Join(" and ", missing) + " first.";
            DownloadsNative.Forget(avatar); Downloads.Forget(avatar);
            return ApplyNative(root, report);
        }

        /// <summary>Puts Pawlygon's native face tracking prefab on the avatar (one Undo step unless <paramref name="nestedUndo"/>).</summary>
        internal static string ApplyNative(Transform root, FaceTrackingReport report, bool nestedUndo = false)
        {
            if (!FaceTrackingNative.SdkSupported) return FaceTrackingNative.SdkRequirementMessage();
            if (report?.NativeReady != true) return "No native tracking keys match this avatar's face.";
            if (FaceTrackingNative.TemplateProblem() is string problem) return problem;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FaceTrackingNative.PawlygonPrefabPath);
            if (prefab == null) return "Pawlygon’s native face tracking prefab was not found: update Pawlygon VRC Facetracking in the Creator Companion.";
            int group = 0;
            if (!nestedUndo)
            {
                Undo.IncrementCurrentGroup();
                group = Undo.GetCurrentGroup();
            }
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root);
            Undo.RegisterCreatedObjectUndo(instance, "Add native face tracking");
            var marker = Undo.AddComponent<MyAvatarFaceTracking>(instance);
            marker.mode = FaceTrackingMode.Native;
            marker.standard = report?.Standard?.Id ?? FaceTrackingStandard.UnifiedExpressions.Id;
            marker.face = report?.Face ?? Orbiters.Toolkit.Editor.VRChat.FaceTrackingFit.Face(root);
            marker.expressiveMouth = true;
            marker.guardAvatarAnimations = true;
            marker.trackingStrength = 1f;
            marker.pupilEmulation = false;
            FaceTrackingNative.ApplyDefaults(instance, marker.face, root, undo: true);
            if (!nestedUndo)
            {
                Undo.SetCurrentGroupName("Add native face tracking");
                Undo.CollapseUndoOperations(group);
            }
            return null;
        }

        /// <summary>
        /// Sets up legacy face tracking on <paramref name="root"/> once nothing is missing (<see cref="Missing"/>; the section
        /// downloads it first). Returns a note for the user.
        /// </summary>
        internal static string Start(MyAvatar avatar, Transform root)
        {
            var report = FaceTrackingDetection.Inspect(root);
            if (report.SetUp) return "Face tracking is already set up on this avatar.";
            if (!report.Ready) return "This avatar's face does not have enough face tracking blendshapes.";
            var missing = Missing();
            if (missing.Count > 0) return "Download " + string.Join(" and ", missing) + " first.";
            Downloads.Forget(avatar); DownloadsNative.Forget(avatar);
            return Apply(root, report);
        }

        /// <summary>Puts the legacy Adjerry91 template on the avatar (one Undo step). Null when done, else why not.</summary>
        internal static string Apply(Transform root, FaceTrackingReport report, bool nestedUndo = false)
        {
            string guid = AssetDatabase.FindAssets(report.Standard.Prefab + " t:Prefab", new[] { FaceTrackingDetection.PackageFolder })
                .FirstOrDefault(g => System.IO.Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(g)) == report.Standard.Prefab);
            var prefab = guid != null ? AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid)) : null;
            if (prefab == null) return "The installed templates have no “" + report.Standard.Prefab + "”: update Adjerry91’s Face Tracking Templates in the Creator Companion.";
            int group = 0;
            if (!nestedUndo)
            {
                Undo.IncrementCurrentGroup();
                group = Undo.GetCurrentGroup();
            }
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root);
            Undo.RegisterCreatedObjectUndo(instance, "Add face tracking");
            // Point the template's "Body" at the face wherever it is.
            string facePath = AnimationUtility.CalculateTransformPath(report.Face.transform, root);
            if (!PointBody(instance, facePath, undo: true))
            {
                if (!nestedUndo) Undo.RevertAllDownToGroup(group);
                return "This template version has no path rewrite to point it at “" + facePath + "”.";
            }
            var marker = Undo.AddComponent<MyAvatarFaceTracking>(instance);
            marker.mode = FaceTrackingMode.Legacy;
            marker.standard = report.Standard.Id;
            marker.face = report.Face;
            if (!nestedUndo)
            {
                Undo.SetCurrentGroupName("Add face tracking");
                Undo.CollapseUndoOperations(group);
            }
            return null;
        }

        /// <summary>Switches a My Avatar native setup back to the legacy Adjerry91 template in a single Undo step.</summary>
        internal static string SwitchNativeToLegacy(MyAvatarFaceTracking nativeMarker, Transform root)
        {
            if (nativeMarker == null || root == null) return "The avatar is no longer open.";
            if (!FaceTrackingMigration.SafeTemplateObject(nativeMarker.gameObject, root, nativeMarker))
                return "Move added content out of the tracking prefab before switching.";
            var report = FaceTrackingDetection.Inspect(root);
            if (!report.Ready) return "This avatar's face does not have enough face tracking blendshapes.";
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Switch to legacy face tracking");
            string problem;
            try
            {
                RemoveTemplate(nativeMarker, root, "Switch to legacy face tracking");
                problem = Apply(root, report, nestedUndo: true);
            }
            catch (System.Exception ex)
            {
                problem = "Could not switch to legacy tracking. " + ex.Message;
            }
            if (problem != null)
            {
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(group);
                return problem;
            }
            Undo.CollapseUndoOperations(group);
            return null;
        }

        /// <summary>The face <paramref name="marker"/> animates: its own when it is on the avatar, else the face found there (null if none).</summary>
        internal static SkinnedMeshRenderer CurrentFace(MyAvatarFaceTracking marker, Transform root)
        {
            if (marker == null || root == null) return null;
            var face = marker.face;
            return face != null && face.sharedMesh != null && face.transform.IsChildOf(root) ? face : Orbiters.Toolkit.Editor.VRChat.FaceTrackingFit.Face(root);
        }

        /// <summary>Where the template's "Body" points: the path of its rewrite, "Body" without one, null without a Full Controller.</summary>
        internal static string BodyTarget(GameObject template)
        {
            bool any = false;
            foreach (var (_, feature, kind) in VrcFury.Features(template))
            {
                if (kind != "FullController") continue;
                any = true;
                if (!(VrcFury.Field(feature, "rewriteBindings") is IEnumerable rules)) continue;
                foreach (var rule in rules)
                    if (rule != null && rule.GetType().GetField("from")?.GetValue(rule) as string == TemplateFace)
                        return rule.GetType().GetField("to")?.GetValue(rule) as string ?? "";
            }
            return any ? TemplateFace : null;
        }

        /// <summary>
        /// Points the template's "Body" at <paramref name="facePath"/>: the Full Controllers with a "Body" rewrite follow (the
        /// first one gets it when none has), and it goes when the face is "Body". False when the template has no rewrites.
        /// </summary>
        internal static bool PointBody(GameObject template, string facePath, bool undo)
        {
            var lists = VrcFury.Features(template).Where(f => f.kind == "FullController")
                .Select(f => { var serialized = new SerializedObject(f.component); return (serialized, rules: serialized.FindProperty("content.rewriteBindings")); })
                .Where(f => f.rules != null && f.rules.isArray).ToList();
            if (lists.Count == 0) return facePath == TemplateFace;
            bool anyRule = lists.Any(f => BodyRule(f.rules) >= 0);
            for (int i = 0; i < lists.Count; i++)
            {
                var (serialized, rules) = lists[i];
                int at = BodyRule(rules);
                if (facePath == TemplateFace) { if (at < 0) continue; rules.DeleteArrayElementAtIndex(at); }
                else if (at >= 0)
                {
                    var to = rules.GetArrayElementAtIndex(at).FindPropertyRelative("to");
                    if (to.stringValue == facePath) continue;
                    to.stringValue = facePath;
                }
                else if (i == 0 && !anyRule)
                {
                    rules.arraySize++;
                    var rule = rules.GetArrayElementAtIndex(rules.arraySize - 1);
                    rule.FindPropertyRelative("from").stringValue = TemplateFace;
                    rule.FindPropertyRelative("to").stringValue = facePath;
                    rule.FindPropertyRelative("delete").boolValue = false;
                }
                else continue;
                if (undo) serialized.ApplyModifiedProperties();
                else serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            return true;
        }

        private static int BodyRule(SerializedProperty rules)
        {
            for (int i = 0; i < rules.arraySize; i++)
                if (rules.GetArrayElementAtIndex(i).FindPropertyRelative("from")?.stringValue == TemplateFace) return i;
            return -1;
        }

        /// <summary>Points the template at the avatar's face again (one Undo step): the marker's face, else the face found. Null when done, else why not.</summary>
        internal static string Repoint(MyAvatarFaceTracking marker, Transform root)
        {
            var face = CurrentFace(marker, root);
            if (face == null) return "No face was found on this avatar.";
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            if (marker.face != face)
            {
                Undo.RecordObject(marker, "Repoint face tracking");
                marker.face = face;
                PrefabUtility.RecordPrefabInstancePropertyModifications(marker);
            }
            if (marker.mode == FaceTrackingMode.Native)
            {
                FaceTrackingNative.SyncNonAutoFillOverrides(marker.gameObject, root, face, undo: true);
            }
            else
            {
                string facePath = AnimationUtility.CalculateTransformPath(face.transform, root);
                if (!PointBody(marker.gameObject, facePath, undo: true))
                {
                    Undo.RevertAllDownToGroup(group);
                    return "This template version has no path rewrite to point it at “" + facePath + "”.";
                }
            }
            Undo.SetCurrentGroupName("Repoint face tracking");
            Undo.CollapseUndoOperations(group);
            return null;
        }

        /// <summary>Takes the template My Avatar set up off the avatar (one Undo step). Its package stays installed.</summary>
        internal static string Remove(MyAvatarFaceTracking marker)
        {
            var descriptor = marker != null ? marker.GetComponentInParent<VRC.SDK3.Avatars.Components.VRCAvatarDescriptor>() : null;
            if (descriptor == null || !FaceTrackingMigration.SafeTemplateObject(marker.gameObject, descriptor.transform, marker))
                return "This object contains other avatar content. Move it out of the tracking prefab before removing tracking.";
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            RemoveTemplate(marker, descriptor.transform, "Remove face tracking");
            // What it replaced comes back as it was.
            AvatarLeftOut.BringBack(descriptor.transform, FaceTrackingReplace.MadeWayFor, "Remove face tracking");
            Undo.SetCurrentGroupName("Remove face tracking");
            Undo.CollapseUndoOperations(group);
            return null;
        }

        private static void RemoveTemplate(MyAvatarFaceTracking marker, Transform root, string undoName)
        {
            if (FaceTrackingMigration.CanDestroyObject(marker.gameObject, root))
                Undo.DestroyObjectImmediate(marker.gameObject);
            else
            {
                Undo.RecordObject(marker.gameObject, undoName);
                marker.gameObject.tag = "EditorOnly";
                marker.gameObject.SetActive(false);
                PrefabUtility.RecordPrefabInstancePropertyModifications(marker.gameObject);
            }
        }

        // After the download reloaded Unity's scripts: finish the setup that was asked for.
        [InitializeOnLoadMethod]
        private static void Resume()
        {
            Downloads.Resume();
            DownloadsNative.Resume();
        }

        // The native setup the user confirmed replacing in "Switch to legacy" before its packages were downloaded, per avatar root.
        private const string LegacySwitchKey = "Orbiters.MyAvatar.FaceTracking.ConfirmedLegacySwitch.";

        /// <summary>
        /// The user confirmed switching <paramref name="nativeMarker"/> to legacy and the packages are downloading: the switch
        /// finishes by itself once they are imported, if the avatar still has that same native setup.
        /// </summary>
        internal static void ConfirmLegacySwitch(Transform root, MyAvatarFaceTracking nativeMarker)
        {
            if (root == null || nativeMarker == null) return;
            SessionState.SetInt(LegacySwitchKey + root.gameObject.GetInstanceID(), nativeMarker.GetInstanceID());
        }

        /// <summary>The switch confirmed for <paramref name="root"/> was cancelled before its download started.</summary>
        internal static void ForgetLegacySwitch(Transform root)
        {
            if (root != null) SessionState.EraseInt(LegacySwitchKey + root.gameObject.GetInstanceID());
        }

        internal static string FinishLegacy(GameObject root)
        {
            var report = FaceTrackingDetection.Inspect(root.transform);
            if (report.IsNative || report.ExistingIsNative)
            {
                string key = LegacySwitchKey + root.GetInstanceID();
                int confirmed = SessionState.GetInt(key, 0);
                SessionState.EraseInt(key);
                // Confirmed in the switch prompt, and still the same setup: switch now, without asking twice.
                if (confirmed != 0 && report.IsNative && report.Ours != null && report.Ours.GetInstanceID() == confirmed)
                {
                    string switched = SwitchNativeToLegacy(report.Ours, root.transform);
                    if (switched == null) Debug.Log("[My Avatar] Face tracking switched to Adjerry91’s legacy template on " + root.name + ".");
                    return switched;
                }
                return "Legacy packages are ready. Select Switch to legacy to confirm replacing the native setup.";
            }
            string problem = report.SetUp ? null : report.Ready ? Apply(root.transform, report) : "the face no longer has enough face tracking blendshapes";
            if (problem == null) Debug.Log("[My Avatar] Face tracking set up on " + root.name + " with Adjerry91’s " + report.Standard.Label + " template.");
            return problem;
        }

        internal static string FinishNative(GameObject root)
        {
            // Replace asked for before the download: the old setup left out and native added, in one step.
            var old = FaceTrackingReplace.TakePending(root.transform);
            if (old.Count > 0)
            {
                string replaced = FaceTrackingReplace.Replace(root.transform, old);
                if (replaced == null) Debug.Log("[My Avatar] Face tracking on " + root.name + " replaced: native face tracking for this body, " + FaceTrackingReplace.Named(old) + " left out of uploads.");
                return replaced;
            }
            // The switch to native confirmed before the download: what was ticked comes out and native goes on, in one step.
            var confirmed = FaceTrackingMigration.TakeConfirmed(root.transform, out bool asked);
            if (asked)
            {
                if (confirmed == null) return "the avatar changed while Pawlygon downloaded. Select “" + FaceTrackingSection.SwitchLabel + "” to review it again and confirm.";
                FaceTrackingTest.StopAll();
                string switched = FaceTrackingMigration.Execute(root.transform, confirmed, addNative: true);
                if (switched == null) Debug.Log("[My Avatar] Face tracking on " + root.name + " switched to native face tracking with Pawlygon VRC Facetracking.");
                return switched;
            }
            var report = FaceTrackingDetection.Inspect(root.transform);
            if (report.IsNative || report.ExistingIsNative) return null;
            if (report.SetUp)
                return "the avatar still has its other face tracking. Select “" + FaceTrackingSection.SwitchLabel + "” to review what comes out and confirm.";
            string problem = report.NativeReady ? ApplyNative(root.transform, report) : "the face no longer has matching native tracking keys";
            if (problem == null) Debug.Log("[My Avatar] Native face tracking set up on " + root.name + " with Pawlygon VRC Facetracking.");
            return problem;
        }
    }
}
