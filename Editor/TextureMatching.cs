using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Orbiters.Toolkit.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Orbiters.MyAvatar.Editor
{
    internal sealed class TextureSlot
    {
        public string materialName, shader, property, description, role, existingName, rendererPath, rendererKind;
        // The object holding the renderers apart from the skeleton ("Rexouium Spiky hair V2" for a hair put under the head
        // bone), else the renderer: names a material whose own name says nothing ("Material.008").
        public string owner;
        public string existingPath;
        public int existingWidth, existingHeight;
        public Material material;
        public Texture existing;
        public List<string> renderers = new List<string>();
        // Words of what holds the renderers apart from the skeleton (the objects above them and their model files), without
        // the avatar's own name: "spiky", "hair" for "Rexouium Spiky hair V2/NurbsPath.001". Those of an object or model
        // holding one or two materials name them (namingWords) like a mesh name does; the rest only tell meshes apart.
        public HashSet<string> ownerWords = new HashSet<string>(), namingWords = new HashSet<string>();
        // Renderer and material index (= submesh) pairs that draw this material, for UV layout comparison.
        public List<(Renderer renderer, int index)> parts = new List<(Renderer, int)>();
        public bool secondary, active;
        // Images bundled with an accessory fill gaps; they are not a request to replace its setup.
        public bool fillOnly;
        public string Label => materialName + " / " + description + " (" + property + ") · " + rendererPath;

        // A slot of its own over the same collections (see TextureMatching.Slots).
        internal TextureSlot Copy() => (TextureSlot)MemberwiseClone();
    }

    internal static class TextureMatching
    {
        internal const string RememberedReason = "Your earlier choice for this file on this avatar.";
        internal const string ChosenReason = "Chosen by you.";
        internal const string MissingSlotReason = "The rest of this texture set matched ";
        internal const string NoClearMatchReason = "No clear material and texture-slot match.";

        internal static bool CanAutoAssign(TextureEntry entry, TextureSlot slot) => !slot.fillOnly ||
            slot.existing && slot.existing == entry.texture ||
            !slot.existing && !slot.secondary && (entry.role == slot.role || entry.role == "unknown" || MaterialSurfaceMaps.CanAssign(entry.role, slot.property));

        /// <summary>
        /// Every texture slot of the avatar's materials, one per (material, texture property), in renderer order. Kept per
        /// avatar state (<see cref="TextureSlotCache"/>): each call hands out its own copies, whose collections are shared and
        /// must not be changed.
        /// </summary>
        internal static List<TextureSlot> Slots(MyAvatar avatar, bool includeAll = false) => TextureSlotCache.Slots(avatar, includeAll);

        // The slots of these renderers; `textures` receives, per material, the texture properties its slots read.
        internal static List<TextureSlot> Build(MyAvatar avatar, List<Renderer> renderers, bool includeAll, Dictionary<Material, TextureSlotCache.Reads> textures)
        {
            var result = new List<TextureSlot>();
            var byMaterial = new Dictionary<Material, List<TextureSlot>>();
            var owners = new Owners(avatar.transform, renderers);
            var paths = new Dictionary<Texture, string>();
            var read = new List<int>();
            var stripped = new List<string>();
            foreach (var renderer in renderers)
            {
                var (ownerWords, namingWords) = owners.Of(renderer);
                string kind = renderer is SkinnedMeshRenderer ? "skinned" : renderer is MeshRenderer ? "mesh" :
                    renderer is ParticleSystemRenderer || renderer is TrailRenderer || renderer is LineRenderer ? "effect" : "other";
                bool visible = renderer.enabled && renderer.gameObject.activeInHierarchy;
                string rendererPath = null;
                var materials = renderer.sharedMaterials;
                for (int index = 0; index < materials.Length; index++)
                {
                    var material = materials[index];
                    // Locked/optimized shaders (e.g. Poiyomi's Hidden/Locked/...) are the norm on avatars. They keep only the features
                    // that were on when locked, so slots come from the shader they were made from (hair locked with emission off
                    // still takes an emission map); applying a texture unlocks the copy.
                    if (!material || !material.shader || material.shader.name == "Hidden/InternalErrorShader") continue;
                    if (byMaterial.TryGetValue(material, out var known))
                    {
                        foreach (var slot in known)
                        {
                            if (!slot.renderers.Contains(renderer.name)) slot.renderers.Add(renderer.name);
                            if (slot.rendererKind == "effect" && kind != "effect") slot.rendererKind = kind;
                            slot.active |= visible; slot.parts.Add((renderer, index));
                            slot.ownerWords.UnionWith(ownerWords); slot.namingWords.UnionWith(namingWords);
                        }
                        continue;
                    }
                    var slots = byMaterial[material] = new List<TextureSlot>();
                    string owner = owners.Holder(renderer);
                    var shader = Orbiters.Toolkit.Editor.MaterialSurfaceMaps.OriginalShader(material) ?? material.shader;
                    string shaderName = ShaderName(material);
                    rendererPath ??= AnimationUtility.CalculateTransformPath(renderer.transform, avatar.transform);
                    read.Clear(); stripped.Clear();
                    foreach (var template in TextureSlotCache.Of(shader))
                    {
                        if (!includeAll && (!template.tex2D || template.hidden)) continue;
                        Texture texture;
                        if (material.HasProperty(template.id)) { texture = material.GetTexture(template.id); read.Add(template.id); }
                        else { texture = Orbiters.Toolkit.Editor.MaterialSurfaceMaps.StrippedTexture(material, template.property); stripped.Add("_stripped_tex_" + template.property); }
                        string path = "";
                        if (texture && !paths.TryGetValue(texture, out path)) paths[texture] = path = AssetDatabase.GetAssetPath(texture);
                        var slot = new TextureSlot { material = material, materialName = material.name,
                            shader = shaderName, property = template.property, description = template.description, role = template.role,
                            secondary = template.secondary, existing = texture, existingName = texture ? texture.name : "",
                            existingPath = path, existingWidth = texture ? texture.width : 0, existingHeight = texture ? texture.height : 0,
                            rendererPath = rendererPath, rendererKind = kind, active = visible, owner = owner };
                        slot.renderers.Add(renderer.name); slot.parts.Add((renderer, index));
                        slot.ownerWords.UnionWith(ownerWords); slot.namingWords.UnionWith(namingWords);
                        slots.Add(slot); result.Add(slot);
                    }
                    textures[material] = new TextureSlotCache.Reads { ids = read.ToArray(), strippedTags = stripped.ToArray() };
                }
            }
            return result;
        }

        // What holds each renderer: the objects above it that are not the skeleton, and the model file of its mesh.
        private sealed class Owners
        {
            private readonly Transform root, hips;
            private readonly HashSet<Transform> bones;
            private readonly List<Renderer> renderers;
            private readonly Dictionary<string, int> modelMaterials;
            private readonly Dictionary<Transform, int> heldMaterials = new Dictionary<Transform, int>();
            // The avatar's own name and those of models holding many of its materials ("Rexouium" for every part of a
            // Rexouium) say nothing about one part.
            private readonly HashSet<string> shared;

            internal Owners(Transform root, List<Renderer> renderers)
            {
                this.root = root; this.renderers = renderers;
                var animator = root.GetComponent<Animator>();
                hips = animator && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
                bones = new HashSet<Transform>(renderers.OfType<SkinnedMeshRenderer>().SelectMany(r => r.bones).Where(b => b));
                modelMaterials = renderers.Select(r => (renderer: r, model: Model(r))).Where(p => p.model != null)
                    .GroupBy(p => p.model).ToDictionary(g => g.Key, g => Materials(g.Select(p => p.renderer)));
                shared = new HashSet<string>(Identity(root.name).Concat(modelMaterials.Where(p => p.Value > 2).SelectMany(p => Identity(ModelName(p.Key)))));
            }

            internal (HashSet<string> all, HashSet<string> naming) Of(Renderer renderer)
            {
                var all = new HashSet<string>(); var naming = new HashSet<string>();
                void Add(string name, bool names)
                {
                    var words = Identity(name).Where(w => !shared.Contains(w)).ToList();
                    all.UnionWith(words); if (names) naming.UnionWith(words);
                }
                if (renderer.transform != root)
                    for (var t = renderer.transform.parent; t && t != root; t = t.parent)
                        if (!bones.Contains(t) && !(hips && hips.IsChildOf(t))) Add(t.name, Held(t) <= 2);
                string model = Model(renderer);
                if (model != null) Add(ModelName(model), modelMaterials[model] <= 2);
                return (all, naming);
            }

            // The outermost object above the renderer that is not the skeleton (an accessory put under a bone), else the renderer.
            internal string Holder(Renderer renderer)
            {
                var holder = renderer.transform;
                for (var t = renderer.transform.parent; t && t != root; t = t.parent)
                    if (!bones.Contains(t) && !(hips && hips.IsChildOf(t))) holder = t;
                return holder.name.Trim();
            }

            private int Held(Transform t)
            {
                if (!heldMaterials.TryGetValue(t, out int count))
                    heldMaterials[t] = count = Materials(renderers.Where(r => r.transform.IsChildOf(t)));
                return count;
            }

            private static int Materials(IEnumerable<Renderer> held) => held.SelectMany(r => r.sharedMaterials).Where(m => m).Distinct().Count();

            private static string ModelName(string path) => System.IO.Path.GetFileNameWithoutExtension(path);

            private static string Model(Renderer renderer)
            {
                var mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh : renderer.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
                string path = mesh ? AssetDatabase.GetAssetPath(mesh) : null;
                return !string.IsNullOrEmpty(path) && AssetImporter.GetAtPath(path) is ModelImporter ? path : null;
            }
        }

        /// <summary>
        /// A material as the user knows its part: a default name ("Material.008") says nothing, so the object holding it
        /// follows ("Material.008 · Rexouium Spiky hair V2").
        /// </summary>
        internal static string Display(TextureSlot slot) =>
            string.IsNullOrEmpty(slot.owner) || slot.owner == slot.materialName || Identity(slot.materialName).Any(w => w.IndexOf('#') < 0) ? slot.materialName : slot.materialName + " · " + slot.owner;

        // Locked shaders report the shader they were generated from (Poiyomi stores it in the OriginalShader tag).
        internal static string ShaderName(Material material)
        {
            string original = material.GetTag("OriginalShader", false);
            return string.IsNullOrEmpty(original) ? material.shader.name : original;
        }

        // Shader GUI frameworks append metadata to display names, e.g. Thry/Poiyomi "Normal Map--{reference_properties:[...]}".
        private static readonly Regex ExpandHint = new Regex(@"\s*\((?:expand|click to expand)\)|\s*\[click to expand\]", RegexOptions.IgnoreCase);

        internal static string CleanDescription(string description)
        {
            string value = description ?? "";
            int metadata = value.IndexOf("--{", StringComparison.Ordinal);
            if (metadata >= 0) value = value.Substring(0, metadata);
            return ExpandHint.Replace(value, "").Trim();
        }

        // ---- Roles -------------------------------------------------------------------------------------------

        private static readonly (string role, string[] words)[] RoleWords = {
            ("normal", new[] { "normal", "nrm", "norm", "nor", "bump", "normalmap", "bumpmap" }),
            ("emission", new[] { "emission", "emissive", "emit", "glow", "emissionmap" }),
            ("metallic", new[] { "metallic", "metal", "metalness", "metallicsmoothness", "metallicgloss" }),
            ("roughness", new[] { "roughness", "rough" }),
            ("smoothness", new[] { "smoothness", "smooth", "gloss", "glossiness" }),
            ("occlusion", new[] { "occlusion", "ao", "ambientocclusion" }),
            ("height", new[] { "height", "displacement", "disp", "parallax", "heightmap" }),
            ("specular", new[] { "specular", "spec", "specgloss" }),
            ("mask", new[] { "mask", "opacity", "alpha", "transparency" }),
            ("color", new[] { "basecolor", "basecolour", "albedo", "diffuse", "diff", "color", "colour", "col", "basemap", "maintex", "base" }),
        };

        private static readonly Dictionary<char, string> LetterRoles = new Dictionary<char, string> {
            ['d'] = "color", ['c'] = "color", ['a'] = "color", ['n'] = "normal", ['e'] = "emission", ['m'] = "metallic", ['r'] = "roughness",
            ['s'] = "smoothness", ['h'] = "height", ['o'] = "occlusion" };

        // Role of an incoming image, from its filename tokens; the last role word wins ("Normal_Emission" → emission).
        internal static string FileRole(string fileName)
        {
            if (MaterialSurfaceMaps.IsPackedFile(fileName)) return "metallic";
            var tokens = Tokens(System.IO.Path.GetFileNameWithoutExtension(fileName ?? ""), stem: false);
            string role = "unknown"; int position = -1;
            foreach (var (candidate, words) in RoleWords)
                for (int i = tokens.Count - 1; i > position; i--)
                    if (words.Contains(tokens[i]) || words.Contains(Stem(tokens[i]))) { role = candidate; position = i; break; }
            // Game-art suffix letters as the final token: Body_D / _N / _E / _M / _R / _S / _H / _O.
            if (role == "unknown" && tokens.Count > 1 && tokens[tokens.Count - 1].Length == 1 && LetterRoles.TryGetValue(tokens[tokens.Count - 1][0], out var letterRole)) role = letterRole;
            return role;
        }

        /// <summary>A name that says a map's role and nothing else ("Normal", "Albedo maps"), not a part ("HairColor").</summary>
        internal static bool RoleOnly(string name) => FileRole(name) != "unknown" && Identity(name).Count == 0;

        private static readonly Regex AsciiLettersAndDigits = new Regex("[^a-zA-Z0-9]");

        internal static string SlotRole(string property, string description)
        {
            string s = AsciiLettersAndDigits.Replace(property + " " + description, "").ToLowerInvariant();
            // Masks first: "_EmissionMask" or "_DetailMask" restrict another effect, they are not emission or detail maps.
            if (s.Contains("mask") && !s.Contains("maskmap")) return "mask";
            if (s.Contains("normal") || s.Contains("bump")) return "normal";
            if (s.Contains("emission") || s.Contains("emissive")) return "emission";
            if (s.Contains("metallic") || s.Contains("packed") || s.Contains("maskmap")) return "metallic";
            if (s.Contains("occlusion") || s.Contains("aomap")) return "occlusion";
            if (s.Contains("roughness")) return "roughness";
            if (s.Contains("smoothness") || s.Contains("gloss") && !s.Contains("specgloss")) return "smoothness";
            if (s.Contains("height") || s.Contains("parallax")) return "height";
            if (s.Contains("specular") || s.Contains("specgloss")) return "specular";
            if (s.Contains("alpha") || s.Contains("opacity")) return "mask";
            if (s.Contains("basecolor") || s.Contains("basemap") || s.Contains("maintex") || s.Contains("albedo") || s.Contains("diffuse") ||
                s.Contains("colormap") || s.StartsWith("maintexture", StringComparison.Ordinal)) return "color";
            return "unknown";
        }

        private static readonly string[] SecondaryWords = { "detail", "matcap", "rim", "distortion", "decal", "flipbook", "gradation", "sdf", "shadow", "lighting",
            "cubemap", "refl", "curve", "glitter", "dissolve", "outline", "layer", "flow", "noise", "ramp", "adjust", "sparkle", "iridescence", "backface", "vertex",
            "audiolink", "secondary", "second", "overlay", "stencil", "fur", "clearcoat", "sheen", "subsurface", "thickness", "anisotropy", "panosphere" };

        // Effect layers and extra slots; a plain texture set belongs in the primary slots.
        private static readonly Regex Numbered = new Regex(@"\d+$"), NumberedMap = new Regex(@"\d+(?:Map|Tex|Texture)$");

        internal static bool Secondary(string property, string description)
        {
            string s = (property + " " + description).ToLowerInvariant();
            return SecondaryWords.Any(s.Contains) || Numbered.IsMatch(property ?? "") || NumberedMap.IsMatch(property ?? "");
        }

        private static readonly string[] Primary = { "_MainTex", "_BaseMap", "_BaseColorMap", "_Albedo", "_BumpMap", "_NormalMap", "_EmissionMap", "_EmissiveColorMap",
            "_MetallicGlossMap", "_MochieMetallicMaps", "_OcclusionMap", "_ParallaxMap", "_SpecGlossMap", "_MaskMap" };

        private static readonly string[] ColorFamily = { "color", "emission" };
        private static readonly string[] SurfaceFamily = { "roughness", "smoothness", "specular", "occlusion" };

        private static double RoleFit(string textureRole, string slotRole)
        {
            if (textureRole == slotRole && textureRole != "unknown") return 0;
            if (ColorFamily.Contains(textureRole) && ColorFamily.Contains(slotRole)) return -1;
            if (textureRole == "unknown" && slotRole != "normal") return -.75;
            if (slotRole == "unknown" && textureRole != "normal") return -.75;
            return double.NaN;
        }

        internal static bool Compatible(string textureRole, string slotRole) => !double.IsNaN(RoleFit(textureRole, slotRole));
        internal static bool Compatible(string role, TextureSlot slot) => !double.IsNaN(RoleFit(role, slot));
        private static double RoleFit(string role, TextureSlot slot) => MaterialSurfaceMaps.CanAssign(role, slot.property) ? 0 : RoleFit(role, slot.role);

        // A metallic slot packs several maps in its channels (Standard: metallic in red, smoothness in alpha), so a single
        // roughness, smoothness, specular or occlusion image put there as it is renders wrong. Never chosen automatically;
        // the slot menu offers it apart, for an image that is already packed that way.
        internal static bool Packed(string textureRole, string slotRole) => SurfaceFamily.Contains(textureRole) && slotRole == "metallic";

        // ---- Names ------------------------------------------------------------------------------------------

        private static readonly HashSet<string> Generic = new HashSet<string>(RoleWords.SelectMany(r => r.words).Concat(new[] {
            "t", "tx", "tex", "texture", "textures", "map", "maps", "mat", "material", "materials", "png", "jpg", "jpeg", "tga", "psd", "img", "image",
            "srgb", "linear", "dx", "gl", "ogl", "packed", "orm", "arm", "mra", "rgb", "rgba", "copy", "final", "new", "default", "the", "and", "for",
            "hi", "lo", "high", "low", "res", "lod", "udim", "tile", "mesh", "tiled", "rgb", "channel", "main" }));

        // Common avatar part names that creators use interchangeably. Synonym evidence counts less than a direct match.
        private static readonly string[][] Synonyms = { new[] { "hair", "feather", "tuft", "mane" }, new[] { "eye", "iris", "pupil" }, new[] { "body", "skin" },
            new[] { "cloth", "clothe", "clothing", "outfit", "garment" }, new[] { "teeth", "tooth" }, new[] { "shoe", "boot" } };

        // Letters and digits of any script ("髪_Normal", "Cheveux_été"); a run of Chinese, Japanese or Korean is its own token.
        internal static List<string> Tokens(string value, bool stem = true) =>
            Words(value).Where(t => !t.All(char.IsDigit)).Select(t => stem ? Stem(t) : t).ToList();

        // Tokens with their numbers ("material", "002"), lower-cased. Runs of letters and digits of any script, split where a
        // lower-case letter meets an upper-case one ("bodyMap"), before the last capital of a run followed by a lower-case
        // letter ("BODYMap" -> "body", "map"), between letters and decimal digits, and where a Chinese, Japanese or Korean run
        // starts or ends. One pass: this runs for every name a drop compares.
        private static List<string> Words(string value)
        {
            var words = new List<string>();
            if (string.IsNullOrEmpty(value)) return words;
            int start = -1;
            for (int i = 0; i < value.Length; i++)
            {
                if (!WordChar(value[i]))
                {
                    if (start >= 0) { words.Add(value.Substring(start, i - start).ToLowerInvariant()); start = -1; }
                    continue;
                }
                if (start < 0) start = i;
                else if (WordBreak(value, i)) { words.Add(value.Substring(start, i - start).ToLowerInvariant()); start = i; }
            }
            if (start >= 0) words.Add(value.Substring(start).ToLowerInvariant());
            return words;
        }

        private static bool WordChar(char c)
        {
            switch (char.GetUnicodeCategory(char.ToLowerInvariant(c)))
            {
                case UnicodeCategory.UppercaseLetter: case UnicodeCategory.LowercaseLetter: case UnicodeCategory.TitlecaseLetter:
                case UnicodeCategory.ModifierLetter: case UnicodeCategory.OtherLetter:
                case UnicodeCategory.DecimalDigitNumber: case UnicodeCategory.LetterNumber: case UnicodeCategory.OtherNumber:
                    return true;
                default: return false;
            }
        }

        private static bool Letter(UnicodeCategory c) => c <= UnicodeCategory.OtherLetter;

        // Between two word characters at i - 1 and i.
        private static bool WordBreak(string value, int i)
        {
            char before = value[i - 1], at = value[i];
            UnicodeCategory b = char.GetUnicodeCategory(before), a = char.GetUnicodeCategory(at);
            if (b == UnicodeCategory.LowercaseLetter && a == UnicodeCategory.UppercaseLetter) return true;
            if (b == UnicodeCategory.UppercaseLetter && a == UnicodeCategory.UppercaseLetter && i + 1 < value.Length &&
                char.GetUnicodeCategory(value[i + 1]) == UnicodeCategory.LowercaseLetter) return true;
            if (Letter(b) && a == UnicodeCategory.DecimalDigitNumber || b == UnicodeCategory.DecimalDigitNumber && Letter(a)) return true;
            return Wordless(before) != Wordless(at);
        }

        // Chinese, Japanese and Korean are written without spaces between words.
        private static bool Wordless(char c) => c >= '\u3040' && c <= '\u30FF' || c >= '\u31F0' && c <= '\u31FF' || c >= '\u3400' && c <= '\u4DBF' ||
            c >= '\u4E00' && c <= '\u9FFF' || c >= '\uAC00' && c <= '\uD7AF' || c == '\u3005';
        private static bool Ideograph(char c) => c >= '\u3400' && c <= '\u4DBF' || c >= '\u4E00' && c <= '\u9FFF' || c == '\u3005';

        private static string Stem(string token) => token.Length > 3 && token.EndsWith("s", StringComparison.Ordinal) && !token.EndsWith("ss", StringComparison.Ordinal) &&
            !token.EndsWith("is", StringComparison.Ordinal) && !token.EndsWith("us", StringComparison.Ordinal) ? token.Substring(0, token.Length - 1) : token;

        // One ideograph is already a word ("髪" hair, "体" body). A word with its number is a name of its own, generic words
        // included: "Material.002" is "material#2", which ties "hair_Material.002_Normal" to that material and not to
        // "Material.001". Map words with a number ("Normal 1", "Height_4") are copies, not names.
        private static HashSet<string> Identity(string name)
        {
            var words = Words(name);
            var identity = new HashSet<string>(words.Where(t => !t.All(char.IsDigit)).Select(Stem).Where(t => (t.Length > 1 || Ideograph(t[0])) && !Generic.Contains(t)));
            for (int i = 0; i + 1 < words.Count; i++)
                if (words[i].Length > 1 && !words[i].All(char.IsDigit) && words[i + 1].All(char.IsDigit) && !RoleWords.Any(r => r.words.Contains(words[i])))
                    identity.Add(Stem(words[i]) + "#" + (words[i + 1].TrimStart('0') is var number && number.Length > 0 ? number : "0"));
            return identity;
        }

        // Common part names, for avatars whose materials are named otherwise ("Material.001"). Synonyms extend them.
        private static readonly string[] PartWords = { "body", "head", "face", "hair", "eye", "teeth", "tongue", "mouth", "ear", "tail", "horn", "wing",
            "hand", "leg", "arm", "foot", "feet", "paw", "fur", "nail", "claw", "lash", "cloth", "shirt", "pant", "shoe", "hat", "jacket" };

        /// <summary>
        /// Whether a folder's name names a part of the avatar: a word of its materials, meshes or objects, or a common part
        /// name ("Hair", "Body_Textures"). Read on any thread once made.
        /// </summary>
        internal static Func<string, bool> NamesPart(List<TextureSlot> slots)
        {
            var words = new HashSet<string>(PartWords);
            foreach (var slot in slots)
            {
                words.UnionWith(Identity(slot.materialName));
                foreach (var renderer in slot.renderers) words.UnionWith(Identity(renderer));
                words.UnionWith(slot.namingWords);
            }
            words.RemoveWhere(w => w.IndexOf('#') >= 0);
            return name => Identity(name).Any(word => word.IndexOf('#') < 0 && Best(word, words) >= 1);
        }

        // 1 for equal tokens or a prefix of at least three letters ("bodymatt" ~ "body", "ulti" ~ "ultiv"), 0.6 for synonyms.
        // Names written without spaces match when one contains the other ("髪" ~ "髪の毛"), 0.6 when they share most of
        // the shorter one's ideographs ("前髪" ~ "髪の毛").
        private static double Similarity(string a, string b)
        {
            if (a == b) return 1;
            // Numbered names match only exactly ("material#2" is neither "material#21" nor "material").
            if (a.IndexOf('#') >= 0 || b.IndexOf('#') >= 0) return 0;
            if (Math.Min(a.Length, b.Length) >= 3 && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal))) return 1;
            if (a.Any(Wordless) || b.Any(Wordless))
            {
                if (a.Contains(b) || b.Contains(a)) return 1;
                var shorter = (a.Length <= b.Length ? a : b).Where(Ideograph).Distinct().ToList();
                string longer = a.Length <= b.Length ? b : a;
                return shorter.Count > 0 && shorter.Count(longer.Contains) * 2 >= shorter.Count ? .6 : 0;
            }
            foreach (var group in Synonyms) if (group.Any(a.StartsWith) && group.Any(b.StartsWith)) return .6;
            return 0;
        }

        // Main, normal, emission, metallic, occlusion and other well-known maps first, then any slot whose role is known.
        internal static int Commonness(TextureSlot slot) => Primary.Contains(slot.property) ? 2 : slot.role != "unknown" ? 1 : 0;

        private static double Best(string token, IEnumerable<string> bag) => bag.Select(b => Similarity(token, b)).DefaultIfEmpty(0).Max();

        // Identities of names (without extension) starting with an export prefix: leading words names of different sets share
        // (the next words differ), when they are a name of two words or more or start three sets or more. A single shared
        // word ("Hair_Front", "Hair_Back") still names the part. The names come from the dropped files and from the images
        // already in the avatar's slots, so a drop of one set ("<model> hairs for substance_EyeMatt.001_…") still finds the
        // prefix it shares with the sets already there ("…_MiscMatt.001_…"). Within one prefix, words its sets all share in
        // part ("Matt" and ".001" of "EyeMatt.001", "MiscMatt.001") do not tell them apart either: "Eye" and "Misc" do.
        //
        // Two names share exactly their first k words when they part at a node of depth k of the tree of word lists, so each
        // node with several branches looks at its names once instead of every pair of names being compared.
        private static Dictionary<string, HashSet<string>> ExportIdentities(IEnumerable<string> names)
        {
            var list = names.Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
            var words = list.Select(Words).ToList();
            var rests = new Dictionary<(int name, int skip), HashSet<string>>();
            HashSet<string> Rest(int name, int skip)
            {
                if (!rests.TryGetValue((name, skip), out var rest)) rests[(name, skip)] = rest = Identity(string.Join(" ", words[name].Skip(skip)));
                return rest;
            }
            string Sorted(HashSet<string> set) => string.Join(" ", set.OrderBy(w => w, StringComparer.Ordinal));
            var root = new PrefixNode(0);
            for (int n = 0; n < list.Count; n++)
            {
                var node = root;
                foreach (var word in words[n])
                {
                    if (!node.children.TryGetValue(word, out var child)) node.children[word] = child = new PrefixNode(node.depth + 1);
                    node = child; node.names.Add(n);
                }
            }
            // A node's sets: the rests of names under it that part there from a name with another rest. Files of one set
            // ("…EyeMatt_BaseColor", "…EyeMatt_Normal") differ only by their map.
            var stack = new Stack<(PrefixNode node, string key)>();
            foreach (var pair in root.children) stack.Push((pair.Value, pair.Key));
            while (stack.Count > 0)
            {
                var (node, key) = stack.Pop();
                foreach (var pair in node.children) stack.Push((pair.Value, key + " " + pair.Key));
                if (node.children.Count < 2) continue;
                var parting = new List<(string branch, string set)>();
                foreach (int n in node.names)
                {
                    if (words[n].Count == node.depth) continue;
                    var rest = Rest(n, node.depth);
                    if (rest.Count > 0) parting.Add((words[n][node.depth], Sorted(rest)));
                }
                var total = new Dictionary<string, int>();
                var perBranch = new Dictionary<string, int>();
                var inBranch = new Dictionary<(string, string), int>();
                foreach (var (branch, set) in parting)
                {
                    total[set] = total.TryGetValue(set, out int t) ? t + 1 : 1;
                    perBranch[branch] = perBranch.TryGetValue(branch, out int b) ? b + 1 : 1;
                    inBranch[(branch, set)] = inBranch.TryGetValue((branch, set), out int i) ? i + 1 : 1;
                }
                foreach (var (branch, set) in parting)
                {
                    int others = parting.Count - perBranch[branch], othersAlike = total[set] - inBranch[(branch, set)];
                    if (othersAlike < others) node.sets.Add(set);
                }
                node.key = key;
                node.export = node.sets.Count >= 3 || node.sets.Count > 0 && Identity(key).Count >= 2;
            }
            var result = new Dictionary<string, HashSet<string>>();
            var family = new Dictionary<string, string>();
            for (int n = 0; n < list.Count; n++)
            {
                // The longest export prefix shorter than the name.
                PrefixNode export = null;
                var node = root;
                for (int k = 0; k + 1 < words[n].Count; k++)
                {
                    node = node.children[words[n][k]];
                    if (node.export) export = node;
                }
                if (export == null) continue;
                var rest = Rest(n, export.depth);
                if (rest.Count == 0) continue;
                result[list[n]] = rest; family[list[n]] = export.key;
            }
            foreach (var members in family.GroupBy(f => f.Value))
            {
                var sets = members.Select(m => string.Join(" ", result[m.Key].OrderBy(w => w, StringComparer.Ordinal))).Distinct().ToList();
                var shared = new HashSet<string>(sets.SelectMany(set => set.Split(' ')).GroupBy(w => w).Where(g => g.Count() >= 2).Select(g => g.Key));
                foreach (var member in members)
                {
                    var kept = new HashSet<string>(result[member.Key].Where(w => !shared.Contains(w)));
                    if (kept.Count > 0) result[member.Key] = kept;
                }
            }
            return result;
        }

        private sealed class PrefixNode
        {
            public readonly int depth;
            public readonly Dictionary<string, PrefixNode> children = new Dictionary<string, PrefixNode>();
            // Names whose first `depth` words are this node's.
            public readonly List<int> names = new List<int>();
            public readonly HashSet<string> sets = new HashSet<string>();
            public string key;
            public bool export;
            public PrefixNode(int depth) { this.depth = depth; }
        }

        // ---- Matching ---------------------------------------------------------------------------------------

        private sealed class Candidate { public TextureSlot slot; public double evidence, home, score; }

        // My Avatar's own files (drop folders, material copies): where it put something says nothing of what it is.
        private const string Generated = "Assets/Orbiters/MyAvatar/";

        // The folder of a project file that can say which part it belongs to, else null: not My Avatar's own folders, not
        // the project's root folders, not Unity's built-in resources.
        private static string Home(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath) || assetPath.StartsWith(Generated, StringComparison.Ordinal) ||
                !assetPath.StartsWith("Assets/", StringComparison.Ordinal) && !assetPath.StartsWith("Packages/", StringComparison.Ordinal)) return null;
            string folder = System.IO.Path.GetDirectoryName(assetPath).Replace('\\', '/');
            return folder == "Assets" || folder == "Packages" ? null : folder;
        }

        // The folders of each material's own files: the material, the meshes drawing it, the images in its slots.
        private static Dictionary<Material, HashSet<string>> Homes(IEnumerable<IGrouping<Material, TextureSlot>> materials)
        {
            var homes = new Dictionary<Material, HashSet<string>>();
            foreach (var group in materials)
            {
                var set = homes[group.Key] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                void Add(string path) { string folder = Home(path); if (folder != null) set.Add(folder); }
                Add(AssetDatabase.GetAssetPath(group.Key));
                foreach (var slot in group) Add(slot.existingPath);
                foreach (var (renderer, _) in group.First().parts)
                {
                    if (!renderer) continue;
                    var mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh : renderer.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
                    if (mesh) Add(AssetDatabase.GetAssetPath(mesh));
                }
            }
            return homes;
        }

        // The folders a dropped project image lies in that can say whose it is: its own and the one holding it (an item's
        // "textures" folder and the item's folder), never Assets itself or what is further up.
        private static List<string> SourceFolders(TextureEntry texture)
        {
            var folders = new List<string>();
            const string asset = "asset:";
            if (texture.sourceKey == null || !texture.sourceKey.StartsWith(asset, StringComparison.Ordinal)) return folders;
            for (string folder = Home(AssetDatabase.GUIDToAssetPath(texture.sourceKey.Substring(asset.Length))); folder != null && folder.IndexOf('/') > 0 && folders.Count < 2;
                 folder = System.IO.Path.GetDirectoryName(folder).Replace('\\', '/'))
                folders.Add(folder);
            return folders;
        }

        // Default material names: "Material.002" names one material. Other generic words with a number ("IMG_0398", "Height_4")
        // are camera, export or copy numbers.
        private static readonly HashSet<string> MaterialNames = new HashSet<string> { "material", "mat" };

        // Words of the names cameras, phones and image editors give ("IMG_0398", "DSC_0042", "Untitled-1", "New Layer copy").
        private static readonly HashSet<string> Meaningless = new HashSet<string> { "img", "image", "images", "dsc", "dscn", "dscf", "pxl", "photo",
            "pic", "screenshot", "untitled", "unnamed", "new", "copy", "export", "file", "download", "whatsapp", "edited", "texture", "tex", "layer" };

        /// <summary>A name that says nothing of a part: only map, generic or camera words and numbers ("base 2", "IMG_0398").</summary>
        internal static bool Nameless(string fileName) => Nameless(Identity(System.IO.Path.GetFileNameWithoutExtension(fileName ?? "")));

        private static bool Nameless(IEnumerable<string> identity) => identity.All(w =>
        {
            int number = w.IndexOf('#');
            string word = number < 0 ? w : w.Substring(0, number);
            return Meaningless.Contains(word) || number > 0 && Generic.Contains(word);
        });

        internal static void Match(List<TextureEntry> textures, List<TextureSlot> slots, Dictionary<Texture2D, TextureStats> stats, Dictionary<string, List<TextureMemory.Slot>> memory)
        {
            var materials = slots.GroupBy(s => s.material).ToList();
            // A mesh name identifies a material only when that mesh has one or two materials ("HairFrontMesh"), not a whole-avatar "Body".
            var materialsPerRenderer = slots.SelectMany(s => s.renderers.Select(r => (r, s.material))).Distinct().GroupBy(p => p.r).ToDictionary(g => g.Key, g => g.Count());
            // So does an object or model file holding the mesh with one or two materials ("Spiky hair" above "NurbsPath.001").
            // Each name is tokenized once per call; these sets are shared and only read.
            var identityOf = new Dictionary<string, HashSet<string>>();
            HashSet<string> IdentityOf(string name)
            {
                name ??= "";
                if (!identityOf.TryGetValue(name, out var known)) identityOf[name] = known = Identity(name);
                return known;
            }
            var nameBag = materials.ToDictionary(g => g.Key, g => new HashSet<string>(IdentityOf(g.Key.name)
                .Concat(g.First().renderers.Where(r => materialsPerRenderer[r] <= 2).SelectMany(IdentityOf)).Concat(g.First().namingWords)));
            // Every mesh name still adds a little evidence: shared by all of a mesh's materials, it only separates meshes.
            var meshBag = materials.ToDictionary(g => g.Key, g => new HashSet<string>(g.First().renderers.SelectMany(IdentityOf).Concat(g.First().ownerWords)));
            // An image an earlier drop copied in only shows where that drop's guess put it: its name is no evidence there, or
            // a wrong guess would pull the same files back on every drop ("hair_Material.002_Normal" left on the body's
            // MiscMatt by a drop that missed the hair). Slots you chose for a file are remembered and keep theirs.
            var byName = new Dictionary<(string material, string shader, string property), List<TextureSlot>>();
            foreach (var slot in slots)
            {
                if (!byName.TryGetValue((slot.materialName, slot.shader, slot.property), out var named)) byName[(slot.materialName, slot.shader, slot.property)] = named = new List<TextureSlot>();
                named.Add(slot);
            }
            var chosen = new HashSet<TextureSlot>(memory.Values.SelectMany(m => m)
                .SelectMany(m => byName.TryGetValue((m.material, m.shader, m.property), out var named) ? named : Enumerable.Empty<TextureSlot>()));
            // So is a project image a drop put in its own material copy without copying the image ("…_EyeMatt_BaseColor" used
            // from its folder): it is among the files dropped again.
            var dropping = new HashSet<Texture>(textures.Where(t => t.texture).Select(t => (Texture)t.texture));
            bool Guessed(TextureSlot s) => TextureImport.Dropped(s.existingPath) || s.existing && dropping.Contains(s.existing) && TextureImport.DropMaterial(s.material);
            var shown = slots.ToDictionary(s => s, s => Guessed(s) && !chosen.Contains(s) ? "" : s.existingName);
            // Export prefixes (see ExportIdentities), found among the dropped files and the images in the slots.
            string Bare(TextureEntry t) => System.IO.Path.GetFileNameWithoutExtension(t.fileName ?? "");
            var exported = ExportIdentities(textures.Select(Bare).Concat(shown.Values));
            // Shared and only read, like IdentityOf's.
            var namedOf = new Dictionary<string, HashSet<string>>();
            HashSet<string> Named(string name)
            {
                name ??= "";
                if (!namedOf.TryGetValue(name, out var known)) namedOf[name] = known = exported.TryGetValue(name, out var export) ? export : Identity(name);
                return known;
            }
            var contextBag = materials.ToDictionary(g => g.Key, g => new HashSet<string>(g.SelectMany(s => Named(shown[s]))));
            // Hidden objects (disabled variants, toggled outfits) neither receive a set first nor dilute evidence for visible ones.
            var visible = materials.Where(g => g.Any(s => s.active)).Select(g => g.Key).ToList();
            var slotBag = slots.ToDictionary(s => s, s => Named(shown[s]));
            // Tokens shared by most of the dropped files (a common export prefix) do not tell files apart, nor do the words
            // several sets start with ("<model> hairs for substance_EyeMatt…", "…_MiscMatt…"): what follows does.
            // The folders a file was found in name it too ("Hair/BaseColor.png" in a pack with one folder per part).
            var identities = textures.ToDictionary(t => t, t => new HashSet<string>(string.IsNullOrEmpty(t.folder) ? Named(Bare(t)) : Named(Bare(t)).Concat(IdentityOf(t.folder))));
            if (textures.Count >= 4)
                foreach (var common in identities.Values.SelectMany(i => i).GroupBy(w => w).Where(g => g.Count() > textures.Count / 2).Select(g => g.Key).ToList())
                    foreach (var identity in identities.Values) identity.Remove(common);

            // What a slot's names and texts are, worked out once for every file.
            var lowered = new Dictionary<string, string>();
            var shownTokens = new Dictionary<string, List<string>>();
            var slotText = new Dictionary<TextureSlot, string>();
            foreach (var name in shown.Values)
                if (!lowered.ContainsKey(name)) { lowered[name] = name.ToLowerInvariant(); shownTokens[name] = Tokens(name, stem: false); }
            foreach (var slot in slots) slotText[slot] = (slot.property + " " + slot.description).ToLowerInvariant();

            // Where a dropped project image lies: in the folder of a part's own model, material or images (an accessory's
            // "textures" beside its model), it is that part's, whatever its name ("base 2.jpg"). A folder several materials
            // share counts for each of them as much as a word they share.
            var sources = textures.ToDictionary(t => t, SourceFolders);
            var homes = sources.Values.Any(f => f.Count > 0) ? Homes(materials) : null;
            var homeWeight = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            double HomeWeight(string folder)
            {
                if (homeWeight.TryGetValue(folder, out double value)) return value;
                int count = visible.Count(m => homes[m].Contains(folder));
                if (count == 0) count = homes.Count(p => p.Value.Contains(folder));
                return homeWeight[folder] = count == 0 ? 0 : 1.0 / count;
            }

            var linked = new List<TextureEntry>();
            var grouped = new List<TextureEntry>();
            var layout = new UvLayouts();
            foreach (var texture in textures)
            {
                var remembered = TextureMemory.Find(memory, texture, slots);
                if (remembered.Count > 0)
                {
                    Assign(texture, remembered[0], 1f, RememberedReason);
                    foreach (var extra in remembered.Skip(1)) linked.Add(Link(texture, extra, RememberedReason));
                    continue;
                }
                var identity = identities[texture];
                // A default material name with its number ("Material.002") names one material: a set made for one this avatar
                // doesn't have (a part since removed) is not guessed onto another part.
                string missing = identity.FirstOrDefault(w => w.IndexOf('#') > 0 && MaterialNames.Contains(w.Substring(0, w.IndexOf('#'))) &&
                    !materials.Any(g => nameBag[g.Key].Contains(w) || contextBag[g.Key].Contains(w)));
                if (missing != null)
                {
                    string word = missing.Substring(0, missing.IndexOf('#'));
                    texture.reason = "Made for a material named “" + char.ToUpperInvariant(word[0]) + word.Substring(1) + "." + missing.Substring(missing.IndexOf('#') + 1).PadLeft(3, '0') +
                                     "”, which this avatar doesn't have. Choose a slot below.";
                    continue;
                }
                // A token that appears on many materials (a base or author name) is weak evidence for any one of them.
                var weight = identity.ToDictionary(w => w, w => {
                    bool Mentions(Material m) => Best(w, nameBag[m]) > 0 || Best(w, contextBag[m]) > 0;
                    int count = visible.Count(Mentions);
                    if (count == 0) count = materials.Count(g => Mentions(g.Key));
                    return count == 0 ? 0 : 1.0 / count; });
                // Bags are shared by the slots of a material, and by the slots showing one name: each is weighed once.
                var evidenceOf = new Dictionary<HashSet<string>, double>();
                double Evidence(HashSet<string> bag)
                {
                    if (!evidenceOf.TryGetValue(bag, out double value)) evidenceOf[bag] = value = identity.Sum(w => weight[w] * Best(w, bag));
                    return value;
                }
                string bare = System.IO.Path.GetFileNameWithoutExtension(texture.fileName), plainName = bare.ToLowerInvariant();
                var fileTokens = Tokens(bare, stem: false);
                var variantOf = new Dictionary<string, bool>();
                bool Variant(string name)
                {
                    if (!variantOf.TryGetValue(name, out bool value)) variantOf[name] = value = VariantOf(fileTokens, shownTokens[name]);
                    return value;
                }
                string file = texture.fileName.ToLowerInvariant();
                var fileSecondary = SecondaryWords.Where(file.Contains).ToList();
                // The folder is evidence only for the one material it points at more than at any other: a folder several parts
                // share equally (an avatar's "Textures") leads nowhere.
                Material leader = null;
                double lead = 0;
                var found = sources[texture];
                if (homes != null && found.Count > 0)
                {
                    var leads = materials.Select(g => (material: g.Key, value: found.Where(homes[g.Key].Contains).Select(HomeWeight).DefaultIfEmpty(0).Max()))
                        .Where(p => p.value > 0).OrderByDescending(p => p.value).Take(2).ToList();
                    if (leads.Count == 1 || leads.Count == 2 && leads[0].value > leads[1].value) (leader, lead) = leads[0];
                }
                double HomeOf(Material material) => material == leader ? lead : 0;
                var ranked = new List<Candidate>();
                Candidate best = null;
                foreach (var slot in slots)
                {
                    if (!CanAutoAssign(texture, slot)) continue;
                    double fit = RoleFit(texture.role, slot);
                    if (double.IsNaN(fit)) continue;
                    double home = HomeOf(slot.material) * 2;
                    double evidence = Evidence(slotBag[slot]) * 3 + Evidence(nameBag[slot.material]) * 3 + Evidence(contextBag[slot.material]) * 1.5 + Evidence(meshBag[slot.material]) + home;
                    string current = shown[slot];
                    if (lowered[current] == plainName) evidence += 10;
                    // A variant of the texture now in the slot keeps its whole name and adds to it ("Body_BaseMap" ->
                    // "Body_BaseMap_Green"): the strongest sign short of the same name.
                    else if (Variant(current)) evidence += 8;
                    var candidate = new Candidate { slot = slot, evidence = evidence, home = home, score = evidence + fit + Preference(fileSecondary, slotText[slot], slot) };
                    ranked.Add(candidate);
                    if (best == null || candidate.score > best.score) best = candidate;
                }
                // Every candidate, for a guess made without a clear match.
                var all = ranked;
                // Only candidates within .5 of the best can join its group or rival it: the rest is never sorted.
                if (best != null) ranked = ranked.Where(c => best.score - c.score < .5).OrderByDescending(c => c.score).ToList();
                if (best == null && slots.Any(s => Packed(texture.role, s.role)))
                { texture.reason = $"No {texture.role} slot here: metallic maps pack metallic and smoothness in their channels. Choose a slot below if this image is packed that way."; continue; }
                // A guess is a suggestion only when something points at its material more than at any other: without evidence
                // (only the kind of map), or with another material as likely, the slot menu offers every part alike.
                if (best == null || best.evidence < 1)
                {
                    texture.reason = NoClearMatchReason + (Nameless(Identity(bare).Concat(IdentityOf(texture.folder))) ? " Its name does not say where it goes." : "") + " Choose a slot below.";
                    if (best != null && best.evidence > 0 && !all.Any(c => c.slot.material != best.slot.material && c.evidence >= best.evidence)) Suggest(texture, best.slot);
                    continue;
                }
                // Parts of one mesh that share a UV layout (colour variants of the same strands, for example) are one target:
                // a single texture set covers all of them.
                var group = ranked.Skip(1).Where(c => best.score - c.score < .5 && c.slot.property == best.slot.property && c.slot.material != best.slot.material &&
                    layout.Siblings(best.slot, c.slot)).ToList();
                // Slots currently showing the same texture are one target too: replacing it everywhere is expected.
                var rival = ranked.Skip(1).FirstOrDefault(c => !group.Contains(c) && !(best.slot.existing && c.slot.existing == best.slot.existing));
                if (rival != null && best.score - rival.score < .5)
                {
                    texture.reason = rival.slot.material == best.slot.material
                        ? $"Probably {best.slot.materialName}, but its {best.slot.description} and {rival.slot.description} slots are about as likely."
                        : $"Probably {best.slot.materialName}, but {rival.slot.materialName} is about as likely.";
                    Suggest(texture, best.slot); continue;
                }
                Assign(texture, best.slot, (float)Math.Min(.99, .9 + best.evidence / 100), "Matched " + best.slot.materialName + " / " + best.slot.description +
                    (best.evidence - best.home < 1 ? ": it is in the folder of its model and materials." : " by name."));
                foreach (var member in group) grouped.Add(Link(texture, member.slot, "Shares its mesh and UV layout with " + best.slot.materialName + "."));
            }
            SeparateEmission(textures, slots, stats);
            RejectConflicts(textures);
            // Files that share a name stem are one exported set ("Hair_Normal", "Hair_BaseColor"): an undecided member follows
            // the material its siblings matched, when that material has a free compatible slot.
            foreach (var texture in textures.Where(t => !t.material && identities[t].Count > 0).ToList())
            {
                bool SameSet(TextureEntry other) => other != texture && identities[other].SetEquals(identities[texture]);
                var siblings = textures.Where(t => t.material && SameSet(t)).Select(t => t.material)
                    .Concat(grouped.Where(g => textures.Any(t => t.texture == g.texture && SameSet(t))).Select(g => g.material)).Distinct().ToList();
                if (siblings.Count == 0) continue;
                // Siblings on several materials must be one layout group (see above); otherwise the set's home is unclear.
                var home = slots.First(s => s.material == siblings[0]);
                if (siblings.Skip(1).Any(m => !layout.Siblings(home, slots.First(s => s.material == m)))) continue;
                var targets = siblings.Select(m => slots.Where(s => s.material == m && CanAutoAssign(texture, s) && Compatible(texture.role, s) && !textures.Concat(grouped).Any(t => t.material == s.material && t.property == s.property))
                    .OrderByDescending(s => RoleFit(texture.role, s) + Preference(texture, s)).FirstOrDefault())
                    .Where(t => t != null && RoleFit(texture.role, t) + Preference(texture, t) > -1).ToList();
                if (targets.Count > 0)
                {
                    Assign(texture, targets[0], .93f, "Same texture set as the other " + string.Join(" ", identities[texture]) + " files on " + targets[0].materialName + ".");
                    foreach (var extra in targets.Skip(1)) grouped.Add(Link(texture, extra, "Same texture set, and shares its mesh and UV layout with " + targets[0].materialName + "."));
                }
                else
                {
                    // Locked/optimized shaders only keep the features that were enabled, so the slot may simply not exist yet.
                    texture.suggestedMaterialName = siblings[0].name; texture.suggestedProperty = null;
                    texture.reason = MissingSlotReason + string.Join(", ", siblings.Select(m => m.name)) + ", which has no free " + texture.role + " slot. Enable that feature on the material (unlock its shader if it is locked), then drop again, or choose a slot below.";
                }
            }
            // Layout-group members only fill slots nothing else targets.
            foreach (var member in grouped)
                if (!textures.Concat(linked).Any(t => t.material == member.material && t.property == member.property)) linked.Add(member);
            // Propagate each confident match to other slots of the same kind that currently use the texture being replaced.
            foreach (var texture in textures.Concat(linked).Where(t => t.material && !t.applied).ToList())
            {
                var slot = slots.FirstOrDefault(s => s.material == texture.material && s.property == texture.property);
                if (slot?.existing == null) continue;
                foreach (var other in slots.Where(s => s != slot && s.existing == slot.existing && s.role == slot.role &&
                    CanAutoAssign(texture, s) &&
                    !textures.Concat(linked).Any(t => t.material == s.material && t.property == s.property)))
                    linked.Add(Link(texture, other, "Replaces " + slot.existingName + " here too, like on " + slot.materialName + "."));
            }
            textures.AddRange(linked);
        }

        // Tokens without stems of the file name and of the name now in the slot.
        private static bool VariantOf(List<string> fileTokens, List<string> existingTokens)
        {
            if (existingTokens.Count == 0 || existingTokens.All(Generic.Contains)) return false;
            return fileTokens.Count > existingTokens.Count && existingTokens.All(fileTokens.Contains);
        }

        private static double Preference(TextureEntry texture, TextureSlot slot)
        {
            string file = texture.fileName.ToLowerInvariant();
            return Preference(SecondaryWords.Where(file.Contains).ToList(), (slot.property + " " + slot.description).ToLowerInvariant(), slot);
        }

        // fileSecondary: the secondary words in the lower-cased file name; slotText: the slot's lower-cased property and description.
        private static double Preference(List<string> fileSecondary, string slotText, TextureSlot slot)
        {
            double value = 0;
            if (slot.secondary && !fileSecondary.Any(slotText.Contains)) value -= 2.5;
            else if (Primary.Contains(slot.property)) value += .5;
            if (slot.existing) value += .3;
            if (slot.rendererKind == "effect") value -= 1.5;
            if (!slot.active) value -= 3;
            return value;
        }

        // Coarse UV coverage per mesh submesh; two submeshes of one mesh with nearly the same coverage share a layout.
        private sealed class UvLayouts
        {
            private const int Size = 32;
            private readonly Dictionary<(Mesh, int), bool[]> cache = new Dictionary<(Mesh, int), bool[]>();

            internal bool Siblings(TextureSlot a, TextureSlot b)
            {
                foreach (var (renderer, indexA) in a.parts)
                foreach (var (other, indexB) in b.parts)
                {
                    if (renderer != other) continue;
                    var mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh : (renderer.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null);
                    if (!mesh || indexA >= mesh.subMeshCount || indexB >= mesh.subMeshCount) continue;
                    bool[] first = Grid(mesh, indexA), second = Grid(mesh, indexB);
                    int both = 0, countA = 0, countB = 0;
                    for (int i = 0; i < first.Length; i++) { if (first[i]) countA++; if (second[i]) countB++; if (first[i] && second[i]) both++; }
                    if (Math.Min(countA, countB) > 0 && both >= .8 * Math.Max(countA, countB)) return true;
                }
                return false;
            }

            // The cells each triangle covers, not just its corners: complementary halves of an atlas stay apart. A tiled
            // triangle moves into the 0–1 square as a whole, so a corner at exactly 1 is never folded back onto 0.
            private bool[] Grid(Mesh mesh, int submesh)
            {
                if (cache.TryGetValue((mesh, submesh), out var grid)) return grid;
                grid = new bool[Size * Size];
                var uv = new List<Vector2>();
                mesh.GetUVs(0, uv);
                var indices = uv.Count > 0 ? mesh.GetIndices(submesh) : Array.Empty<int>();
                var topology = mesh.GetTopology(submesh);
                int corners = topology == MeshTopology.Triangles ? 3 : topology == MeshTopology.Quads ? 4 : 1;
                for (int i = 0; i + corners <= indices.Length; i += corners)
                {
                    bool valid = true;
                    for (int c = i; c < i + corners; c++) valid &= indices[c] < uv.Count;
                    if (!valid) continue;
                    var first = uv[indices[i]];
                    if (corners == 1) { Cover(grid, first, first, first); continue; }
                    Cover(grid, first, uv[indices[i + 1]], uv[indices[i + 2]]);
                    if (corners == 4) Cover(grid, first, uv[indices[i + 2]], uv[indices[i + 3]]);
                }
                return cache[(mesh, submesh)] = grid;
            }

            private static void Cover(bool[] grid, Vector2 a, Vector2 b, Vector2 c)
            {
                var tile = new Vector2(Mathf.Floor((a.x + b.x + c.x) / 3), Mathf.Floor((a.y + b.y + c.y) / 3));
                a = (a - tile) * Size; b = (b - tile) * Size; c = (c - tile) * Size;
                int Cell(float v) => Mathf.Clamp(Mathf.FloorToInt(v), 0, Size - 1);
                // Corners always count, so triangles smaller than a cell still leave a mark.
                grid[Cell(a.y) * Size + Cell(a.x)] = grid[Cell(b.y) * Size + Cell(b.x)] = grid[Cell(c.y) * Size + Cell(c.x)] = true;
                float Side(Vector2 p, Vector2 q, Vector2 r) => (q.x - p.x) * (r.y - p.y) - (q.y - p.y) * (r.x - p.x);
                float area = Side(a, b, c);
                if (Mathf.Abs(area) < 1e-6f) return;
                for (int y = Cell(Mathf.Min(a.y, Mathf.Min(b.y, c.y))), yEnd = Cell(Mathf.Max(a.y, Mathf.Max(b.y, c.y))); y <= yEnd; y++)
                for (int x = Cell(Mathf.Min(a.x, Mathf.Min(b.x, c.x))), xEnd = Cell(Mathf.Max(a.x, Mathf.Max(b.x, c.x))); x <= xEnd; x++)
                {
                    var center = new Vector2(x + .5f, y + .5f);
                    float u = Side(b, c, center) / area, v = Side(c, a, center) / area, w = Side(a, b, center) / area;
                    if (u > 0 && v > 0 && w > 0) grid[y * Size + x] = true;
                }
            }
        }

        private static TextureEntry Link(TextureEntry source, TextureSlot slot, string reason)
        {
            var entry = new TextureEntry { texture = source.texture, sourceKey = source.sourceKey, fileName = source.fileName, folder = source.folder, role = source.role };
            Assign(entry, slot, source.confidence > 0 ? source.confidence : .95f, reason);
            return entry;
        }

        private static void Suggest(TextureEntry texture, TextureSlot slot) { texture.suggestedMaterialName = slot.materialName; texture.suggestedProperty = slot.property; }

        private static void Assign(TextureEntry texture, TextureSlot slot, float confidence, string reason)
        {
            texture.material = slot.material; texture.property = slot.property; texture.confidence = confidence;
            texture.suggestedMaterialName = slot.materialName; texture.suggestedProperty = slot.property; texture.reason = reason;
        }

        // Two colour images aimed at one colour slot, where exactly one is mostly black with bright details and the
        // material has a free emission slot: the dark one is the emission map (e.g. Eyes_BaseColor vs Eyes_BaseColor3).
        private static void SeparateEmission(List<TextureEntry> textures, List<TextureSlot> slots, Dictionary<Texture2D, TextureStats> stats)
        {
            foreach (var group in textures.Where(t => t.material && !t.applied && t.role == "color").GroupBy(t => (t.material, t.property)).Where(g => g.Count() == 2).ToList())
            {
                var emissive = group.Where(t => stats.TryGetValue(t.texture, out var s) && s.LooksEmissive).ToList();
                if (emissive.Count != 1) continue;
                var other = group.First(t => t != emissive[0]);
                if (!stats.TryGetValue(other.texture, out var otherStats) || otherStats.black > .3f) continue;
                var target = slots.Where(s => s.material == group.Key.material && s.role == "emission" && CanAutoAssign(emissive[0], s) && !textures.Any(t => t.material == s.material && t.property == s.property))
                    .OrderByDescending(s => Preference(emissive[0], s)).FirstOrDefault();
                if (target == null) continue;
                Assign(emissive[0], target, .92f, "Mostly black with bright details: matched as " + target.materialName + " / " + target.description + ".");
            }
        }

        internal static void RejectConflicts(List<TextureEntry> textures)
        {
            foreach (var conflict in textures.Where(t => t.material && !t.applied).GroupBy(t => (t.material, t.property))
                .Where(g => g.Count() > 1 && !MaterialSurfaceMaps.CanCombine(g.Key.property, g.Select(e => e.role).ToArray())))
                foreach (var entry in conflict) { entry.material = null; entry.property = null; entry.confidence = 0;
                    entry.reason = "Several images point at " + entry.suggestedMaterialName + " / " + entry.suggestedProperty + ". Choose the target below."; }
        }
    }
}
