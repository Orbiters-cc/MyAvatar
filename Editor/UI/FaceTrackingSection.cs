using System.Collections.Generic;
using System.Linq;
using Orbiters.MyAvatar.Editor.FaceTracking;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.VRChat.Parameters;
using UnityEditor;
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
            Subscribe();
            RegisterCallback<DetachFromPanelEvent>(_ => { Unsubscribe(); detached = true; FaceTrackingTest.Current?.Unwatch(this); });
            // Back in a panel (the Inspector rebuilt or docked again): listen again, and catch up on what changed meanwhile.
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
            string finished = FaceTrackingSetup.DownloadsNative.TakeNote(avatar) ?? FaceTrackingSetup.Downloads.TakeNote(avatar);
            if (finished != null) SetNote(finished, !(finished.StartsWith("Face tracking is on", System.StringComparison.Ordinal) || finished.StartsWith("Native face tracking is on", System.StringComparison.Ordinal)));
            root = avatar ? TextureOptimization.AvatarRoot(avatar) : null;
            setupsKey = DuplicateSetups.Key(root != null ? root.transform : null);
            report = FaceTrackingDetection.Inspect(root != null ? root.transform : null);
            CheckFace();
            string parts = ":" + report.Eyes.Found + "/" + report.Mouth.Found + ":" + report.NativeMappedKeys;
            bool waitingNative = FaceTrackingSetup.DownloadsNative.Waiting(avatar);
            bool waitingLegacy = FaceTrackingSetup.Downloads.Waiting(avatar);
            string twice = report.Ours != null ? ":" + string.Join("|", report.Foreign.Signals) : "";
            string state = report.IsNative ? "native:" + twice + report.Ours.GetInstanceID() + ":" + report.Found + parts + ":" + FaceTrackingNative.SyncedBits(report.Ours, root != null ? root.transform : null) + ":" + faceIssue
                : report.IsLegacy ? "ours:" + twice + report.Ours.GetInstanceID() + ":" + report.Found + parts + ":" + report.Standard?.Id + ":" + faceIssue + ":" + waitingNative
                : report.Existing != null ? "other:" + report.Existing + ":" + report.ExistingIsLegacy + ":" + waitingNative
                : (report.NativeReady || report.Ready) ? "ready:" + string.Join("|", report.Foreign.Signals) + ":" + report.Standard.Id + ":" + report.Found + parts + ":" + report.LegacyExtraBits + ":" + report.CurrentSyncedBits + ":" + FaceTrackingNative.SdkSupported + ":" + FaceTrackingNative.PawlygonInstalled + ":" + FaceTrackingDetection.TemplatesInstalled + ":" + waitingNative + ":" + waitingLegacy : "";
            style.display = state.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            if (state != shown)
            {
                shown = state;
                hero.Clear(); Actions.Clear(); heroTop = null; smoothing = null;
                ResetNativeUiRefs();
                UpdateCredit(legacy: report.IsLegacy || (report.ExistingIsLegacy && !report.IsNative));
                if (report.IsNative) ShowNative();
                else if (report.IsLegacy) ShowOurs();
                else if (report.Existing != null) ShowOther();
                else if (report.NativeReady || report.Ready) ShowSuggestion();
            }
            else if (report.IsNative) UpdateNativeSettings();
            else UpdateSettings();
            if (Test != null && report.Ours != null) { Test.Watch(this); Test.Apply(report.Ours); }
            ShowTest();
        }

        // ---- Hero ----

        private (VisualElement frame, VisualElement actions) Hero(string eyebrow, string eyebrowClass, string title, string subtitle, string version = null)
        {
            var frame = new ToolHero(hero, new Color(0f, .85f, .43f, .18f), eyebrow, eyebrowClass, title, subtitle, version);
            heroTop = frame.Top;
            var badge = frame.Badge;
            var ring = new FaceTrackingRing(); ring.AddToClassList("ft-hero__ring"); badge.Add(ring);
            // VRCFaceTracking's mark inside the ring; the ring fills with the face's share of the tracking shapes.
            var svg = AssetDatabase.LoadAssetAtPath<TextAsset>(LogoPath);
            if (svg != null) { var logo = new OrbitersVectorLogo(svg.text); logo.AddToClassList("ft-hero__logo"); badge.Add(logo); }
            if (report.Standard != null && report.Needed > 0)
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
            string coverage = both
                ? (report.Found == report.Needed ? "All " : report.Found + " of the ") + report.Needed + " " + standard.Label + " shapes are on “" + report.Face.name + "”"
                : "“" + report.Face.name + "” has " + Shapes(ready, standard) + (other.Found == 0
                    ? ", and no " + Word(other) + " shapes yet"
                    : " and " + Shapes(other, standard));
            if (!report.Ready) coverage = $"Face mesh '{report.Face.name}'";
            string mappedText = report.NativeMappedKeys > 0 ? $" ({report.NativeMappedKeys} of 102 native keys mapped)." : ".";
            bool waitingNative = FaceTrackingSetup.DownloadsNative.Waiting(avatar);
            bool waitingLegacy = FaceTrackingSetup.Downloads.Waiting(avatar);
            bool sdkOk = FaceTrackingNative.SdkSupported;

            string subtitle = coverage + mappedText +
                " VRChat native face tracking uses 0 synced parameter bits and works with Selfie Expression, face-tracked headsets, and OSC." +
                (waitingNative ? " Native face tracking goes on as soon as Unity finishes importing."
                    : waitingLegacy ? " Legacy face tracking goes on as soon as Unity finishes importing."
                    : sdkOk && !FaceTrackingNative.PawlygonInstalled ? " Pawlygon VRC Facetracking is downloaded first (plan shown before anything changes)." : "");

            var foreign = report.Foreign;
            var (frame, actions) = Hero(foreign.Found ? "FACE TRACKING SEEMS ALREADY SET UP" : (both || !report.Ready) ? "READY FOR NATIVE FACE TRACKING" : "READY FOR NATIVE " + Tracking(ready).ToUpperInvariant(), foreign.Found ? "warning" : null,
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

            if (foreign.Found)
            {
                ToolHero.DuplicateWarning(actions, DuplicateSetups.FaceTracking, foreign, installed: false);
                SelectOther(actions, foreign.Object);
            }

            Button addNative = null;
            string primaryLabel = waitingNative ? "Downloading…"
                : !sdkOk ? "Update SDK & add native"
                : foreign.Found ? "Add native anyway"
                : "Add native face tracking";
            addNative = MyAvatarEditor.PressButton(primaryLabel, () =>
            {
                addNative.SetEnabled(false);
                StartNativeInstallFlow(() => addNative.SetEnabled(!FaceTrackingSetup.DownloadsNative.Waiting(avatar)));
            });
            addNative.AddToClassList(foreign.Found ? "ft-ghost" : "ft-primary");
            addNative.tooltip = foreign.Found ? "Add VRChat native face tracking beside the setup already on this avatar (one Undo step). Only if you know the other one is not face tracking or you will remove it."
                : sdkOk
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

            var legacyWarn = new Label(LegacyBitsWarningText(report));
            legacyWarn.AddToClassList("ft-legacy-alt__warn");
            legacyAlt.Add(legacyWarn);
        }

        internal static string LegacyBitsWarningText(FaceTrackingReport r)
        {
            if (r == null) return "";
            int extra = r.LegacyExtraBits;
            int remaining = r.RemainingAfterLegacy;
            string prefix = r.MeasuredTemplate ? "Legacy adds" : "Estimated from the reference template:";
            if (remaining < 0)
                return $"{prefix} +{extra} synced bits before build-time compression (estimated {-remaining} bits over VRChat’s {ParameterBudget.MaxSyncedBits}-bit limit; native uses 0).";
            return $"{prefix} +{extra} synced bits before build-time compression (estimated {remaining} of {ParameterBudget.MaxSyncedBits} bits remaining; native uses 0).";
        }

        private void StartNativeInstallFlow(System.Action onDone)
        {
            bool needsSdkUpgrade = !FaceTrackingNative.SdkSupported;
            var missing = FaceTrackingSetup.MissingNative();

            if (needsSdkUpgrade)
            {
#if MYAVATAR_VPM
                SetNote(null, false);
                plan.Clear();
                plan.Add(new PackageSetupPrompt(FaceTrackingNative.PlanUpgradeAsync, "VRChat SDK " + FaceTrackingNative.RequiredSdkVersion + "+ and Pawlygon face tracking", accepted =>
                {
                    string res = FaceTrackingSetup.DownloadsNative.Install(avatar, accepted);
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
                }));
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
                : Hero(report.Foreign.Found ? "FACE TRACKING SET UP TWICE" : "FACE TRACKING ON", report.Foreign.Found ? "warning" : null, "Adjerry91’s face tracking template", coverage + " Run VRCFaceTracking on your PC with VRChat to use it.",
                    version != null ? "v" + version : null);
            WarnTwice(actions);
            if (faceIssue == null && report.Standard != null) ShowParts(actions);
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
            test.AddToClassList(faceIssue != null && faceFound != null ? "ft-ghost" : "ft-primary");
            test.tooltip = "Drive this avatar's face tracking with your iPhone (iFacialMocap or Live Link Face) or the simulator, without Play Mode. " +
                           "The template, the quick settings and your base's corrective blendshapes are put together as at upload, in a second.";
            test.clicked += StartTest;
            actions.Add(test);

            var switchNative = MyAvatarEditor.Button(FaceTrackingSetup.DownloadsNative.Waiting(avatar) ? "Downloading…" : "Switch to native (0 bits)", () => ShowMigrationPrompt());
            switchNative.AddToClassList("ft-ghost");
            switchNative.tooltip = "Replace this legacy OSC template with VRChat's native face tracking (0 synced bits). Shows everything that will be removed first.";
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
            SelectOther(actions, report.Foreign.Object);
        }

        // Selects the object carrying the other setup, when one does (not the avatar's own controllers).
        private void SelectOther(VisualElement actions, GameObject other)
        {
            if (other == null || (root != null && other == root)) return;
            var select = MyAvatarEditor.Button("Select the other", () => { Selection.activeGameObject = other; EditorGUIUtility.PingObject(other); });
            select.AddToClassList("ft-ghost");
            select.tooltip = "Select “" + other.name + "”, the other face tracking setup on this avatar.";
            actions.Add(select);
        }

        private void ShowOther()
        {
            string title = report.ExistingIsNative ? "Native face tracking active" : "Legacy face tracking found";
            string sub = report.ExistingIsNative
                ? "Face tracking is already set up natively: " + report.Existing + "."
                : "Legacy face tracking is already set up: " + report.Existing + ". Switch to VRChat native face tracking to free synced parameter bits and unlock My Avatar's quick settings and live test.";
            var (_, actions) = Hero("FACE TRACKING", report.ExistingIsNative ? null : "muted", title, sub);
            if (report.ExistingIsLegacy)
            {
                var migrate = MyAvatarEditor.Button(FaceTrackingSetup.DownloadsNative.Waiting(avatar) ? "Downloading…" : "Switch to native (0 bits)", () => ShowMigrationPrompt());
                migrate.AddToClassList("ft-primary");
                migrate.tooltip = "Remove the legacy OSC face tracking parts and install VRChat native face tracking (0 synced bits). Shows every item to be removed before changing anything.";
                migrate.SetEnabled(!FaceTrackingSetup.DownloadsNative.Waiting(avatar));
                actions.Add(migrate);
            }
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
            var title = new Label("Switch to VRChat native face tracking"); title.AddToClassList("ft-migrate__title"); card.Add(title);

            if (migration.Blockers.Count > 0)
            {
                foreach (string message in migration.Blockers) card.Add(new Label(message));
                return;
            }
            string freed = migration.FreedSyncedBits > 0
                ? $"The listed items use up to {migration.FreedSyncedBits} synced bits. "
                : "";
            var summary = new Label(freed + (migration.HasAnything
                ? "The following legacy face tracking parts will be removed in one Undo step (shared assets are copied first so other avatars are never changed):"
                : "No packaged legacy parts were found. Review any custom tracking items below before adding native tracking."));
            summary.AddToClassList("ft-migrate__summary"); card.Add(summary);

            var lines = migration.SummaryLines();
            if (lines.Count > 0)
            {
                var list = new VisualElement(); list.AddToClassList("ft-migrate__list"); card.Add(list);
                foreach (string line in lines)
                {
                    var item = new Label("• " + line); item.AddToClassList("ft-migrate__item"); list.Add(item);
                }
            }

            var candidates = FaceTrackingMigration.Inspect(root.transform, includeCustom: true);
            void Optional<T>(List<T> selected, T item, string label)
            {
                var toggle = new Toggle("Remove " + label);
                toggle.RegisterValueChangedCallback(e =>
                {
                    if (e.newValue) selected.Add(item);
                    else selected.Remove(item);
                });
                card.Add(toggle);
            }
            if (candidates.Parameters.Count + candidates.Layers.Count + candidates.Menus.Count >
                migration.Parameters.Count + migration.Layers.Count + migration.Menus.Count)
                card.Add(new Label("These items reference tracking in your own assets. Select only items you want to remove."));
            foreach (var item in candidates.Parameters.Where(x => !migration.Parameters.Any(p => p.Name == x.Name)))
                Optional(migration.Parameters, item, $"parameter '{item.Name}' ({item.Bits} synced bits)");
            foreach (var item in candidates.Layers.Where(x => !migration.Layers.Any(l => l.Slot == x.Slot && l.Controller == x.Controller && l.Index == x.Index)))
                Optional(migration.Layers, item, $"{item.Slot} layer '{item.LayerName}' in '{item.Controller.name}'");
            foreach (var item in candidates.Menus.Where(x => !migration.Menus.Any(m => m.Parent == x.Parent && m.Control == x.Control)))
                Optional(migration.Menus, item, $"menu item '{item.DisplayPath}'");

            if (!FaceTrackingNative.SdkSupported)
            {
                var sdkWarn = new Label(FaceTrackingNative.SdkRequirementMessage() + " Confirming below will show the SDK upgrade and Pawlygon download plan first.");
                sdkWarn.AddToClassList("ft-legacy-alt__warn"); sdkWarn.style.marginTop = 8; card.Add(sdkWarn);
            }

            var row = new VisualElement(); row.AddToClassList("ft-migrate__actions"); card.Add(row);
            string confirmText = !FaceTrackingNative.SdkSupported ? "Update SDK before switching"
                : !FaceTrackingNative.PawlygonInstalled ? "Download Pawlygon before switching"
                : "Remove legacy & add native";
            Button confirm = null;
            confirm = MyAvatarEditor.PressButton(confirmText, () =>
            {
                confirm.SetEnabled(false);
                plan.Clear();
                if (!FaceTrackingNative.SdkSupported || FaceTrackingSetup.MissingNative().Count > 0)
                    StartNativeInstallFlow(() => { });
                else
                {
                    FaceTrackingTest.StopAll();
                    string problem = FaceTrackingMigration.Execute(root.transform, migration, addNative: true);
                    SetNote(problem, problem != null);
                    shown = null;
                    Refresh();
                }
            });
            confirm.AddToClassList("ft-primary");
            row.Add(confirm);

            var cancel = MyAvatarEditor.Button("Cancel", () => plan.Clear());
            cancel.AddToClassList("ft-ghost");
            row.Add(cancel);
        }

        private void SetNote(string text, bool warning) => AvatarSection.ShowNote(note, text, warning, "Face tracking", avatar);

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
            get => Marker != null && SessionState.GetBool(OpenKey + Marker.GetInstanceID(), true);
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
