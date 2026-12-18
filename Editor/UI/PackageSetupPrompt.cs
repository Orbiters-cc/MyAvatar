using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine.UIElements;
#if MYAVATAR_VPM
using Orbiters.Toolkit.Editor.Vpm;
#endif

namespace Orbiters.MyAvatar.Editor
{
    // What a one-click setup (GoGoLoco, face tracking) or a tool to install downloads, shown before anything changes:
    // Toolkit's dependency plan, each package with what needs it and the VPM repositories it adds to the Creator Companion
    // (used by every project). Its button installs them with the editor responsive, the plan showing each step over a bar
    // (a setup then finishes on the avatar once Unity has imported them, PackageSetup); Cancel changes nothing. Without the
    // Creator Companion's resolver it says what to add by hand. The plan is read once the prompt is on screen, so an
    // answer that is ready at once still finds it there.
    internal sealed class PackageSetupPrompt : VisualElement
    {
        private bool started, detached;

        /// <param name="what">What is added, as in "Before adding GoGoLoco".</param>
        /// <param name="done">The note to show (null when cancelled) and whether it is a warning; the prompt is done.</param>
        /// <param name="accepting">Runs once the plan is accepted, right before the download: what the setup then finishes is
        /// kept from there on, never for a prompt closed unanswered.</param>
        /// <param name="title">The plan's title when the download is a step of something else ("Before replacing face
        /// tracking"); else "Before adding " + <paramref name="what"/>.</param>
        /// <param name="confirm">Its button then ("Download & replace"); else "Download and add".</param>
        internal PackageSetupPrompt(PackageSetup setup, MyAvatar avatar, IList<string> missing, string what, Action<string, bool> done, Action accepting = null,
            string title = null, string confirm = null)
        {
            AddToClassList("package-setup");
            style.marginTop = 10;
            var status = new Label("Checking what " + what + " needs…"); status.AddToClassList("ft-note"); Add(status);
            RegisterCallback<DetachFromPanelEvent>(_ => detached = true);
            // Started on screen, after the attach (the section may still be adding it).
            RegisterCallback<AttachToPanelEvent>(_ => Start(() =>
            {
#if MYAVATAR_VPM
                Read(() => setup.PlanAsync(missing), title ?? "Before adding " + what, plan => plan.NothingToDo ? "Add " + what : confirm ?? "Download and add", async (accepted, progress) =>
                {
                    accepting?.Invoke();
                    string note = await setup.InstallAsync(avatar, accepted, progress);
                    done(note, !setup.Waiting(avatar));
                }, status, done);
#else
                done(setup.Unavailable(missing), true);
#endif
            }));
        }

        private void Start(Action read)
        {
            detached = false;
            if (started) return;
            started = true;
            schedule.Execute(() => { if (!detached) read(); else started = false; });
        }

#if MYAVATAR_VPM
        /// <summary>A tool to install (no setup on an avatar follows): the same plan, then <paramref name="install"/> (its note, and whether it is a warning).</summary>
        internal PackageSetupPrompt(Func<Task<VpmDependencyPlan>> plan, string what, Func<VpmDependencyPlan, Action<VpmApplyProgress>, Task<(string note, bool warning)>> install,
            Action<string, bool> done)
        {
            AddToClassList("package-setup");
            style.marginTop = 10;
            var status = new Label("Checking what " + what + " needs…"); status.AddToClassList("ft-note"); Add(status);
            RegisterCallback<DetachFromPanelEvent>(_ => detached = true);
            RegisterCallback<AttachToPanelEvent>(_ => Start(() => Read(plan, "Before installing " + what, read => read.NothingToDo ? "Open " + what : "Install", async (accepted, progress) =>
            {
                var (note, warning) = await install(accepted, progress);
                done(note, warning);
            }, status, done)));
        }

        private async void Read(Func<Task<VpmDependencyPlan>> read, string title, Func<VpmDependencyPlan, string> confirm,
            Func<VpmDependencyPlan, Action<VpmApplyProgress>, Task> install, Label status, Action<string, bool> done)
        {
            VpmDependencyPlan plan;
            try { plan = await read(); }
            catch (Exception ex)
            {
                if (!detached) done("Could not read what to download: " + ex.Message, true);
                return;
            }
            // Gone meanwhile (the section was built again): the new one asks again.
            if (detached) return;
            status.RemoveFromHierarchy();
            DependencyPlanView view = null;
            view = new DependencyPlanView(plan, title, async accepted =>
            {
                // The plan stays on screen with each step over a bar until Unity takes the packages in.
                view.Working("Starting the download…", 0f);
                try { await install(accepted, p => view.Working(p.Text, p.Fraction)); }
                catch (Exception ex) { done("Could not download: " + ex.Message, true); }
            }, () => done(null, false), confirm(plan));
            Add(view);
        }
#endif
    }
}
