using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Orbiters.MyAvatar.Editor.Expressions;
using Orbiters.Toolkit.Editor.Storage;
using Orbiters.Toolkit.Editor.VRChat.Parameters;
using Orbiters.Toolkit.Storage;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;

namespace Orbiters.MyAvatar.Editor.FaceTracking
{
    /// <summary>
    /// Inspects and cleanly removes legacy OSC face tracking setups (My Avatar's Adjerry91 template, standalone Adjerry91
    /// prefabs, Pawlygon VRCFT 1.x setups, legacy expression parameters, FX/Additive tracking layers, and legacy menu
    /// controls) before switching an avatar to VRChat's native face tracking.
    /// Every removal is listed up front for user confirmation, runs in a single Undo step, and copies shared or package
    /// assets into <see cref="MenuSave.CopiesFolder"/> before editing so other avatars and prefabs are never modified.
    /// </summary>
    internal static class FaceTrackingMigration
    {
        private static readonly Regex LegacyParamRegex = new Regex(
            @"^(?:FT/)?v2/|^OSCm/(?:Smooth/)?FT/v2/|^Smoothing/Local$|^(Eye|Lip|Expression)TrackingActive$|^FacialExpressionsDisabled$|^EyeDilationEnable$",
            RegexOptions.CultureInvariant);

        internal sealed class ObjectRemoval
        {
            public GameObject Target;
            public string Path;
            public string Description;
            public int FreedSyncedBits;
            public bool DisableInsteadOfDestroy;
        }

        internal sealed class ParameterRemoval
        {
            public VRCExpressionParameters Source;
            public string Name;
            public int Bits;
            public bool Synced;
        }

        internal sealed class LayerRemoval
        {
            public VRCAvatarDescriptor.AnimLayerType Slot;
            public AnimatorController Controller;
            public int Index;
            public AnimatorStateMachine Machine;
            public string LayerName; // null when clearing the whole controller slot
            public bool WholeController;
        }

        internal sealed class MenuRemoval
        {
            public VRCExpressionsMenu Parent;
            public VRCExpressionsMenu.Control Control;
            public string DisplayPath;
        }

        internal sealed class MigrationPlan
        {
            public readonly List<ObjectRemoval> Objects = new List<ObjectRemoval>();
            public readonly List<ParameterRemoval> Parameters = new List<ParameterRemoval>();
            public readonly List<LayerRemoval> Layers = new List<LayerRemoval>();
            public readonly List<MenuRemoval> Menus = new List<MenuRemoval>();

            public readonly List<string> Blockers = new List<string>();

            public int FreedSyncedBits =>
                Objects.Sum(o => o.FreedSyncedBits) + Parameters.Where(p => p.Synced).Sum(p => p.Bits);

            public bool HasAnything =>
                Objects.Count > 0 || Parameters.Count > 0 || Layers.Count > 0 || Menus.Count > 0;

            /// <summary>Plain-English bullet list of everything that will be removed, shown before confirming.</summary>
            public List<string> SummaryLines()
            {
                var lines = new List<string>();
                foreach (var obj in Objects)
                {
                    string action = obj.DisableInsteadOfDestroy ? "Disable (EditorOnly)" : "Remove";
                    string bits = obj.FreedSyncedBits > 0 ? $" (frees {obj.FreedSyncedBits} synced bits)" : "";
                    lines.Add($"{action}: {obj.Description} (“{obj.Path}”){bits}");
                }
                lines.AddRange(Parameters.Select(p => $"Remove expression parameter '{p.Name}' ({p.Bits} synced bits)"));
                lines.AddRange(Layers.Select(l => l.WholeController ? $"Clear {l.Slot} controller '{l.Controller.name}'"
                    : $"Remove layer '{l.LayerName}' from {l.Slot} controller '{l.Controller.name}'"));
                lines.AddRange(Menus.Select(m => $"Remove menu item '{m.DisplayPath}'"));
                return lines;
            }
        }

        internal static bool IsLegacyParameterName(string name) =>
            !string.IsNullOrEmpty(name) && LegacyParamRegex.IsMatch(name);

        internal static bool IsLegacyAssetPath(string path) => !string.IsNullOrEmpty(path) && (
            path.StartsWith(FaceTrackingDetection.PackageFolder + "/", StringComparison.Ordinal) ||
            path.StartsWith(FaceTrackingNative.PawlygonPackageFolder + "/Deprecated/", StringComparison.Ordinal));

        private static bool IsLegacyTemplate(string path) =>
            FaceTrackingStandard.All.Any(s => path == FaceTrackingDetection.PackageFolder + "/Prefabs/" + s.Prefab + ".prefab" ||
                path == FaceTrackingDetection.PackageFolder + "/Prefabs/" + s.Prefab.Replace("VF_", "MA_") + ".prefab") ||
            (path != null && path.StartsWith(FaceTrackingNative.PawlygonPackageFolder + "/Deprecated/Prefabs/!Pawlygon - ", StringComparison.Ordinal));

        /// <summary>Inspects <paramref name="root"/> and builds a complete plan of every legacy OSC FT item to remove.</summary>
        internal static MigrationPlan Inspect(Transform root, bool includeCustom = false)
        {
            var plan = new MigrationPlan();
            if (root == null) return plan;

            var claimedObjects = new HashSet<GameObject>();

            // 1. My Avatar's own legacy marker object.
            foreach (var marker in root.GetComponentsInChildren<MyAvatarFaceTracking>(true))
            {
                if (marker == null || marker.mode != FaceTrackingMode.Legacy) continue;
                if (FaceTrackingNative.IsEditorOnly(marker.transform, root)) continue;
                if (!claimedObjects.Add(marker.gameObject)) continue;
                if (!SafeTemplateObject(marker.gameObject, root, marker))
                {
                    plan.Blockers.Add($"Move the tracking setup off the shared object '{marker.name}' or remove its legacy components manually.");
                    continue;
                }
                var built = FaceTrackingFeatureSet.Built(marker);
                int bits = FaceTrackingFeatureSet.CostsOf(marker.gameObject).Total(built);
                plan.Objects.Add(new ObjectRemoval
                {
                    Target = marker.gameObject,
                    Path = AnimationUtility.CalculateTransformPath(marker.transform, root),
                    Description = "Adjerry91 face tracking template (My Avatar)",
                    FreedSyncedBits = bits,
                    DisableInsteadOfDestroy = !CanDestroyObject(marker.gameObject, root),
                });
            }

            // Recognized templates from the installed packages.
            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
            {
                if (transform == root || FaceTrackingNative.IsEditorOnly(transform, root)) continue;
                if (claimedObjects.Any(o => transform.IsChildOf(o.transform))) continue;
                if (PrefabUtility.GetNearestPrefabInstanceRoot(transform.gameObject) != transform.gameObject) continue;
                string prefabPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(transform.gameObject);
                if (!IsLegacyTemplate(prefabPath)) continue;
                if (!SafeTemplateObject(transform.gameObject, root, null))
                {
                    plan.Blockers.Add($"The legacy prefab '{transform.name}' has added content. Move that content out before switching.");
                    continue;
                }
                claimedObjects.Add(transform.gameObject);
                int bits = CountMergedSyncedBits(transform.gameObject);
                string kind = prefabPath.Contains("pawlygon") ? "Pawlygon VRCFT 1.x prefab" : "Adjerry91 / VRCFT legacy prefab";
                plan.Objects.Add(new ObjectRemoval
                {
                    Target = transform.gameObject,
                    Path = AnimationUtility.CalculateTransformPath(transform, root),
                    Description = kind,
                    FreedSyncedBits = bits,
                    DisableInsteadOfDestroy = !CanDestroyObject(transform.gameObject, root),
                });
            }

            // Standalone merge components can also contain creator features. Leave those for manual review.
            foreach (var c in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (c == null || FaceTrackingNative.IsEditorOnly(c.transform, root)) continue;
                if (FaceTrackingNative.IsPawlygonComponent(c) || c is VRCAvatarDescriptor) continue;
                if (claimedObjects.Any(o => c.transform.IsChildOf(o.transform))) continue;
                string ns = c.GetType().Namespace ?? "";
                if (!ns.StartsWith("VF.", StringComparison.Ordinal) && !ns.StartsWith("nadena.dev", StringComparison.Ordinal)) continue;
                if (!ReferencesLegacyFaceTracking(c)) continue;

                plan.Blockers.Add($"Review the {c.GetType().Name} component on '{c.name}' and remove its legacy tracking references before switching.");
            }

            // 4. Descriptor expression parameters, FX/Additive controllers, and Expressions Menu.
            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            if (descriptor != null)
            {
                if (descriptor.expressionParameters?.parameters != null && (includeCustom || IsLegacyAssetPath(AssetDatabase.GetAssetPath(descriptor.expressionParameters))))
                {
                    foreach (var p in descriptor.expressionParameters.parameters)
                    {
                        if (p == null || !IsLegacyParameterName(p.name)) continue;
                        bool synced = AvatarParameterBudget.IsSynced(p);
                        plan.Parameters.Add(new ParameterRemoval
                        {
                            Source = descriptor.expressionParameters,
                            Name = p.name,
                            Synced = synced,
                            Bits = synced ? FaceTrackingFeatureSet.SyncedCost(p) : 0,
                        });
                    }
                }

                if (descriptor.baseAnimationLayers != null)
                {
                    foreach (var layer in descriptor.baseAnimationLayers)
                    {
                        if (layer.isDefault || !(layer.animatorController is AnimatorController ctrl)) continue;
                        if (layer.type != VRCAvatarDescriptor.AnimLayerType.FX && layer.type != VRCAvatarDescriptor.AnimLayerType.Additive) continue;
                        InspectController(layer.type, ctrl, plan, includeCustom);
                    }
                }

                if (descriptor.expressionsMenu != null)
                    InspectMenu(descriptor.expressionsMenu, "", new HashSet<VRCExpressionsMenu>(), plan, includeCustom);
            }

            return plan;
        }

        private static void InspectController(VRCAvatarDescriptor.AnimLayerType slot, AnimatorController ctrl, MigrationPlan plan, bool includeCustom)
        {
            string path = AssetDatabase.GetAssetPath(ctrl);
            if (IsLegacyAssetPath(path))
            {
                plan.Layers.Add(new LayerRemoval { Slot = slot, Controller = ctrl, WholeController = true });
                return;
            }
            if (!includeCustom) return;
            var layers = ctrl.layers;
            for (int i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                if (layer.stateMachine != null && IsLegacyTrackingLayer(layer))
                    plan.Layers.Add(new LayerRemoval { Slot = slot, Controller = ctrl, Index = i, Machine = layer.stateMachine, LayerName = layer.name });
            }
        }

        private static void InspectMenu(VRCExpressionsMenu menu, string prefix, HashSet<VRCExpressionsMenu> visited, MigrationPlan plan, bool includeCustom)
        {
            if (menu == null || menu.controls == null || !visited.Add(menu)) return;
            foreach (var control in menu.controls)
            {
                if (control == null) continue;
                string label = string.IsNullOrEmpty(control.name) ? "(unnamed)" : control.name;
                string display = string.IsNullOrEmpty(prefix) ? label : prefix + " / " + label;
                if (control.type == VRCExpressionsMenu.Control.ControlType.SubMenu && control.subMenu != null)
                {
                    string subPath = AssetDatabase.GetAssetPath(control.subMenu);
                    if (IsLegacyAssetPath(subPath))
                    {
                        plan.Menus.Add(new MenuRemoval { Parent = menu, Control = control, DisplayPath = display });
                        continue;
                    }
                    InspectMenu(control.subMenu, display, visited, plan, includeCustom);
                }
                else if ((includeCustom || IsLegacyAssetPath(AssetDatabase.GetAssetPath(menu))) && IsLegacyMenuControl(control))
                {
                    plan.Menus.Add(new MenuRemoval { Parent = menu, Control = control, DisplayPath = display });
                }
            }
        }

        private static bool IsLegacyMenuControl(VRCExpressionsMenu.Control control)
        {
            if (control == null) return false;
            if (control.parameter != null && IsLegacyParameterName(control.parameter.name)) return true;
            if (control.subParameters != null && control.subParameters.Any(p => p != null && IsLegacyParameterName(p.name))) return true;
            return false;
        }

        private static bool IsLegacyTrackingLayer(AnimatorControllerLayer layer)
        {
            var machine = layer.stateMachine;
            if (machine == null) return false;
            foreach (var t in AllTransitions(machine))
                if (t.conditions != null && t.conditions.Any(c => IsLegacyLayerParameter(c.parameter))) return true;
            foreach (var s in AllStates(machine))
                if (MotionReadsLegacy(s.motion)) return true;
            return false;
        }

        private static bool IsLegacyLayerParameter(string p) =>
            !string.IsNullOrEmpty(p) && (p.Contains("v2/") || p.StartsWith("OSCm/", StringComparison.Ordinal) || p.StartsWith("FT/", StringComparison.Ordinal));

        private static bool MotionReadsLegacy(Motion m)
        {
            if (!(m is BlendTree tree)) return false;
            if (IsLegacyLayerParameter(tree.blendParameter) || IsLegacyLayerParameter(tree.blendParameterY)) return true;
            foreach (var c in tree.children)
                if (IsLegacyLayerParameter(c.directBlendParameter) || MotionReadsLegacy(c.motion)) return true;
            return false;
        }

        private static IEnumerable<AnimatorState> AllStates(AnimatorStateMachine machine)
        {
            foreach (var s in machine.states) if (s.state != null) yield return s.state;
            foreach (var sub in machine.stateMachines)
                if (sub.stateMachine != null)
                    foreach (var s in AllStates(sub.stateMachine)) yield return s;
        }

        private static IEnumerable<AnimatorTransitionBase> AllTransitions(AnimatorStateMachine machine)
        {
            foreach (var t in machine.anyStateTransitions) yield return t;
            foreach (var t in machine.entryTransitions) yield return t;
            foreach (var s in machine.states)
                if (s.state != null)
                    foreach (var t in s.state.transitions) yield return t;
            foreach (var sub in machine.stateMachines)
                if (sub.stateMachine != null)
                {
                    foreach (var t in machine.GetStateMachineTransitions(sub.stateMachine)) yield return t;
                    foreach (var t in AllTransitions(sub.stateMachine)) yield return t;
                }
        }

        private static bool ReferencesLegacyFaceTracking(MonoBehaviour component)
        {
            using (var so = new SerializedObject(component))
            {
                var prop = so.GetIterator();
                while (prop.Next(true))
                {
                    if (prop.propertyType != SerializedPropertyType.ObjectReference || prop.objectReferenceValue == null) continue;
                    string path = AssetDatabase.GetAssetPath(prop.objectReferenceValue);
                    if (IsLegacyAssetPath(path)) return true;
                }
            }
            return false;
        }

        private static int CountMergedSyncedBits(GameObject go)
        {
            int bits = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in FaceTrackingFeatureSet.Parameters(go))
                if (p != null && AvatarParameterBudget.IsSynced(p) && seen.Add(p.name))
                    bits += FaceTrackingFeatureSet.SyncedCost(p);
            return bits;
        }

        internal static bool SafeTemplateObject(GameObject target, Transform root, MyAvatarFaceTracking marker)
        {
            if (target == null || target.transform == root || !target.transform.IsChildOf(root)) return false;
            var prefab = PrefabUtility.GetCorrespondingObjectFromSource(target);
            if (prefab == null)
                return marker != null && target.transform.childCount == 0 &&
                    target.GetComponents<Component>().All(c => c is Transform || c == marker);
            string path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(target);
            if (!IsLegacyTemplate(path) && path != FaceTrackingNative.PawlygonPrefabPath) return false;
            if (IsLegacyTemplate(path))
            {
                var modifications = PrefabUtility.GetPropertyModifications(target);
                if (modifications != null && modifications.Any(m => m.target is MonoBehaviour script &&
                    !(script is MyAvatarFaceTracking) && IsLegacyAssetPath(AssetDatabase.GetAssetPath(script)) &&
                    !m.propertyPath.Contains("rewriteBindings") && !m.propertyPath.Contains("bindingRewrites"))) return false;
            }
            return target.GetComponentsInChildren<Component>(true).All(c => c != null &&
                (c == marker || PrefabUtility.GetCorrespondingObjectFromSourceAtPath(c, path) != null));
        }

        internal static bool CanDestroyObject(GameObject go, Transform avatarRoot)
        {
            if (go == null || go.transform == avatarRoot) return false;
            if (!PrefabUtility.IsPartOfPrefabInstance(go)) return true;
            // Only the root of a prefab instance can be destroyed cleanly; nested children inside an avatar prefab are disabled + EditorOnly.
            return PrefabUtility.IsAnyPrefabInstanceRoot(go) && PrefabUtility.GetOutermostPrefabInstanceRoot(go) != avatarRoot.gameObject;
        }


        // ---- Execution (single Undo group, copies shared/package assets first) ----

        /// <summary>
        /// Executes <paramref name="plan"/> in a single Undo step, optionally adding native face tracking right after.
        /// Returns null on success, or an error message (reverting the Undo group on failure).
        /// </summary>
        internal static string Execute(Transform root, MigrationPlan plan, bool addNative)
        {
            if (root == null) return "The avatar is no longer open.";
            if (plan == null) plan = Inspect(root);
            if (plan.Blockers.Count > 0) return string.Join("\n", plan.Blockers);
            var current = Inspect(root, includeCustom: true);
            if (current.Blockers.Count > 0) return string.Join("\n", current.Blockers);
            if (!current.Objects.Select(o => o.Target).SequenceEqual(plan.Objects.Select(o => o.Target)) ||
                plan.Parameters.Any(p => !current.Parameters.Any(c => c.Source == p.Source && c.Name == p.Name && c.Synced == p.Synced && c.Bits == p.Bits)) ||
                plan.Layers.Any(l => !current.Layers.Any(c => c.Slot == l.Slot && c.Controller == l.Controller && c.Index == l.Index &&
                    c.Machine == l.Machine && c.LayerName == l.LayerName && c.WholeController == l.WholeController)) ||
                plan.Menus.Any(m => !current.Menus.Any(c => c.Parent == m.Parent && c.Control == m.Control && c.DisplayPath == m.DisplayPath)))
                return "The avatar changed since the removal list was shown. Review the list again.";
            if (addNative && (FaceTrackingNative.FindExternalPawlygon(root) != null ||
                FaceTrackingNative.HasDescriptorNativeSetup(root.GetComponent<VRCAvatarDescriptor>())))
                return "This avatar already has native face tracking. Review its existing setup first.";
            string undoName = addNative ? "Switch to native face tracking" : "Remove legacy face tracking";

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            var createdAssets = new List<string>();
            try
            {
                var descriptor = root.GetComponent<VRCAvatarDescriptor>();

                // 1. Objects & components.
                foreach (var item in plan.Objects)
                {
                    if (item.Target == null || !SafeTemplateObject(item.Target, root, item.Target.GetComponent<MyAvatarFaceTracking>()))
                        throw new InvalidOperationException("The legacy template changed. Review the removal list again.");
                    if (item.DisableInsteadOfDestroy)
                    {
                        Undo.RecordObject(item.Target, undoName);
                        item.Target.tag = "EditorOnly";
                        item.Target.SetActive(false);
                        PrefabUtility.RecordPrefabInstancePropertyModifications(item.Target);
                    }
                    else
                    {
                        Undo.DestroyObjectImmediate(item.Target);
                    }
                }

                // Copy persistent assets even when the other avatar or prefab that shares them is closed.
                if (descriptor != null && plan.Parameters.Count > 0 && descriptor.expressionParameters != null)
                {
                    var ownParams = descriptor.expressionParameters;
                    if (AssetDatabase.Contains(ownParams))
                    {
                        ownParams = Object.Instantiate(ownParams);
                        string folder = EnsureFolder(MenuSave.CopiesFolder + "/" + SafePaths.FileName(root.name, "Avatar"));
                        string path = AssetDatabase.GenerateUniqueAssetPath(folder + "/Face tracking parameters.asset");
                        AssetDatabase.CreateAsset(ownParams, path);
                        createdAssets.Add(path);
                        Undo.RecordObject(descriptor, undoName);
                        descriptor.expressionParameters = ownParams;
                        PrefabUtility.RecordPrefabInstancePropertyModifications(descriptor);
                    }
                    var removeNames = new HashSet<string>(plan.Parameters.Select(p => p.Name), StringComparer.Ordinal);
                    Undo.RecordObject(ownParams, undoName);
                    ownParams.parameters = ownParams.parameters.Where(p => p == null || !removeNames.Contains(p.name)).ToArray();
                    EditorUtility.SetDirty(ownParams);
                }

                // 3. Animator controllers (whole slot clear OR remove legacy layers from an owned copy).
                if (descriptor != null && plan.Layers.Count > 0 && descriptor.baseAnimationLayers != null)
                {
                    var wholeSlots = new HashSet<VRCAvatarDescriptor.AnimLayerType>(plan.Layers.Where(l => l.WholeController).Select(l => l.Slot));
                    if (wholeSlots.Count > 0)
                    {
                        Undo.RecordObject(descriptor, undoName);
                        for (int i = 0; i < descriptor.baseAnimationLayers.Length; i++)
                        {
                            if (!wholeSlots.Contains(descriptor.baseAnimationLayers[i].type)) continue;
                            descriptor.baseAnimationLayers[i].isDefault = true;
                            descriptor.baseAnimationLayers[i].animatorController = null;
                        }
                        EditorUtility.SetDirty(descriptor);
                        PrefabUtility.RecordPrefabInstancePropertyModifications(descriptor);
                    }

                    foreach (var groupBySlot in plan.Layers.Where(l => !l.WholeController && !wholeSlots.Contains(l.Slot)).GroupBy(l => l.Slot))
                    {
                        int slotIndex = Array.FindIndex(descriptor.baseAnimationLayers, l => l.type == groupBySlot.Key);
                        if (slotIndex < 0) continue;
                        var ctrl = descriptor.baseAnimationLayers[slotIndex].animatorController as AnimatorController;
                        if (ctrl == null) continue;
                        var owned = OwnController(descriptor, slotIndex, ctrl, undoName, createdAssets);
                        if (owned == null) throw new IOException("Could not copy " + ctrl.name);
                        var dropLayers = new HashSet<int>(groupBySlot.Select(l => l.Index));
                        var remaining = owned.layers.Where((layer, index) => !dropLayers.Contains(index)).ToArray();
                        foreach (var layer in remaining)
                        {
                            if (layer.syncedLayerIndex < 0) continue;
                            if (dropLayers.Contains(layer.syncedLayerIndex))
                                throw new InvalidOperationException($"Layer '{layer.name}' still synchronizes to a selected layer.");
                            layer.syncedLayerIndex -= dropLayers.Count(index => index < layer.syncedLayerIndex);
                        }
                        Undo.RecordObject(owned, undoName);
                        owned.layers = remaining;
                        EditorUtility.SetDirty(owned);
                    }
                }

                // 4. Expressions Menu (copies shared/package menus first).
                if (descriptor != null && plan.Menus.Count > 0 && descriptor.expressionsMenu != null)
                {
                    RemoveLegacyMenuItems(descriptor, plan.Menus, undoName, createdAssets);
                }

                // 5. Add native face tracking when requested.
                if (addNative)
                {
                    var report = FaceTrackingDetection.Inspect(root);
                    string problem = FaceTrackingSetup.ApplyNative(root, report, nestedUndo: true);
                    if (problem != null)
                    {
                        Undo.FlushUndoRecordObjects();
                        Undo.RevertAllDownToGroup(group);
                        foreach (string p in createdAssets) AssetDatabase.DeleteAsset(p);
                        return problem;
                    }
                }

                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(group);
                Undo.IncrementCurrentGroup();
                if (createdAssets.Count > 0 && !UnityEditor.SceneManagement.EditorSceneManager.IsPreviewScene(root.gameObject.scene))
                    GeneratedAssets.Track(createdAssets);
                return null;
            }
            catch (Exception ex)
            {
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(group);
                foreach (string p in createdAssets) AssetDatabase.DeleteAsset(p);
                Debug.LogException(ex);
                return "Could not remove legacy face tracking: " + ex.Message;
            }
        }

        private static AnimatorController OwnController(VRCAvatarDescriptor descriptor, int slotIndex, AnimatorController ctrl,
            string undoName, List<string> createdAssets)
        {
            string path = AssetDatabase.GetAssetPath(ctrl);
            bool writable = string.IsNullOrEmpty(path);
            if (writable) return ctrl;

            string folder = EnsureFolder(MenuSave.CopiesFolder + "/" + SafePaths.FileName(descriptor.gameObject.name, "Avatar"));
            string copyPath = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + SafePaths.FileName(ctrl.name, "Controller") + ".controller");
            if (!AssetDatabase.CopyAsset(path, copyPath)) return null;
            createdAssets.Add(copyPath);
            var copy = AssetDatabase.LoadAssetAtPath<AnimatorController>(copyPath);
            if (copy == null) return null;
            Undo.RecordObject(descriptor, undoName);
            descriptor.baseAnimationLayers[slotIndex].animatorController = copy;
            EditorUtility.SetDirty(descriptor);
            PrefabUtility.RecordPrefabInstancePropertyModifications(descriptor);
            return copy;
        }

        private static void RemoveLegacyMenuItems(VRCAvatarDescriptor descriptor, List<MenuRemoval> removals, string undoName, List<string> createdAssets)
        {
            var byMenu = removals.GroupBy(r => r.Parent).ToDictionary(g => g.Key, g => g.Select(r => r.Control).ToList());
            var parentMap = BuildMenuParents(descriptor.expressionsMenu);
            var copies = new Dictionary<VRCExpressionsMenu, VRCExpressionsMenu>();

            VRCExpressionsMenu OwnMenu(VRCExpressionsMenu menu)
            {
                if (copies.TryGetValue(menu, out var existing)) return existing;
                string path = AssetDatabase.GetAssetPath(menu);
                bool writable = string.IsNullOrEmpty(path);
                if (writable) { copies[menu] = menu; return menu; }

                var copy = Object.Instantiate(menu);
                copy.name = menu.name;
                string folder = EnsureFolder(MenuSave.CopiesFolder + "/" + SafePaths.FileName(descriptor.gameObject.name, "Avatar"));
                string copyPath = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + SafePaths.FileName(menu.name, "Menu") + ".asset");
                AssetDatabase.CreateAsset(copy, copyPath);
                createdAssets.Add(copyPath);
                copies[menu] = copies[copy] = copy;

                if (descriptor.expressionsMenu == menu)
                {
                    Undo.RecordObject(descriptor, undoName);
                    descriptor.expressionsMenu = copy;
                    EditorUtility.SetDirty(descriptor);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(descriptor);
                }
                if (parentMap.TryGetValue(menu, out var holders))
                {
                    foreach (var parent in holders)
                    {
                        var ownedParent = OwnMenu(parent);
                        Undo.RecordObject(ownedParent, undoName);
                        foreach (var c in ownedParent.controls)
                            if (c != null && c.subMenu == menu) c.subMenu = copy;
                        EditorUtility.SetDirty(ownedParent);
                    }
                }
                return copy;
            }

            foreach (var kvp in byMenu)
            {
                var origMenu = kvp.Key;
                var indices = kvp.Value.Select(c => origMenu.controls.IndexOf(c)).Where(i => i >= 0).OrderByDescending(i => i).Distinct().ToList();
                if (indices.Count == 0) continue;
                var owned = OwnMenu(origMenu);
                Undo.RecordObject(owned, undoName);
                foreach (int idx in indices)
                    if (idx < owned.controls.Count) owned.controls.RemoveAt(idx);
                EditorUtility.SetDirty(owned);
            }
        }

        private static Dictionary<VRCExpressionsMenu, List<VRCExpressionsMenu>> BuildMenuParents(VRCExpressionsMenu root)
        {
            var map = new Dictionary<VRCExpressionsMenu, List<VRCExpressionsMenu>>();
            var seen = new HashSet<VRCExpressionsMenu>();
            void Walk(VRCExpressionsMenu m)
            {
                if (m == null || m.controls == null || !seen.Add(m)) return;
                foreach (var c in m.controls)
                {
                    if (c == null || c.type != VRCExpressionsMenu.Control.ControlType.SubMenu || c.subMenu == null) continue;
                    if (!map.TryGetValue(c.subMenu, out var list)) map[c.subMenu] = list = new List<VRCExpressionsMenu>();
                    if (!list.Contains(m)) list.Add(m);
                    Walk(c.subMenu);
                }
            }
            Walk(root);
            return map;
        }

        private static string EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return path;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
            return path;
        }
    }
}
