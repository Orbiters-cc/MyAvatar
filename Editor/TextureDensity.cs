using System;
using System.Collections.Generic;
using System.Linq;
using Orbiters.Toolkit.Editor;
using UnityEditor;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor
{
    /// <summary>
    /// Texture sizes from what players see: how many texels a texture spreads over a meter of the avatar's surface (its
    /// UVs against the mesh as it stands), against how many screen pixels a meter of surface covers from a given distance.
    /// A texture is sharp from that distance when it has a texel for every pixel there; closer, it softens.
    /// </summary>
    internal static class TextureDensity
    {
        /// <summary>
        /// Screen pixels across a meter of surface seen from one meter away, about the same in today's headsets (Quest 3:
        /// 2,064 px over 96° per eye) and on a 1440p monitor: twice as many from half the distance.
        /// </summary>
        internal const float PixelsPerMeter = 1000f;
        internal const float DefaultDistance = 1f, Nearest = .25f, Farthest = 4f;
        internal const int MinSize = 128;

        /// <summary>The slider's stops, in meters.</summary>
        internal static readonly float[] Distances = { .25f, .35f, .5f, .7f, 1f, 1.4f, 2f, 3f, 4f };

        // Textures read by direction, not position: matcaps, reflections, rim and sphere maps. Whole words of the slot's
        // name ("_MatCapTex", "_RimTex", "_ReflCube"), so "Primary", "Trim" or "Atmosphere" don't count.
        private static readonly HashSet<string> ViewWords = new HashSet<string> { "matcap", "cube", "cubemap", "reflection", "refl", "sphere", "rim", "envmap", "environment" };

        internal static float Clamp(float distance) => distance <= 0f ? DefaultDistance : Mathf.Clamp(distance, Nearest, Farthest);

        // Metallic, roughness and smoothness: shading detail that reads the same at half the size of the colour on top.
        private static readonly string[] SurfaceWords = { "metal", "rough", "smooth", "gloss" };

        internal static bool SurfaceMap(string slot) => Words(slot).Any(w => SurfaceWords.Any(s => w.StartsWith(s, StringComparison.Ordinal)));

        internal static bool ViewMapped(string slot) => Words(slot).Any(ViewWords.Contains);

        // The name's words, and each with the next one ("Mat Cap" is "matcap", "Env Map" "envmap").
        private static IEnumerable<string> Words(string name)
        {
            var tokens = TextureMatching.Tokens(name ?? "", stem: false);
            for (int i = 0; i < tokens.Count; i++)
            {
                yield return tokens[i];
                if (i + 1 < tokens.Count) yield return tokens[i] + tokens[i + 1];
            }
        }

        /// <summary>
        /// The size a texture needs to stay sharp from <paramref name="distance"/>: from its measured meters of surface per
        /// texture width when it has one, else the sizes My Avatar always used at one meter (the body and face 2048 px, the
        /// rest 512 px) scaled with the distance. A power of two; a texture is never made larger than its image.
        /// </summary>
        internal static int Cap(float? metersPerTexture, bool body, bool view, float distance)
        {
            distance = Clamp(distance);
            if (view) return Mathf.Clamp(Mathf.ClosestPowerOfTwo(Mathf.RoundToInt(512f / distance)), 128, 1024);
            if (metersPerTexture == null) return Mathf.Clamp(Mathf.ClosestPowerOfTwo(Mathf.RoundToInt((body ? TextureOptimization.BodyMaxSize : TextureOptimization.MaxSize) / distance)), 64, 4096);
            // A tenth of slack before the next power of two: 1,100 needed texels fit in 1,024. Below 128 px a texture saves
            // next to nothing and blurs whatever detail a small part has up close.
            float needed = PixelsPerMeter / distance * metersPerTexture.Value / 1.1f;
            return Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.Max(1, Mathf.CeilToInt(needed))), MinSize, 8192);
        }

        /// <summary>From how close a texture of <paramref name="width"/> texels stays sharp, in meters.</summary>
        internal static float SharpFrom(int width, float metersPerTexture) =>
            width <= 0 || metersPerTexture <= 0f ? 0f : PixelsPerMeter * metersPerTexture / width;

        // ---- Measuring ----

        private static readonly Dictionary<int, (string Key, Dictionary<Texture, float> Meters)> Cache = new Dictionary<int, (string, Dictionary<Texture, float>)>();

        /// <summary>
        /// For each texture the avatar's materials show through their main UVs, the meters of surface its full width covers
        /// on its most demanding use (where it is stretched the least). Kept until the avatar's renderers, meshes, scale,
        /// blendshape weights, materials or imported assets change.
        /// </summary>
        /// <summary>
        /// What <see cref="MetersPerTexture"/> measured for the avatar as it is now, or null when it hasn't (nothing is
        /// measured here: a rank plan's estimates only read it).
        /// </summary>
        internal static Dictionary<Texture, float> Known(MyAvatar avatar) =>
            avatar && Cache.TryGetValue(avatar.GetInstanceID(), out var cached) && cached.Key == TextureOptimization.ChangeKey(avatar) ? cached.Meters : null;

        internal static Dictionary<Texture, float> MetersPerTexture(MyAvatar avatar, List<TextureSlot> slots)
        {
            if (Cache.TryGetValue(avatar.GetInstanceID(), out var cached) && cached.Key == TextureOptimization.ChangeKey(avatar)) return cached.Meters;
            var result = new Dictionary<Texture, float>();
            foreach (var _ in Measure(avatar, slots, result)) { }
            return result;
        }

        /// <summary>
        /// The same, yielding between renderers after the frame budget. Once every step ran, <see cref="MetersPerTexture"/>
        /// answers at once, unless the avatar changed meanwhile. No step when it is measured already.
        /// </summary>
        internal static IEnumerable<Renderer> Measure(MyAvatar avatar, List<TextureSlot> slots, Dictionary<Texture, float> result = null, double milliseconds = 0)
        {
            string key = TextureOptimization.ChangeKey(avatar);
            int id = avatar.GetInstanceID();
            if (Cache.TryGetValue(id, out var cached) && cached.Key == key) yield break;
            // A synchronous call cannot change between renderers. Only the estimate yields.
            var watch = result == null ? System.Diagnostics.Stopwatch.StartNew() : null;
            result ??= new Dictionary<Texture, float>();
            var uses = new List<(Texture Texture, float Repeat, Renderer Renderer, int Index)>();
            foreach (var slot in slots.Where(s => s.existing && !ViewMapped(s.property + " " + s.description)))
            {
                var tiling = slot.material && slot.material.HasProperty(slot.property) ? slot.material.GetTextureScale(slot.property) : Vector2.one;
                float repeat = Mathf.Abs(tiling.x * tiling.y);
                if (repeat < 1e-6f) continue;
                foreach (var (renderer, index) in slot.parts) if (renderer) uses.Add((slot.existing, repeat, renderer, index));
            }
            // Each submesh is measured once, whatever number of slots show it.
            var areas = new Dictionary<(Renderer, int), (float World, float Uv)>();
            foreach (var parts in uses.GroupBy(u => u.Renderer, u => u.Index))
            {
                if (!parts.Key) continue;
                Areas(parts.Key, parts.Distinct(), areas);
                if (watch == null || watch.Elapsed.TotalMilliseconds < milliseconds) continue;
                yield return parts.Key;
                // Check on every resume, not just at the end. An edit followed by Undo could
                // otherwise leave one renderer measured at the wrong scale under the original key.
                if (!avatar || TextureOptimization.ChangeKey(avatar) != key) yield break;
                watch.Restart();
            }
            foreach (var use in uses)
            {
                if (!areas.TryGetValue((use.Renderer, use.Index), out var area)) continue;
                var (world, uv) = area;
                if (world <= 1e-8f || uv <= 1e-8f) continue;
                float meters = Mathf.Sqrt(world / (uv * use.Repeat));
                if (!result.TryGetValue(use.Texture, out float most) || meters > most) result[use.Texture] = meters;
            }
            // Avatars gone since (an upload's build copy) leave the cache.
            foreach (int gone in Cache.Keys.Where(k => k != id && EditorUtility.InstanceIDToObject(k) == null).ToList()) Cache.Remove(gone);
            Cache[id] = (key, result);
        }

        private const string Baked = "My Avatar density bake";

        // The mesh as it stands (a skinned mesh posed and shaped as now), in world units, with its main UVs.
        private static (List<Vector3> World, List<Vector2> Uv, Mesh Mesh) Geometry(Renderer renderer)
        {
            Mesh mesh;
            var world = new List<Vector3>();
            if (renderer is SkinnedMeshRenderer skinned)
            {
                if (skinned.sharedMesh == null) return (null, null, null);
                mesh = new Mesh { name = Baked };
                skinned.BakeMesh(mesh);
                mesh.GetVertices(world);
                var uv = new List<Vector2>(); skinned.sharedMesh.GetUVs(0, uv);
                // The bake leaves the renderer's own scale out: only its position and rotation apply (a mesh imported at
                // scale 100 would measure ten thousand times its surface with the full matrix).
                var toWorld = SkinnedMeshBounds.BakedToWorld(skinned);
                for (int i = 0; i < world.Count; i++) world[i] = toWorld.MultiplyPoint3x4(world[i]);
                // The baked copy has the source's submeshes.
                return (world, uv, mesh);
            }
            if (!renderer.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null) return (null, null, null);
            mesh = filter.sharedMesh;
            mesh.GetVertices(world);
            for (int i = 0; i < world.Count; i++) world[i] = renderer.transform.TransformPoint(world[i]);
            var uvs = new List<Vector2>(); mesh.GetUVs(0, uvs);
            return (world, uvs, mesh);
        }

        // Surface and UV areas of the triangles of each of the renderer's submeshes asked for.
        private static void Areas(Renderer renderer, IEnumerable<int> submeshes, Dictionary<(Renderer, int), (float World, float Uv)> areas)
        {
            var shape = Geometry(renderer);
            try
            {
                if (shape.Mesh == null || shape.Uv.Count != shape.World.Count) return;
                // Arrays: a list checks itself at each of a body's million reads.
                var world = shape.World.ToArray();
                var uv = shape.Uv.ToArray();
                foreach (int submesh in submeshes)
                    if (submesh < shape.Mesh.subMeshCount) areas[(renderer, submesh)] = Areas(shape.Mesh, submesh, world, uv);
            }
            finally { if (renderer is SkinnedMeshRenderer && shape.Mesh != null) UnityEngine.Object.DestroyImmediate(shape.Mesh); }
        }

        // Surface and UV areas of one submesh's triangles.
        private static (float World, float Uv) Areas(Mesh mesh, int submesh, Vector3[] world, Vector2[] uv)
        {
            if (mesh.GetTopology(submesh) != MeshTopology.Triangles) return (0f, 0f);
            var indices = mesh.GetIndices(submesh);
            double worldArea = 0, uvArea = 0;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                worldArea += Vector3.Cross(world[b] - world[a], world[c] - world[a]).magnitude * .5;
                var u = uv[b] - uv[a]; var v = uv[c] - uv[a];
                uvArea += Math.Abs(u.x * v.y - u.y * v.x) * .5;
            }
            return ((float)worldArea, (float)uvArea);
        }
    }
}
