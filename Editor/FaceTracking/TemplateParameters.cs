using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Orbiters.Toolkit.Editor.Storage;
using Orbiters.Toolkit.Editor.VRChat;
using Orbiters.Toolkit.Editor.VRChat.Parameters;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace Orbiters.MyAvatar.Editor.FaceTracking
{
    /// <summary>
    /// The synced parameters a face tracking template brings. Reading them loads the whole template (hundreds of controllers
    /// and animations, seconds when the disk has not read them yet), so they are read once per state of the template and kept
    /// in Library/Orbiters.
    /// </summary>
    internal static class TemplateParameters
    {
        [Serializable]
        internal sealed class Entry
        {
            public string name;
            public int bits;
            /// <summary>Which of the template's features brings it: a name two features share stays two parameters unless it is global.</summary>
            public int feature;
            public bool global;
        }

        [Serializable]
        private sealed class Kept { public string prefab, state; public List<Entry> entries = new List<Entry>(); }

        private static readonly Dictionary<string, Kept> Known = new Dictionary<string, Kept>(StringComparer.Ordinal);

        /// <summary>How many times a template itself was read (for tests).</summary>
        internal static int Reads { get; private set; }

        /// <summary>The synced parameters of the template at <paramref name="prefabPath"/>, or null when there is no such prefab.</summary>
        internal static IReadOnlyList<Entry> Of(string prefabPath)
        {
            string guid = string.IsNullOrEmpty(prefabPath) ? null : AssetDatabase.AssetPathToGUID(prefabPath, AssetPathToGUIDOptions.OnlyExistingAssets);
            if (string.IsNullOrEmpty(guid)) return null;
            // Values changed in the Inspector and not saved: read as they are, and not kept for the saved file.
            if (Unsaved(prefabPath)) return Read(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath));
            string state = State(prefabPath);
            if (Known.TryGetValue(guid, out var known) && known.state == state) return known.entries;
            string file = ProjectPaths.InOrbitersLibrary("TemplateParameters", guid + ".json");
            var kept = Load(file, guid, state);
            if (kept == null)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                if (prefab == null) return null;
                kept = new Kept { prefab = guid, state = state, entries = Read(prefab) };
                // Kept for the next session only: without it the template is read again.
                try { File.WriteAllText(file, JsonUtility.ToJson(kept)); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            Known[guid] = kept;
            return kept.entries;
        }

        /// <summary>For tests: forgets what this session knows; what is on disk stays.</summary>
        internal static void ForgetSession() => Known.Clear();

        private static bool Unsaved(string prefabPath) => AssetDatabase.GetDependencies(prefabPath, false).Append(prefabPath)
            .Any(path => AssetDatabase.IsMainAssetAtPathLoaded(path) && EditorUtility.IsDirty(AssetDatabase.LoadMainAssetAtPath(path)));

        // The prefab and what it names itself, its parameter assets among them.
        private static string State(string prefabPath)
        {
            var state = new StringBuilder("1");
            foreach (string path in AssetDatabase.GetDependencies(prefabPath, false).Append(prefabPath).OrderBy(p => p, StringComparer.Ordinal))
                state.Append('|').Append(AssetDatabase.AssetPathToGUID(path)).Append(':').Append(AssetDatabase.GetAssetDependencyHash(path));
            return Hash128.Compute(state.ToString()).ToString();
        }

        private static Kept Load(string file, string guid, string state)
        {
            try
            {
                if (!File.Exists(file)) return null;
                var kept = JsonUtility.FromJson<Kept>(File.ReadAllText(file));
                return kept != null && kept.prefab == guid && kept.state == state && kept.entries != null ? kept : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { return null; }
        }

        private static List<Entry> Read(GameObject prefab)
        {
            Reads++;
            var entries = new List<Entry>();
            int feature = 0;
            foreach (var group in FaceTrackingFeatureSet.ControllerAssets(prefab).GroupBy(pair => pair.feature))
            {
                foreach (var p in group.SelectMany(pair => pair.asset.parameters ?? Array.Empty<VRCExpressionParameters.Parameter>()))
                    if (p != null && !string.IsNullOrEmpty(p.name) && AvatarParameterBudget.IsSynced(p))
                        entries.Add(new Entry { name = p.name, bits = FaceTrackingFeatureSet.SyncedCost(p), feature = feature, global = VrcFury.IsGlobalParameter(group.Key, p.name) });
                feature++;
            }
            return entries;
        }
    }
}
