using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Orbiters.MyAvatar.Editor.Expressions;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.Storage;
using Orbiters.Toolkit.Editor.VRChat;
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
            @"(^|/)v2/|^OSCm/|^FT/|^Smoothing/Local$|^(Eye|Lip|Expression)TrackingActive$|^FacialExpressionsDisabled$|^EyeDilationEnable$",
            RegexOptions.CultureInvariant);

        internal sealed class ObjectRemoval
        {
            public GameObject Target;
            public Component ComponentOnly; // non-null when only removing a single component on a shared object
            public string Path;
            public string Description;
            public int FreedSyncedBits;
            public bool DisableInsteadOfDestroy;
        }

        internal sealed class ParameterRemoval
        {
            public string Name;
            public int Bits;
            public bool Synced;
        }

        internal sealed class LayerRemoval
        {
            public VRCAvatarDescriptor.AnimLayerType Slot;
            public AnimatorController Controller;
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
                if (Parameters.Count > 0)
                {
                    int bits = Parameters.Where(p => p.Synced).Sum(p => p.Bits);
                    lines.Add($"Remove {Parameters.Count} legacy expression {(Parameters.Count == 1 ? "parameter" : "parameters")}" +
                              (bits > 0 ? $" (frees {bits} synced bits)" : ""));
                }
                foreach (var layer in Layers.Where(l => l.WholeController))
                    lines.Add($"Clear legacy {layer.Slot} controller “{layer.Controller.name}”");
                var partialGroups = Layers.Where(l => !l.WholeController).GroupBy(l => (l.Slot, l.Controller));
                foreach (var group in partialGroups)
                {
                    int n = group.Count();
                    lines.Add($"Remove {n} legacy {(n == 1 ? "layer" : "layers")} from {group.Key.Slot} controller “{group.Key.Controller.name}”");
                }
                if (Menus.Count > 0)
                {
                    var names = Menus.Select(m => "“" + m.DisplayPath + "”").Distinct().Take(4).ToList();
                    string extra = Menus.Count > 4 ? $" and {Menus.Count - 4} more" : "";
                    lines.Add($"Remove {Menus.Count} legacy menu {(Menus.Count == 1 ? "item" : "items")}: {string.Join(", ", names)}{extra}");
                }
                return lines;
            }
        }

        internal static bool IsLegacyParameterName(string name) =>
            !string.IsNullOrEmpty(name) && LegacyParamRegex.IsMatch(name);

        internal static bool IsLegacyAssetPath(string path) => !string.IsNullOrEmpty(path) && (
            path.StartsWith(FaceTrackingDetection.PackageFolder + "/", StringComparison.Ordinal) ||
            path.StartsWith("Assets/VRCFaceTracking/", StringComparison.Ordinal) ||
            path.StartsWith(FaceTrackingNative.PawlygonPackageFolder + "/Deprecated/", StringComparison.Ordinal));

        /// <summary>Inspects <paramref name="root"/> and builds a complete plan of every legacy OSC FT item to remove.</summary>
        internal static MigrationPlan Inspect(Transform root)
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

            // 2. External legacy prefabs (Adjerry91, Assets/VRCFaceTracking, Pawlygon 1.x Deprecated).
            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
            {
                if (transform == root || FaceTrackingNative.IsEditorOnly(transform, root)) continue;
                if (claimedObjects.Any(o => transform.IsChildOf(o.transform))) continue;
                if (PrefabUtility.GetNearestPrefabInstanceRoot(transform.gameObject) != transform.gameObject) continue;
                string prefabPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(transform.gameObject);
                if (!IsLegacyAssetPath(prefabPath)) continue;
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

            // 3. Standalone VRCFury / Modular Avatar merge components referencing legacy FT assets or >= 10 v2/* parameters.
            foreach (var c in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (c == null || FaceTrackingNative.IsEditorOnly(c.transform, root)) continue;
                if (FaceTrackingNative.IsPawlygonComponent(c) || c is VRCAvatarDescriptor) continue;
                if (claimedObjects.Any(o => c.transform.IsChildOf(o.transform))) continue;
                string ns = c.GetType().Namespace ?? "";
                if (!ns.StartsWith("VF.", StringComparison.Ordinal) && !ns.StartsWith("nadena.dev", StringComparison.Ordinal)) continue;
                if (!ReferencesLegacyFaceTracking(c)) continue;

                bool removeWholeObject = c.transform != root && c.transform.childCount == 0 &&
                    c.GetComponents<Component>().All(other => other == null || other is Transform ||
                        (other.GetType().Namespace ?? "").StartsWith("VF.", StringComparison.Ordinal) ||
                        (other.GetType().Namespace ?? "").StartsWith("nadena.dev", StringComparison.Ordinal));

                int bits = CountComponentSyncedBits(c);
                if (removeWholeObject)
                {
                    claimedObjects.Add(c.gameObject);
                    plan.Objects.Add(new ObjectRemoval
                    {
                        Target = c.gameObject,
                        Path = AnimationUtility.CalculateTransformPath(c.transform, root),
                        Description = "Legacy OSC face tracking merge object",
                        FreedSyncedBits = bits,
                        DisableInsteadOfDestroy = !CanDestroyObject(c.gameObject, root),
                    });
                }
                else
                {
                    plan.Objects.Add(new ObjectRemoval
                    {
                        Target = c.gameObject,
                        ComponentOnly = c,
                        Path = AnimationUtility.CalculateTransformPath(c.transform, root),
                        Description = $"Legacy OSC face tracking component ({c.GetType().Name})",
                        FreedSyncedBits = bits,
                        DisableInsteadOfDestroy = !CanDestroyComponent(c),
                    });
                }
            }

            // 4. Descriptor expression parameters, FX/Additive controllers, and Expressions Menu.
            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            if (descriptor != null)
            {
                if (descriptor.expressionParameters != null && descriptor.expressionParameters.parameters != null)
                {
                    foreach (var p in descriptor.expressionParameters.parameters)
                    {
                        if (p == null || !IsLegacyParameterName(p.name)) continue;
                        bool synced = AvatarParameterBudget.IsSynced(p);
                        plan.Parameters.Add(new ParameterRemoval
                        {
                            Name = p.name,
                            Synced = synced,
                            Bits = synced ? VRCExpressionParameters.TypeCost(p.valueType) : 0,
                        });
                    }
                }

                if (descriptor.baseAnimationLayers != null)
                {
                    foreach (var layer in descriptor.baseAnimationLayers)
                    {
                        if (layer.isDefault || !(layer.animatorController is AnimatorController ctrl)) continue;
                        if (layer.type != VRCAvatarDescriptor.AnimLayerType.FX && layer.type != VRCAvatarDescriptor.AnimLayerType.Additive) continue;
                        InspectController(layer.type, ctrl, plan);
                    }
                }

                if (descriptor.expressionsMenu != null)
                    InspectMenu(descriptor.expressionsMenu, "", new HashSet<VRCExpressionsMenu>(), plan);
            }

            return plan;
        }

        private static void InspectController(VRCAvatarDescriptor.AnimLayerType slot, AnimatorController ctrl, MigrationPlan plan)
        {
            string path = AssetDatabase.GetAssetPath(ctrl);
            if (IsLegacyAssetPath(path))
            {
                plan.Layers.Add(new LayerRemoval { Slot = slot, Controller = ctrl, WholeController = true });
                return;
            }
            var legacyLayers = new List<string>();
            int totalLayers = ctrl.layers.Length;
            foreach (var layer in ctrl.layers)
                if (layer.stateMachine != null && IsLegacyTrackingLayer(layer))
                    legacyLayers.Add(layer.name);
            if (legacyLayers.Count == 0) return;
            if (legacyLayers.Count == totalLayers && ctrl.parameters.Count(p => IsLegacyParameterName(p.name)) >= 8)
            {
                plan.Layers.Add(new LayerRemoval { Slot = slot, Controller = ctrl, WholeController = true });
                return;
            }
            foreach (string name in legacyLayers)
                plan.Layers.Add(new LayerRemoval { Slot = slot, Controller = ctrl, LayerName = name, WholeController = false });
        }

        private static void InspectMenu(VRCExpressionsMenu menu, string prefix, HashSet<VRCExpressionsMenu> visited, MigrationPlan plan)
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
                    if (IsLegacyAssetPath(subPath) || IsPureLegacySubmenu(control.name, control.subMenu))
                    {
                        plan.Menus.Add(new MenuRemoval { Parent = menu, Control = control, DisplayPath = display });
                        continue;
                    }
                    InspectMenu(control.subMenu, display, visited, plan);
                }
                else if (IsLegacyMenuControl(control))
                {
                    plan.Menus.Add(new MenuRemoval { Parent = menu, Control = control, DisplayPath = display });
                }
            }
        }

        private static bool IsPureLegacySubmenu(string name, VRCExpressionsMenu sub)
        {
            if (sub == null || sub.controls == null || sub.controls.Count == 0) return false;
            string n = (name ?? "").ToLowerInvariant();
            bool namedFt = n.Contains("face track") || n.Contains("vrcft") || n.Contains("facetrack") || n.Contains("adjerry");
            if (!namedFt) return false;
            return sub.controls.All(c => c == null || IsLegacyMenuControl(c) ||
                (c.type == VRCExpressionsMenu.Control.ControlType.SubMenu && IsPureLegacySubmenu(c.name, c.subMenu)));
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
            int oscParamCount = 0;
            using (var so = new SerializedObject(component))
            {
                var prop = so.GetIterator();
                while (prop.Next(true))
                {
                    if (prop.propertyType != SerializedPropertyType.ObjectReference || prop.objectReferenceValue == null) continue;
                    string path = AssetDatabase.GetAssetPath(prop.objectReferenceValue);
                    if (IsLegacyAssetPath(path)) return true;
                    if (prop.objectReferenceValue is AnimatorController ctrl)
                        oscParamCount += ctrl.parameters.Count(p => p.name.Contains("v2/"));
                    else if (prop.objectReferenceValue is VRCExpressionParameters prms && prms.parameters != null)
                        oscParamCount += prms.parameters.Count(p => p != null && p.name != null && p.name.Contains("v2/"));
                }
            }
            return oscParamCount >= 10;
        }

        private static int CountMergedSyncedBits(GameObject go)
        {
            int bits = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in FaceTrackingFeatureSet.Parameters(go))
                if (p != null && AvatarParameterBudget.IsSynced(p) && seen.Add(p.name))
                    bits += VRCExpressionParameters.TypeCost(p.valueType);
            return bits;
        }

        private static int CountComponentSyncedBits(Component c)
        {
            int bits = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            using (var so = new SerializedObject(c))
            {
                var prop = so.GetIterator();
                while (prop.Next(true))
                {
                    if (prop.propertyType == SerializedPropertyType.ObjectReference &&
                        prop.objectReferenceValue is VRCExpressionParameters asset && asset.parameters != null)
                    {
                        foreach (var p in asset.parameters)
                            if (p != null && !string.IsNullOrEmpty(p.name) && AvatarParameterBudget.IsSynced(p) && seen.Add(p.name))
                                bits += VRCExpressionParameters.TypeCost(p.valueType);
                    }
                }
            }
            return bits;
        }

        private static bool CanDestroyObject(GameObject go, Transform avatarRoot)
        {
            if (go == null || go.transform == avatarRoot) return false;
            if (!PrefabUtility.IsPartOfPrefabInstance(go)) return true;
            // Only the root of a prefab instance can be destroyed cleanly; nested children inside an avatar prefab are disabled + EditorOnly.
            return PrefabUtility.IsAnyPrefabInstanceRoot(go) && PrefabUtility.GetOutermostPrefabInstanceRoot(go) != avatarRoot.gameObject;
        }

        private static bool CanDestroyComponent(Component c) =>
            c != null && (!PrefabUtility.IsPartOfPrefabInstance(c) || PrefabUtility.IsAddedComponentOverride(c));

        // ---- Execution (single Undo group, copies shared/package assets first) ----

        /// <summary>
        /// Executes <paramref name="plan"/> in a single Undo step, optionally adding native face tracking right after.
        /// Returns null on success, or an error message (reverting the Undo group on failure).
        /// </summary>
        internal static string Execute(Transform root, MigrationPlan plan, bool addNative)
        {
            if (root == null) return "The avatar is no longer open.";
            if (plan == null) plan = Inspect(root);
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
                    if (item.Target == null) continue;
                    if (item.ComponentOnly != null)
                    {
                        if (item.DisableInsteadOfDestroy)
                        {
                            if (item.ComponentOnly is Behaviour b)
                            {
                                Undo.RecordObject(b, undoName);
                                b.enabled = false;
                                PrefabUtility.RecordPrefabInstancePropertyModifications(b);
                            }
                        }
                        else Undo.DestroyObjectImmediate(item.ComponentOnly);
                    }
                    else if (item.DisableInsteadOfDestroy)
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

                // 2. Expression parameters (copies shared/package asset first via AvatarParameters.Own).
                if (descriptor != null && plan.Parameters.Count > 0 && descriptor.expressionParameters != null)
                {
                    var ownParams = AvatarParameters.Own(descriptor, undoName, out string created);
                    if (created != null) createdAssets.Add(created);
                    if (ownParams != null && ownParams.parameters != null)
                    {
                        var removeNames = new HashSet<string>(plan.Parameters.Select(p => p.Name), StringComparer.Ordinal);
                        Undo.RecordObject(ownParams, undoName);
                        ownParams.parameters = ownParams.parameters.Where(p => p == null || !removeNames.Contains(p.name)).ToArray();
                        EditorUtility.SetDirty(ownParams);
                    }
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
                        if (owned == null) continue;
                        var dropLayers = new HashSet<string>(groupBySlot.Select(l => l.LayerName), StringComparer.Ordinal);
                        Undo.RecordObject(owned, undoName);
                        owned.layers = owned.layers.Where(l => !dropLayers.Contains(l.name)).ToArray();
                        // Drop legacy parameters no remaining layer references.
                        var stillUsed = ReferencedParameters(owned);
                        owned.parameters = owned.parameters.Where(p => !IsLegacyLayerParameter(p.name) || stillUsed.Contains(p.name)).ToArray();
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
            bool writable = string.IsNullOrEmpty(path) || (path.StartsWith("Assets/", StringComparison.Ordinal) && AssetDatabase.IsOpenForEdit(path) && !IsAssetShared(ctrl, descriptor.gameObject));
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
                bool writable = string.IsNullOrEmpty(path) || (path.StartsWith("Assets/", StringComparison.Ordinal) && AssetDatabase.IsOpenForEdit(path) && !IsAssetShared(menu, descriptor.gameObject));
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

        private static bool IsAssetShared(Object asset, GameObject root)
        {
            string path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path)) return false;
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) || !AssetDatabase.IsOpenForEdit(path)) return true;
            for (int s = 0; s < UnityEngine.SceneManagement.SceneManager.sceneCount; s++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (var top in scene.GetRootGameObjects())
                foreach (var other in top.GetComponentsInChildren<VRCAvatarDescriptor>(true))
                {
                    if (other.gameObject == root) continue;
                    if (other.expressionsMenu == asset || other.expressionParameters == asset) return true;
                    if (other.baseAnimationLayers != null && other.baseAnimationLayers.Any(l => l.animatorController == asset)) return true;
                }
            }
            var users = ProjectReferences.DirectUsers(new[] { path }, new[] { "t:Prefab", "t:Scene" });
            if (!users.TryGetValue(path, out var list) || list.Count == 0) return false;
            var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root.scene.path ?? "" };
            var stage = UnityEditor.SceneManagement.PrefabStageUtility.GetPrefabStage(root);
            if (stage != null) own.Add(stage.assetPath);
            if (path.StartsWith(MenuSave.CopiesFolder + "/", StringComparison.Ordinal) && PrefabUtility.IsPartOfPrefabInstance(root))
                own.Add(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root));
            return list.Any(u => !own.Contains(u));
        }

        private static HashSet<string> ReferencedParameters(AnimatorController ctrl)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var layer in ctrl.layers)
            {
                if (layer.stateMachine == null) continue;
                foreach (var t in AllTransitions(layer.stateMachine))
                    if (t.conditions != null)
                        foreach (var c in t.conditions)
                            if (!string.IsNullOrEmpty(c.parameter)) used.Add(c.parameter);
                foreach (var s in AllStates(layer.stateMachine))
                    CollectTreeParams(s.motion, used);
            }
            return used;
        }

        private static void CollectTreeParams(Motion m, HashSet<string> used)
        {
            if (!(m is BlendTree tree)) return;
            if (!string.IsNullOrEmpty(tree.blendParameter)) used.Add(tree.blendParameter);
            if (!string.IsNullOrEmpty(tree.blendParameterY)) used.Add(tree.blendParameterY);
            foreach (var c in tree.children)
            {
                if (!string.IsNullOrEmpty(c.directBlendParameter)) used.Add(c.directBlendParameter);
                CollectTreeParams(c.motion, used);
            }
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
