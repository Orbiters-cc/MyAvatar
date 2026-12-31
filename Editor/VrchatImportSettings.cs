using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Orbiters.Toolkit.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using VRC.SDK3A.Editor;
using VRC.SDKBase.Editor;
using VRC.SDKBase.Editor.BuildPipeline;
using VRC.SDKBase.Validation;

namespace Orbiters.MyAvatar.Editor
{
    /// <summary>
    /// The import settings VRChat's SDK panel asks of an avatar's files before an upload ("Review Any Alerts"): models
    /// imported with Read/Write, skinned meshes whose calculated blendshape normals use Unity's legacy computation (a much
    /// smaller upload), mipmapped textures with Streaming Mip Maps. The same checks as the SDK's own
    /// (VRCSdkControlPanelAvatarBuilder: skinned, filtered and particle meshes and renderers' materials, none under an
    /// EditorOnly object), so its alerts go once these are fixed. Only files in Assets are changed: a package's
    /// files are not the project's to edit.
    /// <para>
    /// Looking at an avatar changes nothing: each file is imported again once fixed, a tenth of a second or more a texture.
    /// By itself (Orbiters settings: "Fix VRChat's import alerts by itself", on by default) My Avatar fixes what its card
    /// found a few files at a time while Unity is not the active application, and what is left when VRChat's SDK panel shows
    /// an avatar My Avatar looks after, behind a progress bar that can be cancelled: the panel then has nothing to report.
    /// </para>
    /// </summary>
    internal static class VrchatImportSettings
    {
        internal const string Feature = "MyAvatar.FixSdkImportAlerts";

        /// <summary>What an avatar's files lack, by asset path.</summary>
        internal sealed class Plan
        {
            public readonly List<string> ReadWrite = new List<string>();
            public readonly List<string> BlendShapeNormals = new List<string>();
            public readonly List<string> StreamingMips = new List<string>();
            /// <summary>Files outside Assets that lack them too (left as they are).</summary>
            public readonly List<string> Elsewhere = new List<string>();
            public int Count => ReadWrite.Union(BlendShapeNormals).Count() + StreamingMips.Count;
            public bool Empty => Count == 0;
            public string Key => string.Join("|", ReadWrite) + "#" + string.Join("|", BlendShapeNormals) + "#" + string.Join("|", StreamingMips);

            /// <summary>Takes in what another plan lists.</summary>
            public void Add(Plan other)
            {
                ReadWrite.AddRange(other.ReadWrite.Except(ReadWrite).ToList());
                BlendShapeNormals.AddRange(other.BlendShapeNormals.Except(BlendShapeNormals).ToList());
                StreamingMips.AddRange(other.StreamingMips.Except(StreamingMips).ToList());
            }

            /// <summary>What it changes, in a sentence: "Read/Write on 2 models, …".</summary>
            public string Describe()
            {
                var parts = new List<string>();
                if (ReadWrite.Count > 0) parts.Add("Read/Write on " + Many(ReadWrite.Count, "model"));
                if (BlendShapeNormals.Count > 0) parts.Add("legacy blendshape normals on " + Many(BlendShapeNormals.Count, "model"));
                if (StreamingMips.Count > 0) parts.Add("streaming mip maps on " + Many(StreamingMips.Count, "texture"));
                return string.Join(", ", parts);
            }

            private static string Many(int n, string what) => n + " " + what + (n == 1 ? "" : "s");
        }

        // ModelImporter's "Legacy Blendshape Normals", not public (the SDK sets it the same way).
        private static readonly PropertyInfo LegacyBlendShapeNormals =
            typeof(ModelImporter).GetProperty("legacyComputeAllNormalsFromSmoothingGroupsWhenMeshHasBlendShapes", BindingFlags.Instance | BindingFlags.NonPublic);

        // Files a fix was tried on this session: one that didn't take (a locked file) is not tried again and again, also
        // after a script reload.
        private static readonly SessionSet Tried = new SessionSet("Orbiters.MyAvatar.ImportSettings.Tried");
        // Avatars (instance ids) whose progress bar was cancelled: left to their card's Fix button for the session.
        private static readonly SessionSet Declined = new SessionSet("Orbiters.MyAvatar.ImportSettings.Declined");
        // Avatars (instance ids) whose card found files to fix, until they are; also after a script reload.
        internal const string WaitingKey = "Orbiters.MyAvatar.ImportSettings.Waiting";
        // Per avatar (instance id): what was fixed this session, and its card's words for it.
        private static readonly Dictionary<int, Plan> FixedFiles = new Dictionary<int, Plan>();
        internal static readonly Dictionary<int, string> FixedNotes = new Dictionary<int, string>();
        internal static event Action<int> Fixed;

        [InitializeOnLoadMethod]
        private static void Register()
        {
            OrbitersFeatures.Register(new OrbitersFeature
            {
                Key = Feature, Product = "My Avatar", Label = "Fix VRChat's import alerts by itself",
                Description = "VRChat's SDK panel asks models to be imported with Read/Write and legacy blendshape normals, and mipmapped textures to " +
                              "stream their mip maps. My Avatar changes those import settings while you are in another application, or when the panel opens, so it has nothing to report. " +
                              "Switch it off to be asked first.",
                Stage = FeatureStage.Stable, Default = true,
            });
            EditorApplication.update += Watch;
            // A brief return between two polls starts the quiet period over too.
            EditorApplication.focusChanged += _ => awaySince = null;
        }

        /// <summary>What the files of the avatar under <paramref name="root"/> lack, as VRChat's SDK panel checks them.</summary>
        internal static Plan Inspect(GameObject root)
        {
            var plan = new Plan();
            if (root == null) return plan;
            // The meshes the SDK looks at: skinned meshes, mesh filters' meshes and particle meshes.
            var meshes = new HashSet<Mesh>();
            foreach (var skinned in root.GetComponentsInChildrenExcludingEditorOnly<SkinnedMeshRenderer>(true))
                if (skinned && skinned.sharedMesh) meshes.Add(skinned.sharedMesh);
            foreach (var filter in root.GetComponentsInChildrenExcludingEditorOnly<MeshFilter>(true))
                if (filter && filter.sharedMesh) meshes.Add(filter.sharedMesh);
            foreach (var particles in root.GetComponentsInChildrenExcludingEditorOnly<ParticleSystemRenderer>(true))
            {
                if (!particles) continue;
                var shapes = new Mesh[particles.meshCount];
                particles.GetMeshes(shapes);
                foreach (var shape in shapes) if (shape) meshes.Add(shape);
            }
            var models = new HashSet<string>();
            foreach (var mesh in meshes)
            {
                if (!AssetDatabase.Contains(mesh)) continue;
                string path = AssetDatabase.GetAssetPath(mesh);
                if (string.IsNullOrEmpty(path) || !models.Add(path) || !(AssetImporter.GetAtPath(path) is ModelImporter importer)) continue;
                bool readWrite = !importer.isReadable;
                bool normals = importer.importBlendShapeNormals == ModelImporterNormals.Calculate && LegacyBlendShapeNormals != null &&
                               !(bool)LegacyBlendShapeNormals.GetValue(importer);
                if (!readWrite && !normals) continue;
                if (!Writable(path)) { plan.Elsewhere.Add(path); continue; }
                if (readWrite) plan.ReadWrite.Add(path);
                if (normals) plan.BlendShapeNormals.Add(path);
            }
            var textures = new HashSet<string>();
            var renderers = root.GetComponentsInChildrenExcludingEditorOnly<Renderer>(true).Where(r => r);
            foreach (var material in renderers.SelectMany(r => r.sharedMaterials).Where(m => m).Distinct())
            foreach (int id in material.GetTexturePropertyNameIDs())
            {
                var texture = material.GetTexture(id);
                if (!texture) continue;
                string path = AssetDatabase.GetAssetPath(texture);
                if (string.IsNullOrEmpty(path) || !textures.Add(path)) continue;
                if (!(AssetImporter.GetAtPath(path) is TextureImporter importer) || !importer.mipmapEnabled || importer.streamingMipmaps) continue;
                if (Writable(path)) plan.StreamingMips.Add(path);
                else plan.Elsewhere.Add(path);
            }
            return plan;
        }

        /// <summary>
        /// Changes the import settings <paramref name="plan"/> lists, every file reimported once at the end. Returns what
        /// changed (empty when nothing did).
        /// </summary>
        internal static Plan Fix(Plan plan)
        {
            var done = new Plan();
            if (plan == null || plan.Empty) return done;
            var tried = new List<string>();
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (string path in plan.ReadWrite.Union(plan.BlendShapeNormals))
                {
                    tried.Add(path);
                    if (!(AssetImporter.GetAtPath(path) is ModelImporter importer) || !Editable(importer)) continue;
                    if (!importer.isReadable) { importer.isReadable = true; done.ReadWrite.Add(path); }
                    if (importer.importBlendShapeNormals == ModelImporterNormals.Calculate && LegacyBlendShapeNormals != null &&
                        !(bool)LegacyBlendShapeNormals.GetValue(importer))
                    {
                        LegacyBlendShapeNormals.SetValue(importer, true);
                        done.BlendShapeNormals.Add(path);
                    }
                    importer.SaveAndReimport();
                }
                foreach (string path in plan.StreamingMips)
                {
                    tried.Add(path);
                    if (!(AssetImporter.GetAtPath(path) is TextureImporter importer) || !importer.mipmapEnabled || importer.streamingMipmaps || !Editable(importer)) continue;
                    importer.streamingMipmaps = true;
                    importer.streamingMipmapsPriority = 0;
                    importer.SaveAndReimport();
                    done.StreamingMips.Add(path);
                }
            }
            finally
            {
                try { AssetDatabase.StopAssetEditing(); }
                finally { foreach (string path in tried) Tried.Add(path); }
            }
            recheck |= !done.Empty;
            return done;
        }

        /// <summary>A file's .meta as it is, and as it may have been before <see cref="Fix"/> changed it.</summary>
        internal static IEnumerable<string> Undone(string meta)
        {
            var fixes = meta.Contains("\nTextureImporter:") ? new[] { "streamingMipmaps" }
                : meta.Contains("\nModelImporter:") ? new[] { "isReadable", "legacyComputeAllNormalsFromSmoothingGroupsWhenMeshHasBlendShapes" } : new string[0];
            for (int set = 0; set < 1 << fixes.Length; set++)
                yield return fixes.Where((_, i) => (set & 1 << i) != 0).Aggregate(meta, (text, fix) => text.Replace(" " + fix + ": 1", " " + fix + ": 0"));
        }

        // Unity may accept a change to an importer in memory even though its .meta cannot be saved.
        private static bool Editable(AssetImporter importer)
        {
            string path = importer.assetPath;
            if (!Writable(path)) return false;
            string meta = path + ".meta";
            try
            {
                if (new FileInfo(meta).IsReadOnly || !AssetDatabase.IsMetaFileOpenForEdit(importer, StatusQueryOptions.ForceUpdate)) return false;
                // A lock or ACL can prevent writing even when the file has no read-only bit.
                using (File.Open(meta, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        /// <summary>
        /// Takes the next files to import together out of <paramref name="plan"/>: one model, or textures of about
        /// <paramref name="textures"/> 2K images' pixels (one at least; a small one counts as 1K).
        /// </summary>
        private static Plan Take(Plan plan, int textures)
        {
            var next = new Plan();
            string model = plan.ReadWrite.Concat(plan.BlendShapeNormals).FirstOrDefault();
            if (model != null)
            {
                if (plan.ReadWrite.Remove(model)) next.ReadWrite.Add(model);
                if (plan.BlendShapeNormals.Remove(model)) next.BlendShapeNormals.Add(model);
                return next;
            }
            long left = textures * 2048L * 2048L;
            int count = 0;
            for (; count < plan.StreamingMips.Count; count++)
            {
                int width = 0, height = 0;
                if (AssetImporter.GetAtPath(plan.StreamingMips[count]) is TextureImporter importer)
                {
                    try { importer.GetSourceTextureWidthAndHeight(out width, out height); }
                    catch (UnityException) { width = height = 4096; }
                }
                left -= Math.Max((long)width * height, 1024L * 1024L);
                if (left < 0 && count > 0) break;
            }
            next.StreamingMips.AddRange(plan.StreamingMips.Take(count));
            plan.StreamingMips.RemoveRange(0, count);
            return next;
        }

        /// <summary>
        /// Fixes what <paramref name="plan"/> lists behind a progress bar, a few files at a time. Cancelled, the rest is left to
        /// the avatar's card for the session. Returns what changed. <paramref name="cancelled"/>: asked before each of them with
        /// the files done and all of them (null: the progress bar).
        /// </summary>
        internal static Plan FixShown(MyAvatar avatar, Plan plan, Func<int, int, bool> cancelled = null, GameObject target = null)
        {
            bool automatic = target != null;
            cancelled ??= (at, of) => EditorUtility.DisplayCancelableProgressBar("My Avatar",
                "Changing the import settings VRChat asks for (" + at + " of " + of + (of == 1 ? " file" : " files") + ")…", (float)at / of);
            var done = new Plan();
            int count = plan.Count;
            try
            {
                while (avatar && !plan.Empty && !Busy)
                {
                    if (cancelled(count - plan.Count, count))
                    {
                        Declined.Add(avatar.GetInstanceID());
                        Debug.Log("[My Avatar] Import fixes cancelled. You can still upload if VRChat's own checks allow it.");
                        // Its card no longer says that they are fixed by themselves.
                        Fixed?.Invoke(avatar.GetInstanceID());
                        break;
                    }
                    // A reimport or a delayed button press can outlive a renderer, material or avatar.
                    // Only touch files both offered to the user and still needed by this avatar.
                    if (!avatar || Busy || automatic && (!target || !ByItself(avatar) || !avatar.transform.IsChildOf(target.transform))) break;
                    var current = Inspect(automatic ? target : TextureOptimization.AvatarRoot(avatar));
                    plan.ReadWrite.RemoveAll(p => !current.ReadWrite.Contains(p));
                    plan.BlendShapeNormals.RemoveAll(p => !current.BlendShapeNormals.Contains(p));
                    plan.StreamingMips.RemoveAll(p => !current.StreamingMips.Contains(p));
                    if (!plan.Empty) done.Add(Fix(Take(plan, ShownTextures)));
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            return done;
        }

        // Textures of 2K imported together: about half a second in the background (somebody coming back to Unity waits for one
        // lot at most), a second behind the progress bar.
        private const int BackgroundTextures = 4, ShownTextures = 8;

        /// <summary>
        /// Whether the files <paramref name="plan"/> lists will be fixed by themselves: the feature is on, nobody cancelled it
        /// for this avatar, and one of them was not tried yet. The avatar then waits for Unity to be in the background.
        /// </summary>
        internal static bool Await(MyAvatar avatar, Plan plan)
        {
            if (!ByItself(avatar) || Untried(plan).Empty) return false;
            var waiting = Waiting;
            if (!waiting.Contains(avatar.GetInstanceID())) Waiting = waiting.Append(avatar.GetInstanceID()).ToArray();
            return true;
        }

        private static int[] Waiting
        {
            get => SessionState.GetIntArray(WaitingKey, Array.Empty<int>());
            set => SessionState.SetIntArray(WaitingKey, value);
        }

        private static bool ByItself(MyAvatar avatar) =>
            avatar && OrbitersFeatures.IsEnabled(Feature) && !EditorUtility.IsPersistent(avatar) && !Declined.Contains(avatar.GetInstanceID());

        private static Plan Untried(Plan plan)
        {
            var left = new Plan();
            left.ReadWrite.AddRange(plan.ReadWrite.Where(p => !Tried.Contains(p)));
            left.BlendShapeNormals.AddRange(plan.BlendShapeNormals.Where(p => !Tried.Contains(p)));
            left.StreamingMips.AddRange(plan.StreamingMips.Where(p => !Tried.Contains(p)));
            return left;
        }

        // What was fixed by itself, for the avatar's card and the console.
        private static void Say(MyAvatar avatar, GameObject root)
        {
            if (!FixedFiles.TryGetValue(avatar.GetInstanceID(), out var files)) return;
            string note = "VRChat's SDK asked for " + files.Describe() + ": fixed in their import settings.";
            if (FixedNotes.TryGetValue(avatar.GetInstanceID(), out string said) && said == note) return;
            FixedNotes[avatar.GetInstanceID()] = note;
            Debug.Log("[My Avatar] " + root.name + ": " + note);
            Fixed?.Invoke(avatar.GetInstanceID());
        }

        private static void Record(MyAvatar avatar, Plan done)
        {
            if (done.Empty) return;
            if (!FixedFiles.TryGetValue(avatar.GetInstanceID(), out var files)) FixedFiles[avatar.GetInstanceID()] = files = new Plan();
            files.Add(done);
        }

        // Since when Unity has not been the active application, and how long it must have been before files are imported.
        private static double? awaySince;
        private const double Settled = 3;

        /// <summary>
        /// Fixes the next few files of an avatar waiting for it once Unity has been in the background for a while; true when
        /// there may be more. The files are looked at anew each time: what changed meanwhile, a file, a setting or the avatar
        /// gone, counts.
        /// </summary>
        internal static bool FixInBackground(double now, bool active)
        {
            if (active || Busy) { awaySince = null; return false; }
            awaySince ??= now;
            // A gallery installation checks its files before it replaces them: they stay as they are meanwhile.
            if (now - awaySince.Value < Settled || !OrbitersFeatures.IsEnabled(Feature) || Gallery.GalleryInstaller.Working) return false;
            foreach (int id in Waiting)
            {
                var avatar = EditorUtility.InstanceIDToObject(id) as MyAvatar;
                if (ByItself(avatar))
                {
                    var root = TextureOptimization.AvatarRoot(avatar);
                    var plan = Untried(Inspect(root));
                    if (!plan.Empty) { Record(avatar, Fix(Take(plan, BackgroundTextures))); return true; }
                    Say(avatar, root);
                }
                Waiting = Waiting.Where(w => w != id).ToArray();
            }
            return false;
        }

        private static IVRCSdkAvatarBuilderApi builderInUse;
        private static bool Working(IVRCSdkAvatarBuilderApi builder) => builder != null &&
            (builder.BuildState == SdkBuildState.Building || builder.UploadState == SdkUploadState.Uploading);

        private static bool Busy => EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
            EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer || Working(builderInUse);

        // A build can beat the next panel poll. The SDK supplies the actual target (including platform
        // overrides) only at OnSdkBuildStart, synchronously before entering Building and making its copy.
        // Subscribe at the request itself, even if the SDK panel only just opened.
        internal sealed class BeforeBuild : IVRCSDKBuildRequestedCallback
        {
            public int callbackOrder => 0;

            public bool OnBuildRequested(VRCSDKRequestedBuildType type)
            {
                if (type != VRCSDKRequestedBuildType.Avatar || !OrbitersFeatures.IsEnabled(Feature)) return true;
                try
                {
                    if (VRCSdkControlPanel.window != null && VRCSdkControlPanel.TryGetBuilder<IVRCSdkAvatarBuilderApi>(out var builder) && builder != null)
                    {
                        builder.OnSdkBuildStart -= Starting;
                        builder.OnSdkBuildStart += Starting;
                    }
                }
                catch (Exception ex) { Debug.LogWarning("[My Avatar] Could not follow the SDK build. " + ex.Message); }
                return true;
            }

            private static void Starting(object sender, object target)
            {
                try
                {
                    if (sender is IVRCSdkAvatarBuilderApi builder)
                    {
                        builderInUse = builder;
                        builder.OnSdkBuildStart -= Starting;
                    }
                    FixForSdk(target as GameObject);
                }
                catch (Exception ex)
                {
                    // A cancelled or failed fix leaves the decision to VRChat's checks.
                    Debug.LogWarning("[My Avatar] Could not finish the import settings before the build. " + ex.Message);
                }
            }
        }

        internal static void FixForSdk(GameObject root, Func<int, int, bool> cancelled = null)
        {
            if (!root || Busy) return;
            var avatar = root.GetComponentInChildren<MyAvatar>(true);
            if (!ByItself(avatar)) return;
            var plan = Untried(Inspect(root));
            if (plan.Empty) return;
            Record(avatar, FixShown(avatar, plan, cancelled, root));
            if (avatar && root) Say(avatar, root);
        }

        // Unity's place among the applications, and the avatar VRChat's SDK panel shows, looked at every few seconds: one My
        // Avatar looks after is fixed before the panel lists its alerts (it checks them again as it draws).
        private static double nextWatch;
        // The avatar last looked at, when, and whether the editor reported a change since (Toolkit's change bus): an avatar
        // found fine is looked at again after a change, or after LookAgain seconds for changes nothing reported (a script
        // without Undo). What a fix does is still decided from a fresh Inspect.
        private const double LookAgain = 10;
        private static int lookedAt;
        private static double lookedWhen;
        private static bool changedSince = true, listening;

        private static void Watch()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < nextWatch) return;
            nextWatch = now + 2;
            if (!listening)
            {
                listening = true;
                Orbiters.Toolkit.Editor.EditorChangeBus.Changed += changes => changedSince = true;
            }
            try
            {
                if (Busy || !OrbitersFeatures.IsEnabled(Feature)) { awaySince = null; return; }
                IVRCSdkAvatarBuilderApi builder = null;
                bool panel = VRCSdkControlPanel.window != null && VRCSdkControlPanel.TryGetBuilder(out builder) && builder != null;
                // Never while the SDK builds or uploads.
                builderInUse = builder;
                if (Working(builder)) return;
                // A batch mode editor is never the active application.
                bool active = Application.isBatchMode || UnityEditorInternal.InternalEditorUtility.isApplicationActive;
                // A moment between two lots: Unity notices that somebody came back.
                if (FixInBackground(now, active)) nextWatch = EditorApplication.timeSinceStartup + .2;
                // Hidden behind another tab, the panel shows nothing.
                if (!active || !panel || VRCSdkControlPanel.window.rootVisualElement.panel == null) return;
                var pane = VRCSdkControlPanel.window.rootVisualElement.Q("builder-panel");
                if (pane != null && (pane.childCount == 0 || pane.resolvedStyle.display == DisplayStyle.None)) return;
                var selected = Orbiters.Toolkit.Editor.VRChat.VrcSdkAvatarBuilder.Selected(builder);
                if (selected == null) return;
                var avatar = selected.GetComponentInChildren<MyAvatar>(true);
                if (!avatar) return;
                Orbiters.Toolkit.Editor.EditorChangeBus.Flush();
                if (changedSince || lookedAt != avatar.GetInstanceID() || now - lookedWhen >= LookAgain)
                {
                    changedSince = false; lookedAt = avatar.GetInstanceID(); lookedWhen = now;
                    FixForSdk(selected);
                }
                if (recheck) Recheck(builder);
            }
            catch (Exception)
            {
                // A destroyed avatar or a closing panel: looked at again shortly.
            }
        }

        // The SDK's panel lists its alerts when it opens and after a change in the scene; a file imported again is none. After a
        // fix it is asked to look again, or it goes on showing an alert whose files are fine.
        private static bool recheck;

        private static void Recheck(IVRCSdkAvatarBuilderApi builder)
        {
            recheck = false;
            (builder.GetType().GetProperty("OnShouldRevalidate")?.GetValue(builder) as EventHandler)?.Invoke(builder, EventArgs.Empty);
        }

        private static bool Writable(string path) => path.StartsWith("Assets/", StringComparison.Ordinal);
    }
}
