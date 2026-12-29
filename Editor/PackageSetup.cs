using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;
#if MYAVATAR_VPM
using System.Threading.Tasks;
using Orbiters.Toolkit.Editor.Vpm;
#endif

namespace Orbiters.MyAvatar.Editor
{
    /// <summary>
    /// The downloads of a one-click setup (face tracking, GoGoLoco): the missing packages are shown as a plan first (every
    /// package, and the VPM repositories it adds to the Creator Companion), come through VPM once accepted, then the setup
    /// finishes on each avatar it was asked for as soon as Unity has imported them, after a script reload too. When that
    /// takes too long, or the project's scripts do not compile, the section says so once with the reason, and the setup still
    /// finishes by itself when the packages arrive later in the session (unless it is done another way, <see cref="Forget"/>).
    /// What happened is kept for the avatar's section to say (<see cref="TakeNote"/>, <see cref="Finished"/>).
    /// </summary>
    internal sealed class PackageSetup
    {
        // Once downloaded, the packages are waited for this long before the section says so, checked about once a second.
        internal const double PendingTimeout = 300;
        // Script errors keep Unity from loading anything new: said as soon as they are not just between two compilations.
        internal const double ScriptErrorsAfter = 30;
        private const double PollSeconds = 1;
        private readonly string pendingKey, noteKey, what, waitingFor;
        private readonly Func<bool> imported;
        private readonly Func<GameObject, string> finish;
        private readonly Func<string> problem;
        /// <summary>Replaced in tests.</summary>
        internal Func<bool> ScriptErrors = () => EditorUtility.scriptCompilationFailed;
        private double nextPoll;

        /// <summary>Raised with the avatar's instance ID once its setup finished, failed or is taking too long.</summary>
        internal static event Action<int> Finished;

        /// <param name="key">Names the setup's pending state (Orbiters.MyAvatar.&lt;key&gt;.PendingAvatars).</param>
        /// <param name="what">What is set up, as in "set up face tracking".</param>
        /// <param name="waitingFor">The packages, for the note when they never arrive ("VRCFury or GoGoLoco").</param>
        /// <param name="imported">Whether everything the setup needs is in the project.</param>
        /// <param name="finish">Finishes on the avatar's root: null when done (it logs what it did), else why not.</param>
        /// <param name="problem">What is missing while <paramref name="imported"/> says no, as a sentence; null when it cannot tell.</param>
        internal PackageSetup(string key, string what, string waitingFor, Func<bool> imported, Func<GameObject, string> finish, Func<string> problem = null)
        {
            pendingKey = "Orbiters.MyAvatar." + key + ".PendingAvatars";
            noteKey = "Orbiters.MyAvatar." + key + ".Note.";
            this.what = what; this.waitingFor = waitingFor; this.imported = imported; this.finish = finish; this.problem = problem;
        }

        private string What => char.ToUpperInvariant(what[0]) + what.Substring(1);

#if MYAVATAR_VPM
        /// <summary>
        /// What downloading <paramref name="missing"/> (package ids) installs, read from their repositories before anything
        /// changes: each package with what it needs, and the repositories added to the Creator Companion.
        /// </summary>
        internal async Task<VpmDependencyPlan> PlanAsync(IList<string> missing)
        {
            var dependencies = VpmDependencies.For("orbiters.myavatar");
            var statuses = missing.Select(id => dependencies.OptionalStatus(id, true)).ToList();
            if (statuses.Any(s => s == null)) throw new InvalidOperationException("My Avatar does not know where to download " + string.Join(" and ", missing) + ".");
            return await VpmDependencies.PlanAsync(statuses, "My Avatar");
        }

        /// <summary>
        /// Installs the plan the user accepted with the editor responsive (each step reported to <paramref name="progress"/>),
        /// then finishes on <paramref name="avatar"/>. Returns a note for the user.
        /// </summary>
        internal async Task<string> InstallAsync(MyAvatar avatar, VpmDependencyPlan plan, Action<VpmApplyProgress> progress = null)
        {
            // Kept through a script reload; the wait itself starts once everything is downloaded.
            string names = string.Join(" and ", plan.Changes.Select(s => s.DisplayName ?? s.Id));
            Expect(avatar);
            VpmDependencyInstallResult result;
            try { result = await VpmPlanInstaller.ApplyAsync(plan, progress); }
            catch (Exception ex) { result = new VpmDependencyInstallResult { Errors = { ex.Message } }; }
            if (result.Success)
            {
                if (Waiting(avatar)) Expect(avatar);
                return (names.Length > 0 ? "Downloaded " + names + ". " : "") + What + " is set up as soon as Unity has imported " + (names.Length > 0 ? "them." : "everything.");
            }
            Forget(avatar);
            return "Could not download " + (names.Length > 0 ? names : waitingFor) + ": " + result.ErrorMessage;
        }
#endif

        /// <summary>Without the VRChat Creator Companion's resolver: what the user does instead.</summary>
        internal string Unavailable(IList<string> missing) =>
            "Add " + string.Join(" and ", missing) + " to this project in the VRChat Creator Companion, then set up " + what + " again.";

        /// <summary>
        /// Waits for the downloads, then finishes on <paramref name="avatar"/> too (each avatar asked for is set up). Its section
        /// says when that takes longer than <see cref="PendingTimeout"/>.
        /// </summary>
        internal void Expect(MyAvatar avatar)
        {
            int id = avatar != null ? avatar.GetInstanceID() : 0;
            if (id == 0) return;
            var pending = Pending();
            pending[id] = new Wait { Since = EditorApplication.timeSinceStartup };
            Save(pending);
            SessionState.EraseString(noteKey + id);
            Arm();
        }

        /// <summary>Forgets a download asked for <paramref name="avatar"/> (the setup was done another way, or the download failed).</summary>
        internal void Forget(MyAvatar avatar)
        {
            if (avatar == null) return;
            var pending = Pending();
            pending.Remove(avatar.GetInstanceID());
            Save(pending);
        }

        /// <summary>
        /// Whether a download is awaited for <paramref name="avatar"/>. No longer once its section said it takes too long (it can
        /// be asked for again), though it still finishes if the packages arrive.
        /// </summary>
        internal bool Waiting(MyAvatar avatar) => avatar != null && Pending().TryGetValue(avatar.GetInstanceID(), out var wait) && !wait.Told;

        /// <summary>What happened to the setup asked for <paramref name="avatar"/> since (done, or why not), once; null when nothing new.</summary>
        internal string TakeNote(MyAvatar avatar)
        {
            if (avatar == null) return null;
            string key = noteKey + avatar.GetInstanceID();
            string note = SessionState.GetString(key, null);
            SessionState.EraseString(key);
            return string.IsNullOrEmpty(note) ? null : note;
        }

        /// <summary>Forgets every download asked before.</summary>
        internal void StopWaiting()
        {
            SessionState.EraseString(pendingKey);
            EditorApplication.update -= Poll;
        }

        /// <summary>After a script reload, keeps waiting for a download asked before it. Called from an [InitializeOnLoadMethod].</summary>
        internal void Resume()
        {
            if (Pending().Count == 0) return;
            Arm();
        }

        private void Arm()
        {
            // Packages of assets only may import without a script reload: finish as soon as everything is there.
            EditorApplication.update -= Poll;
            EditorApplication.update += Poll;
        }

        private struct Wait
        {
            public double Since;
            /// <summary>The section said that it takes too long.</summary>
            public bool Told;
        }

        // Each avatar waiting and since when ("id@seconds,...", then "@late" once told; the editor's clock, kept across script reloads).
        private Dictionary<int, Wait> Pending()
        {
            var pending = new Dictionary<int, Wait>();
            foreach (string entry in SessionState.GetString(pendingKey, "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = entry.Split('@');
                if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && id != 0)
                    pending[id] = new Wait
                    {
                        Since = parts.Length > 1 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double since) ? since : EditorApplication.timeSinceStartup,
                        Told = parts.Length > 2,
                    };
            }
            return pending;
        }

        private void Save(Dictionary<int, Wait> pending)
        {
            if (pending.Count == 0) { StopWaiting(); return; }
            SessionState.SetString(pendingKey, string.Join(",", pending.Select(p => p.Key.ToString(CultureInfo.InvariantCulture) + "@" + p.Value.Since.ToString("R", CultureInfo.InvariantCulture) + (p.Value.Told ? "@late" : ""))));
        }

        private void Poll()
        {
            if (Pending().Count == 0) { EditorApplication.update -= Poll; return; }
            double now = EditorApplication.timeSinceStartup;
            if (now < nextPoll) return;
            nextPoll = now + PollSeconds;
            TryFinish(now);
        }

        /// <summary>Finishes on every avatar waiting once the packages are imported; says once what keeps them when it takes too long.</summary>
        internal void TryFinish(double now)
        {
            var pending = Pending();
            if (pending.Count == 0 || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
#if MYAVATAR_VPM
            if (VpmDependencies.IsInstalling) return;
#endif
            if (!imported())
            {
                bool errors = ScriptErrors();
                var late = pending.Where(p => !p.Value.Told && now - p.Value.Since >= (errors ? ScriptErrorsAfter : PendingTimeout)).Select(p => p.Key).ToList();
                if (late.Count == 0) return;
                foreach (int id in late) pending[id] = new Wait { Since = pending[id].Since, Told = true };
                Save(pending);
                string note;
                if (errors)
                {
                    // The project's scripts, for the person to fix: not a fault to report.
                    note = What + " waits for the project’s scripts: they have errors, so Unity does not load " + waitingFor +
                           ". Fix the red errors in Unity’s Console, or update the package they name in the Creator Companion; it is then set up by itself.";
                    Debug.Log("[My Avatar] " + note);
                }
                else
                {
                    string why = problem?.Invoke();
                    note = What + " is not set up yet: Unity has still not imported " + waitingFor + " after " + PendingTimeout / 60 + " minutes. " +
                           (string.IsNullOrEmpty(why) ? "" : why + " ") + "It is set up by itself once that is done; if nothing moves, restart Unity.";
                    Debug.LogWarning("[My Avatar] " + note);
                }
                foreach (int id in late) Tell(id, note);
                return;
            }
            StopWaiting();
            foreach (int id in pending.Keys)
            {
                var avatar = EditorUtility.InstanceIDToObject(id) as MyAvatar;
                var root = avatar != null ? TextureOptimization.AvatarRoot(avatar) : null;
                if (root == null)
                {
                    Debug.LogWarning("[My Avatar] " + What + " was not set up: the avatar it was asked for is no longer open. Set it up again from My Avatar.");
                    continue;
                }
                // A step of its own, never added to whatever the user did last.
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                string failed;
                try { failed = finish(root); }
                catch (Exception ex) { Debug.LogException(ex); failed = ex.Message; }
                Undo.SetCurrentGroupName(What + " on " + root.name);
                Undo.CollapseUndoOperations(group);
                Undo.IncrementCurrentGroup();
                if (failed != null) Debug.LogWarning("[My Avatar] " + What + " was not set up on " + root.name + ": " + failed);
                Tell(id, failed == null ? What + " is on " + root.name + " now. Undo takes it off." : What + " was not set up: " + failed);
            }
        }

        private void Tell(int id, string note)
        {
            SessionState.SetString(noteKey + id, note);
            Finished?.Invoke(id);
        }
    }
}
