using System;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
#if MYAVATAR_VPM
using Orbiters.Toolkit.Editor.Vpm;
#endif

namespace Orbiters.MyAvatar.Editor.FaceTracking
{
    /// <summary>
    /// Opens when an upload stops because this project's packages do not suit native face tracking (Pawlygon in a version My
    /// Avatar was not tested with, or missing, or an SDK too old): what changes, and the button that changes it. The face
    /// tracking card offers the same.
    /// </summary>
    internal sealed class FaceTrackingRepairWindow : EditorWindow
    {
        internal const string ActionText = "Install a version that works";
#if MYAVATAR_VPM
        internal const string Hint = "My Avatar opened a window that installs a version that works; upload again after that.";
#else
        internal const string Hint = "Choose it in the VRChat Creator Companion or ALCOM, then upload again.";
#endif

        /// <summary>Replaced in tests.</summary>
        internal static Action Offer = () =>
        {
#if MYAVATAR_VPM
            if (Application.isBatchMode) return;
            // Once the build has ended: the SDK's panel is still working when it asks.
            EditorApplication.delayCall += Open;
#endif
        };

#if MYAVATAR_VPM
        internal static void Open()
        {
            if (!FaceTrackingNative.PackagesNeedChange) return;
            var window = GetWindow<FaceTrackingRepairWindow>(true, "Face tracking");
            window.minSize = new Vector2(420f, 300f);
            window.Show();
        }

        private void CreateGUI() => Fill(rootVisualElement);

        internal static void Fill(VisualElement root)
        {
            root.Clear();
            foreach (string path in new[] { "Packages/orbiters.toolkit/Editor/UI/settings-window.uss", "Packages/orbiters.toolkit/Runtime/EditorServices/theme.uss",
                         "Packages/orbiters.myavatar/Editor/UI/myavatar.uss", "Packages/orbiters.myavatar/Editor/UI/face-tracking.uss" })
            {
                var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
                if (sheet) root.styleSheets.Add(sheet);
            }
            root.AddToClassList("orbiters-settings");
            var scroll = new ScrollView(ScrollViewMode.Vertical); scroll.AddToClassList("orbiters-settings__scroll"); root.Add(scroll);
            var body = new VisualElement(); body.AddToClassList("orbiters-settings__content"); scroll.Add(body);
            var title = new Label("The upload stopped at face tracking"); title.AddToClassList("section-title"); body.Add(title);
            var text = new Label(FaceTrackingNative.SdkRequirementMessage() ?? FaceTrackingNative.TemplateProblem() ?? "Face tracking is ready: upload again.");
            text.AddToClassList("ft-note"); body.Add(text);
            var host = new VisualElement(); body.Add(host);
            void Ask()
            {
                host.Clear();
                host.Add(Prompt((note, warning) =>
                {
                    host.Clear();
                    if (note != null)
                    {
                        var said = new Label(note); said.AddToClassList("ft-note"); said.EnableInClassList("warning", warning); host.Add(said);
                        if (!warning) return;
                    }
                    var again = MyAvatarEditor.Button(ActionText, Ask); again.AddToClassList("mcb-button--primary"); host.Add(again);
                }));
            }
            Ask();
        }

        /// <summary>The plan of the version change and its button; <paramref name="done"/> gets what to say (null when cancelled) and whether it is a warning.</summary>
        internal static PackageSetupPrompt Prompt(Action<string, bool> done) =>
            new PackageSetupPrompt(FaceTrackingNative.PlanUpgradeAsync, "Pawlygon VRC Facetracking", Install, done);

        private static async Task<(string note, bool warning)> Install(VpmDependencyPlan plan, Action<VpmApplyProgress> progress)
        {
            var result = await VpmPlanInstaller.ApplyAsync(plan, progress);
            return result.Success ? ("Done. Upload again once Unity has imported it.", false) : ("Could not change it: " + result.ErrorMessage, true);
        }
#endif
    }
}
