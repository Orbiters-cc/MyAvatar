using System;
using System.Collections.Generic;
using System.Linq;
using Orbiters.Toolkit.Editor.VRChat;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
#if MYAVATAR_VPM
using System.Threading.Tasks;
using Orbiters.Toolkit.Editor.Vpm;
#endif

namespace Orbiters.MyAvatar.Editor.FaceTracking
{
    internal enum NativeMeshMode { Auto = 0, Manual = 1 }
    internal enum NativeLipSyncMode { FaceTrackingVisemes = 0, KeepExisting = 1 }
    internal enum NativeEyelidMode { FaceTracking = 0, KeepExisting = 1 }
    internal enum NativeGazeMode { Auto = 0, Both = 1, FaceTracking = 2, BoneRotation = 3, KeepExisting = 4 }
    internal enum NativeEyeRotationRange { KeepExisting = 0, HumanoidRig = 1 }
    internal enum NativeTongueMode { Auto = 0, TongueOut = 1, Steps = 2 }
    internal enum NativeTongueMorphMode { Auto = 0, Off = 1 }
    internal enum NativeVisemeDampenMode { None = 0, DampenTracking = 1, DampenVisemes = 2 }
    internal enum NativeVisemesLevel { Full = 0, Medium = 1, Low = 2, Off = 3 }
    internal enum NativeFixCombine { Average = 0, Minimum = 1, Multiply = 2, Maximum = 3 }

    /// <summary>Snapshot of the Pawlygon VRC Facetracking component settings on an avatar.</summary>
    internal sealed class NativeFaceTrackingSettings
    {
        public NativeMeshMode MeshMode = NativeMeshMode.Auto;
        public List<SkinnedMeshRenderer> Meshes = new List<SkinnedMeshRenderer>();
        public bool UseAllTrackingKeys = true;
        public List<(string key, string blendshape)> KeyOverrides = new List<(string, string)>();
        public List<(string key, float multiplier)> KeyMultipliers = new List<(string, float)>();
        public NativeTongueMode TongueMode = NativeTongueMode.Auto;
        public NativeTongueMorphMode TongueMorphs = NativeTongueMorphMode.Auto;
        public NativeLipSyncMode LipSync = NativeLipSyncMode.FaceTrackingVisemes;
        public NativeEyelidMode Eyelids = NativeEyelidMode.FaceTracking;
        public NativeGazeMode EyeGaze = NativeGazeMode.Auto;
        public NativeEyeRotationRange EyeRotationRange = NativeEyeRotationRange.KeepExisting;
        public NativeVisemeDampenMode VisemeDampenMode = NativeVisemeDampenMode.DampenVisemes;
        public float VisemeDampenAmount = .5f;
        public bool VisemesMenu;
        public NativeVisemesLevel VisemesDefault = NativeVisemesLevel.Full;
        public string MenuName = "Face Tracking";

        // Emulation
        public bool HasEmulation;
        public bool TongueOpensJaw = true;
        public float TongueOpensJawAmount = .25f;
        public bool BrowsUpWithWideEyes = true;
        public float BrowsUpWithWideEyesAmount = .33f;
        public bool BrowsDownWithSquint = true;
        public float BrowsDownWithSquintAmount = .67f;
        public bool AngryBrows;
        public float AngryBrowsAmount = 1f;
        public bool SadBrows;
        public float SadBrowsAmount = 1f;
        public bool LimitFunnelByChinRaise = true;
        public bool LimitRaisersByMouthClosed = true;
        public bool LimitTongueByFunnel = true;
        public bool LimitLipsByFunnel;
        public bool LimitJawByMouthSideways;
        public bool LimitFrownByMouthSideways;
        public bool LimitLipSuckByMouthClosed;

        // Guards (Pawlygon's baked guard drivers & optional Disable Gestures menu toggle)
        public bool HasGuards;
        public bool GuardGestures;
        public bool DisableWithFaceTracking = true;
        public bool GesturesDisabledByDefault = true;
        public bool GuardBlinking = true;

        // Blendshape fixes
        public bool HasFixes;
        public bool FixesAutoDetect = true;
        public NativeFixCombine FixesCombine = NativeFixCombine.Average;

        // Pupil emulation
        public bool HasPupilEmulationComponent;
        public bool PupilMoodReactions = true;
        public bool PupilTrackingToggle = true;
        public bool PupilEmulationToggle = true;

        // Forwarded legacy OSC parameters
        public bool HasParameters;
        public bool ForwardLegacyParameters = true;
    }

    /// <summary>VRChat native face tracking performance rank estimate (SDK 3.10.6 thresholds).</summary>
    internal struct NativePerformanceEstimate
    {
        public int Operations;
        public int ForwardedParameters;
        public int ExpressionInstructions;
        public int MappedKeys;
        public int Behaviors;
        public string Rank;
        public bool OverMobileLimit;
    }

    /// <summary>
    /// Package status, VRChat SDK 3.10.6 version checks, VPM upgrade planning, and reflection/SerializedObject access
    /// to Pawlygon's VRC Facetracking components (<c>net.pawlygon.vrc-facetracking</c>). Compiles cleanly on every
    /// supported VRChat SDK (3.7.x through 3.10.6+) and works whether or not Pawlygon is installed yet.
    /// </summary>
    internal static class FaceTrackingNative
    {
        internal const string PawlygonPackageId = "net.pawlygon.vrc-facetracking";
        internal const string PawlygonPackageFolder = "Packages/" + PawlygonPackageId;
        internal const string PawlygonPrefabPath = PawlygonPackageFolder + "/Prefabs/!Pawlygon - Face Tracking.prefab";
        internal const string PawlygonRepository = "https://github.com/PawlygonStudio/VRC-Facetracking";
        internal const string PawlygonVpmUrl = "https://vcc.pawlygon.net/index.json";
        internal const string VrchatDocsUrl = Orbiters.Toolkit.Editor.AvatarFaceTracking.VrchatGuideUrl;
        internal const string RequiredSdkVersion = "3.10.6";
        internal const string RequiredSdkRange = ">=3.10.6 <4.0.0";
        /// <summary>
        /// The Pawlygon versions My Avatar was tested with: its prefab, components, parameters and menu are read and written
        /// here. The same range is in package.json (a test compares them). A later version is let in once it was tested.
        /// </summary>
        internal const string PawlygonVersionRange = ">=2.3.0 <2.5.0";
        internal const string PawlygonVersions = "2.3 or 2.4";
        private static readonly Version PawlygonFrom = new Version(2, 3, 0), PawlygonBefore = new Version(2, 5, 0);
        internal const string VrcSdkAvatarsId = "com.vrchat.avatars";
        internal const int MaxMeshes = 16;

        internal const string TypeFaceTracking = "Pawlygon.FaceTracking.PawlygonFaceTracking";
        internal const string TypeEmulation = "Pawlygon.FaceTracking.PawlygonFTEmulation";
        internal const string TypeGuards = "Pawlygon.FaceTracking.PawlygonFTGuards";
        internal const string TypeFixes = "Pawlygon.FaceTracking.PawlygonFTBlendshapeFixes";
        internal const string TypePupilEmulation = "Pawlygon.FaceTracking.PawlygonFTPupilEmulation";
        internal const string TypeParameters = "Pawlygon.FaceTracking.PawlygonFTParameters";

        internal const string BaseSetName = "Pawlygon Base";

#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
        internal static bool SdkSupported => true;
#else
        internal static bool SdkSupported => false;
#endif

        /// <summary>Installed VRChat Avatars SDK version, or null.</summary>
        internal static string InstalledSdkVersion =>
            UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/" + VrcSdkAvatarsId)?.version;

        /// <summary>Installed Pawlygon VRC Facetracking version, or null.</summary>
        internal static string PawlygonVersion => InstalledPawlygonVersion();

        /// <summary>Replaced in tests.</summary>
        internal static Func<string> InstalledPawlygonVersion = () => UnityEditor.PackageManager.PackageInfo.FindForAssetPath(PawlygonPackageFolder)?.version;

        /// <summary>Whether My Avatar works with this Pawlygon version (<see cref="PawlygonVersionRange"/>).</summary>
        internal static bool Supports(string pawlygonVersion) =>
            Version.TryParse((pawlygonVersion ?? "").Split('-', '+')[0], out var version) && version >= PawlygonFrom && version < PawlygonBefore;

        /// <summary>
        /// Whether the problem of this project's packages is one <see cref="PlanUpgradeAsync"/> repairs: an SDK too old, or
        /// Pawlygon missing or in a version My Avatar does not work with.
        /// </summary>
        internal static bool PackagesNeedChange => !SdkSupported || !PawlygonInstalled || !Supports(PawlygonVersion);

        /// <summary>Whether Pawlygon's package and its ready-to-use prefab are imported in this project.</summary>
        internal static bool PawlygonInstalled =>
            AssetDatabase.IsValidFolder(PawlygonPackageFolder) && AssetDatabase.LoadAssetAtPath<GameObject>(PawlygonPrefabPath) != null;

        internal static string TemplateProblem()
        {
            string version = PawlygonVersion;
            if (!Supports(version))
                return $"Native face tracking needs Pawlygon VRC Facetracking {PawlygonVersions}; this project has {(string.IsNullOrEmpty(version) ? "none" : version)}.";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PawlygonPrefabPath);
            return prefab != null && FindComponent(prefab, TypeFaceTracking) != null ? null :
                "The Pawlygon face tracking prefab or script is missing. Restore the package in Creator Companion.";
        }

        /// <summary>Whether Modular Avatar is installed in this project.</summary>
        internal static bool HasModularAvatar =>
            FindType("nadena.dev.modular_avatar.core.ModularAvatarMergeAnimator") != null;

        /// <summary>Whether VRCFury or Modular Avatar is installed (only needed for optional in-game menus or Pupil Emulation).</summary>
        internal static bool HasMerger => VrcFury.Installed || HasModularAvatar;

        /// <summary>Packages missing for 0-bit native face tracking (VRCFury is not required unless optional menus are enabled).</summary>
        internal static List<string> Missing()
        {
            var missing = new List<string>();
            if (!PawlygonInstalled || !Supports(PawlygonVersion)) missing.Add(PawlygonPackageId);
            return missing;
        }

        /// <summary>Why native face tracking cannot run on the current VRChat SDK, or null when SDK 3.10.6+ is installed.</summary>
        internal static string SdkRequirementMessage()
        {
            if (SdkSupported) return null;
            string current = InstalledSdkVersion;
            return string.IsNullOrEmpty(current)
                ? $"VRChat native face tracking needs VRChat SDK - Avatars {RequiredSdkVersion} or newer."
                : $"VRChat native face tracking needs VRChat SDK - Avatars {RequiredSdkVersion} or newer (this project has {current}).";
        }

#if MYAVATAR_VPM
        /// <summary>
        /// Builds a user-approved VPM plan that upgrades <c>com.vrchat.avatars</c> to 3.10.6+ (when needed) and installs
        /// <c>net.pawlygon.vrc-facetracking</c>, so users on older SDKs have a one-click update path.
        /// </summary>
        internal static async Task<VpmDependencyPlan> PlanUpgradeAsync()
        {
            var requirements = new List<VpmDependencyPlan.Requirement>
            {
                new VpmDependencyPlan.Requirement(PawlygonPackageId, PawlygonVersionRange, "My Avatar"),
            };
            if (!SdkSupported)
                requirements.Insert(0, new VpmDependencyPlan.Requirement(VrcSdkAvatarsId, RequiredSdkRange, "Native face tracking"));

            var known = new List<VpmCandidate>();
            try
            {
                var listing = await VpmListingReader.ReadAsync(PawlygonVpmUrl);
                if (listing != null) known.AddRange(listing);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[My Avatar] Could not read Pawlygon VPM repository: " + ex.Message);
            }
            return await VpmApprovalPlanner.PlanAsync(requirements, known);
        }
#endif

        // ---- Component lookup (no hard asmdef reference to Pawlygon) ----

        internal static Type FindType(string fullName)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = asm.GetType(fullName, throwOnError: false);
                if (t != null) return t;
            }
            return null;
        }

        internal static MonoBehaviour FindComponent(GameObject holder, string fullTypeName)
        {
            if (holder == null) return null;
            foreach (var c in holder.GetComponentsInChildren<MonoBehaviour>(true))
                if (c != null && c.GetType().FullName == fullTypeName) return c;
            return null;
        }

        internal static bool IsPawlygonComponent(Component c) =>
            c != null && (c.GetType().Namespace == "Pawlygon.FaceTracking" || (c.GetType().FullName?.StartsWith("Pawlygon.FaceTracking.", StringComparison.Ordinal) ?? false));

        /// <summary>Finds an external Pawlygon native FT component on <paramref name="root"/> (skipping <paramref name="skip"/>).</summary>
        internal static MonoBehaviour FindExternalPawlygon(Transform root, Transform skip = null)
        {
            if (root == null) return null;
            foreach (var c in AvatarScope.Components<MonoBehaviour>(root))
            {
                if (c == null || (skip != null && c.transform.IsChildOf(skip))) continue;
                if (AvatarScope.LeftOut(c.transform, root)) continue;
                if (c.GetType().FullName == TypeFaceTracking) return c;
            }
            return null;
        }

        /// <summary>Whether the avatar descriptor itself has native face tracking configured directly (without Pawlygon).</summary>
        internal static bool HasDescriptorNativeSetup(VRCAvatarDescriptor descriptor)
        {
#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
            return descriptor != null && descriptor.enableFaceTracking;
#else
            return false;
#endif
        }

        // ---- Reading & writing Pawlygon component fields via SerializedObject ----

        internal static NativeFaceTrackingSettings ReadSettings(GameObject holder)
        {
            var s = new NativeFaceTrackingSettings();
            if (holder == null) return s;

            var main = FindComponent(holder, TypeFaceTracking);
            if (main != null)
            {
                using (var so = new SerializedObject(main))
                {
                    s.MeshMode = (NativeMeshMode)GetInt(so, "meshMode", 0);
                    var meshesProp = so.FindProperty("meshes");
                    if (meshesProp != null && meshesProp.isArray)
                        for (int i = 0; i < meshesProp.arraySize; i++)
                            if (meshesProp.GetArrayElementAtIndex(i).objectReferenceValue is SkinnedMeshRenderer smr) s.Meshes.Add(smr);
                    s.UseAllTrackingKeys = GetBool(so, "useAllTrackingKeys", true);
                    var ovProp = so.FindProperty("keyOverrides");
                    if (ovProp != null && ovProp.isArray)
                    {
                        for (int i = 0; i < ovProp.arraySize; i++)
                        {
                            var el = ovProp.GetArrayElementAtIndex(i);
                            string k = el.FindPropertyRelative("key")?.stringValue;
                            string b = el.FindPropertyRelative("blendshape")?.stringValue ?? "";
                            if (!string.IsNullOrEmpty(k)) s.KeyOverrides.Add((k, b));
                        }
                    }
                    var multProp = so.FindProperty("keyMultipliers");
                    if (multProp != null && multProp.isArray)
                    {
                        for (int i = 0; i < multProp.arraySize; i++)
                        {
                            var el = multProp.GetArrayElementAtIndex(i);
                            string k = el.FindPropertyRelative("key")?.stringValue;
                            float m = el.FindPropertyRelative("multiplier")?.floatValue ?? 1f;
                            if (!string.IsNullOrEmpty(k)) s.KeyMultipliers.Add((k, m));
                        }
                    }
                    s.TongueMode = (NativeTongueMode)GetInt(so, "tongueMode", 0);
                    s.TongueMorphs = (NativeTongueMorphMode)GetInt(so, "tongueMorphs", 0);
                    s.LipSync = (NativeLipSyncMode)GetInt(so, "lipSync", 0);
                    s.Eyelids = (NativeEyelidMode)GetInt(so, "eyelids", 0);
                    s.EyeGaze = (NativeGazeMode)GetInt(so, "eyeGaze", 0);
                    s.EyeRotationRange = (NativeEyeRotationRange)GetInt(so, "eyeRotationRange", 0);
                    s.VisemeDampenMode = (NativeVisemeDampenMode)GetInt(so, "visemeDampenMode", 0);
                    s.VisemeDampenAmount = GetFloat(so, "visemeDampenAmount", .5f);
                    s.VisemesMenu = GetBool(so, "visemesMenu", false);
                    s.VisemesDefault = (NativeVisemesLevel)GetInt(so, "visemesDefault", 0);
                    s.MenuName = GetString(so, "menuName", "Face Tracking");
                }
            }

            var emu = FindComponent(holder, TypeEmulation);
            if (emu != null)
            {
                s.HasEmulation = true;
                using (var so = new SerializedObject(emu))
                {
                    s.TongueOpensJaw = GetBool(so, "tongueOpensJaw", true);
                    s.TongueOpensJawAmount = GetFloat(so, "tongueOpensJawAmount", .25f);
                    s.BrowsUpWithWideEyes = GetBool(so, "browsUpWithWideEyes", true);
                    s.BrowsUpWithWideEyesAmount = GetFloat(so, "browsUpWithWideEyesAmount", .33f);
                    s.BrowsDownWithSquint = GetBool(so, "browsDownWithSquint", true);
                    s.BrowsDownWithSquintAmount = GetFloat(so, "browsDownWithSquintAmount", .67f);
                    s.AngryBrows = GetBool(so, "angryBrows", false);
                    s.AngryBrowsAmount = GetFloat(so, "angryBrowsAmount", 1f);
                    s.SadBrows = GetBool(so, "sadBrows", false);
                    s.SadBrowsAmount = GetFloat(so, "sadBrowsAmount", 1f);
                    s.LimitFunnelByChinRaise = GetBool(so, "limitFunnelByChinRaise", true);
                    s.LimitRaisersByMouthClosed = GetBool(so, "limitRaisersByMouthClosed", true);
                    s.LimitTongueByFunnel = GetBool(so, "limitTongueByFunnel", true);
                    s.LimitLipsByFunnel = GetBool(so, "limitLipsByFunnel", false);
                    s.LimitJawByMouthSideways = GetBool(so, "limitJawByMouthSideways", false);
                    s.LimitFrownByMouthSideways = GetBool(so, "limitFrownByMouthSideways", false);
                    s.LimitLipSuckByMouthClosed = GetBool(so, "limitLipSuckByMouthClosed", false);
                }
            }

            var guards = FindComponent(holder, TypeGuards);
            if (guards != null)
            {
                s.HasGuards = true;
                using (var so = new SerializedObject(guards))
                {
                    s.GuardGestures = GetBool(so, "guardGestures", false);
                    s.DisableWithFaceTracking = GetBool(so, "disableWithFaceTracking", true);
                    s.GesturesDisabledByDefault = GetBool(so, "gesturesDisabledByDefault", true);
                    s.GuardBlinking = GetBool(so, "guardBlinking", true);
                }
            }

            var fixes = FindComponent(holder, TypeFixes);
            if (fixes != null)
            {
                s.HasFixes = true;
                using (var so = new SerializedObject(fixes))
                {
                    s.FixesAutoDetect = GetBool(so, "autoDetect", true);
                    s.FixesCombine = (NativeFixCombine)GetInt(so, "combine", 0);
                }
            }

            var pupil = FindComponent(holder, TypePupilEmulation);
            if (pupil != null)
            {
                s.HasPupilEmulationComponent = true;
                using (var so = new SerializedObject(pupil))
                {
                    s.PupilMoodReactions = GetBool(so, "moodReactions", true);
                    s.PupilTrackingToggle = GetBool(so, "pupilTrackingToggle", true);
                    s.PupilEmulationToggle = GetBool(so, "pupilEmulationToggle", true);
                }
            }

            var prms = FindComponent(holder, TypeParameters);
            if (prms != null)
            {
                s.HasParameters = true;
                using (var so = new SerializedObject(prms))
                {
                    s.ForwardLegacyParameters = GetBool(so, "autoDetect", true);
                }
            }
            return s;
        }

        internal static bool EditComponent(GameObject holder, string fullTypeName, string undoName, Action<SerializedObject> edit, bool undo = true)
        {
            var component = FindComponent(holder, fullTypeName);
            if (component == null) return false;
            if (undo) Undo.RecordObject(component, undoName);
            using (var so = new SerializedObject(component))
            {
                edit(so);
                if (undo) so.ApplyModifiedProperties();
                else so.ApplyModifiedPropertiesWithoutUndo();
            }
            EditorUtility.SetDirty(component);
            if (undo) PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            return true;
        }

        /// <summary>
        /// Configures a freshly instantiated Pawlygon prefab for zero-bit native face tracking with smart defaults:
        /// voice-over-tracking viseme dampening on by default (0 bits), optional menus off (0 bits), and non-standard
        /// avatar blendshapes (like Rexouium 1.6's <c>LipTrack_*</c>) pre-mapped so Pawlygon works immediately.
        /// </summary>
        internal static void ApplyDefaults(GameObject instance, SkinnedMeshRenderer face, Transform root, bool undo)
        {
            if (instance == null) return;
            var faceShapes = face != null && face.sharedMesh != null
                ? FaceTrackingNativeKeys.BlendshapesOf(new[] { face })
                : Array.Empty<string>();
            bool sdkFindsFace = FaceTrackingNativeKeys.HasSdkAutoMatch(faceShapes);
            var overrides = FaceTrackingNativeKeys.NonAutoFillOverrides(faceShapes, useAllKeys: true);

            EditComponent(instance, TypeFaceTracking, "Configure native face tracking", so =>
            {
                SetBool(so, "useAllTrackingKeys", true);
                SetInt(so, "lipSync", (int)NativeLipSyncMode.FaceTrackingVisemes);
                SetInt(so, "eyelids", (int)NativeEyelidMode.FaceTracking);
                SetInt(so, "eyeGaze", (int)NativeGazeMode.Auto);
                SetInt(so, "visemeDampenMode", (int)NativeVisemeDampenMode.DampenVisemes);
                SetFloat(so, "visemeDampenAmount", .5f);
                // Keep synced parameter cost at 0 bits by default; users can opt into the Visemes menu in Advanced.
                SetBool(so, "visemesMenu", false);

                if (!sdkFindsFace && face != null)
                {
                    SetInt(so, "meshMode", (int)NativeMeshMode.Manual);
                    SetMeshes(so, new[] { face });
                }
                Wrote(instance, overrides.Count > 0 ? MergeOverrides(so, overrides) : new List<(string, string)>(), undo);
            }, undo);

            // My Avatar's non-destructive build guard handles unguarded FX gestures & blinks at 0 synced bits;
            // disable Pawlygon's baked-guard menu toggle by default so no extra synced bits are added unexpectedly.
            EditComponent(instance, TypeGuards, "Configure native face tracking", so =>
            {
                SetBool(so, "guardGestures", false);
            }, undo);
        }

        /// <summary>
        /// Keeps <c>keyOverrides</c> what a fresh setup on this face gives: the mappings My Avatar wrote
        /// (<see cref="MyAvatarFaceTracking.mapped"/>) are worked out again for the face, any mapping to a shape it no longer
        /// has goes, and the person's own mappings to shapes it has stay.
        /// </summary>
        internal static void SyncNonAutoFillOverrides(GameObject instance, Transform root, SkinnedMeshRenderer fallbackFace, bool undo)
        {
            if (instance == null) return;
            var settings = ReadSettings(instance);
            var meshes = ResolvedMeshes(instance, root, fallbackFace);
            if (meshes.Count == 0 && settings.MeshMode == NativeMeshMode.Auto && fallbackFace != null) meshes.Add(fallbackFace);
            if (meshes.Count == 0) return;

            var allShapes = FaceTrackingNativeKeys.BlendshapesOf(meshes);
            var overrides = FaceTrackingNativeKeys.NonAutoFillOverrides(allShapes, settings.UseAllTrackingKeys);
            bool needsManual = settings.MeshMode == NativeMeshMode.Auto && !FaceTrackingNativeKeys.HasSdkAutoMatch(allShapes);

            var onFace = new HashSet<string>(allShapes, StringComparer.Ordinal);
            var marker = instance.GetComponent<MyAvatarFaceTracking>();
            var written = new HashSet<(string, string)>(marker != null && marker.mapped != null ? marker.mapped.Select(m => (m.key, m.blendshape)) : Enumerable.Empty<(string, string)>());
            EditComponent(instance, TypeFaceTracking, "Sync face tracking mappings", so =>
            {
                // What My Avatar wrote is worked out again below; a mapping to a shape the face no longer has (made for the
                // body before a version swap) maps nothing and goes, whoever set it.
                var mapped = so.FindProperty("keyOverrides");
                if (mapped != null && mapped.isArray)
                    for (int i = mapped.arraySize - 1; i >= 0; i--)
                    {
                        var element = mapped.GetArrayElementAtIndex(i);
                        string key = element.FindPropertyRelative("key")?.stringValue, shape = element.FindPropertyRelative("blendshape")?.stringValue;
                        if (written.Contains((key, shape)) || !string.IsNullOrEmpty(shape) && !onFace.Contains(shape)) mapped.DeleteArrayElementAtIndex(i);
                    }
                if (needsManual)
                {
                    SetInt(so, "meshMode", (int)NativeMeshMode.Manual);
                    SetMeshes(so, meshes);
                }
                Wrote(instance, overrides.Count > 0 ? MergeOverrides(so, overrides) : new List<(string, string)>(), undo);
            }, undo);
        }

        // Keeps what My Avatar wrote into keyOverrides on its marker.
        private static void Wrote(GameObject instance, List<(string key, string blendshape)> added, bool undo)
        {
            var marker = instance != null ? instance.GetComponent<MyAvatarFaceTracking>() : null;
            if (marker == null) return;
            var now = added.Select(a => new FaceTrackingMapping { key = a.key, blendshape = a.blendshape }).ToList();
            if (marker.mapped != null && marker.mapped.SequenceEqual(now)) return;
            if (undo) Undo.RecordObject(marker, "Sync face tracking mappings");
            marker.mapped = now;
            EditorUtility.SetDirty(marker);
            if (undo) PrefabUtility.RecordPrefabInstancePropertyModifications(marker);
        }

        // A version swap (MCB installing a version, or going back) changes the face's shapes: the native mappings follow at once,
        // so the card and the live test show the new face's mapping. Uploads sync again on their copy (Prepare).
        [InitializeOnLoadMethod]
        private static void FollowTheBody() => Orbiters.Toolkit.Editor.Refit.CustomBases.Changed += Resync;

        private static void Resync(Transform root)
        {
            if (root == null || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var marker = AvatarScope.Components<MyAvatarFaceTracking>(root)
                .FirstOrDefault(m => m != null && m.mode == FaceTrackingMode.Native && !AvatarScope.LeftOut(m.transform, root));
            var face = marker != null ? FaceTrackingSetup.CurrentFace(marker, root) : null;
            if (face != null) SyncNonAutoFillOverrides(marker.gameObject, root, face, undo: true);
        }

        internal static void SetMeshes(SerializedObject so, IEnumerable<SkinnedMeshRenderer> meshes)
        {
            var prop = so.FindProperty("meshes");
            if (prop == null || !prop.isArray) return;
            var list = meshes.Where(m => m != null).Distinct().Take(MaxMeshes).ToList();
            prop.arraySize = list.Count;
            for (int i = 0; i < list.Count; i++)
                prop.GetArrayElementAtIndex(i).objectReferenceValue = list[i];
        }

        /// <summary>Adds the mappings for keys <c>keyOverrides</c> doesn't map yet; returns those added.</summary>
        internal static List<(string key, string blendshape)> MergeOverrides(SerializedObject so, IEnumerable<(string key, string blendshape)> additions)
        {
            var added = new List<(string key, string blendshape)>();
            var prop = so.FindProperty("keyOverrides");
            if (prop == null || !prop.isArray) return added;
            var existing = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < prop.arraySize; i++)
            {
                string k = prop.GetArrayElementAtIndex(i).FindPropertyRelative("key")?.stringValue;
                if (!string.IsNullOrEmpty(k)) existing.Add(k);
            }
            foreach (var (key, blendshape) in additions)
            {
                if (!existing.Add(key)) continue;
                int idx = prop.arraySize++;
                var el = prop.GetArrayElementAtIndex(idx);
                el.FindPropertyRelative("key").stringValue = key;
                el.FindPropertyRelative("blendshape").stringValue = blendshape ?? "";
                added.Add((key, blendshape ?? ""));
            }
            return added;
        }

        /// <summary>The face tracking meshes this setup drives on <paramref name="root"/> (up to 16).</summary>
        internal static List<SkinnedMeshRenderer> ResolvedMeshes(GameObject holder, Transform root, SkinnedMeshRenderer fallbackFace)
        {
            var result = new List<SkinnedMeshRenderer>();
            if (root == null) return result;
            var settings = ReadSettings(holder);
            if (settings.MeshMode == NativeMeshMode.Manual)
            {
                foreach (var smr in settings.Meshes)
                    if (smr != null && smr.sharedMesh != null && smr.transform.IsChildOf(root) && !result.Contains(smr))
                        result.Add(smr);
            }
            else
            {
                foreach (var smr in AvatarScope.Components<SkinnedMeshRenderer>(root))
                {
                    if (smr == null || smr.sharedMesh == null || smr.sharedMesh.blendShapeCount == 0 || AvatarScope.LeftOut(smr.transform, root)) continue;
                    var shapes = FaceTrackingNativeKeys.BlendshapesOf(new[] { smr });
                    if (FaceTrackingNativeKeys.HasSdkAutoMatch(shapes)) result.Add(smr);
                }
            }
            if (settings.MeshMode == NativeMeshMode.Auto && result.Count == 0 && fallbackFace != null && fallbackFace.sharedMesh != null && fallbackFace.transform.IsChildOf(root))
                result.Add(fallbackFace);
            if (result.Count > MaxMeshes) result.RemoveRange(MaxMeshes, result.Count - MaxMeshes);
            return result;
        }

        // ---- Synced bit count, optimizer checks, eye range, performance rank ----

        /// <summary>Whether any tracked mesh has pupil dilation or constriction shapes.</summary>
        internal static bool HasPupilShapes(MyAvatarFaceTracking marker, Transform root)
        {
            var face = FaceTrackingSetup.CurrentFace(marker, root);
            var meshes = marker != null ? ResolvedMeshes(marker.gameObject, root, face) : (face != null ? new List<SkinnedMeshRenderer> { face } : new List<SkinnedMeshRenderer>());
            var resolved = FaceTrackingNativeKeys.ResolveAll(FaceTrackingNativeKeys.BlendshapesOf(meshes), useAllKeys: true);
            return resolved.ContainsKey("EyeDilationLeft") || resolved.ContainsKey("EyeDilationRight") ||
                   resolved.ContainsKey("EyeConstrictLeft") || resolved.ContainsKey("EyeConstrictRight");
        }

        /// <summary>Whether the face has tongue step blendshapes (e.g. Tongue_LongStep1 + Tongue_LongStep2).</summary>
        internal static bool HasTongueSteps(IEnumerable<string> blendshapes)
        {
            bool step1 = false, step2 = false;
            foreach (string s in blendshapes ?? Enumerable.Empty<string>())
            {
                string n = FaceTrackingNames.Normalize(s).Replace("tounge", "tongue");
                if (n.Contains("tongue") && n.EndsWith("step1", StringComparison.Ordinal)) step1 = true;
                else if (n.Contains("tongue") && n.EndsWith("step2", StringComparison.Ordinal)) step2 = true;
            }
            return step1 && step2;
        }

        /// <summary>Whether the face has diagonal tongue morph blendshapes (standard or Rexouium <c>LipTrack_TongueUpLeft</c> etc.).</summary>
        internal static bool HasTongueMorphs(IEnumerable<string> blendshapes)
        {
            var set = new HashSet<string>((blendshapes ?? Enumerable.Empty<string>()).Select(s => FaceTrackingNames.Normalize(s).Replace("tounge", "tongue")));
            foreach (string suffix in new[] { "upleft", "upright", "downleft", "downright" })
            {
                if (set.Contains("tongue" + suffix + "morph") || set.Contains("liptracktongue" + suffix) || set.Contains("tongue" + suffix))
                    return true;
            }
            return false;
        }

        // Use the same source controllers and mapping plan as the supported templates. A declaration
        // alone does not count: the guard builder only creates a parameter when an animation reads it.
        internal static HashSet<string> GuardReaders(VRCAvatarDescriptor descriptor)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            if (descriptor == null || !SdkSupported || !Supports(PawlygonVersion)) return result;
            var sources = FindType("Pawlygon.FaceTracking.Editor.FTAvatarAssets")?.GetMethod("GetSourceFXControllers");
            var reads = FindType("Pawlygon.FaceTracking.Editor.FaceTrackingGuardsBuilder")?.GetMethod("UsesParameter");
            if (sources?.Invoke(null, new object[] { descriptor }) is IEnumerable<(string, UnityEditor.Animations.AnimatorController, bool)> controllers && reads != null)
                foreach (var source in controllers)
                    foreach (string name in new[] { "FacialExpressionsDisabled", "EyeTrackingActive", "LipTrackingActive" })
                        if ((bool)reads.Invoke(null, new object[] { source.Item2, name })) result.Add(name);
            return result;
        }

        internal static bool HasMappedVisemes(MyAvatarFaceTracking marker, VRCAvatarDescriptor descriptor)
        {
            if (marker == null || descriptor == null || !SdkSupported || !Supports(PawlygonVersion)) return false;
            var component = FindComponent(marker.gameObject, TypeFaceTracking);
            if (component == null) return false;
            var type = FindType("Pawlygon.FaceTracking.Editor.FaceTrackingSetupPlan");
            var plan = type?.GetMethod("Resolve")?.Invoke(null, new object[] { component, descriptor });
            return plan != null && (bool)type.GetField("UseFaceTrackingLipSync").GetValue(plan) &&
                (int)type.GetField("MappedVisemes").GetValue(plan) > 0;
        }

        internal static int SyncedBits(MyAvatarFaceTracking marker, Transform root)
        {
            if (marker == null || marker.mode != FaceTrackingMode.Native || !HasMerger || root == null) return 0;
            var settings = ReadSettings(marker.gameObject);
            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            var names = settings.HasGuards && settings.GuardGestures ? GuardReaders(descriptor) : new HashSet<string>();
            int visemes = settings.VisemesMenu && HasMappedVisemes(marker, descriptor) ? 2 : 0;
            if (marker.pupilEmulation && settings.HasPupilEmulationComponent && HasPupilShapes(marker, root))
            {
                names.Add("EyeTrackingActive");
                if (settings.PupilTrackingToggle && settings.UseAllTrackingKeys) names.Add("PawlygonFT/PupilTracking");
                if (settings.PupilEmulationToggle) names.Add("PawlygonFT/PupilEmulation");
            }
            return names.Count + visemes;
        }

        /// <summary>
        /// Checks for an outdated blendshape optimizer (VRCFury &lt; 1.1434.1-beta.2 or AAO &lt; 1.9.21) on <paramref name="root"/>
        /// that would strip native face tracking blendshapes. Returns a clear warning string, or null when safe.
        /// </summary>
        internal static string IncompatibleOptimizerWarning(Transform root)
        {
            if (root == null) return null;
            foreach (var c in AvatarScope.Components<MonoBehaviour>(root))
            {
                if (c == null || AvatarScope.LeftOut(c.transform, root)) continue;
                string type = c.GetType().FullName;
                if (type == "VF.Model.VRCFury")
                {
                    using (var so = new SerializedObject(c))
                    {
                        var content = so.FindProperty("content");
                        if (content == null || !(content.managedReferenceFullTypename?.EndsWith("BlendshapeOptimizer", StringComparison.Ordinal) ?? false)) continue;
                    }
                    string v = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/com.vrcfury.vrcfury")?.version;
                    if (!VersionAtLeast(v, 1, 1434, 1))
                        return $"VRCFury’s Blendshape Optimizer on “{c.gameObject.name}” may strip native face tracking shapes in VRCFury {v ?? "(unknown)"}. Update VRCFury to 1.1434.1-beta.2 or newer.";
                }
                else if (type == "Anatawa12.AvatarOptimizer.TraceAndOptimize" && c.gameObject == root.gameObject)
                {
                    bool optimizes = false;
                    using (var so = new SerializedObject(c))
                    {
                        var opt = so.FindProperty("optimizeBlendShape") ?? so.FindProperty("freezeBlendShape");
                        optimizes = opt != null && opt.boolValue;
                    }
                    if (!optimizes) continue;
                    string v = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/com.anatawa12.avatar-optimizer")?.version;
                    if (!VersionAtLeast(v, 1, 9, 21))
                        return $"Avatar Optimizer (AAO) {v ?? "(unknown)"} may freeze native face tracking shapes. Update AAO to 1.9.21 or newer, or turn off Optimize BlendShape.";
                }
            }
            return null;
        }

        internal static bool VersionAtLeast(string version, int major, int minor, int patch)
        {
            if (string.IsNullOrEmpty(version)) return false;
            int dash = version.IndexOf('-');
            string core = dash >= 0 ? version.Substring(0, dash) : version;
            var parts = core.Split('.');
            if (parts.Length < 3) return false;
            if (!int.TryParse(parts[0], out int ma) || !int.TryParse(parts[1], out int mi) || !int.TryParse(parts[2], out int pa)) return false;
            if (ma != major) return ma > major;
            if (mi != minor) return mi > minor;
            return pa >= patch;
        }

        /// <summary>Summarizes the avatar's Eye Look bone rotation degrees (current descriptor range vs humanoid rig range).</summary>
        internal static (bool hasEyeBones, string defaultDegrees, string widerDegrees) EyeRangeSummary(VRCAvatarDescriptor descriptor)
        {
            if (descriptor == null || !descriptor.enableEyeLook) return (false, null, null);
            var eye = descriptor.customEyeLookSettings;
            if (eye.leftEye == null || eye.rightEye == null) return (false, null, null);
            Quaternion Straight(Quaternion q, Transform bone) => q.x == 0 && q.y == 0 && q.z == 0 && q.w == 0 ? bone.localRotation : q;
            var l0 = Straight(eye.eyesLookingStraight.left, eye.leftEye);
            var r0 = Straight(eye.eyesLookingStraight.right, eye.rightEye);
            int Avg(VRCAvatarDescriptor.CustomEyeLookSettings.EyeRotations rot) =>
                Mathf.RoundToInt((Quaternion.Angle(l0, rot.left) + Quaternion.Angle(r0, rot.right)) * .5f);
            int up = Avg(eye.eyesLookingUp), down = Avg(eye.eyesLookingDown);
            int sides = (Avg(eye.eyesLookingLeft) + Avg(eye.eyesLookingRight)) / 2;
            string current = $"↑{up}° ↓{down}° ↔{sides}°";
            // Pawlygon's HumanoidRig range (up ×2.8, down ×3.5, in/out ×2) is computed from humanoid limits when eye bones match.
            var animator = descriptor.GetComponent<Animator>();
            bool humanoid = animator != null && animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman;
            return (true, current, humanoid ? "Humanoid rig (wider)" : null);
        }

        /// <summary>Estimates VRChat SDK 3.10.6 native Face Tracking Performance Rank for a descriptor.</summary>
        internal static NativePerformanceEstimate EstimatePerformance(VRCAvatarDescriptor descriptor)
        {
            var est = new NativePerformanceEstimate { Rank = "Excellent" };
#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
            if (descriptor == null || !descriptor.enableFaceTracking) return est;
            var meshes = (descriptor.faceTrackingMeshes ?? new List<SkinnedMeshRenderer>()).Where(m => m != null && m.sharedMesh != null).ToList();
            var shapeCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var smr in meshes)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < smr.sharedMesh.blendShapeCount; i++)
                {
                    string name = smr.sharedMesh.GetBlendShapeName(i);
                    if (seen.Add(name)) shapeCounts[name] = (shapeCounts.TryGetValue(name, out int c) ? c : 0) + 1;
                }
            }
            int MeshCount(string shape) => !string.IsNullOrEmpty(shape) && shapeCounts.TryGetValue(shape, out int c) ? c : 0;

            var mappedKeys = new HashSet<int>();
            foreach (var set in descriptor.faceTrackingBlendshapesSetList ?? Enumerable.Empty<VRCAvatarDescriptor.FaceTrackingBlendshapesSet>())
            {
                if (set == null) continue;
                if (set.faceTrackingBlendshapeNames != null)
                {
                    for (int k = 0; k < set.faceTrackingBlendshapeNames.Length; k++)
                    {
                        string shape = set.faceTrackingBlendshapeNames[k];
                        if (string.IsNullOrEmpty(shape)) continue;
                        mappedKeys.Add(k);
                        est.Operations += Math.Max(1, MeshCount(shape));
                    }
                }
                if (set.visemeBlendshapeNames != null)
                {
                    for (int v = 0; v < set.visemeBlendshapeNames.Length; v++)
                    {
                        string shape = set.visemeBlendshapeNames[v];
                        if (!string.IsNullOrEmpty(shape)) est.Operations += Math.Max(1, MeshCount(shape));
                    }
                }
            }
            est.MappedKeys = mappedKeys.Count;

            foreach (var b in descriptor.faceTrackingParameterBehaviors ?? Enumerable.Empty<VRCAvatarDescriptor.FaceTrackingParameterBehavior>())
            {
                if (b == null) continue;
                est.Behaviors++;
                if (b.targetMode == VRCAvatarDescriptor.ParameterBehaviorTargetMode.ForwardToAnimator)
                    est.ForwardedParameters++;
                int ops;
                if (b.combineMode == VRCAvatarDescriptor.ParameterBehaviorCombineMode.Custom)
                {
                    int instr = CountExpressionOps(b.customExpression);
                    est.ExpressionInstructions += instr;
                    ops = instr;
                }
                else
                {
                    ops = b.inputTrackingKeys != null ? b.inputTrackingKeys.Length : 0;
                }
                if (b.targetMode == VRCAvatarDescriptor.ParameterBehaviorTargetMode.ApplyToBlendshape ||
                    b.targetMode == VRCAvatarDescriptor.ParameterBehaviorTargetMode.LimitBlendshapeMin ||
                    b.targetMode == VRCAvatarDescriptor.ParameterBehaviorTargetMode.LimitBlendshapeMax)
                {
                    ops += Math.Max(1, MeshCount(b.targetBlendshapeName));
                }
                est.Operations += ops;
            }
            est.Rank = PerformanceRank(est.Operations, est.ForwardedParameters);
            est.OverMobileLimit = est.Rank == "Very Poor";
#endif
            return est;
        }

        internal static string PerformanceRank(int operations, int forwarded)
        {
            int opRank = operations <= 2000 ? 0 : operations <= 4000 ? 1 : operations <= 8000 ? 2 : operations <= 16000 ? 3 : 4;
            int fwdRank = forwarded <= 10 ? 0 : forwarded <= 20 ? 1 : forwarded <= 30 ? 2 : forwarded <= 40 ? 3 : 4;
            int worst = Math.Max(opRank, fwdRank);
            return worst == 0 ? "Excellent" : worst == 1 ? "Good" : worst == 2 ? "Medium" : worst == 3 ? "Poor" : "Very Poor";
        }

        /// <summary>Counts numeric literals, inputs, operators and function calls as the SDK expression validator estimates them.</summary>
        internal static int CountExpressionOps(string expr)
        {
            if (string.IsNullOrWhiteSpace(expr)) return 0;
            int count = 0;
            int i = 0;
            while (i < expr.Length)
            {
                char c = expr[i];
                if (char.IsWhiteSpace(c) || c == '(' || c == ')' || c == ',') { i++; continue; }
                if (c == '+' || c == '-' || c == '*' || c == '/') { count++; i++; continue; }
                if (char.IsDigit(c) || c == '.')
                {
                    while (i < expr.Length && (char.IsDigit(expr[i]) || expr[i] == '.')) i++;
                    count++;
                    continue;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    while (i < expr.Length && (char.IsLetterOrDigit(expr[i]) || expr[i] == '_')) i++;
                    count++;
                    continue;
                }
                i++;
            }
            return count;
        }

        // ---- SerializedObject helpers ----

        internal static bool GetBool(SerializedObject so, string name, bool fallback) { var p = so.FindProperty(name); return p != null ? p.boolValue : fallback; }
        internal static int GetInt(SerializedObject so, string name, int fallback) { var p = so.FindProperty(name); return p != null ? p.intValue : fallback; }
        internal static float GetFloat(SerializedObject so, string name, float fallback) { var p = so.FindProperty(name); return p != null ? p.floatValue : fallback; }
        internal static string GetString(SerializedObject so, string name, string fallback) { var p = so.FindProperty(name); return p != null ? p.stringValue : fallback; }

        internal static void SetBool(SerializedObject so, string name, bool value) { var p = so.FindProperty(name); if (p != null) p.boolValue = value; }
        internal static void SetInt(SerializedObject so, string name, int value) { var p = so.FindProperty(name); if (p != null) p.intValue = value; }
        internal static void SetFloat(SerializedObject so, string name, float value) { var p = so.FindProperty(name); if (p != null) p.floatValue = value; }
        internal static void SetString(SerializedObject so, string name, string value) { var p = so.FindProperty(name); if (p != null) p.stringValue = value ?? ""; }
    }
}
