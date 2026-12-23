using System;
using System.Collections.Generic;
using System.Linq;
using Orbiters.MyAvatar.Editor.FaceTracking;
using Orbiters.Toolkit.Editor;
using Orbiters.Toolkit.Editor.VRChat.Parameters;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using VRC.SDK3.Avatars.Components;
using Orbiters.Toolkit.Editor.VRChat;

namespace Orbiters.MyAvatar.Editor
{
    // Native VRChat face tracking hero, intuitive Quick Settings fold (with live preview), folded Advanced options,
    // and Switch-to-Legacy confirmation with real synced bit cost warning.
    internal sealed partial class FaceTrackingSection
    {
        private VisualElement nativeFoldBody, nativeAdvBody, nativeDampenSliderRow, nativeMeshList, nativeVisemeLevelRow, nativePupilMoodRow, nativeGuardsDefaultRow;
        private VectorIcon nativeChevron, nativeAdvChevron;
        private Label nativeFoldSummary, nativeStrengthValue, nativeDampenValue, nativeDampenCaption, nativePerfRank, nativePerfDetail, nativeBitsPill;
        private ToggleSwitch nativeExpressive, nativeGuardAnim, nativeAllKeys, nativeLipSync, nativeEyelids, nativeFixesAuto;
        private ToggleSwitch nativeEmuTongueJaw, nativeEmuWideBrows, nativeEmuSquintBrows, nativeEmuAngry, nativeEmuSad;
        private ToggleSwitch nativeLimFunnelChin, nativeLimRaiserClosed, nativeLimTongueFunnel, nativeLimLipsFunnel, nativeLimJawSide, nativeLimFrownSide, nativeLimSuckClosed;
        private ToggleSwitch nativeVisemesMenu, nativeGuardMenu, nativeGuardDefault, nativePupilEmu, nativePupilMood, nativeForwardLegacy;
        private SegmentedControl nativeDampenMode, nativeGazeMode, nativeEyeRange, nativeMeshMode, nativeTongueMode, nativeTongueMorphs, nativeFixCombine, nativeVisemeDefault;
        private Slider nativeStrengthSlider, nativeDampenSlider;
        private readonly List<(SkinnedMeshRenderer mesh, ToggleSwitch toggle)> nativeMeshRows = new List<(SkinnedMeshRenderer, ToggleSwitch)>();

        private bool NativeAdvOpen
        {
            get => Marker != null && SessionState.GetBool(AdvOpenKey + Marker.GetInstanceID(), false);
            set { if (Marker != null) SessionState.SetBool(AdvOpenKey + Marker.GetInstanceID(), value); }
        }

        private void ResetNativeUiRefs()
        {
            nativeFoldBody = nativeAdvBody = nativeDampenSliderRow = nativeMeshList = nativeVisemeLevelRow = nativePupilMoodRow = nativeGuardsDefaultRow = null;
            nativeChevron = nativeAdvChevron = null;
            nativeFoldSummary = nativeStrengthValue = nativeDampenValue = nativeDampenCaption = nativePerfRank = nativePerfDetail = nativeBitsPill = null;
            nativeExpressive = nativeGuardAnim = nativeAllKeys = nativeLipSync = nativeEyelids = nativeFixesAuto = null;
            nativeEmuTongueJaw = nativeEmuWideBrows = nativeEmuSquintBrows = nativeEmuAngry = nativeEmuSad = null;
            nativeLimFunnelChin = nativeLimRaiserClosed = nativeLimTongueFunnel = nativeLimLipsFunnel = nativeLimJawSide = nativeLimFrownSide = nativeLimSuckClosed = null;
            nativeVisemesMenu = nativeGuardMenu = nativeGuardDefault = nativePupilEmu = nativePupilMood = nativeForwardLegacy = null;
            nativeDampenMode = nativeGazeMode = nativeEyeRange = nativeMeshMode = nativeTongueMode = nativeTongueMorphs = nativeFixCombine = nativeVisemeDefault = null;
            nativeStrengthSlider = nativeDampenSlider = null;
            nativeMeshRows.Clear();
        }

        private void ShowNative()
        {
            var marker = report.Ours;
            if (marker == null || root == null) return;
            var s = FaceTrackingNative.ReadSettings(marker.gameObject);
            int syncedBits = FaceTrackingNative.SyncedBits(marker, root.transform);
            string version = FaceTrackingNative.PawlygonVersion;
            string faceName = marker.face != null ? marker.face.name : (report.Face != null ? report.Face.name : "the face");
            string coverage = $"“{faceName}” · {report.NativeMappedKeys} of 102 tracking keys mapped · Works with VRChat Selfie Expression, face-tracked headsets, and OSC." + LeftOutText();

            var (frame, actions) = faceIssue != null
                ? Hero("CHECK THE FACE", "warning", "VRChat native face tracking", faceIssue, version != null ? "Pawlygon v" + version : null)
                : Hero(report.Foreign.Found ? "FACE TRACKING SET UP TWICE" : "NATIVE FACE TRACKING ON", report.Foreign.Found ? "warning" : null, "VRChat native face tracking", coverage, version != null ? "Pawlygon v" + version : null);
            // Parts chips + synced bits pill, then the warning right above the buttons.
            if (faceIssue == null && report.Standard != null) ShowParts(actions);
            WarnTwice(actions);
            var partsRow = frame.Q(className: "ft-parts");
            nativeBitsPill = new Label();
            nativeBitsPill.AddToClassList("ft-pill");
            UpdateBitsPill(syncedBits);
            if (partsRow != null) partsRow.Add(nativeBitsPill);

            // SDK / optimizer warnings if applicable.
            if (!FaceTrackingNative.SdkSupported)
            {
                AddWarningBanner(actions, FaceTrackingNative.SdkRequirementMessage() + " Uploads need VRChat SDK " + FaceTrackingNative.RequiredSdkVersion + "+.");
            }
            string optimizerWarn = FaceTrackingNative.IncompatibleOptimizerWarning(root.transform);
            if (optimizerWarn != null) AddWarningBanner(actions, optimizerWarn);

            if (faceIssue != null && faceFound != null)
            {
                var repoint = MyAvatarEditor.Button("Point at “" + faceFound.name + "”", null);
                repoint.AddToClassList("ft-primary");
                repoint.tooltip = "Point native face tracking at the face mesh where it is now (one Undo step).";
                repoint.clicked += () =>
                {
                    SetEnabled(false);
                    schedule.Execute(() =>
                    {
                        string problem = root != null ? FaceTrackingSetup.Repoint(marker, root.transform) : null;
                        SetEnabled(true); SetNote(problem, problem != null); shown = null; Refresh();
                    });
                };
                actions.Add(repoint);
            }

            var test = MyAvatarEditor.Button("Test live", StartTest);
            // Set up twice: leaving the old one out is the step to take first.
            test.AddToClassList(faceIssue != null && faceFound != null || report.Foreign.Found ? "ft-ghost" : "ft-primary");
            test.tooltip = "Preview native face tracking live with the built-in simulator or an iPhone (iFacialMocap / Live Link Face), without Play Mode. Settings below update the face live.";
            test.SetEnabled(FaceTrackingNative.SdkSupported);
            actions.Add(test);

            var switchLegacy = MyAvatarEditor.Button("Switch to legacy", ShowSwitchToLegacyPrompt);
            switchLegacy.AddToClassList("ft-ghost");
            switchLegacy.tooltip = "Replace native face tracking with Adjerry91's legacy OSC template (uses extra synced parameter bits).";
            actions.Add(switchLegacy);

            var docs = MyAvatarEditor.Button("VRChat docs", () => Application.OpenURL(FaceTrackingNative.VrchatDocsUrl));
            docs.AddToClassList("ft-ghost");
            docs.tooltip = "Open VRChat's official native Face Tracking documentation:\n" + FaceTrackingNative.VrchatDocsUrl;
            actions.Add(docs);

            var select = MyAvatarEditor.Button("Select", () => { Selection.activeGameObject = marker.gameObject; EditorGUIUtility.PingObject(marker.gameObject); });
            select.AddToClassList("avatar-link");
            select.tooltip = "Select Pawlygon's native face tracking object on the avatar.";
            Actions.Add(select);

            var remove = MyAvatarEditor.Button("Remove", () =>
            {
                FaceTrackingTest.StopAll();
                SetEnabled(false);
                schedule.Execute(() => { string problem = FaceTrackingSetup.Remove(marker); SetEnabled(true); SetNote(problem, problem != null); shown = null; Refresh(); });
            });
            remove.AddToClassList("avatar-link");
            remove.tooltip = "Remove native face tracking from this avatar (one Undo step; Pawlygon stays installed)." +
                             (report.LeftOut.Count > 0 ? " " + FaceTrackingReplace.Named(report.LeftOut) + " comes back into uploads." : "");
            Actions.Add(remove);
            ShowDone(actions);

            string problem = FaceTrackingNative.SdkRequirementMessage() ?? FaceTrackingNative.TemplateProblem();
            if (problem == null && FaceTrackingNative.FindComponent(marker.gameObject, FaceTrackingNative.TypeFaceTracking) == null)
                problem = "The native setup is missing its Pawlygon component. Restore the prefab before building.";
            if (problem != null)
            {
                var banner = AddWarningBanner(actions, problem);
#if MYAVATAR_VPM
                if (FaceTrackingNative.PackagesNeedChange)
                {
                    var row = new VisualElement(); row.AddToClassList("ft-banner__actions"); banner.Add(row);
                    Button repair = null;
                    repair = MyAvatarEditor.Button(FaceTrackingRepairWindow.ActionText, () =>
                    {
                        repair.SetEnabled(false);
                        SetNote(null, false);
                        plan.Clear();
                        plan.Add(FaceTrackingRepairWindow.Prompt((note, warning) =>
                        {
                            plan.Clear();
                            SetNote(note, warning);
                            repair.SetEnabled(true);
                        }));
                    });
                    repair.AddToClassList("mcb-button--primary");
                    repair.tooltip = "Shows the version My Avatar was tested with and what else changes, then installs it.";
                    row.Add(repair);
                }
#endif
                test.SetEnabled(false);
            }
            else BuildNativeSettings(frame, marker, s);
        }

        private VisualElement AddWarningBanner(VisualElement actions, string text)
        {
            var banner = new VisualElement(); banner.AddToClassList("ft-banner");
            var label = new Label(text); label.AddToClassList("ft-banner__text"); banner.Add(label);
            actions.parent.Insert(actions.parent.IndexOf(actions), banner);
            return banner;
        }

        private void UpdateBitsPill(int syncedBits)
        {
            if (nativeBitsPill == null) return;
            nativeBitsPill.text = syncedBits == 0 ? "0 synced bits" : $"Up to +{syncedBits} synced {(syncedBits == 1 ? "bit" : "bits")}";
            nativeBitsPill.EnableInClassList("ft-pill--native", syncedBits == 0);
            nativeBitsPill.EnableInClassList("ft-pill--bits", syncedBits > 0);
            nativeBitsPill.tooltip = syncedBits == 0
                ? "VRChat syncs all 102 native face tracking keys directly without using any of your avatar's 256 synced expression parameter bits."
                : "Optional menus and legacy guard readers can add synced bits. The final cost depends on the merged FX controller.";
        }

        private void ShowSwitchToLegacyPrompt()
        {
            var marker = Marker;
            if (marker == null || root == null) return;
            plan.Clear();
            SetNote(null, false);

            var card = new VisualElement(); card.AddToClassList("ft-migrate"); plan.Add(card);
            var title = new Label("Switch to legacy Adjerry91 template?"); title.AddToClassList("ft-migrate__title"); card.Add(title);
            var summary = new Label(LegacyBitsWarningText(report) + " Legacy face tracking requires VRCFury and VRCFaceTracking on PC.");
            summary.AddToClassList("ft-migrate__summary"); card.Add(summary);

            var row = new VisualElement(); row.AddToClassList("ft-migrate__actions"); card.Add(row);
            var missing = FaceTrackingSetup.Missing();
            Button confirm = null;
            confirm = MyAvatarEditor.PressButton(missing.Count > 0 ? "Download legacy and switch" : "Switch to legacy", () =>
            {
                confirm.SetEnabled(false);
                if (missing.Count > 0)
                {
                    plan.Clear();
                    // Confirmed here: the switch finishes once the download is imported (FaceTrackingSetup.FinishLegacy).
                    FaceTrackingSetup.ConfirmLegacySwitch(root.transform, marker);
                    var switchRoot = root.transform;
                    plan.Add(new PackageSetupPrompt(FaceTrackingSetup.Downloads, avatar, missing, "legacy face tracking", (result, warning) =>
                    {
                        if (result == null || warning) FaceTrackingSetup.ForgetLegacySwitch(switchRoot);
                        plan.Clear();
                        SetNote(result, warning);
                        shown = null;
                        Refresh();
                    }));
                    return;
                }
                plan.Clear();
                FaceTrackingTest.StopAll();
                string err = FaceTrackingSetup.SwitchNativeToLegacy(marker, root.transform);
                SetNote(err, err != null);
                shown = null;
                Refresh();
            });
            confirm.AddToClassList("ft-ghost");
            row.Add(confirm);

            var cancel = MyAvatarEditor.Button("Keep native", () => plan.Clear());
            cancel.AddToClassList("ft-primary");
            row.Add(cancel);
        }

        // ---- Native Quick Settings + Folded Advanced ----

        private void BuildNativeSettings(VisualElement frame, MyAvatarFaceTracking marker, NativeFaceTrackingSettings s)
        {
            var fold = new VisualElement(); fold.AddToClassList("ft-fold"); frame.Add(fold);
            var header = new VisualElement(); header.AddToClassList("ft-fold__header"); fold.Add(header);
            nativeChevron = new VectorIcon(IconGlyph.Chevron); nativeChevron.AddToClassList("ft-fold__chevron"); header.Add(nativeChevron);
            var title = new Label("Quick settings"); title.AddToClassList("ft-fold__title"); header.Add(title);
            nativeFoldSummary = new Label(); nativeFoldSummary.AddToClassList("ft-fold__summary"); header.Add(nativeFoldSummary);
            header.tooltip = "Applied at upload and previewed live in Test live.";
            header.RegisterCallback<PointerDownEvent>(e => { if (e.button != 0) return; Open = !Open; UpdateNativeFolds(); e.StopPropagation(); });
            nativeFoldBody = new VisualElement(); nativeFoldBody.AddToClassList("ft-fold__body"); fold.Add(nativeFoldBody);

            var faceMesh = FaceTrackingSetup.CurrentFace(marker, root.transform)?.sharedMesh;
            bool hasSculptedGrin = faceMesh != null && faceMesh.GetBlendShapeIndex("Grin_L") >= 0;

            // 1. Natural smile & mouth weights (tuned for faces with LipTrack shapes, carried to native)
            var smileSetting = Setting(nativeFoldBody, "Natural smile & mouth weights", hasSculptedGrin ? "Sculpted grin" : null, first: true);
            var smileRow = new VisualElement(); smileRow.AddToClassList("ft-switch-row"); smileSetting.Add(smileRow);
            var smileDesc = new Label(hasSculptedGrin
                ? "Smiles and frowns reach full at 80%, blending into this face’s sculpted grin (Grin_L/R) when the upper lip rises, with tuned lip, cheek and pout weights and eyelid follow."
                : "Smiles and frowns reach full at 80%, and smiling with a raised upper lip adds a natural cheek and eye squint.");
            smileDesc.AddToClassList("ft-feature__detail"); smileDesc.AddToClassList("ft-switch-row__text");
            smileRow.Add(smileDesc);
            nativeExpressive = new ToggleSwitch(marker.expressiveMouth, on => ChangeNativeMarker("Natural smile & mouth weights", m => m.expressiveMouth = on));
            smileRow.Add(nativeExpressive);
            smileSetting.style.display = FaceTrackingNativeBuild.HasRexouiumFace(faceMesh) ? DisplayStyle.Flex : DisplayStyle.None;

            // 2. Expression strength (50%..150%, live preview)
            var strengthSetting = Setting(nativeFoldBody, "Expression strength", "Live preview");
            var strengthRow = new VisualElement(); strengthRow.AddToClassList("ft-slider-row"); strengthSetting.Add(strengthRow);
            var strengthLbl = new Label("Intensity"); strengthLbl.AddToClassList("ft-slider-row__label"); strengthRow.Add(strengthLbl);
            nativeStrengthSlider = new Slider(.5f, 1.5f) { value = marker.trackingStrength <= 0f ? 1f : marker.trackingStrength };
            nativeStrengthSlider.AddToClassList("ft-slider-row__slider");
            nativeStrengthSlider.tooltip = "Scales mouth, cheek, brow, and tongue expressions (50%–150%) while keeping blinks at 100% and eye gaze accurate.";
            nativeStrengthSlider.RegisterValueChangedCallback(evt =>
            {
                float rounded = Mathf.Round(evt.newValue * 20f) / 20f;
                ChangeNativeMarker("Face tracking expression strength", m => m.trackingStrength = rounded);
            });
            strengthRow.Add(nativeStrengthSlider);
            nativeStrengthValue = new Label(); nativeStrengthValue.AddToClassList("ft-slider-row__value"); strengthRow.Add(nativeStrengthValue);

            // 3. Voice & mouth blending (Viseme Dampening — 0 bits!)
            var voiceSetting = Setting(nativeFoldBody, "Voice & mouth blending", "Viseme dampening · 0 bits");
            nativeDampenMode = new SegmentedControl(new[]
            {
                new SegmentedControl.Option("Off", null, "Voice visemes and mouth tracking play at full strength together."),
                new SegmentedControl.Option("Favor voice", null, "Dampen mouth tracking while speaking so audio lip sync stays clear (DampenTracking)."),
                new SegmentedControl.Option("Favor tracking", null, "Dampen audio visemes while face tracking is active so tracked expressions stay natural (DampenVisemes). Recommended."),
            }, index => ChangeNativeComponent(FaceTrackingNative.TypeFaceTracking, "Voice & mouth blending", so => FaceTrackingNative.SetInt(so, "visemeDampenMode", index)));
            voiceSetting.Add(nativeDampenMode);

            nativeDampenSliderRow = new VisualElement(); nativeDampenSliderRow.AddToClassList("ft-slider-row"); voiceSetting.Add(nativeDampenSliderRow);
            var dampenLbl = new Label("Blend strength"); dampenLbl.AddToClassList("ft-slider-row__label"); nativeDampenSliderRow.Add(dampenLbl);
            nativeDampenSlider = new Slider(0f, 1f) { value = s.VisemeDampenAmount };
            nativeDampenSlider.AddToClassList("ft-slider-row__slider");
            nativeDampenSlider.RegisterValueChangedCallback(evt =>
            {
                float rounded = Mathf.Round(evt.newValue * 20f) / 20f;
                ChangeNativeComponent(FaceTrackingNative.TypeFaceTracking, "Viseme dampen amount", so => FaceTrackingNative.SetFloat(so, "visemeDampenAmount", rounded));
            });
            nativeDampenSliderRow.Add(nativeDampenSlider);
            nativeDampenValue = new Label(); nativeDampenValue.AddToClassList("ft-slider-row__value"); nativeDampenSliderRow.Add(nativeDampenValue);
            nativeDampenCaption = new Label(); nativeDampenCaption.AddToClassList("ft-setting__caption"); voiceSetting.Add(nativeDampenCaption);

            // 4. Eye movement & eye turn range
            var eyeSetting = Setting(nativeFoldBody, "Eye movement", out _);
            nativeGazeMode = new SegmentedControl(new[]
            {
                new SegmentedControl.Option("Auto", null, "Uses both eye bones and EyeLook shapes when available."),
                new SegmentedControl.Option("Bones + shapes", null, "Rotates eye bones and drives EyeLook blendshapes together."),
                new SegmentedControl.Option("Shapes only", null, "Drives EyeLook blendshapes only (no eye bone rotation)."),
                new SegmentedControl.Option("Bones only", null, "Rotates eye bones only (ignores EyeLook blendshapes)."),
            }, index => ChangeNativeComponent(FaceTrackingNative.TypeFaceTracking, "Eye movement mode", so => FaceTrackingNative.SetInt(so, "eyeGaze", index)));
            eyeSetting.Add(nativeGazeMode);

            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            var (hasEyeBones, defaultDeg, widerLabel) = FaceTrackingNative.EyeRangeSummary(descriptor);
            if (hasEyeBones && widerLabel != null)
            {
                var rangeRow = new VisualElement(); rangeRow.style.marginTop = 8; eyeSetting.Add(rangeRow);
                var rangeLbl = new Label($"Eye turn range (avatar default: {defaultDeg})");
                rangeLbl.AddToClassList("ft-feature__detail"); rangeLbl.style.marginBottom = 4; rangeRow.Add(rangeLbl);
                nativeEyeRange = new SegmentedControl(new[]
                {
                    new SegmentedControl.Option("Avatar default", null, "Keep the descriptor's Eye Look up/down/left/right rotations (" + defaultDeg + ")."),
                    new SegmentedControl.Option("Wider range", null, "Use the humanoid rig's wider eye turn range (Pawlygon 1.x multipliers: up 2.8×, down 3.5×, sides 2×)."),
                }, index => ChangeNativeComponent(FaceTrackingNative.TypeFaceTracking, "Eye turn range", so => FaceTrackingNative.SetInt(so, "eyeRotationRange", index)));
                rangeRow.Add(nativeEyeRange);
            }

            // 5. Pause hand gestures & blinks (My Avatar's non-destructive 0-bit guard!)
            var guardSetting = Setting(nativeFoldBody, "Hand gestures & blinks", "0 synced bits");
            var guardRow = new VisualElement(); guardRow.AddToClassList("ft-switch-row"); guardSetting.Add(guardRow);
            var guardDesc = new Label("Pause unguarded hand-gesture expressions (UserFaceTracking), avatar blinks (UserEyeTracking), and ear-gesture mouth moves while tracking is active — non-destructive at upload.");
            guardDesc.AddToClassList("ft-feature__detail"); guardDesc.AddToClassList("ft-switch-row__text");
            guardRow.Add(guardDesc);
            nativeGuardAnim = new ToggleSwitch(marker.guardAvatarAnimations, on => ChangeNativeMarker("Pause hand gestures & blinks", m => m.guardAvatarAnimations = on));
            guardRow.Add(nativeGuardAnim);

            // ---- Folded Advanced options ----
            var advFold = new VisualElement(); advFold.AddToClassList("ft-adv"); nativeFoldBody.Add(advFold);
            var advHeader = new VisualElement(); advHeader.AddToClassList("ft-fold__header"); advFold.Add(advHeader);
            nativeAdvChevron = new VectorIcon(IconGlyph.Chevron); nativeAdvChevron.AddToClassList("ft-fold__chevron"); advHeader.Add(nativeAdvChevron);
            var advTitle = new Label("Advanced options"); advTitle.AddToClassList("ft-fold__title"); advHeader.Add(advTitle);
            var advSummary = new Label("Meshes, emulations, optional menus, rank"); advSummary.AddToClassList("ft-fold__summary"); advHeader.Add(advSummary);
            advHeader.RegisterCallback<PointerDownEvent>(e => { if (e.button != 0) return; NativeAdvOpen = !NativeAdvOpen; UpdateNativeFolds(); e.StopPropagation(); });
            nativeAdvBody = new VisualElement(); nativeAdvBody.AddToClassList("ft-fold__body"); advFold.Add(nativeAdvBody);

            BuildNativeAdvanced(nativeAdvBody, marker, s, faceMesh);
            UpdateNativeSettings();
        }

        private void BuildNativeAdvanced(VisualElement parent, MyAvatarFaceTracking marker, NativeFaceTrackingSettings s, Mesh faceMesh)
        {
            var faceShapes = faceMesh != null ? FaceTrackingDetection.Shapes(faceMesh).ToArray() : Array.Empty<string>();

            // Group 1: VRChat Descriptor & Mapping
            var descGroup = AdvGroup(parent, "DESCRIPTOR & MAPPING");
            nativeAllKeys = AdvToggle(descGroup, "Use all 102 tracking keys",
                "Enables full Unified Expressions and the Face Tracking badge in VRChat. Off limits to eye look and eyelids only.",
                null, s.UseAllTrackingKeys, on => ChangeNativeComponent(FaceTrackingNative.TypeFaceTracking, "Use all tracking keys", so => FaceTrackingNative.SetBool(so, "useAllTrackingKeys", on)));
            nativeLipSync = AdvToggle(descGroup, "Face tracking lip sync (visemes)",
                "Routes avatar visemes through VRChat's native face tracking mode so voice and mouth tracking blend cleanly.",
                null, s.LipSync == NativeLipSyncMode.FaceTrackingVisemes,
                on => ChangeNativeComponent(FaceTrackingNative.TypeFaceTracking, "Face tracking lip sync", so => FaceTrackingNative.SetInt(so, "lipSync", (int)(on ? NativeLipSyncMode.FaceTrackingVisemes : NativeLipSyncMode.KeepExisting))));
            nativeEyelids = AdvToggle(descGroup, "Face tracking eyelids",
                "Drives blinks and eyelid openness through native EyeClosedLeft/Right.",
                null, s.Eyelids == NativeEyelidMode.FaceTracking,
                on => ChangeNativeComponent(FaceTrackingNative.TypeFaceTracking, "Face tracking eyelids", so => FaceTrackingNative.SetInt(so, "eyelids", (int)(on ? NativeEyelidMode.FaceTracking : NativeEyelidMode.KeepExisting))));

            if (FaceTrackingNative.HasTongueSteps(faceShapes))
            {
                var lbl = new Label("Tongue extension mode"); lbl.AddToClassList("ft-feature__detail"); lbl.style.marginTop = 8; descGroup.Add(lbl);
                nativeTongueMode = new SegmentedControl(new[]
                {
                    new SegmentedControl.Option("Auto", null, "Uses TongueOut if present, else plays Step1 and Step2 in sequence."),
                    new SegmentedControl.Option("Single", null, "Maps a single TongueOut blendshape."),
                    new SegmentedControl.Option("Two steps", null, "Plays Step1 then Step2 in sequence as the tongue extends."),
                }, idx => ChangeNativeComponent(FaceTrackingNative.TypeFaceTracking, "Tongue mode", so => FaceTrackingNative.SetInt(so, "tongueMode", idx)));
                descGroup.Add(nativeTongueMode);
            }

            if (FaceTrackingNative.HasTongueMorphs(faceShapes))
            {
                var lbl = new Label("Diagonal tongue morphs"); lbl.AddToClassList("ft-feature__detail"); lbl.style.marginTop = 8; descGroup.Add(lbl);
                nativeTongueMorphs = new SegmentedControl(new[]
                {
                    new SegmentedControl.Option("Auto", null, "Drives diagonal tongue shapes (e.g. TongueUpLeft) by multiplying their two directions."),
                    new SegmentedControl.Option("Off", null, "Leaves diagonal tongue morph shapes undriven."),
                }, idx => ChangeNativeComponent(FaceTrackingNative.TypeFaceTracking, "Diagonal tongue morphs", so => FaceTrackingNative.SetInt(so, "tongueMorphs", idx)));
                descGroup.Add(nativeTongueMorphs);
            }

            // Tracked meshes (Auto / Manual up to 16)
            var meshLbl = new Label("Tracked meshes (up to 16)"); meshLbl.AddToClassList("ft-feature__detail"); meshLbl.style.marginTop = 8; descGroup.Add(meshLbl);
            nativeMeshMode = new SegmentedControl(new[]
            {
                new SegmentedControl.Option("Auto", null, "Automatically includes meshes with recognized face tracking shapes."),
                new SegmentedControl.Option("Manual", null, "Choose exactly which SkinnedMeshRenderers receive native face tracking (up to 16)."),
            }, idx =>
            {
                ChangeNativeComponent(FaceTrackingNative.TypeFaceTracking, "Face tracking mesh mode", so =>
                {
                    FaceTrackingNative.SetInt(so, "meshMode", idx);
                    if (idx == (int)NativeMeshMode.Manual)
                    {
                        var cur = FaceTrackingNative.ResolvedMeshes(marker.gameObject, root.transform, marker.face);
                        if (cur.Count > 0) FaceTrackingNative.SetMeshes(so, cur);
                    }
                });
            });
            descGroup.Add(nativeMeshMode);

            nativeMeshList = new VisualElement(); nativeMeshList.AddToClassList("ft-adv__mesh-list"); descGroup.Add(nativeMeshList);
            nativeMeshRows.Clear();
            var allMeshes = root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(m => m != null && m.sharedMesh != null && m.sharedMesh.blendShapeCount > 0 && !AvatarScope.LeftOut(m.transform, root.transform))
                .ToList();
            foreach (var smr in allMeshes)
            {
                var mRow = new VisualElement(); mRow.AddToClassList("ft-adv__mesh-row");
                var mName = new Label(smr.name); mName.AddToClassList("ft-adv__mesh-name"); mRow.Add(mName);
                var mCount = new Label(smr.sharedMesh.blendShapeCount + " shapes"); mCount.AddToClassList("ft-adv__mesh-count"); mRow.Add(mCount);
                var captured = smr;
                var mToggle = new ToggleSwitch(s.Meshes.Contains(captured), on => ToggleManualMesh(captured, on));
                mRow.Add(mToggle);
                nativeMeshList.Add(mRow);
                nativeMeshRows.Add((captured, mToggle));
            }

            var mapActions = new VisualElement(); mapActions.AddToClassList("ft-adv__actions"); descGroup.Add(mapActions);
            var editKeys = MyAvatarEditor.Button("Edit all 102 key mappings & multipliers…", () =>
            {
                var comp = FaceTrackingNative.FindComponent(marker.gameObject, FaceTrackingNative.TypeFaceTracking);
                Selection.activeObject = comp != null ? (UnityEngine.Object)comp.gameObject : marker.gameObject;
                EditorGUIUtility.PingObject(Selection.activeObject);
            });
            editKeys.AddToClassList("ft-ghost");
            editKeys.tooltip = "Selects the Pawlygon Face Tracking component in the Inspector to inspect or override any of the 102 tracking keys individually.";
            mapActions.Add(editKeys);

            // Group 2: Emulations & anti-clipping (0 bits, pure native expressions)
            if (s.HasEmulation || s.HasFixes)
            {
                var emuGroup = AdvGroup(parent, "EMULATIONS & ANTI-CLIPPING (0 BITS)");
                if (s.HasEmulation)
                {
                    nativeEmuTongueJaw = AdvToggle(emuGroup, "Tongue opens jaw", "Sticking the tongue out opens the jaw slightly so it doesn't clip through closed lips.", null, s.TongueOpensJaw,
                        on => ChangeNativeComponent(FaceTrackingNative.TypeEmulation, "Tongue opens jaw", so => FaceTrackingNative.SetBool(so, "tongueOpensJaw", on)));
                    nativeEmuWideBrows = AdvToggle(emuGroup, "Wide eyes raise brows", "Fills in raised brows when eyes open wide (helpful on eye-only trackers).", null, s.BrowsUpWithWideEyes,
                        on => ChangeNativeComponent(FaceTrackingNative.TypeEmulation, "Wide eyes raise brows", so => FaceTrackingNative.SetBool(so, "browsUpWithWideEyes", on)));
                    nativeEmuSquintBrows = AdvToggle(emuGroup, "Squint lowers brows", "Lowers the brows when squinting.", null, s.BrowsDownWithSquint,
                        on => ChangeNativeComponent(FaceTrackingNative.TypeEmulation, "Squint lowers brows", so => FaceTrackingNative.SetBool(so, "browsDownWithSquint", on)));
                    nativeEmuAngry = AdvToggle(emuGroup, "Angry brows from sneer", "Nose sneer or chin raise lowers the brows into an angry look.", null, s.AngryBrows,
                        on => ChangeNativeComponent(FaceTrackingNative.TypeEmulation, "Angry brows", so => FaceTrackingNative.SetBool(so, "angryBrows", on)));
                    nativeEmuSad = AdvToggle(emuGroup, "Sad brows from frown", "Frowning with both corners raises the inner brows into a sad look.", null, s.SadBrows,
                        on => ChangeNativeComponent(FaceTrackingNative.TypeEmulation, "Sad brows", so => FaceTrackingNative.SetBool(so, "sadBrows", on)));

                    nativeLimFunnelChin = AdvToggle(emuGroup, "Relax lip funnel on chin raise", "Prevents lip funnel and lower mouth raiser from fighting.", null, s.LimitFunnelByChinRaise,
                        on => ChangeNativeComponent(FaceTrackingNative.TypeEmulation, "Limit funnel by chin raise", so => FaceTrackingNative.SetBool(so, "limitFunnelByChinRaise", on)));
                    nativeLimRaiserClosed = AdvToggle(emuGroup, "Relax mouth raisers when closed", "Eases upper/lower mouth raisers when the mouth is closed.", null, s.LimitRaisersByMouthClosed,
                        on => ChangeNativeComponent(FaceTrackingNative.TypeEmulation, "Limit raisers by mouth closed", so => FaceTrackingNative.SetBool(so, "limitRaisersByMouthClosed", on)));
                    nativeLimTongueFunnel = AdvToggle(emuGroup, "Pull tongue in on lip funnel", "Reduces false tongue-out triggers when funneling lips.", null, s.LimitTongueByFunnel,
                        on => ChangeNativeComponent(FaceTrackingNative.TypeEmulation, "Limit tongue by funnel", so => FaceTrackingNative.SetBool(so, "limitTongueByFunnel", on)));
                    nativeLimLipsFunnel = AdvToggle(emuGroup, "Relax lips on lip funnel", "Eases upper lip up, lower lip down, and pucker while funneling.", null, s.LimitLipsByFunnel,
                        on => ChangeNativeComponent(FaceTrackingNative.TypeEmulation, "Limit lips by funnel", so => FaceTrackingNative.SetBool(so, "limitLipsByFunnel", on)));
                    nativeLimJawSide = AdvToggle(emuGroup, "Reduce jaw sideways with mouth", "Prevents double sideways shift when both jaw and mouth move.", null, s.LimitJawByMouthSideways,
                        on => ChangeNativeComponent(FaceTrackingNative.TypeEmulation, "Limit jaw by mouth sideways", so => FaceTrackingNative.SetBool(so, "limitJawByMouthSideways", on)));
                    nativeLimFrownSide = AdvToggle(emuGroup, "Reduce frown with mouth sideways", "Keeps sideways mouth movement from pulling down into a frown.", null, s.LimitFrownByMouthSideways,
                        on => ChangeNativeComponent(FaceTrackingNative.TypeEmulation, "Limit frown by mouth sideways", so => FaceTrackingNative.SetBool(so, "limitFrownByMouthSideways", on)));
                    nativeLimSuckClosed = AdvToggle(emuGroup, "Relax lip suck when closed", "Eases lip suck while the mouth is closed.", null, s.LimitLipSuckByMouthClosed,
                        on => ChangeNativeComponent(FaceTrackingNative.TypeEmulation, "Limit lip suck by mouth closed", so => FaceTrackingNative.SetBool(so, "limitLipSuckByMouthClosed", on)));
                }
                if (s.HasFixes)
                {
                    nativeFixesAuto = AdvToggle(emuGroup, "Auto-detect clipping fix shapes",
                        "Drives helper shapes named ShapeA-ShapeB (e.g. MouthSmileLeft-EyeClosedLeft) natively without animators.", null, s.FixesAutoDetect,
                        on => ChangeNativeComponent(FaceTrackingNative.TypeFixes, "Auto-detect blendshape fixes", so => FaceTrackingNative.SetBool(so, "autoDetect", on)));
                    var cLbl = new Label("Fix shape combine mode"); cLbl.AddToClassList("ft-feature__detail"); cLbl.style.marginTop = 6; emuGroup.Add(cLbl);
                    nativeFixCombine = new SegmentedControl(new[]
                    {
                        new SegmentedControl.Option("Average", null, "Average of the fixed shapes."),
                        new SegmentedControl.Option("Minimum", null, "Minimum of the fixed shapes."),
                        new SegmentedControl.Option("Multiply", null, "Product of the fixed shapes."),
                        new SegmentedControl.Option("Maximum", null, "Maximum of the fixed shapes."),
                    }, idx => ChangeNativeComponent(FaceTrackingNative.TypeFixes, "Blendshape fix combine mode", so => FaceTrackingNative.SetInt(so, "combine", idx)));
                    emuGroup.Add(nativeFixCombine);
                }
            }

            // Group 3: Optional in-game menus & OSC forwarding
            var menuGroup = AdvGroup(parent, "OPTIONAL IN-GAME MENUS & COMPATIBILITY");
            bool hasMerger = FaceTrackingNative.HasMerger;
            if (!hasMerger)
            {
                var mergerNote = new Label("Optional in-game menus and Pupil Emulation need VRCFury or Modular Avatar. Core native face tracking works without either.");
                mergerNote.AddToClassList("ft-feature__detail"); mergerNote.style.marginBottom = 6; menuGroup.Add(mergerNote);
            }

            nativeVisemesMenu = AdvToggle(menuGroup, "Visemes strength menu",
                "Requires mapped face tracking visemes. Adds Full, Medium, Low and Off to the expression menu.",
                "Up to 2 bits with mapped visemes", s.VisemesMenu,
                on => ChangeNativeComponent(FaceTrackingNative.TypeFaceTracking, "Visemes strength menu", so => FaceTrackingNative.SetBool(so, "visemesMenu", on)),
                enabled: hasMerger);

            nativeVisemeLevelRow = new VisualElement(); nativeVisemeLevelRow.style.marginTop = 6; menuGroup.Add(nativeVisemeLevelRow);
            var vlLbl = new Label("Default visemes level"); vlLbl.AddToClassList("ft-feature__detail"); nativeVisemeLevelRow.Add(vlLbl);
            nativeVisemeDefault = new SegmentedControl(new[]
            {
                new SegmentedControl.Option("Full"), new SegmentedControl.Option("Medium"),
                new SegmentedControl.Option("Low"), new SegmentedControl.Option("Off"),
            }, idx => ChangeNativeComponent(FaceTrackingNative.TypeFaceTracking, "Default visemes level", so => FaceTrackingNative.SetInt(so, "visemesDefault", idx)));
            nativeVisemeLevelRow.Add(nativeVisemeDefault);

            if (s.HasGuards)
            {
                nativeGuardMenu = AdvToggle(menuGroup, "Disable Gestures menu toggle",
                    "Adds Pawlygon's manual Disable Gestures toggle for avatars with baked FacialExpressionsDisabled FX guards.",
                    "Up to 3 bits with legacy guards", s.GuardGestures,
                    on => ChangeNativeComponent(FaceTrackingNative.TypeGuards, "Disable Gestures menu toggle", so => FaceTrackingNative.SetBool(so, "guardGestures", on)),
                    enabled: hasMerger);
                nativeGuardsDefaultRow = new VisualElement(); menuGroup.Add(nativeGuardsDefaultRow);
                nativeGuardDefault = AdvToggle(nativeGuardsDefaultRow, "Start with gestures disabled",
                    "The Disable Gestures toggle starts turned on (saved).", null, s.GesturesDisabledByDefault,
                    on => ChangeNativeComponent(FaceTrackingNative.TypeGuards, "Gestures disabled by default", so => FaceTrackingNative.SetBool(so, "gesturesDisabledByDefault", on)),
                    child: true);
            }

            bool hasPupils = FaceTrackingNative.HasPupilShapes(marker, root.transform);
            if (s.HasPupilEmulationComponent && hasPupils)
            {
                nativePupilEmu = AdvToggle(menuGroup, "Pupil emulation & blink reflex",
                    "Adds subtle idle pupil drift, blink reflexes, and optional headset pupil tracking toggles via an FX layer.",
                    "1–3 bits with pupil shapes", marker.pupilEmulation,
                    on => ChangeNativeMarker("Pupil emulation", m => m.pupilEmulation = on),
                    enabled: hasMerger);
                nativePupilMoodRow = new VisualElement(); menuGroup.Add(nativePupilMoodRow);
                nativePupilMood = AdvToggle(nativePupilMoodRow, "Mood pupil reactions",
                    "Constricts pupils on wide eyes and dilates them on frowns.", null, s.PupilMoodReactions,
                    on => ChangeNativeComponent(FaceTrackingNative.TypePupilEmulation, "Pupil mood reactions", so => FaceTrackingNative.SetBool(so, "moodReactions", on)),
                    child: true);
            }

            if (s.HasParameters)
            {
                nativeForwardLegacy = AdvToggle(menuGroup, "Forward legacy OSC parameters",
                    "Automatically forwards FT/v2/* parameters read by custom props or FX layers (no synced bits used).",
                    "0 bits", s.ForwardLegacyParameters,
                    on => ChangeNativeComponent(FaceTrackingNative.TypeParameters, "Forward legacy OSC parameters", so => FaceTrackingNative.SetBool(so, "autoDetect", on)));
            }

            // Group 4: VRChat Performance Rank estimate
            var perf = new VisualElement(); perf.AddToClassList("ft-perf"); parent.Add(perf);
            var perfRow = new VisualElement(); perfRow.AddToClassList("ft-perf__row"); perf.Add(perfRow);
            var perfTitle = new Label("Estimated face tracking rank"); perfTitle.AddToClassList("ft-perf__title"); perfRow.Add(perfTitle);
            nativePerfRank = new Label("Excellent"); nativePerfRank.AddToClassList("ft-perf__rank"); perfRow.Add(nativePerfRank);
            nativePerfDetail = new Label(); nativePerfDetail.AddToClassList("ft-perf__detail"); perf.Add(nativePerfDetail);
        }

        private static VisualElement AdvGroup(VisualElement parent, string title)
        {
            var group = new VisualElement(); group.AddToClassList("ft-adv__group"); parent.Add(group);
            var lbl = new Label(title); lbl.AddToClassList("ft-adv__group-title"); group.Add(lbl);
            return group;
        }

        private static ToggleSwitch AdvToggle(VisualElement parent, string name, string detail, string badge, bool initial, Action<bool> onChange, bool enabled = true, bool child = false)
        {
            var row = new VisualElement(); row.AddToClassList("ft-feature");
            if (child) row.AddToClassList("ft-feature--child");
            row.SetEnabled(enabled);
            var texts = new VisualElement(); texts.AddToClassList("ft-feature__texts"); row.Add(texts);
            var title = new Label(name); title.AddToClassList("ft-feature__name"); texts.Add(title);
            if (!string.IsNullOrEmpty(detail)) { var sub = new Label(detail); sub.AddToClassList("ft-feature__detail"); texts.Add(sub); }
            if (!string.IsNullOrEmpty(badge))
            {
                var pill = new Label(badge); pill.AddToClassList("ft-bits");
                if (badge == "0 bits") pill.AddToClassList("ft-bits--off");
                row.Add(pill);
            }
            var toggle = new ToggleSwitch(initial, onChange);
            row.Add(toggle);
            parent.Add(row);
            return toggle;
        }

        private void ToggleManualMesh(SkinnedMeshRenderer smr, bool include)
        {
            var marker = Marker;
            if (marker == null) return;
            var s = FaceTrackingNative.ReadSettings(marker.gameObject);
            var list = new List<SkinnedMeshRenderer>(s.Meshes);
            if (include) { if (!list.Contains(smr) && list.Count < FaceTrackingNative.MaxMeshes) list.Add(smr); }
            else if (list.Count > 1) list.Remove(smr);
            ChangeNativeComponent(FaceTrackingNative.TypeFaceTracking, "Face tracking meshes", so => FaceTrackingNative.SetMeshes(so, list));
        }

        private void ChangeNativeMarker(string undo, Action<MyAvatarFaceTracking> edit)
        {
            var marker = Marker;
            if (marker == null) return;
            Undo.RecordObject(marker, undo);
            edit(marker);
            EditorUtility.SetDirty(marker);
            PrefabUtility.RecordPrefabInstancePropertyModifications(marker);
            UpdateNativeSettings();
            Test?.Apply(marker);
        }

        private void ChangeNativeComponent(string fullTypeName, string undo, Action<SerializedObject> edit)
        {
            var marker = Marker;
            if (marker == null) return;
            FaceTrackingNative.EditComponent(marker.gameObject, fullTypeName, undo, edit, undo: true);
            UpdateNativeSettings();
            Test?.Apply(marker);
        }

        private void UpdateNativeFolds()
        {
            if (nativeFoldBody != null)
            {
                bool open = Open;
                nativeFoldBody.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
                nativeChevron?.EnableInClassList("ft-fold__chevron--open", open);
            }
            if (nativeAdvBody != null)
            {
                bool adv = NativeAdvOpen;
                nativeAdvBody.style.display = adv ? DisplayStyle.Flex : DisplayStyle.None;
                nativeAdvChevron?.EnableInClassList("ft-fold__chevron--open", adv);
            }
        }

        private void UpdateNativeSettings()
        {
            var marker = Marker;
            if (marker == null || nativeFoldBody == null || root == null) return;
            UpdateNativeFolds();
            var s = FaceTrackingNative.ReadSettings(marker.gameObject);
            int syncedBits = FaceTrackingNative.SyncedBits(marker, root.transform);
            UpdateBitsPill(syncedBits);

            nativeExpressive?.SetValueWithoutNotify(marker.expressiveMouth);
            float strength = marker.trackingStrength <= 0f ? 1f : marker.trackingStrength;
            nativeStrengthSlider?.SetValueWithoutNotify(strength);
            if (nativeStrengthValue != null) nativeStrengthValue.text = Mathf.RoundToInt(strength * 100f) + "%";

            nativeDampenMode?.SetIndex((int)s.VisemeDampenMode);
            nativeDampenSlider?.SetValueWithoutNotify(s.VisemeDampenAmount);
            if (nativeDampenValue != null) nativeDampenValue.text = Mathf.RoundToInt(s.VisemeDampenAmount * 100f) + "%";
            if (nativeDampenSliderRow != null) nativeDampenSliderRow.style.display = s.VisemeDampenMode == NativeVisemeDampenMode.None ? DisplayStyle.None : DisplayStyle.Flex;
            if (nativeDampenCaption != null)
            {
                nativeDampenCaption.text = s.VisemeDampenMode == NativeVisemeDampenMode.None
                    ? "Voice visemes and tracked mouth play at full strength together."
                    : s.VisemeDampenMode == NativeVisemeDampenMode.DampenTracking
                        ? $"Mouth tracking is softened by {Mathf.RoundToInt(s.VisemeDampenAmount * 100f)}% while you speak so visemes stay clear."
                        : $"Audio visemes are softened by {Mathf.RoundToInt(s.VisemeDampenAmount * 100f)}% while face tracking is active so tracked expressions lead.";
            }

            nativeGazeMode?.SetIndex(Mathf.Clamp((int)s.EyeGaze, 0, 3));
            nativeEyeRange?.SetIndex(Mathf.Clamp((int)s.EyeRotationRange, 0, 1));
            nativeGuardAnim?.SetValueWithoutNotify(marker.guardAvatarAnimations);

            // Advanced controls
            nativeAllKeys?.SetValueWithoutNotify(s.UseAllTrackingKeys);
            nativeLipSync?.SetValueWithoutNotify(s.LipSync == NativeLipSyncMode.FaceTrackingVisemes);
            nativeEyelids?.SetValueWithoutNotify(s.Eyelids == NativeEyelidMode.FaceTracking);
            nativeTongueMode?.SetIndex((int)s.TongueMode);
            nativeTongueMorphs?.SetIndex((int)s.TongueMorphs);
            nativeMeshMode?.SetIndex((int)s.MeshMode);
            if (nativeMeshList != null) nativeMeshList.style.display = s.MeshMode == NativeMeshMode.Manual ? DisplayStyle.Flex : DisplayStyle.None;
            foreach (var (mesh, toggle) in nativeMeshRows)
            {
                bool selected = s.Meshes.Contains(mesh);
                toggle.SetValueWithoutNotify(selected);
                toggle.SetEnabled(selected ? s.Meshes.Count > 1 : s.Meshes.Count < FaceTrackingNative.MaxMeshes);
            }
            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            nativeVisemesMenu?.SetEnabled(FaceTrackingNative.HasMerger && (s.VisemesMenu || FaceTrackingNative.HasMappedVisemes(marker, descriptor)));
            nativeGuardMenu?.SetEnabled(FaceTrackingNative.HasMerger && (s.GuardGestures || FaceTrackingNative.GuardReaders(descriptor).Contains("FacialExpressionsDisabled")));

            nativeEmuTongueJaw?.SetValueWithoutNotify(s.TongueOpensJaw);
            nativeEmuWideBrows?.SetValueWithoutNotify(s.BrowsUpWithWideEyes);
            nativeEmuSquintBrows?.SetValueWithoutNotify(s.BrowsDownWithSquint);
            nativeEmuAngry?.SetValueWithoutNotify(s.AngryBrows);
            nativeEmuSad?.SetValueWithoutNotify(s.SadBrows);
            nativeLimFunnelChin?.SetValueWithoutNotify(s.LimitFunnelByChinRaise);
            nativeLimRaiserClosed?.SetValueWithoutNotify(s.LimitRaisersByMouthClosed);
            nativeLimTongueFunnel?.SetValueWithoutNotify(s.LimitTongueByFunnel);
            nativeLimLipsFunnel?.SetValueWithoutNotify(s.LimitLipsByFunnel);
            nativeLimJawSide?.SetValueWithoutNotify(s.LimitJawByMouthSideways);
            nativeLimFrownSide?.SetValueWithoutNotify(s.LimitFrownByMouthSideways);
            nativeLimSuckClosed?.SetValueWithoutNotify(s.LimitLipSuckByMouthClosed);

            nativeFixesAuto?.SetValueWithoutNotify(s.FixesAutoDetect);
            nativeFixCombine?.SetIndex((int)s.FixesCombine);

            nativeVisemesMenu?.SetValueWithoutNotify(s.VisemesMenu);
            if (nativeVisemeLevelRow != null) nativeVisemeLevelRow.style.display = s.VisemesMenu ? DisplayStyle.Flex : DisplayStyle.None;
            nativeVisemeDefault?.SetIndex((int)s.VisemesDefault);

            nativeGuardMenu?.SetValueWithoutNotify(s.GuardGestures);
            if (nativeGuardsDefaultRow != null) nativeGuardsDefaultRow.style.display = s.GuardGestures ? DisplayStyle.Flex : DisplayStyle.None;
            nativeGuardDefault?.SetValueWithoutNotify(s.GesturesDisabledByDefault);

            nativePupilEmu?.SetValueWithoutNotify(marker.pupilEmulation);
            if (nativePupilMoodRow != null) nativePupilMoodRow.style.display = marker.pupilEmulation ? DisplayStyle.Flex : DisplayStyle.None;
            nativePupilMood?.SetValueWithoutNotify(s.PupilMoodReactions);

            nativeForwardLegacy?.SetValueWithoutNotify(s.ForwardLegacyParameters);

            if (nativeFoldSummary != null)
            {
                string bitsLabel = syncedBits == 0 ? "0 bits" : $"up to +{syncedBits} bits";
                nativeFoldSummary.text = $"{Mathf.RoundToInt(strength * 100f)}% · {bitsLabel}";
            }

            UpdateNativePerformance(marker, s, syncedBits);
        }

        private void UpdateNativePerformance(MyAvatarFaceTracking marker, NativeFaceTrackingSettings s, int syncedBits)
        {
            if (nativePerfRank == null || nativePerfDetail == null || root == null) return;
#if MYAVATAR_VRCSDK_3_10_6_OR_NEWER
            // Estimate performance rank cleanly in-memory using a scratch descriptor component on a hidden GameObject.
            var scratch = new GameObject("FTPerfScratch") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var desc = scratch.AddComponent<VRCAvatarDescriptor>();
                var srcDesc = root.GetComponent<VRCAvatarDescriptor>();
                if (srcDesc != null)
                {
                    desc.lipSync = srcDesc.lipSync;
                    desc.VisemeSkinnedMesh = srcDesc.VisemeSkinnedMesh;
                    desc.VisemeBlendShapes = srcDesc.VisemeBlendShapes;
                    desc.enableEyeLook = srcDesc.enableEyeLook;
                    desc.customEyeLookSettings = srcDesc.customEyeLookSettings;
                }
                FaceTrackingNativeBuild.BuildPreviewDescriptor(desc, root.transform, marker, s);
                var est = FaceTrackingNative.EstimatePerformance(desc);
                nativePerfRank.text = est.Rank;
                nativePerfRank.EnableInClassList("warn", est.Rank == "Medium" || est.Rank == "Poor");
                nativePerfRank.EnableInClassList("bad", est.OverMobileLimit);
                nativePerfDetail.text = $"Operations: {est.Operations:N0} / 2,000 (Excellent) · Forwarded: {est.ForwardedParameters} / 10 · Custom expr ops: {est.ExpressionInstructions:N0} / 2,048 · Synced bits: up to {syncedBits}";
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(scratch);
            }
#else
            nativePerfRank.text = "SDK 3.10.6+";
            nativePerfDetail.text = "Performance rank estimation requires VRChat SDK 3.10.6 or newer.";
#endif
        }
    }
}
