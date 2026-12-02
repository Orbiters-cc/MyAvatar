using System;
using System.Collections.Generic;
using Orbiters.Toolkit.Editor;
using UnityEditor;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor
{
    /// <summary>
    /// My Avatar's diagnostics, sent until the person turns them off (Enzo, 2026-12-02: opt-in brought no report at all):
    /// its own warnings and errors, the notes and failures its inspector shows (<see cref="OrbitersIssueReporter.Shown"/>),
    /// the milestones it records (<see cref="OrbitersIssueReporter.Event"/>) and, with each report, its latest log lines,
    /// sent by Orbiters Toolkit's shared reporter, which masks them and bounds what is sent. Nothing leaves before the
    /// inspector showed the Toolkit's notice (DiagnosticsNotice, at the bottom of the page) once on this computer. Its
    /// switch is <see cref="MyAvatarDiagnosticsSettings"/>.
    /// </summary>
    [InitializeOnLoad]
    internal static class MyAvatarIssueReporter
    {
        internal const string ToolName = "My Avatar";

        internal static IssueReporterOptions Options() => new IssueReporterOptions
        {
            ToolName = ToolName,
            SettingsKey = "MyAvatar",
            PackageName = "orbiters.myavatar",
            Namespaces = new[] { "Orbiters.MyAvatar." },
            TestNamespaces = new[] { "Orbiters.MyAvatar.Editor.Tests" }
        };

        // Registered as the editor loads, so what My Avatar logs while it starts is not missed.
        internal static readonly OrbitersIssueReporter Reporter = OrbitersIssueReporter.Register(Options());

        static MyAvatarIssueReporter()
        {
        }

        /// <summary>
        /// A failure or warning shown about <paramref name="avatar"/>, sent without the names it may hold: the avatar's and
        /// every object's under it (accessories, meshes, bones), at least three characters, and <paramref name="more"/>
        /// (names of things not on the avatar yet). Successes are events, never this.
        /// </summary>
        internal static void ShownOnAvatar(string context, string text, UnityEngine.Object avatar, Exception exception = null, params string[] more)
        {
            if (string.IsNullOrEmpty(text) || !Reporter.ShareIssueLogs) return;
            var names = new List<string>(more ?? Array.Empty<string>());
            // Unity's == first: a destroyed object passes "is" (and its transform throws).
            Transform root = null;
            if (avatar != null) root = avatar is GameObject gameObject ? gameObject.transform : avatar is Component component ? component.transform : null;
            if (root != null)
                foreach (var transform in root.GetComponentsInChildren<Transform>(true))
                    if (transform != null && transform.name.Length >= 3) names.Add(transform.name);
            Reporter.Shown(context + ": " + OrbitersIssueReporter.WithoutNames(text, names), LogType.Warning, exception);
        }
    }
}
