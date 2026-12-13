using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;

namespace Orbiters.MyAvatar.Editor
{
    /// <summary>
    /// A feature's setup already on an avatar that My Avatar did not put there, and what gave it away: each signal says where
    /// in a few words ("GoGoLoco layers in the Base and Action controllers", "12 Go/ parameters in “Params”").
    /// </summary>
    internal sealed class ForeignSetup
    {
        public readonly List<string> Signals = new List<string>();
        /// <summary>An object on the avatar that carries it, to select, or null when it lives in the avatar's own controllers.</summary>
        public GameObject Object;

        public bool Found => Signals.Count > 0;

        /// <summary>The signals in one line: the first three, then how many more.</summary>
        public string Summary
        {
            get
            {
                var shown = Signals.Take(3).ToList();
                string text = shown.Count <= 1 ? shown.FirstOrDefault() ?? "" : string.Join(", ", shown.Take(shown.Count - 1)) + " and " + shown[shown.Count - 1];
                int more = Signals.Count - shown.Count;
                return more > 0 ? text + " (and " + more + " more)" : text;
            }
        }

        internal void Add(string signal, GameObject carrier = null)
        {
            if (string.IsNullOrEmpty(signal) || Signals.Contains(signal)) return;
            Signals.Add(signal);
            if (Object == null && carrier != null) Object = carrier;
        }
    }

    /// <summary>
    /// One kind of setup to look for (GoGoLoco, face tracking): how its parameters are named, how many make it more than a
    /// coincidence, and which files are its package's.
    /// </summary>
    internal sealed class SetupFamily
    {
        /// <summary>Its name at the start of a sentence ("GoGoLoco", "Face tracking") and inside one ("GoGoLoco", "face tracking").</summary>
        public string Name, Word;
        /// <summary>How its parameters are called in a count: "Go/ parameters", "face tracking parameters".</summary>
        public string ParameterWord;
        /// <summary>Whether an animator or expression parameter is one of its own.</summary>
        public Func<string, bool> IsParameter;
        /// <summary>Whether the parameter names found (its own only) are enough to say it is there.</summary>
        public Func<IReadOnlyCollection<string>, bool> Enough;
        /// <summary>Whether an asset path is one of its package's files.</summary>
        public Func<string, bool> IsPackageAsset = _ => false;
        /// <summary>How many of its controls a menu needs to count.</summary>
        public int MenuControls = 2;
    }

    /// <summary>
    /// Finds a feature's setup already on an avatar beside (or instead of) My Avatar's, from several independent signals: its
    /// prefabs and VRCFury / Modular Avatar components (by package file or by what they merge), its layers merged into the
    /// descriptor's playable layers, its parameters in the expression parameters, and its controls in the menu. Only what
    /// is saved in the project counts: controllers VRCFury or Modular Avatar generate in Play Mode are theirs, not a setup.
    /// <see cref="Key"/> is cheap: sections look again only when it moved.
    /// </summary>
    internal static class DuplicateSetups
    {
        // ---- The families -------------------------------------------------------------------------------------

        /// <summary>GoGoLoco: every parameter of its own starts with "Go/" (Go/Stationary, Go/Locomotion, Go/Height...).</summary>
        internal static readonly SetupFamily GoGoLoco = new SetupFamily
        {
            Name = "GoGoLoco", Word = "GoGoLoco", ParameterWord = "Go/ parameters",
            IsParameter = name => name != null && name.StartsWith("Go/", StringComparison.Ordinal),
            // GoGoLoco's controllers have 17 to 33 of them and its menu syncs 17; an avatar's own controller may read one or two.
            Enough = names => names.Count >= 3,
            IsPackageAsset = path => global::Orbiters.MyAvatar.Editor.Locomotion.GoGoLoco.IsGoGoLocoAsset(path),
        };

        // VRCFaceTracking's parameters: Unified Expressions ("v2/JawOpen", "FT/v2/EyeLidLeft"), OSCmooth's ("OSCm/..."), and
        // the first templates' (SRanipal names: "EyesY", "LeftEyeLidExpandedSqueeze", "JawOpenSuck", "SmileSadRight", with
        // binary parts "SmileSadRight1", "SmileSadRightNegative").
        // "FT/" alone is a creator's folder as much as face tracking's ("FT/Hat"): only Unified Expressions under it count
        // at once, an old name under it ("FT/JawOpen") counts as that old name.
        private static readonly Regex UnifiedParameter = new Regex(@"^(?:FT/)?v2/|^OSCm/", RegexOptions.CultureInvariant);
        private static readonly Regex FtFolder = new Regex(@"^FT/", RegexOptions.CultureInvariant);
        private static readonly Regex TrackingState = new Regex(@"^(?:EyeTrackingActive|LipTrackingActive|EyeDilationEnable|FacialExpressionsDisabled?)$", RegexOptions.CultureInvariant);
        private static readonly Regex LegacyParameter = new Regex(
            @"^(?:(?:Left|Right|Combined)?Eyes?(?:X|Y|Lid|LidExpanded|LidExpandedSqueeze|Widen|Squeeze|Dilation|PupilDiameter|Constrict)" +
            @"|Jaw(?:Open|X|Left|Right|Forward)\w*" +
            @"|Mouth(?:Upper|Lower|Ape|Pout|Smile|Sad|X|Raiser|Stretch|Tightener|Press|Closed|Funnel|Pucker)\w*" +
            @"|(?:SmileSad|SmileFrown|SmileFull)(?:Left|Right)?" +
            @"|Cheek(?:Puff|Suck|Squint)\w*" +
            @"|Tongue(?:Steps|LongStep\d|X|Y|Out|Roll|Up|Down|Left|Right|Twist)\w*" +
            @"|Brows?(?:Expression|Up|Down|Inner|Outer|Pinch|Lowerer)\w*" +
            @"|(?:Lip|Lips)(?:Suck|Funnel|Pucker)\w*" +
            @"|NoseSneer\w*)$", RegexOptions.CultureInvariant);
        // A binary-encoded parameter's parts: "SmileSadRight1", "…2", "…4", "…8", "…Negative".
        private static readonly Regex BinaryPart = new Regex(@"(?:1|2|4|8|16|32|Negative)$", RegexOptions.CultureInvariant);

        internal static bool IsFaceTrackingParameter(string name) =>
            !string.IsNullOrEmpty(name) && (UnifiedParameter.IsMatch(name) || TrackingState.IsMatch(Bare(name)) || LegacyParameter.IsMatch(Legacy(name)));

        private static string Bare(string name) => FtFolder.Replace(name, "");
        private static string Legacy(string name) => BinaryPart.Replace(Bare(name), "");

        /// <summary>
        /// Face tracking: one Unified Expressions, OSCmooth or tracking-state parameter is enough (no avatar has those for
        /// anything else); the old names are common words, so four different ones are needed.
        /// </summary>
        internal static readonly SetupFamily FaceTracking = new SetupFamily
        {
            Name = "Face tracking", Word = "face tracking", ParameterWord = "face tracking parameters",
            IsParameter = IsFaceTrackingParameter,
            Enough = names => names.Any(n => UnifiedParameter.IsMatch(n) || TrackingState.IsMatch(Bare(n))) ||
                              names.Where(n => LegacyParameter.IsMatch(Legacy(n))).Select(Legacy).Distinct().Count() >= 4,
            IsPackageAsset = path => !string.IsNullOrEmpty(path) &&
                (path.StartsWith(global::Orbiters.MyAvatar.Editor.FaceTracking.FaceTrackingDetection.PackageFolder + "/", StringComparison.Ordinal) ||
                 path.StartsWith(global::Orbiters.MyAvatar.Editor.FaceTracking.FaceTrackingNative.PawlygonPackageFolder + "/", StringComparison.Ordinal)),
        };

        // ---- Finding --------------------------------------------------------------------------------------------

        /// <summary>
        /// The <paramref name="family"/> setup on the avatar of <paramref name="root"/> outside <paramref name="ours"/> (the
        /// part My Avatar put on, or null), with every signal that gave it away. Objects tagged EditorOnly don't count: they
        /// are not uploaded.
        /// </summary>
        internal static ForeignSetup Find(Transform root, SetupFamily family, Transform ours = null)
        {
            var found = new ForeignSetup();
            if (root == null || family == null) return found;
            Components(root, family, ours, found);
            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            if (descriptor == null) return found;
            Controllers(descriptor, family, found);
            if (descriptor.customExpressions)
            {
                Parameters(descriptor.expressionParameters, family, found);
                Menu(descriptor.expressionsMenu, family, found);
            }
            return found;
        }

        // Prefabs of its package and VRCFury / Modular Avatar components merging its files, or merging controllers, parameters
        // or menus made of its parameters (a creator's own copy of a template), each named by the object carrying it.
        private static void Components(Transform root, SetupFamily family, Transform ours, ForeignSetup found)
        {
            var carriers = new List<GameObject>();
            foreach (var transform in root.GetComponentsInChildren<Transform>(true))
            {
                if (Skipped(transform, root, ours)) continue;
                if (PrefabUtility.GetNearestPrefabInstanceRoot(transform.gameObject) == transform.gameObject &&
                    family.IsPackageAsset(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(transform.gameObject)))
                    carriers.Add(transform.gameObject);
            }
            foreach (var component in PackageUse.Components(root, reference => Carries(reference, family), ours))
                if (!Skipped(component.transform, root, ours)) carriers.Add(Carrier(component.gameObject, root));
            foreach (var carrier in carriers.Distinct())
                if (!carriers.Any(other => other != carrier && carrier.transform.IsChildOf(other.transform)))
                    found.Add(family.Word + " on “" + carrier.name + "”", carrier);
        }

        private static bool Skipped(Transform transform, Transform root, Transform ours) =>
            (ours != null && transform.IsChildOf(ours)) || IsEditorOnly(transform, root);

        private static bool IsEditorOnly(Transform transform, Transform root)
        {
            for (var t = transform; t != null; t = t.parent)
            {
                if (t.CompareTag("EditorOnly")) return true;
                if (t == root) break;
            }
            return false;
        }

        // The prefab a component sits in, said by the object a creator dragged on (its outermost instance below the avatar).
        private static GameObject Carrier(GameObject gameObject, Transform root)
        {
            var outer = PrefabUtility.GetOutermostPrefabInstanceRoot(gameObject);
            return outer != null && outer.transform.IsChildOf(root) && outer.transform != root ? outer : gameObject;
        }

        private static bool Carries(Object reference, SetupFamily family)
        {
            if (reference == null || Generated(reference)) return false;
            if (family.IsPackageAsset(AssetDatabase.GetAssetPath(reference))) return true;
            switch (reference)
            {
                case AnimatorController controller: return family.Enough(Read(controller, family).Names);
                case VRCExpressionParameters parameters: return family.Enough(Names(parameters, family));
                case VRCExpressionsMenu menu: return MenuControls(menu, family) >= family.MenuControls;
                default: return false;
            }
        }

        // The descriptor's playable layers: its package's controllers put there directly, or its layers merged into the
        // avatar's own controllers ("GoGoLoco layers in the Base, Action and Sitting controllers").
        private static void Controllers(VRCAvatarDescriptor descriptor, SetupFamily family, ForeignSetup found)
        {
            var own = new List<string>(); var merged = new List<string>(); var parametersOnly = new List<string>();
            foreach (var layer in (descriptor.baseAnimationLayers ?? Array.Empty<VRCAvatarDescriptor.CustomAnimLayer>())
                     .Concat(descriptor.specialAnimationLayers ?? Array.Empty<VRCAvatarDescriptor.CustomAnimLayer>()))
            {
                if (layer.isDefault || !(layer.animatorController is AnimatorController controller) || Generated(controller)) continue;
                string type = layer.type.ToString();
                if (family.IsPackageAsset(AssetDatabase.GetAssetPath(controller))) { own.Add(type); continue; }
                var read = Read(controller, family);
                if (!family.Enough(read.Names)) continue;
                (read.Layers > 0 ? merged : parametersOnly).Add(type);
            }
            if (own.Count > 0) found.Add(family.Word + "’s own " + Join(own) + (own.Count == 1 ? " controller" : " controllers") + " in the playable layers", descriptor.gameObject);
            if (merged.Count > 0) found.Add(family.Word + " layers in the " + Join(merged) + (merged.Count == 1 ? " controller" : " controllers"));
            if (parametersOnly.Count > 0) found.Add(family.Word + " parameters in the " + Join(parametersOnly) + (parametersOnly.Count == 1 ? " controller" : " controllers"));
        }

        private static void Parameters(VRCExpressionParameters parameters, SetupFamily family, ForeignSetup found)
        {
            if (parameters == null || Generated(parameters)) return;
            var names = Names(parameters, family);
            if (family.Enough(names)) found.Add(names.Count + " " + family.ParameterWord + " in “" + parameters.name + "”");
        }

        private static void Menu(VRCExpressionsMenu menu, SetupFamily family, ForeignSetup found)
        {
            if (menu == null || Generated(menu)) return;
            int controls = MenuControls(menu, family);
            if (controls >= family.MenuControls) found.Add(controls + " " + family.Word + " controls in the menu “" + menu.name + "”");
        }

        private static string Join(IList<string> items) =>
            items.Count == 1 ? items[0] : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[items.Count - 1];

        // ---- Reading assets -------------------------------------------------------------------------------------

        /// <summary>
        /// Whether VRCFury or Modular Avatar made <paramref name="asset"/> while building the avatar (Play Mode, Build &amp;
        /// Test): not saved in the project, or saved in their temporary folders.
        /// </summary>
        internal static bool Generated(Object asset)
        {
            if (asset == null || !EditorUtility.IsPersistent(asset)) return true;
            string path = AssetDatabase.GetAssetPath(asset);
            return string.IsNullOrEmpty(path) || path.StartsWith("Packages/com.vrcfury.temp/", StringComparison.Ordinal) ||
                   path.StartsWith("Assets/_VRCFury/", StringComparison.Ordinal) || path.IndexOf("ZZZ_GeneratedAssets", StringComparison.Ordinal) >= 0 ||
                   path.IndexOf("/__Generated", StringComparison.Ordinal) >= 0;
        }

        private sealed class ControllerRead
        {
            public List<string> Names = new List<string>();
            /// <summary>How many of the controller's layers read the family's parameters.</summary>
            public int Layers;
        }

        // What a controller has of each family, read again only once it changed (its dirty count).
        private static readonly Dictionary<(int id, string family), (int dirty, ControllerRead read)> Reads = new Dictionary<(int, string), (int, ControllerRead)>();

        [InitializeOnLoadMethod]
        private static void ForgetOnProjectChange() => EditorApplication.projectChanged += Reads.Clear;

        private static ControllerRead Read(AnimatorController controller, SetupFamily family)
        {
            var key = (controller.GetInstanceID(), family.Name);
            int dirty = EditorUtility.GetDirtyCount(controller);
            if (Reads.TryGetValue(key, out var known) && known.dirty == dirty) return known.read;
            var read = new ControllerRead();
            read.Names = (controller.parameters ?? Array.Empty<AnimatorControllerParameter>()).Select(p => p.name).Where(family.IsParameter).Distinct().ToList();
            if (read.Names.Count > 0)
                foreach (var layer in controller.layers ?? Array.Empty<AnimatorControllerLayer>())
                    if (layer.stateMachine != null && ReadsParameter(layer.stateMachine, family.IsParameter, new HashSet<Object>())) read.Layers++;
            Reads[key] = (dirty, read);
            return read;
        }

        // Whether a state machine's transitions or blend trees read one of the parameters.
        private static bool ReadsParameter(AnimatorStateMachine machine, Func<string, bool> isParameter, HashSet<Object> seen)
        {
            if (machine == null || !seen.Add(machine)) return false;
            bool Conditions(IEnumerable<AnimatorTransitionBase> transitions) =>
                transitions != null && transitions.Any(t => t != null && t.conditions.Any(c => isParameter(c.parameter)));
            if (Conditions(machine.anyStateTransitions) || Conditions(machine.entryTransitions)) return true;
            foreach (var child in machine.states)
            {
                var state = child.state;
                if (state == null) continue;
                if (Conditions(state.transitions) || Motion(state.motion, isParameter, seen)) return true;
                if ((state.speedParameterActive && isParameter(state.speedParameter)) || (state.timeParameterActive && isParameter(state.timeParameter))) return true;
            }
            foreach (var child in machine.stateMachines)
                if (ReadsParameter(child.stateMachine, isParameter, seen) || Conditions(machine.GetStateMachineTransitions(child.stateMachine))) return true;
            return false;
        }

        private static bool Motion(Motion motion, Func<string, bool> isParameter, HashSet<Object> seen)
        {
            if (!(motion is BlendTree tree) || !seen.Add(tree)) return false;
            if (isParameter(tree.blendParameter) || (tree.blendType != BlendTreeType.Simple1D && tree.blendType != BlendTreeType.Direct && isParameter(tree.blendParameterY))) return true;
            return tree.children.Any(c => (tree.blendType == BlendTreeType.Direct && isParameter(c.directBlendParameter)) || Motion(c.motion, isParameter, seen));
        }

        private static List<string> Names(VRCExpressionParameters parameters, SetupFamily family) =>
            (parameters != null && parameters.parameters != null ? parameters.parameters : Array.Empty<VRCExpressionParameters.Parameter>())
            .Where(p => p != null && family.IsParameter(p.name)).Select(p => p.name).Distinct().ToList();

        /// <summary>How many controls of <paramref name="menu"/> and its submenus drive one of the family's parameters.</summary>
        internal static int MenuControls(VRCExpressionsMenu menu, SetupFamily family) => MenuControls(menu, family, new HashSet<VRCExpressionsMenu>());

        private static int MenuControls(VRCExpressionsMenu menu, SetupFamily family, HashSet<VRCExpressionsMenu> seen)
        {
            if (menu == null || menu.controls == null || !seen.Add(menu) || seen.Count > 64) return 0;
            int count = 0;
            foreach (var control in menu.controls)
            {
                if (control == null) continue;
                if (family.IsParameter(control.parameter?.name) || (control.subParameters ?? Array.Empty<VRCExpressionsMenu.Control.Parameter>()).Any(p => p != null && family.IsParameter(p.name))) count++;
                if (control.type == VRCExpressionsMenu.Control.ControlType.SubMenu) count += MenuControls(control.subMenu, family, seen);
            }
            return count;
        }

        // ---- What the frames say ----------------------------------------------------------------------------------

        /// <summary>
        /// The warning on a feature's frame: before it is added ("seems to be already set up… may leave both broken"), or once
        /// My Avatar's is on beside the other (<paramref name="installed"/>).
        /// </summary>
        internal static string Warning(SetupFamily family, ForeignSetup foreign, bool installed) => installed
            ? "This avatar also has " + family.Word + " set up another way: " + foreign.Summary + ". With both, " + family.Word +
              " may not work at all: keep only one. Remove takes off the one My Avatar added."
            : family.Name + " seems to be already set up on this avatar: " + foreign.Summary + ". Adding it again from My Avatar may leave both broken.";

        // ---- When to look again -------------------------------------------------------------------------------

        /// <summary>
        /// A number that moves when what <see cref="Find"/> reads from the avatar's descriptor may have changed: the
        /// descriptor, its playable layers' controllers, its parameters and menu (each with its dirty count). Hierarchy
        /// changes are told by <see cref="AvatarChanges"/> already.
        /// </summary>
        internal static long Key(Transform root)
        {
            var descriptor = root != null ? root.GetComponent<VRCAvatarDescriptor>() : null;
            if (descriptor == null) return 0;
            long key = 17;
            void Add(Object o) { key = key * 31 + (o != null ? o.GetInstanceID() : 0); key = key * 31 + (o != null ? EditorUtility.GetDirtyCount(o) : 0); }
            Add(descriptor);
            foreach (var layer in (descriptor.baseAnimationLayers ?? Array.Empty<VRCAvatarDescriptor.CustomAnimLayer>())
                     .Concat(descriptor.specialAnimationLayers ?? Array.Empty<VRCAvatarDescriptor.CustomAnimLayer>()))
                Add(layer.isDefault ? null : layer.animatorController);
            Add(descriptor.customExpressions ? descriptor.expressionParameters : null);
            // The menu with its submenus: a control changed in a submenu changes what the menu counts.
            var menus = new HashSet<VRCExpressionsMenu>();
            void AddMenu(VRCExpressionsMenu menu)
            {
                if (menu == null || !menus.Add(menu)) return;
                Add(menu);
                foreach (var control in menu.controls ?? new List<VRCExpressionsMenu.Control>())
                    if (control != null && control.type == VRCExpressionsMenu.Control.ControlType.SubMenu) AddMenu(control.subMenu);
            }
            if (descriptor.customExpressions) AddMenu(descriptor.expressionsMenu);
            else Add(null);
            return key;
        }
    }
}
