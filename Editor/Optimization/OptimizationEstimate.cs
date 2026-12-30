using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Orbiters.Toolkit.Editor.VRChat.BlendShapes;
using Orbiters.Toolkit.Editor.VRChat.Budget;
using Orbiters.Toolkit.Editor.VRChat.Checks;
using Orbiters.Toolkit.Editor.VRChat.Optimization;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDKBase.Validation.Performance;
using VRC.SDKBase.Validation.Performance.Stats;
using Object = UnityEngine.Object;

namespace Orbiters.MyAvatar.Editor.Optimization
{
    /// <summary>
    /// What VRChat would rank the avatar now and once the Optimization card's changes run at upload: the SDK's own stats
    /// (PC and mobile) of the scene avatar, then of a hidden copy put through the same changes. The copy is made inactive in
    /// a preview scene (no editor script on it wakes up) and measured over a few editor frames, so the Inspector never
    /// waits for it. Tools that build at upload (VRCFury, Modular Avatar) have not run on it: it is an estimate.
    /// </summary>
    internal static class OptimizationEstimate
    {
        internal sealed class Snapshot
        {
            public PerformanceRating Pc, Mobile;
            /// <summary>What sets each rank: the categories rated as low as the whole avatar, with their value.</summary>
            public List<string> PcLimits = new List<string>(), MobileLimits = new List<string>();
            public int Polys, Skinned, Meshes, Materials, Bones, PhysBones, PhysBoneTransforms, Colliders, Contacts, Constraints, BlendShapes;
            /// <summary>Texture memory in the formats a PC build and a mobile build will have.</summary>
            public float TextureMegabytes, QuestTextureMegabytes;
            /// <summary>The file players download as VRChat shows it, estimated (see <see cref="DownloadSize"/>), on PC and on mobile.</summary>
            public long Download, QuestDownload;
            /// <summary>The bundle the SDK uploads, compressed and unpacked: what VRChat's limits apply to.</summary>
            public long Bundle, QuestBundle, Unpacked, QuestUnpacked;
            /// <summary>Seconds from the end of the download until the avatar shows, on a desktop PC and on a Quest.</summary>
            public float Load, QuestLoad;
            /// <summary>Every category's value and rating on each platform, and what costs most in each: what a rank plan works from.</summary>
            public RankStats PcRank, MobileRank;
            /// <summary>What the download is made of on each platform: its parts and the pieces that weigh most.</summary>
            public DownloadSize.Parts PcParts, QuestParts;
            /// <summary>The materials whose shader Quest can't show (VRChat's mobile shaders only), and those shaders.</summary>
            public int DesktopShaderMaterials;
            public List<string> DesktopShaders = new List<string>();

            /// <summary>The avatar's renderers and textures as they are (only on the estimate of the avatar now): what a rank plan
            /// estimates the savings of settings not measured yet from.</summary>
            public RankFacts Facts;

            public RankStats Rank(bool mobile) => mobile ? MobileRank : PcRank;
            public DownloadSize.Parts Parts(bool mobile) => mobile ? QuestParts : PcParts;
        }

        internal sealed class Result
        {
            public Snapshot Now, Upload;
            public UploadOptimizer.Report Report;
            /// <summary>Why it couldn't be measured, or null. It stays until something changes or the card tries again.</summary>
            public string Error;
            /// <summary>Measured while meshes were still being simplified in the background: measured again once they are.</summary>
            public bool Partial;
        }

        private sealed class Job
        {
            public string Key;
            /// <summary>What each part of the estimate depends on (see <see cref="Cached"/>).</summary>
            public PartKeys Parts;
            public MyAvatar Avatar;
            public OptimizationPasses Passes;
            public Result Result = new Result();
            public int Step;
            /// <summary>The upload's texture copies, for PC and for mobile.</summary>
            public TextureOptimization.Plan PcTextures, QuestTextures;
            /// <summary>Textures whose download is measured first, a few per editor frame (null: not listed yet).</summary>
            public Queue<(Texture Texture, TextureOptimization.TexturePlan Planned)> Unmeasured;
            /// <summary>The measures it waits for, compressing on other threads (<see cref="DownloadSize.Measure"/>), by key.</summary>
            public readonly HashSet<string> Waiting = new HashSet<string>(StringComparer.Ordinal);
            /// <summary>The hidden copy being put through the upload's changes, a few of them per editor frame.</summary>
            public Copying Copying;
            /// <summary>What the textures' plans and the rank's facts read, measured over several frames: the surface each texture
            /// covers (every mesh baked) and which textures use their alpha.</summary>
            public IEnumerator<Renderer> Surfaces;
            public IEnumerator<Texture> Alpha;
            /// <summary>The avatar as it is, read over several frames: its counts, the animations it read.</summary>
            public bool Sized;
            public IEnumerator<Mesh> Sizing;
            public Measured Reading;
            public readonly List<EditorCurveBinding> Bindings = new List<EditorCurveBinding>();
            public readonly List<Action> Ready = new List<Action>();
            /// <summary>Since when a tool has been editing the avatar's meshes live (the job waits meanwhile), or null.</summary>
            public double? PausedSince;

            /// <summary>Drops the hidden copy of a job that won't finish (replaced, its avatar gone, a script reload).</summary>
            public void Abandon()
            {
                Copying?.Dispose();
                Copying = null;
            }
        }

        // The estimates measured and being measured. Tests measure in a state of their own (Isolated): the user's estimates
        // stay as they are.
        private sealed class State
        {
            public readonly Dictionary<int, (string Key, Result Result)> Done = new Dictionary<int, (string, Result)>();
            public readonly Dictionary<int, Job> Running = new Dictionary<int, Job>();
            // The last estimate each avatar got, whatever changed since: the card shows its rank while measuring again.
            public readonly Dictionary<int, Result> Last = new Dictionary<int, Result>();
            // The estimates each avatar got for other settings since (a level tried and left), newest first: what a rank
            // plan knows those settings save without measuring them again. Only while the avatar stays as it was (their keys).
            public readonly Dictionary<int, List<(string Key, Result Result)>> Earlier = new Dictionary<int, List<(string, Result)>>();
            // Until when the editor frames skip the jobs: each one waited on live edits when last asked.
            public double PausedUntil;
            // The parts of each avatar's last estimate, each kept while what it depends on stays.
            public readonly Dictionary<int, Cached> Parts = new Dictionary<int, Cached>();
            // Hidden copies made (diagnostics, tests).
            public int Copies;
        }

        /// <summary>
        /// The parts of an avatar's last estimate, each with the key of what it depends on: a change redoes only the parts it
        /// touches. The avatar as it is (<see cref="Now"/>) changes with the avatar only; the textures' plans with the
        /// textures, what shows them and the texture settings; the hidden copy's measure (<see cref="Upload"/>) with the
        /// avatar and the other settings. A snapshot is a fold of a measure and the plans (<see cref="Fold"/>): moving the
        /// texture slider plans the textures again and copies nothing; moving the polygon budget copies the avatar again
        /// and plans no texture.
        /// </summary>
        private sealed class Cached
        {
            public string NowKey, TexturesKey, StructureKey;
            public Measured Now, Upload;
            public TextureOptimization.Plan PcTextures, QuestTextures;
            /// <summary>What the structure and material steps did to the copy (the textures' count aside).</summary>
            public UploadOptimizer.Report Report;
        }

        private static Cached CacheOf(int id)
        {
            if (!state.Parts.TryGetValue(id, out var cached)) state.Parts[id] = cached = new Cached();
            return cached;
        }

        /// <summary>The hidden copies the estimates made so far (tests: a texture setting changed makes none).</summary>
        internal static int CopiesMade => state.Copies;

        // What the last script reload kept is read back when first asked for: a reload with no estimate shown since costs nothing.
        private static State current;
        private static State state { get => current ??= Restore(); set => current = value; }

        // ---- Kept across script reloads ----
        // Measuring copies the whole avatar and simplifies its meshes: seconds of work the Inspector redid after every script
        // reload. The finished estimates are kept for the editor session (instance IDs stay the same until Unity quits), each
        // with its key, so one whose avatar changed since is measured again as before. Partial ones are not kept: the meshes
        // they wait for are released before the reload.

        private const string SessionKey = "Orbiters.MyAvatar.OptimizationEstimates.2";

        private sealed class Saved
        {
            public int Id;
            public string Key;
            public Result Result;
            public bool Done;
        }

        // An avatar's texture plans, kept with the key they were planned for (MAF-22): after a reload, a change of the other
        // settings (the polygon budget, a structure pass) plans no texture again. Textures by instance ID (the same for the
        // editor session); a plan whose texture is gone is planned again.
        private const string PlansKey = "Orbiters.MyAvatar.OptimizationEstimates.Plans.1";

        private sealed class SavedPlans
        {
            public int Id;
            public string Key;
            public SavedPlan Pc, Quest;
        }

        internal sealed class SavedPlan
        {
            public long Before, After;
            public float SharpFrom;
            public bool Mobile;
            public List<SavedTexture> Changes = new List<SavedTexture>();

            public static SavedPlan Of(TextureOptimization.Plan plan)
            {
                var saved = new SavedPlan { Before = plan.before, After = plan.after, SharpFrom = plan.sharpFrom, Mobile = plan.mobile };
                foreach (var c in plan.changes)
                    saved.Changes.Add(new SavedTexture
                    {
                        Texture = c.texture != null ? c.texture.GetInstanceID() : 0, Path = c.path, Format = c.format, Width = c.width, Height = c.height,
                        Quality = c.quality, Before = c.before, After = c.after, Linear = c.linear, Normal = c.normal,
                    });
                return saved;
            }

            // Null when a texture is gone.
            public TextureOptimization.Plan Plan()
            {
                var plan = new TextureOptimization.Plan { before = Before, after = After, sharpFrom = SharpFrom, mobile = Mobile };
                foreach (var c in Changes)
                {
                    var texture = EditorUtility.InstanceIDToObject(c.Texture) as Texture2D;
                    if (texture == null) return null;
                    plan.changes.Add(new TextureOptimization.TexturePlan
                    {
                        texture = texture, path = c.Path, format = c.Format, width = c.Width, height = c.Height, quality = c.Quality,
                        before = c.Before, after = c.After, linear = c.Linear, normal = c.Normal,
                    });
                }
                return plan;
            }
        }

        internal sealed class SavedTexture
        {
            public int Texture;
            public string Path;
            public TextureFormat Format;
            public int Width, Height, Quality;
            public long Before, After;
            public bool Linear, Normal;
        }

        // Their JSON is read on a worker right after the reload (a tenth of a second at the first click on the avatar otherwise).
        private static System.Threading.Tasks.Task<(List<Saved> estimates, List<SavedPlans> plans)> readAhead;

        [InitializeOnLoadMethod]
        private static void ReadAhead()
        {
            string estimates = SessionState.GetString(SessionKey, ""), plans = SessionState.GetString(PlansKey, "");
            if (estimates.Length == 0 && plans.Length == 0) return;
            readAhead = System.Threading.Tasks.Task.Run(() => (Read<Saved>(estimates), Read<SavedPlans>(plans)));
        }

        private static List<T> Read<T>(string json) => Newtonsoft.Json.JsonConvert.DeserializeObject<List<T>>(json) ?? new List<T>();

        private static State Restore()
        {
            var restored = new State();
            // Not read yet, or not readable: read here, which says why.
            var ahead = readAhead != null && readAhead.Status == System.Threading.Tasks.TaskStatus.RanToCompletion ? readAhead.Result : default;
            readAhead = null;
            AssemblyReloadEvents.beforeAssemblyReload += Keep;
            try
            {
                string json = SessionState.GetString(SessionKey, "");
                SessionState.EraseString(SessionKey);
                if (string.IsNullOrEmpty(json)) return restored;
                foreach (var saved in ahead.estimates ?? Read<Saved>(json))
                {
                    if (saved?.Result == null || EditorUtility.InstanceIDToObject(saved.Id) == null) continue;
                    if (saved.Done) restored.Done[saved.Id] = (saved.Key, saved.Result);
                    else restored.Last[saved.Id] = saved.Result;
                }
            }
            catch (Exception ex) { Debug.LogWarning("[My Avatar] Optimization: the estimates are measured again (" + ex.Message + ")."); }
            try
            {
                string json = SessionState.GetString(PlansKey, "");
                SessionState.EraseString(PlansKey);
                if (!string.IsNullOrEmpty(json))
                    foreach (var saved in ahead.plans ?? Read<SavedPlans>(json))
                    {
                        if (saved?.Key == null || saved.Pc == null || saved.Quest == null || EditorUtility.InstanceIDToObject(saved.Id) == null) continue;
                        var pc = saved.Pc.Plan();
                        var quest = saved.Quest.Plan();
                        if (pc == null || quest == null) continue;
                        restored.Parts[saved.Id] = new Cached { TexturesKey = saved.Key, PcTextures = pc, QuestTextures = quest };
                    }
            }
            catch (Exception ex) { Debug.LogWarning("[My Avatar] Optimization: the textures are planned again (" + ex.Message + ")."); }
            return restored;
        }

        private static void Keep()
        {
            foreach (var job in state.Running.Values) job.Abandon();
            try
            {
                bool Whole(Result result) => result != null && result.Error == null && !result.Partial && result.Now != null && result.Upload != null;
                var saved = state.Done.Where(p => Whole(p.Value.Result)).Select(p => new Saved { Id = p.Key, Key = p.Value.Key, Result = p.Value.Result, Done = true })
                    .Concat(state.Last.Where(p => Whole(p.Value)).Select(p => new Saved { Id = p.Key, Result = p.Value })).ToList();
                SessionState.SetString(SessionKey, Newtonsoft.Json.JsonConvert.SerializeObject(saved));
            }
            catch (Exception ex) { Debug.LogWarning("[My Avatar] Optimization: the estimates will be measured again after the reload (" + ex.Message + ")."); }
            try
            {
                var plans = state.Parts.Where(p => p.Value.TexturesKey != null && p.Value.PcTextures != null && p.Value.QuestTextures != null)
                    .Select(p => new SavedPlans { Id = p.Key, Key = p.Value.TexturesKey, Pc = SavedPlan.Of(p.Value.PcTextures), Quest = SavedPlan.Of(p.Value.QuestTextures) }).ToList();
                SessionState.SetString(PlansKey, Newtonsoft.Json.JsonConvert.SerializeObject(plans));
            }
            catch (Exception ex) { Debug.LogWarning("[My Avatar] Optimization: the textures will be planned again after the reload (" + ex.Message + ")."); }
        }

        /// <summary>
        /// Estimates of their own until disposed (tests): the user's stay as they are, their jobs waiting meanwhile.
        /// </summary>
        internal static IDisposable Isolated()
        {
            var outer = state;
            state = new State();
            return new Scope(() =>
            {
                state = outer;
                if (state.Running.Count > 0) { EditorApplication.update -= Tick; EditorApplication.update += Tick; }
            });
        }

        private sealed class Scope : IDisposable
        {
            private Action end;
            public Scope(Action end) => this.end = end;
            public void Dispose() { end?.Invoke(); end = null; }
        }

        /// <summary>
        /// The estimate for the avatar as it is and its chosen changes, or null while it is measured; <paramref name="ready"/>
        /// runs once it is.
        /// </summary>
        internal static Result Get(MyAvatar avatar, OptimizationPasses passes, Action ready)
        {
            int id = avatar.GetInstanceID();
            string key = Key(avatar, passes);
            if (state.Done.TryGetValue(id, out var done) && done.Key == key) return done.Result;
            if (!state.Running.TryGetValue(id, out var job) || job.Key != key)
            {
                // Measuring the avatar as it was is no use any more.
                job?.Abandon();
                state.Running[id] = job = new Job
                {
                    Key = key, Avatar = avatar, Passes = passes,
                    Parts = Parts(avatar, passes, avatar.uploadOptimization.PolygonQuality, avatar.uploadOptimization.SharpFrom),
                };
                EditorApplication.update -= Tick; EditorApplication.update += Tick;
            }
            if (ready != null && !job.Ready.Contains(ready)) job.Ready.Add(ready);
            return null;
        }

        /// <summary>The last estimate the avatar got, measured for its settings then (null before the first).</summary>
        internal static Result Latest(MyAvatar avatar) => avatar && state.Last.TryGetValue(avatar.GetInstanceID(), out var result) ? result : null;

        /// <summary>
        /// The finished estimate of the avatar as it is with <paramref name="settings"/> (its own, or others measured since while
        /// it stayed as it is: a level tried and left), or null. Nothing is measured.
        /// </summary>
        internal static Result Known(MyAvatar avatar, UploadOptimization settings)
        {
            if (!avatar || settings == null) return null;
            int id = avatar.GetInstanceID();
            string key = Key(avatar, settings.Passes, settings.PolygonQuality, settings.SharpFrom);
            if (state.Done.TryGetValue(id, out var done) && done.Key == key) return done.Result.Error == null ? done.Result : null;
            return state.Earlier.TryGetValue(id, out var earlier) ? earlier.FirstOrDefault(e => e.Key == key).Result : null;
        }

        /// <summary>A short value that changes when the estimate of the avatar's settings would (a build measured since is out of date).</summary>
        internal static string Fingerprint(MyAvatar avatar) => avatar ? Hash128.Compute(Key(avatar, avatar.uploadOptimization.Passes)).ToString() : "";

        /// <summary>What the estimate of the avatar's own settings is keyed by now (tests: measuring must not change it).</summary>
        internal static string KeyOf(MyAvatar avatar) => Key(avatar, avatar.uploadOptimization.Passes);

        /// <summary>Forgets a failed estimate: the next card measures again.</summary>
        internal static void Retry(MyAvatar avatar)
        {
            if (avatar && state.Done.TryGetValue(avatar.GetInstanceID(), out var done) && done.Result.Error != null) state.Done.Remove(avatar.GetInstanceID());
        }

        // Meshes simplified in the background change what the copy uploads: what was measured without them is measured again.
        static OptimizationEstimate() => PolygonReduction.Ready += () =>
        {
            foreach (int id in state.Done.Where(p => p.Value.Result.Partial).Select(p => p.Key).ToList()) state.Done.Remove(id);
        };

        /// <summary>Forgets every estimate: the next card measures again.</summary>
        internal static void Clear()
        {
            state.Done.Clear();
            state.Last.Clear();
            state.Earlier.Clear();
            state.Parts.Clear();
        }

        /// <summary>Makes estimates fail with this message (tests, and captures of the card's failure state).</summary>
        internal static string FailWith;

        /// <summary>
        /// Measures every pending estimate now, without waiting for editor frames (tests, diagnostics). Live edits of an
        /// avatar's meshes hold its estimate back only when <paramref name="waitForLiveEdits"/>: then it returns once every
        /// job left waits on them. Throws when the estimates could not all be measured otherwise.
        /// </summary>
        internal static void Finish(bool waitForLiveEdits = false)
        {
            for (int guard = 0; state.Running.Count > 0 && guard < 10000; guard++)
            {
                DownloadSize.FinishCompressing();
                if (waitForLiveEdits && Next(true, out _) == null) return;
                Step(waitForLiveEdits);
            }
            if (state.Running.Count > 0) throw new InvalidOperationException(state.Running.Count + " optimization estimate(s) still measuring after 10000 steps.");
        }

        // Seconds a job waiting on live edits keeps its hidden copy: one waiting longer (a Mixer mode left on) lets it go and
        // copies the avatar again once it goes on.
        // The estimates kept per avatar for settings it had before (Earlier).
        private const int KeptEarlier = 6;

        private const double KeepCopyWhilePaused = 5;
        // The time a frame spends starting textures' measures.
        private const double MeasureMilliseconds = 12d;
        // While every job waits on live edits, they are asked again this often, not every frame.
        private const double PausedLook = .25;
        // What a click opens is drawn first: the jobs go on once the selection has stayed this long.
        private const double AfterSelection = .3;
        private static double selectedAt = double.NegativeInfinity;

        private static void Tick()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < state.PausedUntil || now - selectedAt < AfterSelection) return;
            Step(waitForLiveEdits: true);
        }

        // The job to advance: the first one whose avatar no tool edits live (Mixer sculpting: its frames come first, and what
        // it shows is a temporary copy), the others going on meanwhile. One edited live waits, its hidden copy let go if it
        // waits long. Live edits don't count for tests, nor once Play Mode starts (every job stops).
        private static Job Next(bool waitForLiveEdits, out int id)
        {
            double now = EditorApplication.timeSinceStartup;
            bool wait = waitForLiveEdits && !EditorApplication.isPlayingOrWillChangePlaymode;
            foreach (var pair in state.Running)
            {
                var job = pair.Value;
                if (wait && job.Avatar && Orbiters.Toolkit.Editor.Meshes.AvatarMeshEdits.IsLiveEditing(TextureOptimization.AvatarRoot(job.Avatar).transform))
                {
                    job.PausedSince ??= now;
                    if (now - job.PausedSince.Value > KeepCopyWhilePaused) job.Abandon();
                    continue;
                }
                job.PausedSince = null;
                id = pair.Key;
                return job;
            }
            id = 0;
            return null;
        }

        // One step of one job (see Next) per editor frame.
        internal static void Step(bool waitForLiveEdits)
        {
            var running = state.Running;
            // Measures every estimate started land, also those of estimates replaced since (the next ones reuse them).
            DownloadSize.Collect();
            if (running.Count == 0)
            {
                if (!DownloadSize.AnyCompressing) EditorApplication.update -= Tick;
                return;
            }
            var job = Next(waitForLiveEdits, out int id);
            if (job == null) { state.PausedUntil = EditorApplication.timeSinceStartup + PausedLook; return; }
            try
            {
                if (!job.Avatar || EditorApplication.isPlayingOrWillChangePlaymode) { job.Abandon(); running.Remove(id); return; }
                if (FailWith != null) throw new InvalidOperationException(FailWith);
                var root = TextureOptimization.AvatarRoot(job.Avatar);
                var cached = CacheOf(id);
                // First the textures' downloads for the platform the project builds for, as they stand and as the upload's
                // copies (made now, the upload reuses them).
                bool mobile = TextureOptimization.Mobile;
                if (job.Unmeasured == null)
                {
                    if ((job.Passes & TextureOptimization.TexturePasses) != 0)
                    {
                        // Planned again only when the textures, what shows them or their settings changed.
                        if (cached.TexturesKey != job.Parts.Textures)
                        {
                            // What they read first, then each platform's plan on a frame of its own.
                            if (!TexturesMeasured(job, (job.Passes & OptimizationPasses.ResizeTextures) != 0)) return;
                            // Both plans must describe the avatar at the start, even if an edit
                            // between them is undone before the estimate finishes.
                            if (Changed(job)) { Finished(id, job); return; }
                            if (job.PcTextures == null) { job.PcTextures = TextureOptimization.Build(job.Avatar, false); return; }
                            cached.TexturesKey = null;
                            cached.PcTextures = job.PcTextures;
                            cached.QuestTextures = TextureOptimization.Build(job.Avatar, true);
                            cached.TexturesKey = job.Parts.Textures;
                        }
                        job.PcTextures = cached.PcTextures;
                        job.QuestTextures = cached.QuestTextures;
                    }
                    job.Unmeasured = new Queue<(Texture, TextureOptimization.TexturePlan)>(DownloadSize.Unmeasured(root, mobile, mobile ? job.QuestTextures : job.PcTextures));
                    return;
                }
                if (job.Unmeasured.Count > 0)
                {
                    // Several in flight, within the limits every estimate shares, started for a few milliseconds a frame:
                    // reading a texture's data (and making a copy the upload needs, compressed on this thread: Unity's
                    // compressor runs nowhere else) is what the frame spends.
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    do
                    {
                        var (texture, planned) = job.Unmeasured.Peek();
                        var started = DownloadSize.Measuring.Done;
                        string key = null;
                        if (texture)
                            try { started = DownloadSize.Measure(texture, mobile, planned, out key); }
                            catch (Exception ex) { Debug.LogWarning("[My Avatar] Optimization: " + texture.name + "'s download is estimated, not measured (" + ex.Message + ")."); }
                        if (started == DownloadSize.Measuring.Full) break;
                        job.Unmeasured.Dequeue();
                        if (started == DownloadSize.Measuring.Compressing) job.Waiting.Add(key);
                    } while (job.Unmeasured.Count > 0 && watch.Elapsed.TotalMilliseconds < MeasureMilliseconds);
                    return;
                }
                job.Waiting.RemoveWhere(k => !DownloadSize.IsCompressing(k));
                if (job.Waiting.Count > 0) return;
                // Written once for the job's textures.
                DownloadSize.SaveMeasures();
                if (job.Step == 0)
                {
                    // The avatar as it is: measured again only when it changed, whatever the settings.
                    if (cached.NowKey != job.Parts.Now)
                    {
                        // A part a frame: what its textures cover and use, the avatar's counts and download, then the facts
                        // a rank plan works from.
                        cached.NowKey = null;
                        if (!TexturesMeasured(job, true)) return;
                        if (!job.Sized)
                        {
                            job.Sizing ??= DownloadSize.SizeShapes(root).GetEnumerator();
                            var watch = System.Diagnostics.Stopwatch.StartNew();
                            while (!job.Sized && watch.Elapsed.TotalMilliseconds < MeasureMilliseconds) job.Sized = !job.Sizing.MoveNext();
                            return;
                        }
                        if (job.Reading == null)
                        {
                            job.Reading = Read(root, Kept(root, McbPrunes), bindings: job.Bindings);
                            return;
                        }
                        job.Reading.Facts = RankEstimates.Read(root, job.Avatar, job.Bindings);
                        cached.Now = job.Reading;
                        cached.NowKey = job.Parts.Now;
                    }
                    job.Result.Now = Fold(cached.Now, null, null);
                }
                // Off: the upload is the avatar as it is, no copy needed.
                if (job.Step == 1 || job.Passes == OptimizationPasses.None)
                {
                    if (job.Passes == OptimizationPasses.None) { job.Result.Upload = job.Result.Now; job.Result.Report = new UploadOptimizer.Report(); }
                    else
                    {
                        if (job.Copying == null && cached.StructureKey == job.Parts.Structure)
                            // The same changes to the same avatar (only the textures' settings differ): the copy measured
                            // last time, with the textures' new plans.
                            job.Result.Report = cached.Report.Copy();
                        else
                        {
                            // The copy on a frame of its own, then its changes a few per frame: the Inspector stays responsive.
                            if (job.Copying == null)
                            {
                                job.Copying = new Copying(root, id, job.Passes, job.Avatar.uploadOptimization.PolygonQuality);
                                state.Copies++;
                                return;
                            }
                            var measured = job.Copying.Advance(job.Passes);
                            if (measured == null) return;
                            job.Result.Report = job.Copying.Report.Copy();
                            job.Result.Partial = job.Copying.Partial;
                            // Measured while meshes were still simplifying: measured again once they are, so never kept.
                            cached.StructureKey = null;
                            cached.Upload = measured;
                            cached.Report = job.Copying.Report;
                            if (!job.Copying.Partial) cached.StructureKey = job.Parts.Structure;
                            job.Abandon();
                        }
                        // The textures' copies the upload would get, for each platform: their sizes and formats count.
                        job.Result.Upload = Fold(cached.Upload, job.PcTextures, job.QuestTextures);
                        job.Result.Report.ResizedTextures = (TextureOptimization.Mobile ? job.QuestTextures : job.PcTextures)?.changes.Count ?? 0;
                    }
                    Finished(id, job);
                    return;
                }
                job.Step++;
            }
            catch (Exception ex)
            {
                // Kept with its settings: the card says why, and nothing measures again until something changes.
                job.Abandon();
                Debug.LogException(ex);
                job.Result = new Result { Error = ex is UploadOptimizer.PassFailed ? ex.Message : ex.GetBaseException().Message };
                Finished(id, job);
            }
        }

        // Measures what the textures' plans read, a few milliseconds a frame; true once there is nothing left to measure.
        private static bool TexturesMeasured(Job job, bool surfaces)
        {
            if (surfaces)
            {
                job.Surfaces ??= TextureDensity.Measure(job.Avatar, TextureMatching.Slots(job.Avatar), milliseconds: MeasureMilliseconds).GetEnumerator();
                if (job.Surfaces.MoveNext()) return false;
            }
            job.Alpha ??= TextureOptimization.MeasureAlpha(TextureMatching.Slots(job.Avatar)).GetEnumerator();
            return Ran(job.Alpha);
        }

        // Runs steps for the time a frame has; true when none was left (a frame that ran some does nothing else).
        private static bool Ran<T>(IEnumerator<T> steps)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            bool any = false;
            while (steps.MoveNext())
            {
                any = true;
                if (watch.Elapsed.TotalMilliseconds >= MeasureMilliseconds) return false;
            }
            return !any;
        }

        private static bool Changed(Job job) => !job.Avatar || job.Avatar.uploadOptimization.Passes != job.Passes ||
            Key(job.Avatar, job.Passes) != job.Key;

        private static void Finished(int id, Job job)
        {
            DownloadSize.SaveMeasures();
            state.Running.Remove(id);
            // Changed while it was measured (it may have waited a while for the clicks to stop): some of it is the avatar as
            // it was. Not kept, so whoever shows it asks for it as it is now.
            if (job.Result.Error == null && Changed(job))
            {
                state.Parts.Remove(id);
                Report(job);
                return;
            }
            state.Done[id] = (job.Key, job.Result);
            if (job.Result.Error == null) state.Last[id] = job.Result;
            if (job.Result.Error == null && !job.Result.Partial)
            {
                if (!state.Earlier.TryGetValue(id, out var earlier)) state.Earlier[id] = earlier = new List<(string, Result)>();
                earlier.RemoveAll(e => e.Key == job.Key);
                earlier.Insert(0, (job.Key, job.Result));
                if (earlier.Count > KeptEarlier) earlier.RemoveRange(KeptEarlier, earlier.Count - KeptEarlier);
            }
            // Avatars gone since leave the estimates.
            foreach (int gone in state.Done.Keys.Concat(state.Last.Keys).Concat(state.Earlier.Keys).Concat(state.Parts.Keys).Where(k => EditorUtility.InstanceIDToObject(k) == null).Distinct().ToList())
            {
                state.Done.Remove(gone);
                state.Last.Remove(gone);
                state.Earlier.Remove(gone);
                state.Parts.Remove(gone);
            }
            Report(job);
        }

        private static void Report(Job job)
        {
            foreach (var callback in job.Ready)
                try { callback(); } catch (Exception ex) { Debug.LogException(ex); }
        }

        // The hidden copy, put through the structure and material steps over several editor frames. Blendshapes leave no mark on
        // the rank: they are counted, not removed (the slowest step on a sculpted body).
        private sealed class Copying : IDisposable
        {
            // Changes run in a frame until this is spent (one alone may take longer).
            private const double BudgetMilliseconds = 12d;
            private Scene scene;
            private readonly HashSet<Object> before = new HashSet<Object>();
            private readonly List<Object> temporary = new List<Object>();
            private readonly GameObject copy, source;
            private readonly bool prunes;
            private readonly Func<SkinnedMeshRenderer, ICollection<string>> kept;
            private IEnumerator<OptimizationPasses> steps;
            private bool structured, materials;
            // The blendshape sizes of the copy's meshes (new meshes, read whole to size them), a few meshes per frame before
            // the measure, which reads them for each platform.
            private readonly Dictionary<Mesh, Dictionary<string, long>> sizes = new Dictionary<Mesh, Dictionary<string, long>>();
            private Queue<(Mesh Mesh, Mesh Origin)> unsized;
            // The mesh each of the copy's renderers showed before the changes (the avatar's own, sized once and kept).
            private readonly Dictionary<Renderer, Mesh> origins = new Dictionary<Renderer, Mesh>();
            public readonly UploadOptimizer.Report Report = new UploadOptimizer.Report();
            /// <summary>Meshes were still simplifying in the background once the changes ran: measured again once they are ready.</summary>
            public bool Partial;

            public Copying(GameObject root, int owner, OptimizationPasses passes, float quality)
            {
                scene = EditorSceneManager.NewPreviewScene();
                try
                {
                    var holder = new GameObject("My Avatar optimization estimate");
                    holder.SetActive(false);
                    SceneManager.MoveGameObjectToScene(holder, scene);
                    source = root;
                    copy = Object.Instantiate(root, holder.transform);
                    copy.name = root.name;
                    foreach (var renderer in copy.GetComponentsInChildren<Renderer>(true))
                    {
                        before.UnionWith(renderer.sharedMaterials.Where(m => m != null));
                        var mesh = Toolkit.Editor.VRChat.Optimization.MeshOptimization.MeshOf(renderer);
                        if (mesh != null) { before.Add(mesh); origins[renderer] = mesh; }
                    }
                    prunes = (passes & OptimizationPasses.BlendShapes) != 0;
                    kept = Kept(copy, prunes ? (Func<SkinnedMeshRenderer, bool>)(_ => true) : McbPrunes, (passes & OptimizationPasses.ConstantBlendShapes) != 0);
                    steps = UploadOptimizer.StructureSteps(copy, passes & ~OptimizationPasses.BlendShapes, Report, unbuilt: true, polygonQuality: quality,
                        temporary: temporary, shapes: kept, owner: owner).GetEnumerator();
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            /// <summary>
            /// Runs the next changes; the copy's measure once they all ran (materials and measure on frames of their own), else
            /// null. The copies the upload's textures get are counted from the plans when the measure is folded, not made here.
            /// </summary>
            public Measured Advance(OptimizationPasses passes)
            {
                if (!structured)
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    while (watch.Elapsed.TotalMilliseconds < BudgetMilliseconds)
                        if (!steps.MoveNext())
                        {
                            structured = true;
                            Partial = PolygonReduction.Measuring;
                            break;
                        }
                    return null;
                }
                if (!materials)
                {
                    UploadOptimizer.RunMaterials(copy, passes, Report);
                    materials = true;
                    unsized = new Queue<(Mesh, Mesh)>(copy.GetComponentsInChildren<Renderer>(true)
                        .Select(r => (Mesh: Toolkit.Editor.VRChat.Optimization.MeshOptimization.MeshOf(r), Origin: origins.TryGetValue(r, out var origin) ? origin : null))
                        .Where(m => m.Mesh != null && m.Mesh.blendShapeCount > 0 && !EditorUtility.IsPersistent(m.Mesh)).GroupBy(m => m.Mesh).Select(g => g.First()));
                    return null;
                }
                if (unsized.Count > 0)
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    while (unsized.Count > 0 && watch.Elapsed.TotalMilliseconds < BudgetMilliseconds)
                    {
                        var (mesh, origin) = unsized.Dequeue();
                        // A copy whose blendshapes a change left as they were (bones pruned or folded, triangles or slots
                        // removed: the same vertices and shapes) has the sizes of the mesh it was copied from.
                        sizes[mesh] = SameShapes(mesh, origin) ? DownloadSize.ShapeBytes(origin) : DownloadSize.ShapeBytes(mesh, sizes);
                    }
                    return null;
                }
                var measured = Read(copy, kept, sizes, source);
                if (prunes)
                    foreach (var renderer in copy.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh != null))
                    {
                        int unused = renderer.sharedMesh.blendShapeCount - kept(renderer).Count;
                        Report.BlendShapes += unused;
                        measured.BlendShapes -= unused;
                    }
                return measured;
            }

            private static bool SameShapes(Mesh mesh, Mesh origin)
            {
                if (origin == null || origin == mesh || origin.vertexCount != mesh.vertexCount || origin.blendShapeCount != mesh.blendShapeCount) return false;
                for (int shape = 0; shape < mesh.blendShapeCount; shape++)
                    if (origin.GetBlendShapeName(shape) != mesh.GetBlendShapeName(shape) || origin.GetBlendShapeFrameCount(shape) != mesh.GetBlendShapeFrameCount(shape))
                        return false;
                return true;
            }

            // What the steps made lives only for this measure, also when one failed or the estimate was dropped.
            public void Dispose()
            {
                if (!scene.IsValid()) return;
                try { steps?.Dispose(); }
                catch (Exception ex) { Debug.LogException(ex); }
                steps = null;
                if (copy != null)
                    foreach (var renderer in copy.GetComponentsInChildren<Renderer>(true))
                    {
                        foreach (var material in renderer.sharedMaterials)
                            if (material != null && !before.Contains(material) && !EditorUtility.IsPersistent(material)) Object.DestroyImmediate(material);
                        var mesh = Toolkit.Editor.VRChat.Optimization.MeshOptimization.MeshOf(renderer);
                        if (mesh != null && !before.Contains(mesh) && !EditorUtility.IsPersistent(mesh)) Object.DestroyImmediate(mesh);
                    }
                foreach (var value in temporary) if (value != null) Object.DestroyImmediate(value);
                EditorSceneManager.ClosePreviewScene(scene);
                scene = default;
            }
        }

        /// <summary>The animations a controller plays, without making Unity build it (<see cref="AvatarUsage.ClipsOf"/>).</summary>
        internal static IEnumerable<AnimationClip> ClipsOf(RuntimeAnimatorController controller) => AvatarUsage.ClipsOf(controller);

        // MCB removes the unused blendshapes of its custom base's meshes (made under Assets/MCB/) at every upload.
        private static bool McbPrunes(SkinnedMeshRenderer renderer) =>
            renderer.sharedMesh != null && AssetDatabase.GetAssetPath(renderer.sharedMesh).StartsWith("Assets/MCB/", StringComparison.Ordinal);

        // The blendshapes a pruned mesh keeps on an avatar not built yet: what its animations use, and the shapes VRCFury's and
        // Modular Avatar's components name or animate once they have built (a toggle or slider, a merged animator). Other
        // tools' settings name shapes too (MCB's blendshape links), but don't animate them.
        private static Func<SkinnedMeshRenderer, ICollection<string>> Kept(GameObject root, Func<SkinnedMeshRenderer, bool> pruned, bool constantsUnused = false)
        {
            var named = new HashSet<string>(StringComparer.Ordinal);
            // Shapes the build tools' animations animate, by the name of the object they animate (their paths start from
            // wherever the tool merges them, so only the object's own name can be matched).
            var animated = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var clips = new HashSet<AnimationClip>();
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (!Toolkit.Editor.VRChat.VrcFury.IsComponent(component) && !Toolkit.Editor.VRChat.ModularAvatar.IsComponent(component)) continue;
                using (var serialized = new SerializedObject(component))
                {
                    var property = serialized.GetIterator();
                    while (property.Next(true))
                    {
                        if (property.propertyType == SerializedPropertyType.String && !string.IsNullOrEmpty(property.stringValue)) named.Add(property.stringValue);
                        // The animations a build tool will merge in (a full controller, a merged animator): the shapes they animate.
                        else if (property.propertyType == SerializedPropertyType.ObjectReference)
                        {
                            if (property.objectReferenceValue is RuntimeAnimatorController controller) clips.UnionWith(ClipsOf(controller));
                            else if (property.objectReferenceValue is AnimationClip clip) clips.Add(clip);
                        }
                    }
                }
            }
            foreach (var clip in clips)
                foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                    if (binding.type == typeof(SkinnedMeshRenderer) && binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
                    {
                        string target = binding.path.Substring(binding.path.LastIndexOf('/') + 1);
                        if (!animated.TryGetValue(target, out var shapes)) animated[target] = shapes = new HashSet<string>(StringComparer.Ordinal);
                        shapes.Add(binding.propertyName.Substring("blendShape.".Length));
                    }
            // Asked for each mesh several times (simplifying, then measuring each platform): worked out once per mesh a renderer shows.
            var known = new Dictionary<(SkinnedMeshRenderer, Mesh), ICollection<string>>();
            return renderer =>
            {
                if (known.TryGetValue((renderer, renderer.sharedMesh), out var found)) return found;
                return known[(renderer, renderer.sharedMesh)] = Find(renderer);
            };
            ICollection<string> Find(SkinnedMeshRenderer renderer)
            {
                if (!pruned(renderer)) return null;
                var kept = BlendShapePruning.Used(root, renderer, constantsUnused);
                var mesh = renderer.sharedMesh;
                animated.TryGetValue(renderer.name, out var shapes);
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    string name = mesh.GetBlendShapeName(i);
                    // A toggled part's blendshape (merged meshes): its toggle's animations set it at upload.
                    if (named.Contains(name) || shapes != null && shapes.Contains(name) || name.StartsWith(Toolkit.Editor.VRChat.Optimization.MeshMerge.HiddenShapePrefix, StringComparison.Ordinal)) kept.Add(name);
                }
                return kept;
            }
        }

        /// <summary>
        /// What a measure reads of an avatar (the scene's, or a hidden copy put through the upload's changes) whatever its
        /// textures become: the SDK's counts for each platform, what its download holds, what costs most, its shaders. It
        /// keeps no object of the avatar (the copy is gone once read), only the textures; <see cref="Fold"/> makes a snapshot
        /// of it with the textures' plans.
        /// </summary>
        private sealed class Measured
        {
            /// <summary>The SDK's stats; their texture memory is the build's, set at each fold.</summary>
            public AvatarPerformanceStats Pc, Mobile;
            public int BlendShapes;
            /// <summary>Every texture the renderers' materials point at, as VRChat counts texture memory.</summary>
            public HashSet<Texture> Textures;
            public DownloadSize.Contents Contents;
            public RankContributors Contributors;
            public int DesktopShaderMaterials;
            public List<string> DesktopShaders;
            public RankFacts Facts;
        }

        // A copy is read with the avatar it was copied from (sceneRoot): what the copy no longer says (which item an object
        // belongs to) is read there. The avatar as it is also gets its facts, from the bindings the download reads anyway (bindings).
        private static Measured Read(GameObject root, Func<SkinnedMeshRenderer, ICollection<string>> kept, Dictionary<Mesh, Dictionary<string, long>> sizes = null,
            GameObject sceneRoot = null, List<EditorCurveBinding> bindings = null)
        {
            var measured = new Measured
            {
                Pc = SdkStats(root, false), Mobile = SdkStats(root, true),
                BlendShapes = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh != null).Sum(r => r.sharedMesh.blendShapeCount),
                Textures = new HashSet<Texture>(),
            };
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                foreach (var material in renderer.sharedMaterials)
                    if (material != null)
                        foreach (int id in material.GetTexturePropertyNameIDs())
                        {
                            var texture = material.GetTexture(id);
                            if (texture != null) measured.Textures.Add(texture);
                        }
            measured.Contents = DownloadSize.Read(root, kept, sizes, sceneRoot, bindings);
            // What a rank plan works from: what costs most in each category (read once, textures sized for each platform at the fold).
            measured.Contributors = RankContributors.Of(root, sceneRoot);
            var desktop = root.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                .Where(m => m != null && m.shader != null && !QuestParity.QuestShows(m.shader)).Distinct().ToList();
            measured.DesktopShaderMaterials = desktop.Count;
            measured.DesktopShaders = desktop.Select(m => QuestParity.DisplayName(m.shader)).Distinct().ToList();
            return measured;
        }

        // With texture plans, each texture counts as the copy the upload gets. The SDK counts texture memory on what the
        // editor holds (often uncompressed): the rank takes the build's figure instead, the upload's copies included.
        private static Snapshot Fold(Measured measured, TextureOptimization.Plan pcTextures, TextureOptimization.Plan questTextures)
        {
            float pcMegabytes = TextureMegabytes(measured.Textures, false, pcTextures), mobileMegabytes = TextureMegabytes(measured.Textures, true, questTextures);
            var pc = Rated(measured.Pc, false, pcMegabytes);
            var mobile = Rated(measured.Mobile, true, mobileMegabytes);
            var snapshot = new Snapshot
            {
                Pc = pc.GetPerformanceRatingForCategory(AvatarPerformanceCategory.Overall),
                Mobile = mobile.GetPerformanceRatingForCategory(AvatarPerformanceCategory.Overall),
                Polys = pc.polyCount ?? 0, Skinned = pc.skinnedMeshCount ?? 0, Meshes = pc.meshCount ?? 0, Materials = pc.materialCount ?? 0,
                Bones = pc.boneCount ?? 0, Contacts = pc.contactCount ?? 0, Constraints = pc.constraintsCount ?? 0,
                TextureMegabytes = pcMegabytes, QuestTextureMegabytes = mobileMegabytes,
                PhysBones = pc.physBone?.componentCount ?? 0, PhysBoneTransforms = pc.physBone?.transformCount ?? 0,
                Colliders = pc.physBone?.colliderCount ?? 0,
                BlendShapes = measured.BlendShapes,
                Facts = measured.Facts,
            };
            var pcParts = DownloadSize.Fold(measured.Contents, false, pcTextures == null ? null : (Func<Texture, TextureOptimization.TexturePlan>)pcTextures.For);
            var questParts = DownloadSize.Fold(measured.Contents, true, questTextures == null ? null : (Func<Texture, TextureOptimization.TexturePlan>)questTextures.For);
            snapshot.PcParts = pcParts; snapshot.QuestParts = questParts;
            // Each category of each platform, and what costs most in each.
            snapshot.PcRank = RankStats.Of(pc, false);
            measured.Contributors.Fill(snapshot.PcRank, t => (pcTextures?.For(t)?.after ?? TextureOptimization.BuildBytes(t, false)) / 1048576f);
            snapshot.MobileRank = RankStats.Of(mobile, true);
            measured.Contributors.Fill(snapshot.MobileRank, t => (questTextures?.For(t)?.after ?? TextureOptimization.BuildBytes(t, true)) / 1048576f);
            snapshot.DesktopShaderMaterials = measured.DesktopShaderMaterials;
            snapshot.DesktopShaders = measured.DesktopShaders.ToList();
            snapshot.Download = pcParts.Total; snapshot.QuestDownload = questParts.Total;
            snapshot.Bundle = pcParts.Bundle; snapshot.QuestBundle = questParts.Bundle;
            snapshot.Unpacked = pcParts.Raw; snapshot.QuestUnpacked = questParts.Raw;
            snapshot.Load = DownloadSize.LoadSeconds(pcParts, measured.Contents, false);
            snapshot.QuestLoad = DownloadSize.LoadSeconds(questParts, measured.Contents, true);
            Limits(pc, snapshot.Pc, snapshot.PcLimits);
            Limits(mobile, snapshot.Mobile, snapshot.MobileLimits);
            return snapshot;
        }

        // The textures' memory in the formats the build will have (or as the upload's copies): the SDK's own figure in the
        // editor counts the uncompressed copies the editor keeps until a build.
        private static float TextureMegabytes(HashSet<Texture> textures, bool mobile, TextureOptimization.Plan plan) =>
            textures.Where(t => t).Sum(t => plan?.For(t)?.after ?? TextureOptimization.BuildBytes(t, mobile)) / 1048576f;

        private static void Limits(AvatarPerformanceStats stats, PerformanceRating overall, List<string> limits)
        {
            if (overall <= PerformanceRating.Excellent) return;
            foreach (AvatarPerformanceCategory category in Enum.GetValues(typeof(AvatarPerformanceCategory)))
            {
                if (category == AvatarPerformanceCategory.None || category == AvatarPerformanceCategory.Overall || category == AvatarPerformanceCategory.AvatarPerformanceCategoryCount) continue;
                if (stats.GetPerformanceRatingForCategory(category) != overall) continue;
                string value = Value(stats, category);
                limits.Add(AvatarPerformanceStats.GetPerformanceCategoryDisplayName(category).ToLowerInvariant() + (value != null ? " (" + value + ")" : ""));
            }
        }

        private static string Value(AvatarPerformanceStats stats, AvatarPerformanceCategory category)
        {
            int? value;
            switch (category)
            {
                case AvatarPerformanceCategory.PolyCount: value = stats.polyCount; break;
                case AvatarPerformanceCategory.SkinnedMeshCount: value = stats.skinnedMeshCount; break;
                case AvatarPerformanceCategory.MeshCount: value = stats.meshCount; break;
                case AvatarPerformanceCategory.MaterialCount: value = stats.materialCount; break;
                case AvatarPerformanceCategory.BoneCount: value = stats.boneCount; break;
                case AvatarPerformanceCategory.ContactCount: value = stats.contactCount; break;
                case AvatarPerformanceCategory.ConstraintsCount: value = stats.constraintsCount; break;
                case AvatarPerformanceCategory.PhysBoneComponentCount: value = stats.physBone?.componentCount; break;
                case AvatarPerformanceCategory.PhysBoneTransformCount: value = stats.physBone?.transformCount; break;
                case AvatarPerformanceCategory.PhysBoneColliderCount: value = stats.physBone?.colliderCount; break;
                case AvatarPerformanceCategory.PhysBoneCollisionCheckCount: value = stats.physBone?.collisionCheckCount; break;
                case AvatarPerformanceCategory.TextureMegabytes:
                    return stats.textureMegabytes is float megabytes ? megabytes.ToString(megabytes < 10f ? "0.0" : "0", CultureInfo.InvariantCulture) + " MB" : null;
                default: return null;
            }
            return value?.ToString("N0", CultureInfo.InvariantCulture);
        }

        // The SDK's stats of an avatar for a platform.
        private static AvatarPerformanceStats SdkStats(GameObject root, bool mobile)
        {
            var stats = new AvatarPerformanceStats(mobile);
            AvatarPerformance.CalculatePerformanceStats(root.name, root, stats, mobile);
            return stats;
        }

        // The SDK's stats, their texture memory replaced by the build's and every rating recomputed with it.
        private static AvatarPerformanceStats Rated(AvatarPerformanceStats stats, bool mobile, float textureMegabytes)
        {
            stats.textureMegabytes = textureMegabytes;
            stats.CalculateAllPerformanceRatings(mobile);
            return stats;
        }

        // ---- Settings edited ----------------------------------------------------------------------------------

        // Settings of a component edited in an open scene (an Inspector, a tool with Undo): what an upload makes may change.
        // Counted for each avatar root holding the component (by its instance ID), so an edit elsewhere (a light, another
        // avatar) measures no avatar again. Kept across script reloads, like the estimates keyed by them.
        private const string EditsKey = "Orbiters.MyAvatar.OptimizationEstimate.Edits.";
        private static readonly Dictionary<int, int> edits = new Dictionary<int, int>();

        // What the estimates of the avatar are keyed by: its components' settings edited, and the animations and meshes edited
        // anywhere (an asset the avatar may play or show: which avatars use it is not looked up).
        private static int Edits(GameObject root) => RootEdits(root) + AssetEdits;

        private static int RootEdits(GameObject root)
        {
            int id = root.GetInstanceID();
            if (!edits.TryGetValue(id, out int count)) edits[id] = count = SessionState.GetInt(EditsKey + id, 0);
            return count;
        }

        // Clips, controllers and their states and trees, masks and meshes of the project edited in the editor (the Animation
        // window, an Inspector, a tool with Undo), saved or not yet: only their import was counted before.
        private const string AssetEditsKey = "Orbiters.MyAvatar.OptimizationEstimate.AssetEdits";
        private static int? assetEdits;
        private static int AssetEdits => assetEdits ??= SessionState.GetInt(AssetEditsKey, 0);

        // A project asset: what builds and estimates make in memory changes no avatar's estimate.
        private static bool AnimationOrMesh(Object asset) =>
            asset != null && EditorUtility.IsPersistent(asset) && (asset is Motion || asset is RuntimeAnimatorController || asset is UnityEditor.Animations.AnimatorState || asset is UnityEditor.Animations.AnimatorStateMachine ||
            asset is UnityEditor.Animations.AnimatorTransitionBase || asset is AvatarMask || asset is Mesh);

        [InitializeOnLoadMethod]
        private static void WatchEdits()
        {
            ObjectChangeEvents.changesPublished += Published;
            Selection.selectionChanged += () => selectedAt = EditorApplication.timeSinceStartup;
        }

        private static void Published(ref ObjectChangeEventStream stream)
        {
            HashSet<GameObject> edited = null;
            // Objects whose parents were walked already in this stream.
            var seen = new HashSet<Transform>();
            bool assets = false;
            for (int i = 0; i < stream.length; i++)
            {
                if (stream.GetEventType(i) == ObjectChangeKind.ChangeAssetObjectProperties)
                {
                    stream.GetChangeAssetObjectPropertiesEvent(i, out var asset);
                    assets |= AnimationOrMesh(EditorUtility.InstanceIDToObject(asset.instanceId));
                    continue;
                }
                if (stream.GetEventType(i) != ObjectChangeKind.ChangeGameObjectOrComponentProperties) continue;
                stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var change);
                if (!(EditorUtility.InstanceIDToObject(change.instanceId) is Component component) || !SettingsMatter(component)) continue;
                foreach (var root in RootsOf(component.transform, seen)) (edited ??= new HashSet<GameObject>()).Add(root);
            }
            if (assets)
            {
                assetEdits = AssetEdits + 1;
                SessionState.SetInt(AssetEditsKey, assetEdits.Value);
            }
            if (edited == null) return;
            foreach (var root in edited)
            {
                int id = root.GetInstanceID(), count = RootEdits(root) + 1;
                edits[id] = count;
                SessionState.SetInt(EditsKey + id, count);
            }
        }

        /// <summary>
        /// The avatar roots (as <see cref="TextureOptimization.AvatarRoot"/> finds them: the descriptor's object, else My
        /// Avatar's) at or above <paramref name="transform"/>, whose uploads hold it. None above a transform already in
        /// <paramref name="seen"/> (they were found from it).
        /// </summary>
        internal static IEnumerable<GameObject> RootsOf(Transform transform, HashSet<Transform> seen = null)
        {
            for (var t = transform; t && (seen == null || seen.Add(t)); t = t.parent)
                if (t.GetComponent<VRC.SDKBase.VRC_AvatarDescriptor>() || t.GetComponent<MyAvatar>()) yield return t.gameObject;
        }

        /// <summary>
        /// Whether editing this component's settings may change what an upload makes (a PhysBone's, a toggle's). Not the
        /// components whose settings that matter are keyed already (renderers, the avatar's My Avatar), those that change
        /// without changing the upload (transforms, the Animator, the descriptor), editor tools' own, nor the copies
        /// estimates and previews work on.
        /// </summary>
        internal static bool SettingsMatter(Component component) =>
            !(component is Transform || component is Renderer || component is Animator || component is MyAvatar ||
              component is VRC.SDK3.Avatars.Components.VRCAvatarDescriptor) &&
            !TextureOptimization.EditorHelper(component) && component.gameObject.scene.IsValid() && !EditorSceneManager.IsPreviewScene(component.gameObject.scene);

        // Measured again once the avatar's objects, components (their settings too), meshes, materials or imported assets change.
        private static string Key(MyAvatar avatar, OptimizationPasses passes) =>
            Key(avatar, passes, avatar.uploadOptimization.PolygonQuality, avatar.uploadOptimization.SharpFrom);

        // Keys built while the avatar cannot change (KeysHeld).
        private static Dictionary<(int, OptimizationPasses, float, float), string> heldKeys;

        /// <summary>
        /// Until disposed, each key is built once: for callers that ask several times while nothing can change the avatar (a
        /// card's refresh asks for the estimate, the build fingerprint and the levels of a rank plan).
        /// </summary>
        internal static IDisposable KeysHeld()
        {
            if (heldKeys != null) return null;
            heldKeys = new Dictionary<(int, OptimizationPasses, float, float), string>();
            return new Release();
        }

        private sealed class Release : IDisposable { public void Dispose() => heldKeys = null; }

        // The same for settings the avatar may not have (a level a rank plan looks up).
        private static string Key(MyAvatar avatar, OptimizationPasses passes, float polygonQuality, float sharpFrom)
        {
            var held = (avatar.GetInstanceID(), passes, polygonQuality, sharpFrom);
            if (heldKeys != null && heldKeys.TryGetValue(held, out var known)) return known;
            var root = TextureOptimization.AvatarRoot(avatar);
            var key = new System.Text.StringBuilder().Append((int)passes).Append('|').Append(TextureOptimization.ChangeKey(avatar));
            if ((passes & OptimizationPasses.FewerPolygons) != 0) key.Append('|').Append(polygonQuality.ToString("R", CultureInfo.InvariantCulture));
            if ((passes & OptimizationPasses.ResizeTextures) != 0) key.Append('|').Append(sharpFrom.ToString("R", CultureInfo.InvariantCulture));
            // The platform the textures are planned and measured for.
            key.Append('|').Append(TextureOptimization.PlatformName(TextureOptimization.Mobile));
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (component == null || TextureOptimization.EditorHelper(component)) continue;
                key.Append(',').Append(component.GetInstanceID());
                if (component is Transform t) key.Append(t.gameObject.activeSelf ? '+' : '-');
                else if (component is Behaviour b) key.Append(b.enabled ? '+' : '-');
                else if (component is Renderer r) key.Append(r.enabled ? '+' : '-');
            }
            string result = key.Append('|').Append(Edits(root)).ToString();
            if (heldKeys != null) heldKeys[held] = result;
            return result;
        }

        /// <summary>The keys of what each part of an estimate depends on (<see cref="Cached"/>).</summary>
        private sealed class PartKeys
        {
            /// <summary>The avatar as it is: its objects, components (their settings too), meshes, materials and imported assets.</summary>
            public string Now;
            /// <summary>The textures' plans: the avatar's renderers and what shows them, the texture settings.</summary>
            public string Textures;
            /// <summary>The hidden copy: the avatar as it is and the settings of the changes to objects, meshes and materials.</summary>
            public string Structure;
        }

        // Read when an estimate starts, from the same parts as Key: the platform, every component and whether it is on, the
        // renderers' meshes, scales and materials (ChangeKey) and the settings edited since.
        private static PartKeys Parts(MyAvatar avatar, OptimizationPasses passes, float polygonQuality, float sharpFrom)
        {
            var root = TextureOptimization.AvatarRoot(avatar);
            var shown = new System.Text.StringBuilder().Append(TextureOptimization.ChangeKey(avatar)).Append('|').Append(TextureOptimization.PlatformName(TextureOptimization.Mobile));
            foreach (var component in root.GetComponentsInChildren<Component>(true))
            {
                if (component == null || TextureOptimization.EditorHelper(component)) continue;
                shown.Append(',').Append(component.GetInstanceID());
                if (component is Transform t) shown.Append(t.gameObject.activeSelf ? '+' : '-');
                else if (component is Behaviour b) shown.Append(b.enabled ? '+' : '-');
                else if (component is Renderer r) shown.Append(r.enabled ? '+' : '-');
            }
            string objects = shown.ToString(), now = objects + "|" + Edits(root);
            // Texture plans read the renderers, their materials and whether they show, not other components' settings.
            var texturePasses = passes & (TextureOptimization.TexturePasses | OptimizationPasses.DuplicateTextures);
            string textures = (int)texturePasses + ((passes & OptimizationPasses.ResizeTextures) != 0 ? "|" + sharpFrom.ToString("R", CultureInfo.InvariantCulture) : "") + "|" + objects;
            string structure = (int)(passes & ~TextureOptimization.TexturePasses) +
                               ((passes & OptimizationPasses.FewerPolygons) != 0 ? "|" + polygonQuality.ToString("R", CultureInfo.InvariantCulture) : "") + "|" + now;
            return new PartKeys { Now = now, Textures = textures, Structure = structure };
        }
    }
}
