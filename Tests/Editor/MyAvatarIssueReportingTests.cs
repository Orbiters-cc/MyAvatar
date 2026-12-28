using NUnit.Framework;
using UnityEngine;

namespace Orbiters.MyAvatar.Editor.Tests
{
    /// <summary>
    /// My Avatar's use of Orbiters Toolkit's shared issue reporter (masking, queueing, sending, the trail, events and the
    /// on-by-default setting are the Toolkit's, tested there): which logs are My Avatar's and what its switch says.
    /// </summary>
    public sealed class MyAvatarIssueReportingTests
    {
        [Test]
        public void TheReporterIsMyAvatars()
        {
            Assert.AreEqual("My Avatar", MyAvatarIssueReporter.Reporter.ToolName);
            Assert.AreEqual("MyAvatar", MyAvatarIssueReporter.Options().SettingsKey, "The choice is kept where it always was.");
            Assert.AreEqual("orbiters.myavatar", MyAvatarIssueReporter.Options().PackageName, "Reports say its version.");
        }

        [Test]
        public void OnlyMyAvatarsOwnLogsAreReported()
        {
            var reporter = MyAvatarIssueReporter.Reporter;
            const string own = "UnityEngine.Debug:LogWarning (object)\nOrbiters.MyAvatar.Sample:Run () (at Packages/sample.cs:12)\nUnityEditor.EditorApplication:Internal_CallUpdateFunctions ()";
            const string other = "UnityEngine.Debug:LogWarning (object)\nSomeVendor.Tool:Run () (at Assets/x.cs:3)\nOrbiters.MyAvatar.Sample:Caller ()";
            const string test = "UnityEngine.Debug:Log (object)\nOrbiters.MyAvatar.Editor.Tests.Sample:Case ()";
            const string calledByATest = own + "\nOrbiters.MyAvatar.Editor.Tests.OptimizationTests:AFailingEstimateIsShownUntilTriedAgain ()";
            const string exception = "System.Linq.Enumerable.First[TSource] (System.Collections.Generic.IEnumerable`1[T] source)\nOrbiters.MyAvatar.Sample.Run () (at Packages/sample.cs:12)";
            const string refitThrows = "Orbiters.ReFit.Editor.ReFitEngine.Run () (at Packages/orbiters.refit/Editor/ReFitEngine.cs:40)\nOrbiters.MyAvatar.Editor.Clothing.Fit ()";
            const string vrcfuryThrows = "VF.Builder.Find () (at Packages/com.vrcfury.vrcfury/Editor/Builder.cs:3)\nOrbiters.MyAvatar.Editor.BuildHook.OnPreprocessAvatar ()";
            Assert.True(reporter.IsOwnLog(own, LogType.Warning));
            Assert.False(reporter.IsOwnLog(other, LogType.Warning));
            Assert.False(reporter.IsOwnLog(test, LogType.Log));
            Assert.False(reporter.IsOwnLog(calledByATest, LogType.Warning), "A test's deliberate failure.");
            Assert.True(reporter.IsOwnLog(exception, LogType.Exception));
            Assert.False(reporter.IsOwnLog(exception, LogType.Error), "Linq is not the caller of Debug.LogError.");
            Assert.False(reporter.IsOwnLog(refitThrows, LogType.Exception), "ReFit's exception is ReFit's to report.");
            Assert.False(reporter.IsOwnLog(vrcfuryThrows, LogType.Exception), "VRCFury's exception is not My Avatar's.");
            Assert.False(reporter.IsOwnLog("UnityEngine.Debug:Log (object)\nUnityEditor.Foo:Bar ()", LogType.Exception));
            Assert.False(reporter.IsOwnLog(string.Empty, LogType.Error));
        }

        // Script errors are the project's: the person is told to fix them, and nothing is reported.
        [Test]
        public void ScriptErrorsOfTheProjectAreNotReported()
        {
            Assert.False(AccessoriesSection.IsFault(new Orbiters.Toolkit.Editor.VRChat.ScriptErrorsException()));
            Assert.True(AccessoriesSection.IsFault(new System.NullReferenceException()));
        }

        [Test]
        public void TheSwitchSaysWhatIsSent()
        {
            string text = MyAvatarIssueReporter.Reporter.ConsentText;
            StringAssert.Contains("On until you turn it off", text);
            StringAssert.Contains("latest log lines", text);
            StringAssert.Contains("My Avatar", text);
            StringAssert.Contains("stack traces", text);
            StringAssert.Contains("every Unity project on this computer", text);
            StringAssert.Contains("Orbiters account", text);
        }

        // Sent until the person turns it off; the notice at the bottom of its page (the Toolkit's, which keeps anything from
        // leaving before it showed, tested there) stays until it is answered.
        [Test]
        public void DiagnosticsAreSentByDefaultAndTheNoticeStaysUntilAnswered()
        {
            var reporter = MyAvatarIssueReporter.Reporter;
            const string share = "MyAvatar_ShareIssueLogs", shown = "MyAvatar_DiagnosticsNoticeShown";
            bool hadShare = UnityEditor.EditorPrefs.HasKey(share), wasShare = UnityEditor.EditorPrefs.GetBool(share, false);
            bool hadShown = UnityEditor.EditorPrefs.HasKey(shown), wasShown = UnityEditor.EditorPrefs.GetBool(shown, false);
            try
            {
                UnityEditor.EditorPrefs.DeleteKey(share);
                UnityEditor.EditorPrefs.DeleteKey(shown);
                Assert.True(reporter.ShareIssueLogs, "On until turned off.");
                Assert.True(reporter.NoticeNeeded);
                Assert.False(reporter.NoticeShown);
                reporter.NoticeShown = true;
                Assert.True(reporter.NoticeNeeded, "The notice stays until it is answered.");
                reporter.ShareIssueLogs = false;
                Assert.False(reporter.ShareIssueLogs, "The person's choice is kept.");
                Assert.False(reporter.NoticeNeeded);
            }
            finally
            {
                if (hadShare) UnityEditor.EditorPrefs.SetBool(share, wasShare); else UnityEditor.EditorPrefs.DeleteKey(share);
                if (hadShown) UnityEditor.EditorPrefs.SetBool(shown, wasShown); else UnityEditor.EditorPrefs.DeleteKey(shown);
                reporter.Refresh();
            }
        }

        // Accessory statuses and notes start with the item's name: diagnostics get what was shown, never the words.
        [Test]
        public void AccessoryWarningsReachDiagnosticsWithoutTheirWords()
        {
            var notes = new System.Collections.Generic.List<MyAvatar.AccessoryNote>
            {
                new MyAvatar.AccessoryNote { text = "Mira Commission Jacket is on Foxy.", warning = false },
                new MyAvatar.AccessoryNote { text = "Mira Commission Jacket could not be refitted to Foxy.", warning = true, fit = AccessoryFit.Failed },
                new MyAvatar.AccessoryNote { text = "Mira Commission Jacket is already on the avatar.", warning = true, duplicate = "Mira Commission Jacket (1)" }
            };
            string line = AccessoryService.DiagnosticsLine(true, notes, notes.GetRange(1, 2));
            StringAssert.DoesNotContain("Mira", line);
            StringAssert.DoesNotContain("Foxy", line);
            Assert.AreEqual("Accessories: the status shows a warning; 3 notes, 2 new warnings (fit failed, duplicate)", line);
        }

        [Test]
        public void AStatusNoNoteExplainsSaysItsCause()
        {
            var none = new System.Collections.Generic.List<MyAvatar.AccessoryNote>();
            Assert.AreEqual("Accessories: the status shows a warning; 0 notes, 0 new warnings; cause: script_errors",
                AccessoryService.DiagnosticsLine(true, none, none, AccessoryService.Cause(new Orbiters.Toolkit.Editor.VRChat.ScriptErrorsException())));
            Assert.AreEqual("InvalidOperationException", AccessoryService.Cause(new System.InvalidOperationException("Mira's jacket")));
            var before = new System.Collections.Generic.List<MyAvatar.AccessoryNote>
                { new MyAvatar.AccessoryNote { text = "Mira's jacket", warning = true, reason = AccessoryNoteReason.ManualSetup } };
            Assert.AreEqual("Accessories: the status shows a warning; 1 notes, 0 new warnings; cause: manual_setup", AccessoryService.DiagnosticsLine(true, before, none));
        }

        [Test]
        public void ExplicitWarningReasonsAvoidOtherAndNeverLeakPrivateText()
        {
            var notes = new System.Collections.Generic.List<MyAvatar.AccessoryNote>
            {
                new MyAvatar.AccessoryNote { text = "Private Jacket on Secret Avatar needs manual bone link.", warning = true, reason = AccessoryNoteReason.ManualSetup },
                new MyAvatar.AccessoryNote { text = "Orbiters AI unavailable for Secret Avatar: timeout", warning = true, reason = AccessoryNoteReason.AiUnavailable },
            };
            string line = AccessoryService.DiagnosticsLine(true, notes, notes);
            Assert.AreEqual("Accessories: the status shows a warning; 2 notes, 2 new warnings (manual_setup, ai_unavailable)", line);
            StringAssert.DoesNotContain("other", line);
            StringAssert.DoesNotContain("Private", line);
            StringAssert.DoesNotContain("Jacket", line);
            StringAssert.DoesNotContain("Secret", line);
        }

        [Test]
        public void EveryExplicitAccessoryNoteReasonMapsAwayFromOther()
        {
            foreach (AccessoryNoteReason reason in System.Enum.GetValues(typeof(AccessoryNoteReason)))
            {
                if (reason == AccessoryNoteReason.None) continue;
                var note = new MyAvatar.AccessoryNote
                {
                    text = "SensitiveAssetName on SensitiveAvatarName",
                    warning = true,
                    reason = reason,
                };
                string kind = AccessoryService.NoteKind(note);
                Assert.IsFalse(string.IsNullOrEmpty(kind), reason.ToString());
                Assert.AreNotEqual("other", kind, reason + " must not classify as other.");
                StringAssert.DoesNotContain("Sensitive", kind);
            }
        }

        [Test]
        public void UnchangedStatusWithNewWarningReportsOnlyTheNewReasonAndDeduplicatesRepeatShows()
        {
            var go = new GameObject("AvatarForDiagnosticsTest");
            try
            {
                var avatar = go.AddComponent<MyAvatar>();
                var first = new MyAvatar.AccessoryNote
                {
                    text = "Commission Cape has a manual setup step.",
                    warning = true,
                    reason = AccessoryNoteReason.ManualSetup,
                };
                string firstLine = AccessoryService.DiagnosticsForStatusChange(avatar, "Cape added with a note", true, new System.Collections.Generic.List<MyAvatar.AccessoryNote> { first });
                Assert.AreEqual("Accessories: the status shows a warning; 1 notes, 1 new warning (manual_setup)", firstLine);

                avatar.accessoryStatus = "Cape added with a note";
                avatar.accessoryWarning = true;
                avatar.accessoryNotes = new System.Collections.Generic.List<MyAvatar.AccessoryNote> { first };

                // Calling again with the already-shown warning (same ref or same text) produces no duplicate report.
                Assert.IsNull(AccessoryService.DiagnosticsForStatusChange(avatar, avatar.accessoryStatus, true,
                    new System.Collections.Generic.List<MyAvatar.AccessoryNote> { first }));
                Assert.IsNull(AccessoryService.DiagnosticsForStatusChange(avatar, avatar.accessoryStatus, true,
                    new System.Collections.Generic.List<MyAvatar.AccessoryNote> { new MyAvatar.AccessoryNote { text = first.text, warning = true, reason = AccessoryNoteReason.ManualSetup } }));

                // Adding a new warning while keeping the same status reports unchanged status + only the new reason.
                var second = new MyAvatar.AccessoryNote
                {
                    text = "Configure Commission Cape physics by hand.",
                    warning = true,
                    reason = AccessoryNoteReason.AiSetup,
                };
                string secondLine = AccessoryService.DiagnosticsForStatusChange(avatar, avatar.accessoryStatus, true,
                    new System.Collections.Generic.List<MyAvatar.AccessoryNote> { first, second });
                Assert.AreEqual("Accessories: the status is unchanged; 2 notes, 1 new warning (ai_setup)", secondLine);
                StringAssert.DoesNotContain("Commission", secondLine);
                StringAssert.DoesNotContain("Cape", secondLine);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        // A gallery install's error names the item, the avatar and what it placed: diagnostics get it without them.
        [Test]
        public void GalleryErrorsReachDiagnosticsWithoutTheirNames()
        {
            var job = new Gallery.GalleryJob
            {
                assetName = "Mira Commission Jacket", avatarName = "Foxy", creatorName = "Jane Creator", setupLabel = "Hoodie up",
                placed = new System.Collections.Generic.List<string> { "Foxy/Mira Jacket Prefab" }
            };
            string error = "Mira Commission Jacket could not be placed on Foxy: Mira Jacket Prefab has no armature (Hoodie up, by Jane Creator).";
            string sent = Toolkit.Editor.OrbitersIssueReporter.WithoutNames(error, Gallery.GalleryInstaller.Names(job));
            foreach (string name in new[] { "Mira", "Foxy", "Jane", "Hoodie" }) StringAssert.DoesNotContain(name, sent);
            StringAssert.Contains("could not be placed on", sent);
        }
    }
}
