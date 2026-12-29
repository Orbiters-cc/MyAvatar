using System.Collections.Generic;
using System.Linq;
using Orbiters.MyAvatar.Editor.FaceTracking;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.VRChat.Parameters;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.UIElements;

namespace Orbiters.MyAvatar.Editor
{
    // Face tracking: VRChat's native face tracking (Pawlygon, 0 synced parameter bits) by default, with Adjerry91's
    // legacy OSC template offered as a secondary option showing the real extra synced bit cost on this avatar.
    internal sealed partial class FaceTrackingSection : AvatarSection
    {
        private const string OpenKey = "Orbiters.MyAvatar.FaceTracking.QuickSettingsOpen.";
        private const string AdvOpenKey = "Orbiters.MyAvatar.FaceTracking.NativeAdvancedOpen.";
        private const string LogoPath = "Packages/orbiters.myavatar/Editor/UI/VRCFaceTrackingLogo.svg.txt";
        private static readonly string[] SmoothingCaptions =
        {
            "Snappy: the template's own smoothing, values almost as the tracker sends them. Best with a tracker sending 60 frames a second or more.",
            "Smoothed like OSCmooth: the face glides between the tracker's frames, the mouth a little slower, and others see it glide between network updates instead of jumping. Recommended.",
            "Calm: everything glides, the mouth most, for you and for others. Hides tracking jitter, at the cost of a slight lag.",
        };

        private readonly MyAvatar avatar;
        private readonly VisualElement hero, live, plan, creditSlot;
        private readonly Label note;
        private VisualElement heroTop;
        private IVisualElementScheduledItem pending;
        private string shown, shownCredit;
        private GameObject root;
        private FaceTrackingReport report;

        internal FaceTrackingSection(MyAvatar avatar) : base("Face tracking", card: false)
        {
            this.avatar = avatar;
            ToolHero.Style(this);
            // The live test shows above the frame; the frame keeps the quick settings while it runs.
            live = new VisualElement(); Body.Add(live);
            hero = new VisualElement(); Body.Add(hero);
            plan = new VisualElement(); Body.Add(plan);
            note = new Label(); note.AddToClassList("ft-note"); note.style.display = DisplayStyle.None; Body.Add(note);
            creditSlot = new VisualElement(); Body.Add(creditSlot);
            UpdateCredit(legacy: false);
            RegisterCallback<DetachFromPanelEvent>(_ => { Unsubscribe(); detached = true; FaceTrackingTest.Current?.Unwatch(this); });
            // It listens while in a panel only. Back in one (the Inspector rebuilt or docked again): listen again, and catch up on what changed meanwhile.
            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                Subscribe();
                if (Test != null) Test.Watch(this);
                if (detached) { detached = false; Schedule(); }
            });
            Refresh();
        }

        private void UpdateCredit(bool legacy)
        {
            string key = legacy ? "legacy" : "native";
            if (shownCredit == key) return;
            shownCredit = key;
            creditSlot.Clear();
            if (legacy)
                ToolHero.Credit(creditSlot, "Face tracking blendshapes are animated by", "Adjerry91’s Face Tracking Templates", FaceTrackingDetection.Repository,
                    FaceTrackingDetection.Repository + "\nCredit this on your store or product page when you sell an avatar that uses it.");
            else
                ToolHero.Credit(creditSlot, "Native face tracking is built with", "Pawlygon’s VRC Facetracking (MIT)", FaceTrackingNative.PawlygonRepository,
                    FaceTrackingNative.PawlygonRepository + "\nMIT License (Copyright (c) 2024 Choki). Uses VRChat's built-in native Face Tracking (SDK 3.10.6+).");
        }

        private bool detached;
        private System.IDisposable changes, edits;
        // What the other setups were last read from (DuplicateSetups.Key): a component or asset edit looks again only when it moved.
        private long setupsKey;

        private void Subscribe()
        {
            Unsubscribe();
            changes = AvatarChanges.Watch(avatar, AvatarFacets.Hierarchy | AvatarFacets.Undo, _ => { pending?.Pause(); Refresh(); });
            edits = AvatarChanges.Watch(avatar, AvatarFacets.Components | AvatarFacets.Imports, _ =>
            {
                var current = avatar ? TextureOptimization.AvatarRoot(avatar) : null;
                if (DuplicateSetups.Key(current != null ? current.transform : null) != setupsKey) { pending?.Pause(); Refresh(); }
            });
            PackageSetup.Finished += SetupFinished;
            FaceTrackingTest.Changed += TestChanged; FaceTrackingTest.Rendered += Repaint;
        }

        private void Unsubscribe()
        {
            changes?.Dispose(); changes = null; edits?.Dispose(); edits = null; PackageSetup.Finished -= SetupFinished;
            FaceTrackingTest.Changed -= TestChanged; FaceTrackingTest.Rendered -= Repaint;
        }

        private void SetupFinished(int id) { if (avatar && id == avatar.GetInstanceID()) Schedule(); }

        private MyAvatarFaceTracking Marker => report?.Ours;
        private FaceTrackingTest Test => FaceTrackingTest.Current != null && root != null && FaceTrackingTest.Current.Root == root ? FaceTrackingTest.Current : null;

        private void Schedule()
        {
            pending?.Pause();
            pending = schedule.Execute(Refresh).StartingIn(400);
        }

        private void Refresh()
        {
            // What a download finished meanwhile did (or why it didn't), said once.
            string finishedNative = FaceTrackingSetup.DownloadsNative.TakeNote(avatar);
            string finished = finishedNative ?? FaceTrackingSetup.Downloads.TakeNote(avatar);
            bool finishedWell = finished != null && (finished.StartsWith("Face tracking is on", System.StringComparison.Ordinal) || finished.StartsWith("Native face tracking is on", System.StringComparison.Ordinal));
            // Native face tracking on once its download was imported: the card says what's next, as after a replace here.
            if (finishedNative != null && finishedWell) { done = true; SetNote(null, false); }
            else if (finished != null) SetNote(finished, !finishedWell, report: false);
            root = avatar ? TextureOptimization.AvatarRoot(avatar) : null;
            setupsKey = DuplicateSetups.Key(root != null ? root.transform : null);
            report = FaceTrackingDetection.Inspect(root != null ? root.transform : null);
            if (!report.IsNative) done = false;
            CheckFace();
            string parts = ":" + report.Eyes.Found + "/" + report.Mouth.Found + ":" + report.NativeMappedKeys;
            bool waitingNative = FaceTrackingSetup.DownloadsNative.Waiting(avatar);
            bool waitingLegacy = FaceTrackingSetup.Downloads.Waiting(avatar);
            string twice = report.Ours != null ? ":" + string.Join("|", report.Foreign.Signals) : "";
            // What fits the face, and what was left out for ours: the frame changes when either does.
            twice += ":" + (report.Fit != null ? report.Fit.Setup.GetInstanceID() + "/" + report.Fit.MissingShapes + "/" + report.Fit.Shapes : "") +
                     ":" + string.Join("|", report.LeftOut.Select(o => o.GetInstanceID()));
            // The other setups and what else their objects carry: once the person moves that out, the replace is offered.
            if (root != null && (report.Fit != null || report.Foreign.Found))
            {
                var others = FaceTrackingReplace.Others(root.transform);
                twice += ":" + string.Join("|", others.Select(o => o.GetInstanceID())) + ":" + FaceTrackingReplace.AlsoCarried(others, root.transform);
            }
            string state = report.IsNative ? "native:" + done + ":" + twice + report.Ours.GetInstanceID() + ":" + report.Found + parts + ":" + FaceTrackingNative.SyncedBits(report.Ours, root != null ? root.transform : null) + ":" + faceIssue
                : report.IsLegacy ? "ours:" + twice + report.Ours.GetInstanceID() + ":" + report.Found + parts + ":" + report.Standard?.Id + ":" + faceIssue + ":" + waitingNative
                : report.Fit != null && report.Fit.ForAnotherBody ? "another:" + twice + ":" + report.NativeMappedKeys + ":" + waitingNative
                : report.Existing != null ? "other:" + twice + ":" + report.Existing + ":" + report.ExistingIsLegacy + ":" + waitingNative
                : (report.NativeReady || report.Ready) ? "ready:" + twice + report.Standard.Id + ":" + report.Found + parts + ":" + report.LegacyExtraBits + ":" + report.CurrentSyncedBits + ":" + FaceTrackingNative.SdkSupported + ":" + FaceTrackingNative.PawlygonInstalled + ":" + FaceTrackingDetection.TemplatesInstalled + ":" + waitingNative + ":" + waitingLegacy : "";
            style.display = state.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            if (state != shown)
            {
                shown = state;
                hero.Clear(); Actions.Clear(); heroTop = null; smoothing = null;
                replaceOld = null;
                ResetNativeUiRefs();
                UpdateCredit(legacy: report.IsLegacy || (report.ExistingIsAdjerry && !report.IsNative && !(report.Ours == null && report.Fit != null && report.Fit.ForAnotherBody)));
                if (report.IsNative) ShowNative();
                else if (report.IsLegacy) ShowOurs();
                else if (report.Fit != null && report.Fit.ForAnotherBody) ShowAnotherBody();
                else if (report.Existing != null) ShowOther();
                else if (report.NativeReady || report.Ready) ShowSuggestion();
            }
            else if (report.IsNative) UpdateNativeSettings();
            else UpdateSettings();
            // Watched while on screen only: the card is made some frames before it is shown, or never shown.
            if (Test != null && report.Ours != null) { if (panel != null) Test.Watch(this); Test.Apply(report.Ours); }
            ShowTest();
            UpdateNotice();
        }

        // ---- Hero ----

        private (VisualElement frame, VisualElement actions) Hero(string eyebrow, string eyebrowClass, string title, string subtitle, string version = null,
            float? share = null, string shareTip = null)
        {
            var frame = new ToolHero(hero, new Color(0f, .85f, .43f, .18f), eyebrow, eyebrowClass, title, subtitle, version);
            heroTop = frame.Top;
            var badge = frame.Badge;
            var ring = new FaceTrackingRing(); ring.AddToClassList("ft-hero__ring"); badge.Add(ring);
            // VRCFaceTracking's mark inside the ring; the ring fills with the face's share of the tracking shapes.
            var svg = AssetDatabase.LoadAssetAtPath<TextAsset>(LogoPath);
            if (svg != null) { var logo = new OrbitersVectorLogo(svg.text); logo.AddToClassList("ft-hero__logo"); badge.Add(logo); }
            if (share != null)
            {
                // What the ring tells instead: how much of another setup moves this face.
                float fraction = share.Value;
                ring.schedule.Execute(() => ring.Set(fraction, svg != null ? "" : Mathf.RoundToInt(fraction * 100f) + "%"));
                badge.tooltip = shareTip;
            }
            else if (report.Standard != null && report.Needed > 0)
            {
                float fraction = report.Found / (float)report.Needed;
                ring.schedule.Execute(() => ring.Set(fraction, svg != null ? "" : Mathf.RoundToInt(fraction * 100f) + "%"));
                badge.tooltip = Mathf.RoundToInt(fraction * 100f) + "%: " + report.Found + " of the " + report.Needed + " main " + report.Standard.Label + " shapes are on the face" +
                                (report.Missing.Count > 0 ? " (not: " + string.Join(", ", report.Missing) + ")." : ".");
            }
            else ring.schedule.Execute(() => ring.Set(1f, svg != null ? "" : "✓", "set up"));
            return (frame.Frame, frame.Actions);
        }

        // The ring, title and actions; hidden while the live test shows above the frame.
        private void ShowHeroTop(bool show)
        {
            if (heroTop != null) heroTop.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            if (hero.childCount > 0) hero[0].EnableInClassList("ft-hero--settings-only", !show);
        }

        private void ShowSuggestion()
        {
            var standard = report.Standard;
            bool both = report.Eyes.Ready && report.Mouth.Ready;
            var ready = report.Mouth.Ready ? report.Mouth : report.Eyes;
            var other = ready == report.Mouth ? report.Eyes : report.Mouth;
            // Native face tracking is the offer: the face's shapes counted as VRChat's expressions, not as a legacy template's.
            string coverage = report.NativeMappedKeys > 0
                ? "“" + report.Face.name + "” has shapes for " + report.NativeMappedKeys + " of VRChat's 102 face tracking expressions" +
                  (!both && report.Ready && other.Found == 0 ? ", and no " + Word(other) + " shapes yet" : "")
                : "“" + report.Face.name + "”";
            string mappedText = ".";
            bool waitingNative = FaceTrackingSetup.DownloadsNative.Waiting(avatar);
            bool waitingLegacy = FaceTrackingSetup.Downloads.Waiting(avatar);
            bool sdkOk = FaceTrackingNative.SdkSupported;

            string subtitle = coverage + mappedText +
                " VRChat native face tracking uses 0 synced parameter bits and works with Selfie Expression, face-tracked headsets, and OSC." +
                (waitingNative ? " Native face tracking goes on as soon as Unity finishes importing."
                    : waitingLegacy ? " Legacy face tracking goes on as soon as Unity finishes importing."
                    : sdkOk && !FaceTrackingNative.PawlygonInstalled ? " Pawlygon VRC Facetracking is downloaded first (plan shown before anything changes)." : "");

            // Any other setup is shown on its own frame (ShowOther, ShowAnotherBody): here the avatar has none.
            var (frame, actions) = Hero((both || !report.Ready) ? "READY FOR NATIVE FACE TRACKING" : "READY FOR NATIVE " + Tracking(ready).ToUpperInvariant(), null,
                (both || !report.Ready) ? "Native face tracking available" : char.ToUpperInvariant(Tracking(ready)[0]) + Tracking(ready).Substring(1) + " available",
                subtitle, sdkOk ? "0 synced bits" : "Needs SDK " + FaceTrackingNative.RequiredSdkVersion + "+");
            ShowParts(actions);

            if (!sdkOk)
            {
                var banner = new VisualElement(); banner.AddToClassList("ft-banner");
                var msg = new Label(FaceTrackingNative.SdkRequirementMessage() + " Update the VRChat SDK to use native face tracking (0 synced bits), or use the legacy template below.");
                msg.AddToClassList("ft-banner__text"); banner.Add(msg);
                actions.parent.Insert(actions.parent.IndexOf(actions), banner);
            }

            Button addNative = null;
            string primaryLabel = waitingNative ? "Downloading…"
                : !sdkOk ? "Update SDK & add native"
                : "Add native face tracking";
            addNative = MyAvatarEditor.PressButton(primaryLabel, () =>
            {
                addNative.SetEnabled(false);
                StartNativeInstallFlow(() => addNative.SetEnabled(!FaceTrackingSetup.DownloadsNative.Waiting(avatar)));
            });
            addNative.AddToClassList("ft-primary");
            addNative.tooltip = sdkOk
                ? "Add VRChat native face tracking via Pawlygon (0 synced parameter bits, one Undo step)."
                : "Show the Creator Companion update plan for VRChat SDK " + FaceTrackingNative.RequiredSdkVersion + "+ and Pawlygon VRC Facetracking.";
            addNative.SetEnabled(report.NativeReady && !waitingNative && !waitingLegacy);
            actions.Add(addNative);

            var docs = MyAvatarEditor.Button("VRChat docs", () => Application.OpenURL(FaceTrackingNative.VrchatDocsUrl));
            docs.AddToClassList("ft-ghost");
            docs.tooltip = "Open VRChat's official native Face Tracking documentation:\n" + FaceTrackingNative.VrchatDocsUrl;
            actions.Add(docs);

            // Secondary option: legacy Adjerry91 template with real computed extra synced parameter bits on THIS avatar.
            if (!report.Ready) return;
            var legacyAlt = new VisualElement(); legacyAlt.AddToClassList("ft-legacy-alt"); frame.Add(legacyAlt);
            var legacyRow = new VisualElement(); legacyRow.AddToClassList("ft-legacy-alt__row"); legacyAlt.Add(legacyRow);
            Button addLegacy = null;
            addLegacy = MyAvatarEditor.PressButton(waitingLegacy ? "Downloading legacy…" : "Use legacy template (Adjerry91)", () =>
            {
                addLegacy.SetEnabled(false);
                var missing = FaceTrackingSetup.Missing();
                if (missing.Count > 0)
                {
                    SetNote(null, false);
                    plan.Clear();
                    plan.Add(new PackageSetupPrompt(FaceTrackingSetup.Downloads, avatar, missing, "legacy face tracking", (result, warning) =>
                    {
                        plan.Clear();
                        SetNote(result, warning);
                        addLegacy.SetEnabled(!FaceTrackingSetup.Downloads.Waiting(avatar));
                        shown = null;
                        Refresh();
                    }));
                    return;
                }
                SetNote("Setting up legacy face tracking…", false);
                schedule.Execute(() =>
                {
                    string result = root != null ? FaceTrackingSetup.Start(avatar, root.transform) : "The avatar is no longer open.";
                    SetNote(result, result != null);
                    addLegacy.SetEnabled(true);
                    Refresh();
                });
            });
            addLegacy.AddToClassList("ft-secondary");
            addLegacy.tooltip = "Install Adjerry91's legacy OSC template with VRCFury and VRCFaceTracking (compatible with older VRChat SDKs, uses avatar synced parameter bits).";
            addLegacy.SetEnabled(!waitingNative && !waitingLegacy);
            legacyRow.Add(addLegacy);

            var legacyFit = new Label("Adjerry91’s " + standard.Label + " template fits this face: " + report.Found + " of its " + report.Needed + " shapes.");
            legacyFit.AddToClassList("ft-legacy-alt__fit");
            legacyAlt.Add(legacyFit);
            var legacyWarn = new Label(LegacyBitsWarningText(report));
            legacyWarn.AddToClassList("ft-legacy-alt__warn");
            legacyAlt.Add(legacyWarn);
        }

        internal static string LegacyBitsWarningText(FaceTrackingReport r)
        {
            if (r == null) return "";
            int extra = r.LegacyExtraBits;
            int remaining = r.RemainingAfterLegacy;
            string adds = (r.MeasuredTemplate ? "Legacy adds " : "Legacy adds about ") + FaceTrackingMigration.SyncedBits(extra) + "; VRChat face tracking adds none.";
            if (remaining < 0)
                return adds + $" Counted before compression, this avatar is already at {r.CurrentSyncedBits} of VRChat’s {ParameterBudget.MaxSyncedBits}: VRCFury packs parameters at upload, so the real total shows only after a build.";
            return adds + $" About {remaining} of VRChat’s {ParameterBudget.MaxSyncedBits} stay free (counted before compression).";
        }

        // <paramref name="accepting"/> runs once the download plan is accepted, right before the download; <paramref
        // name="title"/> and <paramref name="confirm"/> word the plan when the download is a step of something else
        // ("Before replacing face tracking", "Download & replace").
        private void StartNativeInstallFlow(System.Action onDone, System.Action accepting = null, string title = null, string confirm = null)
        {
            bool needsSdkUpgrade = !FaceTrackingNative.SdkSupported;
            var missing = FaceTrackingSetup.MissingNative();

            if (needsSdkUpgrade)
            {
#if MYAVATAR_VPM
                SetNote(null, false);
                plan.Clear();
                plan.Add(new PackageSetupPrompt(FaceTrackingNative.PlanUpgradeAsync, "VRChat SDK " + FaceTrackingNative.RequiredSdkVersion + "+ and Pawlygon face tracking", async (accepted, progress) =>
                {
                    accepting?.Invoke();
                    string res = await FaceTrackingSetup.DownloadsNative.InstallAsync(avatar, accepted, progress);
                    return (res, !FaceTrackingSetup.DownloadsNative.Waiting(avatar));
                }, (result, warning) =>
                {
                    plan.Clear();
                    SetNote(result, warning);
                    onDone?.Invoke();
                    shown = null;
                    Refresh();
                }));
#else
                SetNote("Update VRChat SDK - Avatars to " + FaceTrackingNative.RequiredSdkVersion + " or newer and add " + FaceTrackingNative.PawlygonPackageId +
                        " (" + FaceTrackingNative.PawlygonVpmUrl + ") in the VRChat Creator Companion, then try again.", true);
                onDone?.Invoke();
#endif
                return;
            }

            if (missing.Count > 0)
            {
                SetNote(null, false);
                plan.Clear();
                plan.Add(new PackageSetupPrompt(FaceTrackingSetup.DownloadsNative, avatar, missing, "native face tracking", (result, warning) =>
                {
                    plan.Clear();
                    SetNote(result, warning);
                    onDone?.Invoke();
                    shown = null;
                    Refresh();
                }, accepting, title, confirm));
                return;
            }

            SetNote("Setting up native face tracking…", false);
            schedule.Execute(() =>
            {
                string result = root != null ? FaceTrackingSetup.StartNative(avatar, root.transform) : "The avatar is no longer open.";
                SetNote(result, result != null);
                onDone?.Invoke();
                shown = null;
                Refresh();
            });
        }

        // VRCFaceTracking runs on the PC beside VRChat and sends it the tracker's data.
        private static Button VrcftLink()
        {
            var link = MyAvatarEditor.Button("Get VRCFaceTracking", () => Application.OpenURL(FaceTrackingDetection.VrcftInstall));
            link.AddToClassList("ft-ghost");
            link.tooltip = "VRCFaceTracking is the free desktop app that sends your tracker's data to VRChat. Opens its install guide:\n" + FaceTrackingDetection.VrcftInstall;
            return link;
        }

        // What each part is called in the card: "eye" shapes and eye tracking, "mouth" shapes and lip tracking.
        private static string Word(FaceTrackingPart part) => part.Name == "Eyes" ? "eye" : "mouth";
        private static string Tracking(FaceTrackingPart part) => part.Name == "Eyes" ? "eye tracking" : "lip tracking";

        private static string Shapes(FaceTrackingPart part, FaceTrackingStandard standard) =>
            (part.Found == part.Needed ? "all " : part.Found + " of the ") + part.Needed + " " + standard.Label + " " + Word(part) + " shapes";

        // The parts of the face that will move, above the actions: a green dot for a part with most of its shapes, amber for
        // some, grey for none (left out until the face has them).
        private void ShowParts(VisualElement actions)
        {
            var row = new VisualElement(); row.AddToClassList("ft-parts");
            foreach (var part in new[] { report.Mouth, report.Eyes })
            {
                if (part.Needed == 0) continue;
                var chip = new VisualElement(); chip.AddToClassList("ft-part");
                chip.AddToClassList(part.Ready ? "ft-part--ready" : part.Found > 0 ? "ft-part--some" : "ft-part--none");
                var dot = new VisualElement(); dot.AddToClassList("ft-part__dot"); chip.Add(dot);
                var name = new Label(part.Name == "Eyes" ? "Eyes" : "Lips & mouth"); name.AddToClassList("ft-part__name"); chip.Add(name);
                var count = new Label(part.Found == 0 ? "missing" : part.Found + "/" + part.Needed); count.AddToClassList("ft-part__count"); chip.Add(count);
                chip.tooltip = (part.Found == 0 ? "Not tracked: the face has none of the " + part.Needed + " " + Word(part) + " shapes" :
                                   part.Found + " of the " + part.Needed + " " + Word(part) + " shapes are on the face, tracked") +
                               (part.Missing.Count > 0 ? ".\nMissing: " + string.Join(", ", part.Missing) + "." : ".");
                row.Add(chip);
            }
            actions.parent.Insert(actions.parent.IndexOf(actions), row);
        }

        private void ShowOurs()
        {
            var marker = report.Ours;
            string standard = report.Standard != null ? report.Standard.Label : marker.standard;
            string coverage = report.Standard == null ? "" : (report.Found == report.Needed ? "All " : report.Found + " of the ") + report.Needed + " " + standard + " shapes are on “" +
                (marker.face != null ? marker.face.name : "the face") + "”; names that differ are matched at upload.";
            foreach (var part in new[] { report.Eyes, report.Mouth })
                if (report.Standard != null && part.Found == 0)
                    coverage += " No " + Word(part) + " shapes yet: their parameters are left out at upload until the face has them.";
            string version = FaceTrackingDetection.TemplatesVersion;
            var (frame, actions) = faceIssue != null
                ? Hero("CHECK THE FACE", "warning", "Adjerry91’s face tracking template", faceIssue, version != null ? "v" + version : null)
                : Hero(report.Foreign.Found ? "FACE TRACKING SET UP TWICE" : "FACE TRACKING ON", report.Foreign.Found ? "warning" : null, "Adjerry91’s face tracking template", coverage + " Run VRCFaceTracking on your PC with VRChat to use it." + LeftOutText(),
                    version != null ? "v" + version : null);
            if (faceIssue == null && report.Standard != null) ShowParts(actions);
            WarnTwice(actions);
            if (faceIssue != null && faceFound != null)
            {
                var repoint = MyAvatarEditor.Button("Point at “" + faceFound.name + "”", null);
                repoint.AddToClassList("ft-primary");
                repoint.tooltip = "Point the template at the face where it is now (one Undo step).";
                repoint.clicked += () =>
                {
                    SetEnabled(false);
                    schedule.Execute(() =>
                    {
                        string problem = root != null ? FaceTrackingSetup.Repoint(marker, root.transform) : null;
                        SetEnabled(true); SetNote(problem, problem != null); Refresh();
                    });
                };
                actions.Add(repoint);
            }
            var test = MyAvatarEditor.Button("Test live", null);
            // Set up twice: leaving the old one out is the step to take first.
            test.AddToClassList(faceIssue != null && faceFound != null || report.Foreign.Found ? "ft-ghost" : "ft-primary");
            test.tooltip = "Drive this avatar's face tracking with your iPhone (iFacialMocap or Live Link Face) or the simulator, without Play Mode. " +
                           "The template, the quick settings and your base's corrective blendshapes are put together as at upload, in a second.";
            test.clicked += StartTest;
            actions.Add(test);

            var switchNative = MyAvatarEditor.Button(FaceTrackingSetup.DownloadsNative.Waiting(avatar) ? "Downloading…" : SwitchLabel, () => ShowMigrationPrompt());
            switchNative.AddToClassList("ft-ghost");
            switchNative.tooltip = "Replace this legacy OSC template with VRChat's built-in face tracking, which uses none of the avatar's synced parameter memory (0 bits). Shows everything that will be removed first.";
            switchNative.SetEnabled(!FaceTrackingSetup.DownloadsNative.Waiting(avatar));
            actions.Add(switchNative);

            actions.Add(VrcftLink());
            var select = MyAvatarEditor.Button("Select", () => { Selection.activeGameObject = marker.gameObject; EditorGUIUtility.PingObject(marker.gameObject); });
            select.AddToClassList("avatar-link");
            select.tooltip = "Select the template on the avatar.";
            Actions.Add(select);
            var remove = MyAvatarEditor.Button("Remove", null);
            remove.AddToClassList("avatar-link");
            remove.tooltip = "Take the template off this avatar. Undo puts it back; the downloaded templates stay installed.";
            remove.clicked += () =>
            {
                FaceTrackingTest.StopAll();
                SetEnabled(false);
                schedule.Execute(() => { string problem = FaceTrackingSetup.Remove(marker); SetEnabled(true); SetNote(problem, problem != null); Refresh(); });
            };
            Actions.Add(remove);
            BuildSettings(frame);
        }

        // Why the template does not animate the marker's face where it is now (null when it does), and the face to point it at.
        private string faceIssue;
        private SkinnedMeshRenderer faceFound;

        private void CheckFace()
        {
            faceIssue = null; faceFound = null;
            var marker = report.Ours;
            if (marker == null || root == null) return;
            faceFound = FaceTrackingSetup.CurrentFace(marker, root.transform);
            if (faceFound == null) { faceIssue = "The face mesh is missing and no face was found on this avatar: face tracking won't move the face."; return; }
            if (faceFound != marker.face) { faceIssue = "The saved face mesh is missing. Uploads use “" + faceFound.name + "”, the face found on this avatar; point face tracking at it to keep them in step."; return; }
            if (marker.mode == FaceTrackingMode.Native) return;
            string path = AnimationUtility.CalculateTransformPath(faceFound.transform, root.transform);
            string target = FaceTrackingSetup.BodyTarget(marker.gameObject);
            if (target != null && target != path)
                faceIssue = "“" + faceFound.name + "” moved or was renamed since face tracking was set up: the template still points at “" + target + "”. Uploads follow the face; point the template at it to keep them in step.";
        }

        // My Avatar's face tracking is on and another setup too: the strong warning, and a way to the other one.
        private void WarnTwice(VisualElement actions)
        {
            if (!report.Foreign.Found) return;
            ToolHero.DuplicateWarning(actions, DuplicateSetups.FaceTracking, report.Foreign, installed: true);
            // Every other setup goes out together, or none: one left in would still bring face tracking twice.
            var old = root != null ? FaceTrackingReplace.Others(root.transform) : new List<GameObject>();
            if (old.Any(o => o != root))
            {
                string carried = FaceTrackingReplace.AlsoCarried(old, root.transform);
                if (carried != null) ToolHero.Warning(actions, carried, strong: false);
                else
                {
                    bool one = old.Count == 1;
                    var leave = MyAvatarEditor.PressButton(one ? "Leave the old one out" : "Leave the old ones out", () =>
                    {
                        string problem = root != null ? FaceTrackingReplace.Replace(root.transform, old, native: false) : "The avatar is no longer open.";
                        SetNote(problem ?? FaceTrackingReplace.Named(old) + (one ? " stays" : " stay") + " in the scene, left out of uploads. Removing My Avatar's face tracking brings " + (one ? "it" : "them") + " back.", problem != null);
                        shown = null;
                        Refresh();
                    });
                    leave.AddToClassList("ft-primary");
                    leave.tooltip = "Tag " + FaceTrackingReplace.Named(old) + " EditorOnly: " + (one ? "it stays" : "they stay") + " in the scene and uploads leave " + (one ? "it" : "them") + " out (one Undo step).";
                    actions.Add(leave);
                }
            }
            SelectOther(actions, old, old.Count(o => o != root) > 1 ? "Select the others" : "Select the other");
        }

        // What My Avatar left out of uploads for its face tracking, said in the frame.
        private string LeftOutText() => report.LeftOut.Count == 0 ? ""
            : " Replaced " + FaceTrackingReplace.Named(report.LeftOut) + " (kept in your scene, left out of uploads; Remove brings " + (report.LeftOut.Count == 1 ? "it" : "them") + " back).";

        // Face tracking made for the body before a version swap (its shape names): replaced with native for this one.
        private void ShowAnotherBody()
        {
            var fit = report.Fit;
            // Every other setup goes out with it: one left in would still bring face tracking twice.
            var old = root != null ? FaceTrackingReplace.Old(root.transform, fit) : new List<GameObject> { fit.Setup };
            bool one = old.Count == 1;
            bool waiting = FaceTrackingSetup.DownloadsNative.Waiting(avatar);
            // On the avatar itself (its own controllers, a component on its root object) nothing can be left out on its own.
            bool onAvatar = root != null && fit.Setup == root;
            bool inControllers = onAvatar && FaceTrackingReplace.OnTheRoot(root.transform).Count == 0;
            string carried = root != null ? (onAvatar ? FaceTrackingReplace.AlsoCarried(root, root.transform) : FaceTrackingReplace.AlsoCarried(old, root.transform)) : null;
            string sub = (onAvatar ? "This avatar's own face tracking" : one ? "“" + old[0].name + "”" : "Face tracking on " + FaceTrackingReplace.Named(old)) +
                         " was made for another body: " + fit.Said(!onAvatar && !one) + ", so most of the face stays still. " +
                         (inControllers ? carried : carried != null ? "" : "Replace " + (one ? "it" : "them") + " with VRChat face tracking made for this body, which uses none of the avatar's parameter memory. The old " +
                                                 (one ? "one stays" : "ones stay") + " in your scene, left out of uploads; Remove brings " + (one ? "it" : "them") + " back." +
                                                 (!waiting && FaceTrackingNative.SdkSupported && !FaceTrackingNative.PawlygonInstalled ? " Pawlygon's face tracking is downloaded first (you see what before anything changes)." : "")) +
                         (waiting ? " The replace finishes by itself once Unity has imported Pawlygon." : "");
            string missing = fit.MissingShapes + " of the " + fit.Shapes + " shapes it moves aren't on “" + report.Face.name + "”: " + string.Join(", ", fit.Missing.Take(12)) +
                             (fit.Missing.Count > 12 ? " and " + (fit.Missing.Count - 12) + " more." : ".");
            var (frame, actions) = Hero("SET UP FOR ANOTHER BODY", "warning", "Face tracking made for another body", sub, null,
                share: (fit.Shapes - fit.MissingShapes) / (float)fit.Shapes, shareTip: missing);
            if (inControllers)
            {
                var review = MyAvatarEditor.Button(waiting ? "Downloading…" : "Review & switch to VRChat face tracking", () => ShowMigrationPrompt());
                review.AddToClassList("ft-primary");
                review.tooltip = "Shows the face tracking layers, parameters and menu items found in the avatar's own assets before anything changes; they are taken out of copies, with native face tracking added, in one Undo step.";
                review.SetEnabled(report.NativeReady && !waiting);
                actions.Add(review);
            }
            else if (carried != null)
            {
                ToolHero.Warning(actions, carried, strong: true);
                if (onAvatar)
                {
                    var avatarRoot = root;
                    var select = MyAvatarEditor.Button("Select “" + avatarRoot.name + "”", () => { Selection.activeGameObject = avatarRoot; EditorGUIUtility.PingObject(avatarRoot); });
                    select.AddToClassList("ft-ghost");
                    select.tooltip = "Select the avatar's root object: the component bringing this face tracking is in its Inspector.";
                    actions.Add(select);
                }
            }
            else
            {
                Button replace = null;
                replace = MyAvatarEditor.PressButton(waiting ? "Downloading…" : "Replace with face tracking for this body", () =>
                {
                    replace.SetEnabled(false);
                    StartReplace(old, () => replace.SetEnabled(!FaceTrackingSetup.DownloadsNative.Waiting(avatar)));
                });
                replace.AddToClassList("ft-primary");
                replace.tooltip = "One Undo step: " + FaceTrackingReplace.Named(old) + (one ? " is" : " are") + " tagged EditorOnly (" + (one ? "it stays" : "they stay") + " in the scene) and VRChat native face tracking for this face goes on." +
                                  (FaceTrackingNative.PawlygonInstalled ? "" : " Pawlygon VRC Facetracking is downloaded first (its plan shows before anything changes).");
                replace.SetEnabled(report.NativeReady && !waiting);
                actions.Add(replace);
                if (report.NativeReady && !waiting) replaceOld = old;
            }
            SelectOther(actions, old, one ? "Select the old one" : "Select the old ones");
        }

        // Leaves <paramref name="old"/> out of uploads and adds native face tracking (one Undo step); Pawlygon is downloaded
        // first when missing, and the replace then finishes by itself.
        private void StartReplace(List<GameObject> old, System.Action onDone)
        {
            if (root == null || old == null || old.Count == 0) return;
            if (!FaceTrackingNative.SdkSupported || FaceTrackingSetup.MissingNative().Count > 0)
            {
                // Kept only once the download is accepted: a plan closed unanswered (the Inspector closed, another avatar
                // selected) leaves nothing that a later download would finish.
                var replaceRoot = root.transform;
                StartNativeInstallFlow(() =>
                {
                    // Turned down or failed: nothing waits any more.
                    if (!FaceTrackingSetup.DownloadsNative.Waiting(avatar) && replaceRoot != null) FaceTrackingReplace.Forget(replaceRoot);
                    onDone?.Invoke();
                }, () => FaceTrackingReplace.Pending(replaceRoot, old), "Before replacing face tracking", "Download & replace");
                return;
            }
            SetNote("Replacing face tracking…", false);
            schedule.Execute(() =>
            {
                string problem = root != null ? FaceTrackingReplace.Replace(root.transform, old) : "The avatar is no longer open.";
                SetNote(problem, problem != null);
                done = problem == null;
                onDone?.Invoke();
                shown = null;
                Refresh();
            });
        }

        /// <summary>The notice at the top of the avatar's card (<see cref="FaceTrackingNotice"/>): this section says what it shows.</summary>
        internal FaceTrackingNotice Notice
        {
            get => topNotice;
            set { topNotice = value; UpdateNotice(); }
        }
        private FaceTrackingNotice topNotice;

        // What the frame offers to replace now (ShowAnotherBody), for the notice's own button; null when it offers none.
        private List<GameObject> replaceOld;

        private void UpdateNotice()
        {
            if (topNotice == null) return;
            var fit = report?.Fit;
            if (report != null && report.Ours == null && fit != null && fit.ForAnotherBody && root != null)
            {
                bool several = replaceOld != null && replaceOld.Count > 1;
                var old = replaceOld;
                topNotice.Show("Face tracking was made for another body",
                    "Most of the face stays still: " + fit.Said(several) + "." +
                    (old != null ? " Replace swaps in VRChat face tracking made for this body; the old " + (several ? "ones stay" : "one stays") + " in your scene, left out of uploads." : ""),
                    old != null ? "Replace face tracking" : null, old != null ? () => { StartReplace(old, null); Reveal(); } : (System.Action)null,
                    "One Undo step." + (FaceTrackingNative.PawlygonInstalled ? "" : " Pawlygon's face tracking is downloaded first (you see what before anything changes)."),
                    Reveal);
            }
            else if (report != null && report.Ours != null && report.Foreign.Found)
                topNotice.Show("Face tracking is set up twice", "Every upload builds both: they move the same face and their parameters add up. The Face tracking card leaves the other one out in one click.",
                    null, null, null, Reveal);
            else topNotice.Hide();
        }

        // Face tracking for this body just went on (a replace, here or once its download was imported): the card says
        // what to do next right under its buttons, until OK or the next change of what is set up.
        private bool done;

        private void ShowDone(VisualElement actions)
        {
            if (!done) return;
            var strip = new VisualElement(); strip.AddToClassList("ft-banner"); strip.AddToClassList("ft-banner--done");
            var text = new Label("Done: face tracking for this body is on. Next, upload the avatar, then turn on face tracking in VRChat to see it move. Test live previews it here first.");
            text.AddToClassList("ft-banner__text"); strip.Add(text);
            var row = new VisualElement(); row.AddToClassList("ft-banner__actions"); strip.Add(row);
            var guide = MyAvatarEditor.Button("How to turn it on", () => Application.OpenURL(FaceTrackingNative.VrchatDocsUrl));
            guide.AddToClassList("ft-ghost");
            guide.tooltip = "VRChat's guide to face tracking:\n" + FaceTrackingNative.VrchatDocsUrl;
            row.Add(guide);
            var ok = MyAvatarEditor.Button("OK", () => { done = false; shown = null; Refresh(); });
            ok.AddToClassList("ft-ghost");
            row.Add(ok);
            actions.parent.Insert(actions.parent.IndexOf(actions) + 1, strip);
        }

        /// <summary>Shows this card where the person looks, as asked from another tool (MCB's face tracking warning).</summary>
        internal void Reveal()
        {
            shown = null;
            Refresh();
            schedule.Execute(() =>
            {
                GetFirstAncestorOfType<ScrollView>()?.ScrollTo(this);
                AddToClassList("ft-reveal");
                schedule.Execute(() => RemoveFromClassList("ft-reveal")).StartingIn(1600);
            }).StartingIn(60);
        }

        // Selects the objects carrying the other setups, when any does (not the avatar's own controllers).
        private void SelectOther(VisualElement actions, IReadOnlyList<GameObject> others, string label = "Select the other")
        {
            var targets = others.Where(o => o != null && (root == null || o != root)).ToList();
            if (targets.Count == 0) return;
            var select = MyAvatarEditor.Button(label, () => { Selection.objects = targets.ToArray<Object>(); EditorGUIUtility.PingObject(targets[0]); });
            select.AddToClassList("ft-ghost");
            select.tooltip = "Select " + FaceTrackingReplace.Named(targets) + ", the other face tracking " + (targets.Count == 1 ? "setup" : "setups") + " on this avatar.";
            actions.Add(select);
        }

        private void ShowOther()
        {
            // Two setups or more (a creator's prefab beside a template): every upload builds all of them.
            var others = root != null ? FaceTrackingReplace.Others(root.transform) : new List<GameObject>();
            bool twice = others.Count > 1;
            string title = twice ? "Face tracking set up twice" : report.ExistingIsNative ? "Native face tracking active" : "Legacy face tracking found";
            string sub = twice
                ? "Face tracking comes from " + FaceTrackingReplace.Named(others) + ", and every upload builds all of them: their parameters add up and they move the same face. " +
                  (report.ExistingIsLegacy ? "Switch to VRChat face tracking: they are left out of uploads together, in one Undo step." : "Keep one of them.")
                : report.ExistingIsNative
                ? "VRChat face tracking is already set up: " + report.Existing + "."
                : "Set up by " + (report.ExistingObject != null && report.ExistingObject != root ? "“" + report.ExistingObject.name + "”" : report.Existing) + ". " +
                  "Switch to VRChat's built-in face tracking to free the avatar's synced parameter memory and get My Avatar's quick settings and live test.";
            var (_, actions) = Hero(twice ? "FACE TRACKING SET UP TWICE" : "FACE TRACKING", twice ? "warning" : report.ExistingIsNative ? null : "muted", title, sub);
            if (report.ExistingIsLegacy)
            {
                var migrate = MyAvatarEditor.Button(FaceTrackingSetup.DownloadsNative.Waiting(avatar) ? "Downloading…" : SwitchLabel, () => ShowMigrationPrompt());
                migrate.AddToClassList("ft-primary");
                migrate.tooltip = "Take out the legacy OSC face tracking and add VRChat's built-in face tracking, which uses none of the avatar's synced parameter memory (0 bits). Shows what changes before anything does.";
                migrate.SetEnabled(!FaceTrackingSetup.DownloadsNative.Waiting(avatar));
                actions.Add(migrate);
            }
            if (twice) { SelectOther(actions, others, "Select them"); return; }
            if (report.ExistingObject == null) return;
            var target = report.ExistingObject;
            var select = MyAvatarEditor.Button("Select", () => { Selection.activeGameObject = target; EditorGUIUtility.PingObject(target); });
            select.AddToClassList("ft-ghost");
            actions.Add(select);
        }

        private void ShowMigrationPrompt()
        {
            if (root == null) return;
            plan.Clear();
            SetNote(null, false);
            var migration = FaceTrackingMigration.Inspect(root.transform);
            var card = new VisualElement(); card.AddToClassList("ft-migrate"); plan.Add(card);
            var title = new Label(SwitchLabel); title.AddToClassList("ft-migrate__title"); card.Add(title);
            bool sdk = FaceTrackingNative.SdkSupported, ready = sdk && FaceTrackingNative.PawlygonInstalled;

            // Setups on objects of their own that are not one of the templates My Avatar takes apart (a creator's prefab, its
            // own VRCFury or Modular Avatar setup): they stay as they are, left out of uploads, all together.
            var old = FaceTrackingReplace.Others(root.transform).Where(o => o != root).ToList();
            bool takenApart = old.All(other => migration.Objects.Any(o => o.Target != null && (other == o.Target || other.transform.IsChildOf(o.Target.transform))));
            bool one = old.Count == 1;
            if (migration.Blockers.Count > 0 || !takenApart)
            {
                // What still stops the switch once those are left out (My Avatar's own template carrying more, another
                // setup), said as it is: every one, and no button while any is left.
                string carried = old.Count > 0 ? FaceTrackingReplace.AlsoCarried(old, root.transform) : null;
                var still = FaceTrackingMigration.Inspect(root.transform, leaving: old).Blockers;
                if (old.Count == 0 || still.Count > 0) carried = string.Join(" ", new[] { carried }.Concat(still).Where(t => !string.IsNullOrEmpty(t)));
                var why = new Label(carried ?? FaceTrackingReplace.Named(old) + (one ? " stays untouched in your scene and is" : " stay untouched in your scene and are") +
                    " left out of uploads, while VRChat's built-in face tracking runs instead (it uses none of the avatar's parameter memory)." +
                    (report.IsLegacy ? " My Avatar's legacy template comes off too." : "") + " One Undo step; Remove brings " + (one ? "it" : "them") + " back.");
                why.AddToClassList("ft-migrate__summary"); card.Add(why);
                var buttons = new VisualElement(); buttons.AddToClassList("ft-migrate__actions"); card.Add(buttons);
                if (carried == null)
                {
                    Button leave = null;
                    leave = MyAvatarEditor.PressButton(ready ? "Switch" : !sdk ? "Update SDK & switch" : "Download & switch", () =>
                    {
                        leave.SetEnabled(false);
                        plan.Clear();
                        StartReplace(old, null);
                    });
                    leave.AddToClassList("ft-primary");
                    leave.tooltip = "Tag " + FaceTrackingReplace.Named(old) + " EditorOnly (" + (one ? "it stays" : "they stay") + " in the scene)" + (report.IsLegacy ? ", take off My Avatar's legacy template" : "") +
                                    " and add VRChat face tracking, in one Undo step." + (ready ? "" : " Pawlygon's face tracking is downloaded first (you see what before anything changes).");
                    buttons.Add(leave);
                }
                var close = MyAvatarEditor.Button("Cancel", () => plan.Clear());
                close.AddToClassList("ft-ghost");
                buttons.Add(close);
                return;
            }
            var candidates = FaceTrackingMigration.Inspect(root.transform, includeCustom: true);
            if (!candidates.HasAnything)
            {
                // Nothing to take out: switching would only add native face tracking beside the other one.
                var none = new Label("My Avatar found nothing it can take out of this face tracking: no layer moving the face with tracked values and no tracked parameter in the avatar's own controllers, parameters or menu. " +
                                     "Switching now would add VRChat face tracking beside it, so nothing changes. Take the other setup off by hand, then add face tracking here.");
                none.AddToClassList("ft-migrate__summary"); card.Add(none);
                var only = new VisualElement(); only.AddToClassList("ft-migrate__actions"); card.Add(only);
                var back = MyAvatarEditor.Button("Close", () => plan.Clear());
                back.AddToClassList("ft-ghost");
                only.Add(back);
                return;
            }
            string freed = migration.FreedSyncedBits > 0 ? "They use up to " + FaceTrackingMigration.SyncedBits(migration.FreedSyncedBits) + ", freed by the switch. " : "";
            var summary = new Label((migration.HasAnything
                ? "These legacy face tracking parts come out in one Undo step (shared assets are copied first, so other avatars never change). "
                : "These are face tracking parts inside the avatar's own controllers and parameters. The ones moving the face with tracked values are ticked; open a group to change what comes out. They come out of copies, in one Undo step. ") + freed);
            summary.AddToClassList("ft-migrate__summary"); card.Add(summary);

            if (!sdk)
            {
                var sdkWarn = new Label(FaceTrackingNative.SdkRequirementMessage() + " Confirming shows the SDK update and Pawlygon's download first.");
                sdkWarn.AddToClassList("ft-legacy-alt__warn"); sdkWarn.style.marginTop = 8; card.Add(sdkWarn);
            }

            // The answer first: the lists below can be long (Ultinova's own FX: dozens of layers and parameters), folded by kind.
            var row = new VisualElement(); row.AddToClassList("ft-migrate__actions"); card.Add(row);
            Button confirm = null;
            confirm = MyAvatarEditor.PressButton(!sdk ? "Update SDK & switch" : !ready ? "Download & switch" : "Remove selected & switch", () =>
            {
                confirm.SetEnabled(false);
                plan.Clear();
                if (!FaceTrackingNative.SdkSupported || FaceTrackingSetup.MissingNative().Count > 0)
                {
                    // Confirmed here: the switch finishes by itself once the download is imported (FaceTrackingSetup.FinishNative).
                    var switchRoot = root.transform;
                    StartNativeInstallFlow(() => { if (!FaceTrackingSetup.DownloadsNative.Waiting(avatar)) FaceTrackingMigration.Forget(switchRoot); },
                        () => FaceTrackingMigration.Confirm(switchRoot, migration), "Before switching to VRChat face tracking", "Download & switch");
                }
                else
                {
                    FaceTrackingTest.StopAll();
                    string problem = FaceTrackingMigration.Execute(root.transform, migration, addNative: true);
                    SetNote(problem, problem != null);
                    done = problem == null;
                    shown = null;
                    Refresh();
                }
            });
            confirm.AddToClassList("ft-primary");
            // Nothing ticked takes nothing out: native face tracking would come on beside the other one.
            confirm.SetEnabled(migration.HasAnything);
            confirm.tooltip = "Take out what is ticked and add VRChat face tracking, in one Undo step." + (ready ? "" : " Pawlygon's face tracking is downloaded first (you see what before anything changes).");
            row.Add(confirm);
            var cancel = MyAvatarEditor.Button("Cancel", () => plan.Clear());
            cancel.AddToClassList("ft-ghost");
            row.Add(cancel);

            // A fold per kind, like Quick settings: its title says how many are ticked; open when short.
            VisualElement Group(string name, int count, System.Func<string> ticked)
            {
                var fold = new VisualElement(); fold.AddToClassList("ft-fold"); fold.AddToClassList("ft-migrate__group"); card.Add(fold);
                var header = new VisualElement(); header.AddToClassList("ft-fold__header"); fold.Add(header);
                var chevron = new VectorIcon(IconGlyph.Chevron); chevron.AddToClassList("ft-fold__chevron"); header.Add(chevron);
                var label = new Label(name + " (" + count + ")"); label.AddToClassList("ft-fold__title"); header.Add(label);
                var aside = new Label(ticked != null ? ticked() : ""); aside.AddToClassList("ft-fold__summary"); header.Add(aside);
                var body = new VisualElement(); body.AddToClassList("ft-fold__body"); fold.Add(body);
                bool open = count <= 6;
                void Show() { body.style.display = open ? DisplayStyle.Flex : DisplayStyle.None; chevron.EnableInClassList("ft-fold__chevron--open", open); }
                header.RegisterCallback<PointerDownEvent>(e => { if (e.button != 0) return; open = !open; Show(); e.StopPropagation(); });
                if (ticked != null) body.RegisterCallback<ChangeEvent<bool>>(_ => aside.text = ticked());
                Show();
                return body;
            }

            var lines = migration.SummaryLines();
            if (lines.Count > 0)
            {
                var list = Group("Taken out", lines.Count, null);
                list.AddToClassList("ft-migrate__list");
                foreach (string line in lines)
                {
                    var item = new Label("• " + line); item.AddToClassList("ft-migrate__item"); list.Add(item);
                }
            }

            // The avatar's own face tracking (its parameters declaring tracked values, read by its controllers): its layers
            // moving the face with them (all a candidate layer is) and its tracked values start ticked.
            var own = Orbiters.Toolkit.Editor.VRChat.FaceTrackingFit.Brought(root.gameObject, root.transform).FirstOrDefault(s => s.By is VRC.SDK3.Avatars.Components.VRCAvatarDescriptor);
            void Optional<T>(VisualElement parent, List<T> selected, T item, string label, bool ticked = false)
            {
                // Box first, text after: rows of long names stay aligned and the text never pushes the box off the card.
                var toggle = new Toggle { text = label };
                toggle.AddToClassList("ft-migrate__pick");
                if (ticked) { toggle.SetValueWithoutNotify(true); selected.Add(item); }
                toggle.RegisterValueChangedCallback(e =>
                {
                    if (e.newValue) selected.Add(item);
                    else selected.Remove(item);
                    confirm.SetEnabled(migration.HasAnything);
                });
                parent.Add(toggle);
            }
            // With nothing packaged the summary above already asks for ticks.
            if (migration.HasAnything && candidates.Parameters.Count + candidates.Layers.Count + candidates.Menus.Count >
                migration.Parameters.Count + migration.Layers.Count + migration.Menus.Count)
            {
                var ownHint = new Label("These are in your own assets and read tracked values: tick only what you want taken out.");
                ownHint.AddToClassList("ft-migrate__summary"); card.Add(ownHint);
            }
            var parameters = candidates.Parameters.Where(x => !migration.Parameters.Any(p => p.Name == x.Name)).ToList();
            var layers = candidates.Layers.Where(x => !migration.Layers.Any(l => l.Slot == x.Slot && l.Controller == x.Controller && l.Index == x.Index)).ToList();
            var menus = candidates.Menus.Where(x => !migration.Menus.Any(m => m.Parent == x.Parent && m.Control == x.Control)).ToList();
            if (parameters.Count > 0)
            {
                var body = Group("Parameters", parameters.Count, () => parameters.Count(p => migration.Parameters.Contains(p)) + " ticked");
                foreach (var item in parameters)
                    Optional(body, migration.Parameters, item, $"“{item.Name}” ({FaceTrackingMigration.SyncedBits(item.Bits)})",
                        own != null && (own.Values.Contains(Orbiters.Toolkit.Editor.VRChat.FaceTrackingSetups.Value(item.Name) ?? "") || FaceTrackingMigration.IsOscmooth(item.Name)));
                ((Label)body.parent.Q(className: "ft-fold__summary")).text = parameters.Count(p => migration.Parameters.Contains(p)) + " ticked";
            }
            if (layers.Count > 0)
            {
                var body = Group("Layers", layers.Count, () => layers.Count(l => migration.Layers.Contains(l)) + " ticked");
                foreach (var item in layers)
                    Optional(body, migration.Layers, item, $"{item.Slot} layer “{item.LayerName}” in “{item.Controller.name}”", own != null && own.Controllers.Contains(item.Controller));
                ((Label)body.parent.Q(className: "ft-fold__summary")).text = layers.Count(l => migration.Layers.Contains(l)) + " ticked";
            }
            if (menus.Count > 0)
            {
                var body = Group("Menu items", menus.Count, () => menus.Count(m => migration.Menus.Contains(m)) + " ticked");
                foreach (var item in menus) Optional(body, migration.Menus, item, $"“{item.DisplayPath}”");
            }
            confirm.SetEnabled(migration.HasAnything);
        }

        private void SetNote(string text, bool warning, bool report = true) => AvatarSection.ShowNote(note, text, warning, "Face tracking", avatar, report);

        // The switch from a legacy OSC setup, said plainly (its tooltip tells what it costs and frees).
        internal const string SwitchLabel = "Switch to VRChat face tracking";

        // ---- Quick settings ----

        private SegmentedControl smoothing;
        private Label smoothingCaption, budgetText, foldSummary, trackerCaption;
        private VisualElement foldBody, customPanel;
        private VectorIcon chevron;
        private readonly List<(FaceTrackingFeature feature, VisualElement row, ToggleSwitch toggle, Label bits)> featureRows = new List<(FaceTrackingFeature, VisualElement, ToggleSwitch, Label)>();
        private readonly List<(FaceTrackingPreset preset, Button tile, FaceTrackerLogo logo)> trackerTiles = new List<(FaceTrackingPreset, Button, FaceTrackerLogo)>();
        private ToggleSwitch expressive;
        private BudgetBar budget;
        private FaceTrackingFeatureSet.Costs costs;
        private IVisualElementScheduledItem budgetPending;
        private bool overBudget;
        // The face tracking's bits as the budget counts them (parameters the avatar shares with the template once); -1
        // until measured after a change, when the template's own count shows.
        private int faceBits = -1;

        private bool Open
        {
            // Native face tracking works as it comes: its settings stay folded until asked for, so what just happened shows.
            get => Marker != null && SessionState.GetBool(OpenKey + Marker.GetInstanceID(), Marker.mode != FaceTrackingMode.Native);
            set { if (Marker != null) SessionState.SetBool(OpenKey + Marker.GetInstanceID(), value); }
        }

        // A fold at the bottom of the frame: the tracker first, every setting under Custom.
        private void BuildSettings(VisualElement frame)
        {
            var marker = Marker;
            if (marker == null) return;
            featureRows.Clear(); trackerTiles.Clear();
            costs = FaceTrackingFeatureSet.CostsOf(marker.gameObject);
            faceBits = -1;

            var fold = new VisualElement(); fold.AddToClassList("ft-fold"); frame.Add(fold);
            var header = new VisualElement(); header.AddToClassList("ft-fold__header"); fold.Add(header);
            chevron = new VectorIcon(IconGlyph.Chevron); chevron.AddToClassList("ft-fold__chevron"); header.Add(chevron);
            var title = new Label("Quick settings"); title.AddToClassList("ft-fold__title"); header.Add(title);
            foldSummary = new Label(); foldSummary.AddToClassList("ft-fold__summary"); header.Add(foldSummary);
            header.tooltip = "Applied when you upload, and live in the test.";
            // Opens on press; the change is only the fold's.
            header.RegisterCallback<PointerDownEvent>(e => { if (e.button != 0) return; Open = !Open; UpdateFold(); e.StopPropagation(); });
            foldBody = new VisualElement(); foldBody.AddToClassList("ft-fold__body"); fold.Add(foldBody);

            // The trackers
            var tiles = new VisualElement(); tiles.AddToClassList("ft-trackers"); foldBody.Add(tiles);
            var choices = FaceTrackingFeature.Trackers.Select(t => (t.preset, t.label, t.sub, tooltip: t.note + " " + costs.Total(t.features & report.Trackable) + " bits."))
                .Append((FaceTrackingPreset.Custom, "Custom", "Your choice", "Choose each feature, the smoothing and the expressive mouth yourself."));
            foreach (var (preset, label, sub, tip) in choices)
            {
                var tile = MyAvatarEditor.Button("", () => Change("Face tracking tracker", m => FaceTrackingFeature.Choose(m, preset)));
                tile.AddToClassList("ft-tracker");
                tile.tooltip = tip;
                var logo = new FaceTrackerLogo(preset); logo.AddToClassList("ft-tracker__logo"); tile.Add(logo);
                var name = new Label(label); name.AddToClassList("ft-tracker__name"); name.pickingMode = PickingMode.Ignore; tile.Add(name);
                var detail = new Label(sub); detail.AddToClassList("ft-tracker__sub"); detail.pickingMode = PickingMode.Ignore; tile.Add(detail);
                tiles.Add(tile);
                trackerTiles.Add((preset, tile, logo));
            }
            trackerCaption = new Label(); trackerCaption.AddToClassList("ft-trackers__caption"); foldBody.Add(trackerCaption);

            customPanel = new VisualElement(); customPanel.AddToClassList("ft-custom"); foldBody.Add(customPanel);

            // Smoothing
            var smoothRow = Setting(customPanel, "Smoothing", null, true);
            smoothing = new SegmentedControl(new[]
            {
                new SegmentedControl.Option("Responsive", null, "Local smoothing 0.25 (the template's), others see the template's smoothing."),
                new SegmentedControl.Option("Balanced", null, "Local smoothing 0.6 (OSCmooth's), the mouth 1.68× slower; others see OSCmooth's remote smoothing."),
                new SegmentedControl.Option("Smooth", null, "Local smoothing 0.85, the mouth 1.78× slower; others see the face glide slower still."),
            }, index => Change("Face tracking smoothing", m => m.smoothing = (FaceTrackingSmoothing)index));
            smoothRow.Add(smoothing);
            smoothingCaption = new Label(); smoothingCaption.AddToClassList("ft-setting__caption"); smoothRow.Add(smoothingCaption);

            // Features others see
            var featureSetting = Setting(customPanel, "Others see", out _);
            foreach (var feature in FaceTrackingFeature.All.Where(f => costs.Has(f.Flag)))
            {
                var row = new VisualElement(); row.AddToClassList("ft-feature");
                if (feature.Parent != FaceTrackingFeatures.None) row.AddToClassList("ft-feature--child");
                var texts = new VisualElement(); texts.AddToClassList("ft-feature__texts"); row.Add(texts);
                var name = new Label(feature.Label); name.AddToClassList("ft-feature__name"); texts.Add(name);
                bool shapes = (report.Trackable & feature.Flag) != 0;
                var detail = new Label(shapes ? feature.Detail : "No shapes for it on this face yet: left out at upload.");
                detail.AddToClassList("ft-feature__detail"); texts.Add(detail);
                var bits = new Label(costs.Features[feature.Flag] + " bits"); bits.AddToClassList("ft-bits"); row.Add(bits);
                var flag = feature.Flag;
                var toggle = new ToggleSwitch((marker.synced & flag) != 0, on => Change("Face tracking features", m => m.synced = on ? m.synced | flag : m.synced & ~flag));
                row.Add(toggle);
                featureSetting.Add(row);
                featureRows.Add((feature, row, toggle, bits));
            }
            var budgetFrame = new VisualElement(); budgetFrame.AddToClassList("ft-budget"); featureSetting.Add(budgetFrame);
            budget = new BudgetBar(); budget.AddToClassList("orbiters-budget--inline"); budgetFrame.Add(budget);
            budgetText = new Label(); budgetText.AddToClassList("ft-budget__text"); budgetFrame.Add(budgetText);

            // Expressive mouth
            var mouth = Setting(customPanel, "Expressive mouth", out _);
            var mouthRow = new VisualElement(); mouthRow.AddToClassList("ft-switch-row"); mouth.Add(mouthRow);
            bool grin = marker.face != null && marker.face.sharedMesh != null && marker.face.sharedMesh.GetBlendShapeIndex("Grin_L") >= 0;
            var mouthText = new Label("Smiles and frowns reach full at 80 %, as VRCFaceTracking seldom sends more, and the mouth follows a little slower than the eyes. " +
                                      (grin ? "A smile with the lip raised becomes this face's own grin." : "A smile with the lip raised becomes a grin that lifts the cheeks and lower lids."));
            mouthText.AddToClassList("ft-feature__detail"); mouthText.AddToClassList("ft-switch-row__text");
            mouthRow.Add(mouthText);
            expressive = new ToggleSwitch(marker.expressiveMouth, on => Change("Face tracking expressive mouth", m => m.expressiveMouth = on));
            mouthRow.Add(expressive);
            UpdateSettings();
        }

        private void UpdateFold()
        {
            if (foldBody == null) return;
            bool open = Open;
            foldBody.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
            chevron.EnableInClassList("ft-fold__chevron--open", open);
        }

        private VisualElement Setting(VisualElement parent, string title, string aside, bool first = false)
        {
            var setting = Setting(parent, title, out var header);
            if (first) setting.AddToClassList("ft-setting--first");
            if (aside != null) { var label = new Label(aside); label.AddToClassList("ft-setting__aside"); header.Add(label); }
            return setting;
        }

        private VisualElement Setting(VisualElement parent, string title, out VisualElement header)
        {
            var setting = new VisualElement(); setting.AddToClassList("ft-setting"); parent.Add(setting);
            header = new VisualElement(); header.AddToClassList("ft-setting__header"); setting.Add(header);
            var label = new Label(title); label.AddToClassList("ft-setting__title"); header.Add(label);
            return setting;
        }

        // One Undo step on the marker; the controls show the change at once, the budget and the live test follow.
        private void Change(string undo, System.Action<MyAvatarFaceTracking> change)
        {
            var marker = Marker;
            if (marker == null) return;
            Undo.RecordObject(marker, undo);
            change(marker);
            EditorUtility.SetDirty(marker);
            PrefabUtility.RecordPrefabInstancePropertyModifications(marker);
            faceBits = -1;
            UpdateSettings(budgetNow: false);
            budgetPending?.Pause();
            budgetPending = schedule.Execute(() => { UpdateBudget(); Test?.Apply(Marker); }).StartingIn(60);
        }

        private void UpdateSettings() => UpdateSettings(true);

        private void UpdateSettings(bool budgetNow)
        {
            var marker = Marker;
            if (marker == null || smoothing == null) return;
            UpdateFold();
            foreach (var (preset, tile, logo) in trackerTiles)
            {
                bool on = marker.preset == preset;
                tile.EnableInClassList("ft-tracker--on", on);
                logo.On = on;
            }
            customPanel.style.display = marker.preset == FaceTrackingPreset.Custom ? DisplayStyle.Flex : DisplayStyle.None;
            smoothing.SetIndex((int)marker.smoothing);
            smoothingCaption.text = SmoothingCaptions[(int)marker.smoothing];
            var effective = FaceTrackingFeatureSet.Effective(marker.synced);
            foreach (var (feature, row, toggle, bits) in featureRows)
            {
                toggle.SetValueWithoutNotify((marker.synced & feature.Flag) != 0);
                bool parentOn = feature.Parent == FaceTrackingFeatures.None || (effective & feature.Parent) != 0;
                bool shapes = (report.Trackable & feature.Flag) != 0;
                row.SetEnabled(parentOn && shapes);
                bits.EnableInClassList("ft-bits--off", (effective & feature.Flag) == 0 || !shapes);
            }
            expressive.SetValueWithoutNotify(marker.expressiveMouth);
            UpdateCaption();
            if (budgetNow) UpdateBudget();
        }

        private void UpdateCaption()
        {
            var marker = Marker;
            if (marker == null || trackerCaption == null) return;
            var built = FaceTrackingFeatureSet.Built(marker);
            int bits = faceBits >= 0 ? faceBits : costs.Total(built);
            var tracker = FaceTrackingFeature.Trackers.FirstOrDefault(t => t.preset == marker.preset);
            string name = tracker.label != null ? tracker.label : marker.preset == FaceTrackingPreset.Custom ? "Custom" : "No tracker chosen";
            string text = marker.preset == FaceTrackingPreset.Everything
                ? (costs.Total(built) == costs.All ? "Every feature of the template is synced (" + bits + " bits)." : bits + " of the template's " + costs.All + " bits are synced.") +
                  " Pick your tracker to leave out what it can't send."
                : marker.preset == FaceTrackingPreset.Custom ? "Your own choice of features: " + bits + " of " + costs.All + " bits."
                : tracker.note + " " + bits + " of " + costs.All + " bits.";
            if (overBudget) text += " Over VRChat's synced parameter limit: choose Custom to leave out more.";
            trackerCaption.text = text;
            trackerCaption.EnableInClassList("warning", overBudget);
            foldSummary.text = name + " · " + bits + " bits";
        }

        // VRChat's 256 synced bits: this avatar's own, the face tracking it keeps, and what is left.
        private void UpdateBudget()
        {
            var marker = Marker;
            if (marker == null || budget == null || root == null) return;
            var estimate = AvatarParameterBudget.Estimate(root);
            int face = estimate.FaceTrackingBits, all = estimate.TotalBeforeCompression, own = Mathf.Max(0, all - face);
            int built = estimate.BuiltBits, free = Mathf.Max(0, ParameterBudget.MaxSyncedBits - built);
            budget.SetSegments(new[]
            {
                new BudgetBar.Segment("Avatar " + own, own, new Color32(90, 94, 104, 255)),
                new BudgetBar.Segment("Face tracking " + face + " of " + costs.All, face, new Color32(138, 125, 255, 255)),
                new BudgetBar.Segment("Free " + free, free, new Color32(0, 218, 109, 255)),
            });
            string text = all + " of " + ParameterBudget.MaxSyncedBits + " synced bits";
            if (estimate.OverBudget) text += ": over VRChat's limit even after VRCFury's compression. Leave out a feature, or other synced parameters.";
            else if (estimate.Compresses) text += " before VRCFury compresses " + estimate.CompressedParameters + " menu parameters to fit (≈" + built + " bits, a full sync every " + estimate.SyncSeconds.ToString("0.0") + " s). Face tracking itself is never compressed.";
            else text += ".";
            budgetText.text = text;
            budgetText.EnableInClassList("warning", estimate.OverBudget);
            overBudget = estimate.OverBudget;
            faceBits = face;
            UpdateCaption();
        }
    }
}
