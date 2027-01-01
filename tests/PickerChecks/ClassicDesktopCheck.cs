using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

// Test-only entry point. Native shortcut cases require a private desktop and reserved test chords.
// Run on an isolated native desktop with a fresh directory, no real documents.
internal sealed class ClassicDesktopCheck : Application
{
    internal static string Root = "";
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--live-window-worker"]) return SaveWindow.RunPrivateLiveWindowWorker();
        if (args is ["--live-pin-fixture"]) return SaveWindow.RunPrivateLivePinFixture();
        if (args is ["--snap-controls"] && OperatingSystem.IsMacOS())
            return MacSnapCase.Worker();
        if (args is ["--snap-controls"] && Environment.GetEnvironmentVariable("FLYPIN_SNAP_DENIED_WIN")=="denied")
            return SaveWindow.RunSnapDeniedWorker();
        if (args is ["--snap-controls"]) return SaveWindow.RunWinSnapLatencyWorker();
        if (args is ["--snap-boxes"]) return SaveWindow.RunRecordOriginX11Probe();
        Root = Path.GetFullPath(args.Single());
        if (Directory.Exists(Root)) return 2;
        Portable.Data = Directory.CreateDirectory(Path.Combine(Root,"env","data")).FullName;
        var builder = AppBuilder.Configure<ClassicDesktopCheck>().UsePlatformDetect();
        if (OperatingSystem.IsLinux() && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) builder.UseWayland();
        return builder.StartWithClassicDesktopLifetime([]);
    }

    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime app) throw new InvalidOperationException();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                using var lookScope = SaveWindow.LookDesktopScope(this);
                DesktopTheme.Initialize(this);
                var host = new SaveWindow();
                host.ConfigureWorkbench();
                app.MainWindow = host;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(32));
                var operation = Environment.GetEnvironmentVariable("FLYPIN_CHECK_INCREMENT");
                var suite = operation switch
                {
                    "picker-detail" => host.CheckPickerDetail(app),
                    "pin-editor-keys" => host.CheckPinEditorKeys(app),
                    "recognition-layout" => host.CheckRecognitionLayout(app),
                    "preference-color" => host.CheckPreferenceColor(app, timeout.Token),
                    "pin-detail" => host.VerifyPinInteraction(Root),
                    "region-tools" => host.VerifyRegionTools(Root),
                    "settings-detail" => host.VerifySettingsInteraction(Root),
                    "glyphs" => RegionPicker.CheckLanguageIcons(),
                    "preference-transfer" => host.CheckPreferenceTransfer(app),
                    "reset-preference" => host.CheckResetPreference(app),
                    "control-state" => host.CheckControlState(app),
                    "connection-preset" => host.CheckConnectionPreset(app),
                    "question-boundary" => host.CheckQuestionBoundary(app),
                    "recording-shortcut" => host.CheckRecordingShortcut(app),
                    "interrupted-answer" => host.CheckInterruptedAnswer(app),
                    "scroll-owner" => host.CheckScrollOwner(app),
                    "toolbar-states" => RegionPicker.CheckToolbarStates(app),
                    "pin-busy" => host.CheckPinBusy(app),
                    "preference-layout" => host.CheckPreferenceLayout(app),
                    "question-layout" => host.CheckQuestionLayout(app),
                    "preference-restart" => host.CheckPreferenceRestart(app),
                    "editor-appearance" => host.CheckEditorAppearance(app),
                    "workbench-language" => host.CheckWorkbenchLanguage(app),
                    "ask-first" => host.CheckAskFirst(app),
                    "workbench-preview" => host.CheckWorkbenchPreview(app),
                    "toolbar-dock" => RegionPicker.CheckToolbarDock(app),
                    "toolbar-style" => RegionPicker.CheckToolbarStyle(app),
                    "workbench-layout" => host.CheckWorkbenchLayout(app),
                    "pin-focus" => host.CheckPinFocus(app),
                    "workbench-route" => host.CheckWorkbenchRoute(app),
                    "selection-label" => RegionPicker.CheckSelectionLabel(app),
                    "ocr-preference" => host.CheckOcrPreference(app),
                    "history-import" => host.CheckHistoryImport(app),
                    "grip-band" => RegionPicker.CheckGripBand(app),
                    "pin-session-route" => host.CheckPinSessionRoute(app),
                    "baseline-route" => host.CheckBaselineRoute(app),
                    "proofread-route" => host.CheckProofreadRoute(app),
                    "history-window" => host.CheckHistoryWindow(app),
                    "ink-edit" => host.CheckInkEdit(app),
                    "pin-menu" => host.CheckPinMenu(app),
                    "history-page" => host.CheckHistoryPage(app),
                    "review-outputs" => host.CheckReviewOutputs(app),
                    "pin-transform" => host.CheckPinTransform(app),
                    "ink-mask" => host.CheckInkMask(app),
                    "scroll-motion" => host.CheckScrollMotion(app),
                    "ink-shapes" => host.CheckInkShapes(app),
                    "large-memory" => host.CheckLargeMemory(),
                    "ink-undo" => host.CheckInkUndo(app),
                    "pin-state" => host.CheckPinState(app),
                    "scroll-state" => host.CheckScrollState(app),
                    "quick-route" => host.CheckQuickRoutes(app),
                    "save-look" => host.CheckSaveLook(),
                    "relink-place" => host.CheckRelinkPlace(),
                    "save-transform" => host.CheckSaveTransform(app),
                    "size-preview" => host.CheckSizePreview(app),
                    "format-files" => host.CheckFormatFiles(app),
                    "save-path" => host.CheckSavePaths(),
                    "layout-long" => host.CheckSaveLayoutDetails(app),
                    "save-crop" => host.CheckSaveCrop(app),
                    "save-retry" => host.CheckSaveRetry(app),
                    "question-media" => host.CheckQuestionMedia(app),
                    "ink-move" => RegionPicker.CheckInkMove(app),
                    "scroll-feedback" => host.CheckScrollFeedback(app),
                    "toolbar-contour" => RegionPicker.CheckToolbarContour(app),
                    "record-options" => host.CheckRecordOptions(app),
                    "record-destination" => host.CheckRecordDestination(app),
                    "pin-restore" => host.CheckPinRestore(app),
                    "pin-input-x11" => host.CheckPinInputX11(app),
#if FLYPIN_DIAGNOSTICS
                    "record-loss" => host.CheckRecordLoss(app),
                    "record-routes" => host.CheckRecordRoutes(app),
                    "record-controls-win" => host.CheckRecordControlsWin(app),
                    "manual-audio-win" => host.CheckManualAudioWin(app),
                    "encoder-exit-win" => host.CheckEncoderExitWin(app),
                    "display-loss-win" => host.CheckDisplayLossWin(app),
                    "live-cue-win" => host.CheckLiveCueWin(app),
                    "record-cue-paint-win" => host.CheckRecordCuePaintWin(app),
                    "record-pauses" => host.CheckRecordPauses(app),
                    "record-path-worker" => host.CheckRecordPathWorker(app),
#endif
                    "ink-x-cues" => host.CheckX11Cues(app),
                    "x11-bar" => host.CheckX11Bar(app),
                    "portal-bar" => host.CheckSharedBar(app),
                    "mac-snap" => MacSnapCase.Run(app),
                    "mac-bar" => host.CheckMacBar(app),
                    "mac-cues" => host.CheckMacCues(app),
                    "record-origin-x11" => host.CheckRecordOriginX11(app),
                    "record-origin-mac" => host.CheckMacRecordOrigin(app),
                    "mac-missing-mic" => host.CheckMacMissingMic(app),
                    "scroll-input-x11" => host.CheckScrollInputX11(app),
                    "scroll-placement" => host.CheckScrollPlacement(app),
                    "flat-output" => host.CheckFlatOutput(app),
                    "pin-list" => host.CheckPinList(app),
                    "clip-keys" => host.CheckClipKeys(app),
                    "table-edits" => host.CheckTableEdits(app),
                    "pin-card-copy" => host.CheckPinCardCopy(app),
                    "barcode-routes" => host.CheckBarcodeRoutes(app),
                    "table-transfer" => host.CheckTableTransfer(app),
                    "pin-media" => host.CheckPinMedia(app),
                    "clip-output" => host.CheckClipOutput(app),
                    "pin-freeze" => host.CheckPinFreeze(app),
                    "table-entry" => host.CheckTableEntry(app),
                    "tray-groups" => host.CheckTrayGroups(app),
                    "clip-picker" => host.CheckClipPicker(app),
                    "table-layout" => host.CheckTableLayout(app),
                    "join-flow" => host.CheckJoinFlow(app),
                    "card-save" => host.CheckCardSave(app),
                    "text-documents" => host.CheckTextDocuments(app),
                    "text-review" => host.CheckTextReview(app),
                    "pin-text-compare" => host.CheckPinTextCompare(app),
                    "classic-headers" => host.CheckClassicHeaders(app),
                    "table-turn" => host.CheckTableTurn(app),
                    "offer-timer" => host.CheckOfferTimer(app),
                    "update-entry" => host.CheckUpdateEntry(app),
                    "translation-default" => host.CheckTranslationDefault(app),
                    "translation-pin" => host.CheckTranslationPin(app),
                    "sample-color" => RegionPicker.CheckSampleColor(app),
                    "ink-controls" => host.CheckInkControls(app),
                    "mac-fields" => host.CheckMacFields(app),
                    "camera-rescan" => host.CheckCameraRescanMac(app),
                    "pin-edges" => host.CheckPinEdges(app),
                    "look-help" => host.CheckLookHelp(app),
                    "record-question" => host.CheckRecordQuestion(app),
                    "device-choice" => host.CheckDeviceChoice(app),
                    "repair-return" => host.CheckRepairReturn(app),
                    "record-pens" => host.CheckRecordPens(app),
                    "repair-link" => host.CheckRepairLink(app),
                    "mac-repair-rescan" => host.CheckMacRepairRescan(app),
                    "record-cleanup" => host.CheckRecordCleanup(app),
                    "record-stop" => host.CheckRecordStop(app),
#if MAC_CLOCK
                    "capture-mac-clock" => host.CheckMacClock(app),
#endif
                    "capture-missing-pactl" or "capture-missing-pacat" => host.CheckPulseRefresh(app),
                    "capture-x11-encoder" or "capture-x11-layout" or "capture-x11-encoder-quick" or "capture-x11-layout-quick" or
                    "capture-retake" or "capture-quick" or "capture-quick-output" or "capture-pauses" or "capture-pauses-mic" or "capture-pauses-both" or "capture-pauses-silent" or "capture-pauses-switch" or "capture-pauses-monitor" => host.CheckRecordingTimeline(app),
                    "ocr-seams" => OcrLongChecks.Run(Path.Combine(
                        Environment.GetEnvironmentVariable("FLYPIN_TABLE_FIXTURES") ??
                            throw new IOException("Missing isolated OCR sample folder"), "12.png"),Root),
                    "windows-update" => host.CheckWindowsUpdate(app),
                    "mosaic-parity" => host.CheckMosaicParity(app),
                    "profile-fault" => host.CheckProfileFault(app),
                    "profile-return" => host.CheckProfileReturn(app),
                    "profile-move" => host.CheckProfileMove(app),
                    "host-profile" => host.CheckHostProfile(app),
                    "windows-refresh" => RegionPicker.CheckWindowsRefresh(app),
                    "tray-focus" => host.CheckTrayFocus(app),
                    "windows-release" => host.CheckWindowsRelease(app),
                    "toolbar-matrix" => RegionPicker.CheckToolbarMatrix(app),
                    "alt-switch" => host.CheckAltSwitch(app),
                    "translate-drag" => host.CheckTranslateDrag(app),
                    "ask-paste" => host.CheckAskPaste(app),
                    "translate-profiles" => host.CheckTranslateProfiles(app),
                    "tray-hotkeys" => host.CheckTrayHotkeys(app),
                    "pin-placement" => host.CheckPinPlacement(app),
                    "ask-focus-route" => host.CheckAskFocusRoute(app),
                    "ask-remember" => host.CheckAskRemember(app),
                    "tray-residence" => host.CheckTrayResidence(app),
                    "pin-through" => host.CheckPinThrough(app),
                    "windows-registration" => host.CheckWindowsRegistration(app),
                    "scroll-reuse" => host.CheckScrollReuse(app),
                    "local-offer" => host.CheckLocalOfferCase(app),
                    "windows-forward" => host.CheckWindowsForward(app),
                    "component-degrade" => host.CheckComponentDegrade(app),
                    "windows-bindings" => host.CheckWindowsBindings(app),
                    "record-snap" => host.CheckRecordSnap(app),
                    "delayed-route" => host.CheckDelayedRoute(app),
                    "win-snap-latency" => host.CheckWinSnapLatency(app),
                    "scroll-controls-win" => host.CheckScrollControlsWin(app),
                    "live-window-pin" => host.CheckLiveWindowPin(app),
                    "pin-nudge-win" => host.CheckPinNudgeWin(app),
                    "scroll-auto-win" => host.CheckScrollAutoWin(app),
                    "feedback-win" => host.CheckFeedbackWin(app),
                    "quick-feedback-win" => host.CheckQuickFeedbackWin(app),
                    "text-composition-win" => host.CheckTextCompositionWin(app),
                    "frozen-pointer-win" => host.CheckFrozenPointerWin(app),
                    "lesson-launch-win" => host.CheckLessonLaunchWin(app),
                    "question-rules-win" => host.CheckQuestionRulesWin(app),
                    "window-pref-win" => host.CheckWindowPrefWin(app),
                    "picker-focus-win" => host.CheckPickerFocusWin(app),
#if HOSTED_LOCAL_PRINT
                    "hosted-print" => host.CheckHostedPrint(app),
#else
                    "print-win" => host.CheckPrintWin(app),
#endif
                    "balloon-win" => host.CheckBalloonWin(app),
                    "voice-win" => host.CheckVoiceWin(app),
                    "voice-linux" => host.CheckVoiceLinux(app),
                    "voice-mac" => host.CheckVoiceMac(app),
                    "scroll-auto-mac" => host.CheckScrollAutoMac(app),
                    "browser-snap-win" => host.CheckBrowserSnapWin(app),
                    "theme-flow-win" => host.CheckThemeFlowWin(app),
                    "scroll-pointer-win" => host.CheckScrollPointerWin(app),
                    "pin-transfer-win" => host.CheckPinTransferWin(app),
                    "snap-denied-win" => host.CheckSnapDeniedWin(app),
                    "startup-source-win" => host.CheckStartupSourceWin(app),
                    "question-focus-win" => host.CheckQuestionFocusWin(app),
                    "ime-session-win" => host.CheckImeSessionWin(app),
                    "f2-boundary-win" => host.CheckF2BoundaryWin(app),
                    "duplicate-handoff-win" => host.CheckDuplicateHandoffWin(app),
                    "ocr-workspace-win" => host.CheckOcrWorkspaceWin(app),
                    "quick-move-win" => host.CheckQuickMoveWin(app),
                    "legacy-keys-win" => host.CheckLegacyKeysWin(app),
                    "windows-alias" => host.CheckWindowsAlias(app),
                    "recording-anchor" => host.CheckRecordingAnchor(app),
                    "question-capture" => host.CheckQuestionCapture(app),
                    "selection-exit" => RegionPicker.CheckSelectionExit(app),
                    "explicit-save" => host.CheckExplicitSave(app),
                    "marked-handoff" => host.CheckMarkHandoff(app),
                    "tray-delivery" => host.CheckTrayDelivery(app,false),
                    "x11-flow" => host.CheckTrayDelivery(app,true),
                    "modal-retake" => host.CheckModalRetake(Root),
                    "nested-cursor" => RegionPicker.CheckNestedCursor(app),
                    "shortcut-life" => host.VerifyShortcutLifecycle(Root),
                    "nested" => host.VerifyNestedLayers(Root),
                    "text-delivery" => host.VerifyTextDelivery(Root),
                    "scroll-finish" => host.VerifyScrollCompletion(Root),
                    "export-retry" => host.VerifyExportRetry(Root),
                    "device-options" => host.VerifyDeviceOptions(Root),
                    "recording-folders" => host.CheckRecordingFolders(app,timeout.Token),
                    "keys" => RegionPicker.CheckRestoredKeys(app,timeout.Token),
                    "captions" => RegionPicker.CheckClassicCaptions(),
                    "edges" => RegionPicker.CheckClassicEdges(app),
                    "upgrade-release" => RegionPicker.CheckUpgradedRelease(app),
                    "ratios" => RegionPicker.CheckClassicRatios(),
                    "canvas" => RegionPicker.CheckClassicCanvas(app),
                    "masks" => RegionPicker.CheckClassicMasks(app),
                    "tiff" => host.RunDesktopCase(Root,timeout.Token),
                    "history-admin" => host.CheckHistoryManagement(),
                    "retention" => host.VerifyRetention(app,timeout.Token),
                    "outline" => RegionPicker.CheckSelectionBorder(app),
                    "customize" => RegionPicker.CheckClassicLayout(app),
                    "mouse" => RegionPicker.CheckMouseRoutes(),
                    "mouse-snap-center" => RegionPicker.CheckMouseRoutes(snapCenterOnly:true),
                    "recall" => host.VerifyRecall(app,timeout.Token),
                    "details" => host.CheckVisualDetails(app),
                    "scroll-behavior" => host.CheckScrollingDetails(),
                    "gallery" => host.CheckVisualGallery(app),
                    "toolbar" => RegionPicker.CheckToolbarGeometry(),
                    "archive" => host.CheckArchiveAndLocations(),
                    "quick" => host.CheckQuickNotice(),
                    "workbench" => host.CheckWorkbench(),
                    "display" => host.CheckDesktopRead(),
                    "access" => host.CheckAccessAndMedia(app),
                    "save-layout" => host.CheckSaveLayout(app),
                    "drag" => RegionPicker.CheckNativeDrag(app),
                    "tray" => host.CheckTraySets(app),
                    "history" => host.CheckHistoryLayers(),
                    "cards" => host.CheckMediaBranch("cards"),
                    "pin" => host.CheckMediaBranch("pin"),
                    "scroll" => host.CheckMediaBranch("scroll"),
                    null or "base" => host.CheckClassic(app),
                    _ => throw new ArgumentException("Unknown interaction suite")
                };
                await suite.WaitAsync(TimeSpan.FromSeconds(operation=="ocr-seams" ? 310 : operation=="capture-mac-clock" ? 135 : 35));
                File.AppendAllText(Path.Combine(Root,"checks.txt"), "PASS\n");
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(Root,"error.txt"),error.ToString());
                Console.Error.WriteLine(error);
                app.Shutdown(1);
            }
        });
        base.OnFrameworkInitializationCompleted();
    }

    internal static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException(step);
        File.AppendAllText(Path.Combine(Root,"checks.txt"),step+"\n");
    }

    internal static async Task Snap(Window window, string name)
    {
        await Task.Delay(190);
        window.UpdateLayout();
        using var rendered = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width,
            (int)window.ClientSize.Height),new Vector(96,96));
        rendered.Render(window);
        rendered.Save(Path.Combine(Root,name+".png"),new PngBitmapEncoderOptions());
    }
}

internal sealed partial class RegionPicker
{
    [System.Runtime.InteropServices.DllImport("user32",EntryPoint="PostMessageW",SetLastError=true)]
    private static extern bool PostToTestWindow(nint window, uint message, nint key, nint param);

    internal static async Task CheckToolbarGeometry()
    {
        var path = Environment.GetEnvironmentVariable("FLYPIN_CLASSIC_SAMPLE");
        using Bitmap sample = !string.IsNullOrEmpty(path) ? new Bitmap(path) :
            new RenderTargetBitmap(new PixelSize(1024,544),new Vector(96,96));
        var picker = new RegionPicker(sample,_=>{}) {
            Focusable=true, picked=_=>{}, regionAction=_=>{}, primary=RegionAction.Copy,
            recalled=new PixelRect(61,100,873,295)
        };
        var surface = new Window { Width=1024,Height=544,Content=picker.Surface(),WindowDecorations=WindowDecorations.None };
        surface.Show();
        try
        {
            picker.UpdateActionBar();
            await ClassicDesktopCheck.Snap(surface,"toolbar");
            var bar = picker.Child ?? throw new IOException("Missing toolbar");
            var actual = bar.Bounds;
            File.WriteAllText(Path.Combine(ClassicDesktopCheck.Root,"geometry.txt"),
                $"{surface.ClientSize} / {picker.Bounds} / {actual}");
            ClassicDesktopCheck.Check(Math.Abs(actual.Width-669)<1.1 && Math.Abs(actual.Height-41)<1.1 &&
                Math.Abs(actual.Right-934)<1.1 && Math.Abs(actual.Y-405)<1.1,
                "F01-22 toolbar right edge and gap match the legacy 1024x544 capture");
            var controls = bar.GetVisualDescendants().OfType<Button>().ToArray();
            RegionAction[] required = [RegionAction.Box,RegionAction.Arrow,RegionAction.Pen,RegionAction.Erase,
                RegionAction.Annotate,RegionAction.Undo,RegionAction.Edit,RegionAction.Scroll,RegionAction.Record,
                RegionAction.Pin,RegionAction.Save,RegionAction.Translate,RegionAction.Ocr,RegionAction.Ask,
                RegionAction.Refresh,RegionAction.Copy,RegionAction.Cancel];
            ClassicDesktopCheck.Check(controls.Length==18 && controls.Last()==picker.moreButton &&
                controls.Take(17).Select(b=>(RegionAction)b.Tag!).SequenceEqual(required) &&
                controls.All(b=>b.Content is Avalonia.Controls.Shapes.Path),
                "F01-21 seventeen icons and more in 1.0.1 order");
            foreach (var text in new[]{false,true})
            {
                picker.SyncToolbar(picker.toolbar with {TextButtons=text});
                var toolbar = (Border)picker.Child!;
                var buttons = (SelectionButtons)toolbar.Child!;
                for (var w=262; w<=685; w+=9)
                {
                    buttons.Measure(new Size(w,double.PositiveInfinity));
                    buttons.Arrange(new Rect(0,0,buttons.DesiredSize.Width,buttons.DesiredSize.Height));
                    var copy = picker.toolButtons[RegionAction.Copy].Bounds;
                    var cancel = picker.toolButtons[RegionAction.Cancel].Bounds;
                    ClassicDesktopCheck.Check(Math.Abs(copy.Top-cancel.Top)<1 &&
                        buttons.Children.All(b=>b.Bounds.Right<=w+1 && b.Bounds.Bottom<=buttons.Bounds.Height+1),
                        "F01-22 copy + cancel stay together, " + (text ? "labels" : "icons") + ", width " + w);
                }
            }
        }
        finally { surface.Close(); }
    }

    internal static async Task CheckNativeDrag(IClassicDesktopStyleApplicationLifetime app)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var frame = new SKBitmap(1080,720, SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(new SKColor(169,219,206));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(7));
        RegionAction? action = null;
        var result = Select(frame,new PixelRect(0,0,1080,720),revoked:limit.Token,
            action:kind=>action=kind,picked:_=>{},annotated:_=>{});
        Window? host = null;
        for (int i=0;i<100 && host==null && !result.IsCompleted;i++)
        {
            await Task.Delay(25);
            host=app.Windows.FirstOrDefault(w=>w.Title=="选择截图区域");
        }
        if (result.IsFaulted) await result;
        if (host==null || host.TryGetPlatformHandle() is not {Handle:var hwnd} || hwnd==0)
            throw new IOException("Missing test selector");
        await Task.Delay(180);
        var picker=host.GetVisualDescendants().OfType<RegionPicker>().Single();
        var rect=picker.ContentRect();
        async Task Send(uint m, int k, double x=0, double y=0)
        {
            int px=(int)((rect.X+rect.Width*x)*host.RenderScaling);
            int py=(int)((rect.Y+rect.Height*y)*host.RenderScaling);
            if(!host.IsVisible || !PostToTestWindow(hwnd,m,k,px|(py<<16)))
                throw new IOException("Private window message failed");
            await Task.Delay(75);
        }
        await Send(0x200,0,.15,.25);
        await Send(0x201,1,.15,.25);
        await Send(0x200,1,.7,.56);
        await Send(0x202,0,.7,.56);
        await Task.Delay(180);
        File.WriteAllText(Path.Combine(ClassicDesktopCheck.Root,"selection.txt"),
            $"content {rect}, dpi {host.RenderScaling}, region {picker.recalled}, toolbar {picker.Child?.IsVisible}, active {picker.anchor}");
        ClassicDesktopCheck.Check(!result.IsCompleted && host.IsVisible && picker.anchor==null &&
            picker.recalled is {Width:>500,Height:>180} && picker.Child is { IsVisible:true } && action==null &&
            !app.Windows.Any(w=>w.Title=="保存图片"),"F01-04 Win32 mouse-down drag release leaves selected rectangle and toolbar");
        await ClassicDesktopCheck.Snap(host,"native-drag");
        if (!PostToTestWindow(hwnd,0x100,0x1b,1)) throw new IOException("Escape failed");
        var cancelled=await result;
        ClassicDesktopCheck.Check(!limit.IsCancellationRequested && cancelled==null && !host.IsVisible && action==null,
            "F01-25 Win32 Escape closes without export");
    }

    internal static async Task<PinMark[]> CheckClassicOverlay(SKBitmap frame, PixelRect box)
    {
        using var png = ChatImage.EncodePng(frame,frame.Width,frame.Height);
        using var stream = new MemoryStream(png.ToArray());
        using var pixels = new Bitmap(stream);
        RegionAction? command = null;
        var picker = new RegionPicker(pixels,_=>{}) {
            Focusable = true, toolbarOnRelease = RegionReleasePreference.ShowToolbar(),
            picked = _=>{}, regionAction = c=>command=c, recalled = box, primary = RegionAction.Copy
        };
        var window = new Window { Width = frame.Width, Height = frame.Height, Content = picker.Surface(),
            WindowDecorations = WindowDecorations.None };
        window.Show();
        try
        {
            await Task.Delay(120);
            picker.UpdateActionBar();
            ClassicDesktopCheck.Check(picker.KeepSelection(KeyModifiers.None) && picker.Child is { IsVisible:true },
                "F01-04 ordinary release keeps toolbar");
            ClassicDesktopCheck.Check(picker.ChooseAction(RegionAction.Arrow) && command == null,
                "F02-01 arrow stays on frozen screen");
            var ink = picker.ink ?? throw new IOException("Missing in-place editor");
            ink.Begin(new MarkPoint(479,154)); ink.End(new MarkPoint(260,205));
            picker.RefreshInk();
            await ClassicDesktopCheck.Snap(window,"selection");
            var marks = ink.InRegion(box);
            ClassicDesktopCheck.Check(marks.Length==1 && marks[0].Valid(box.Size), "F02-03 local layer for delivery");
            picker.HandleActionKey(new KeyEventArgs { Key=Key.S, KeyModifiers=KeyModifiers.Control });
            ClassicDesktopCheck.Check(command == RegionAction.Save, "F03-01 explicit Ctrl+S");
            return marks;
        }
        finally { picker.ReleasePreview(); window.Close(); }
    }
}

public partial class SaveWindow
{
    [System.Runtime.InteropServices.DllImport("user32",EntryPoint="PostMessageW")]
    private static extern bool QuestionMessage(nint hwnd,uint message,nint key,nint param);

    internal async Task CheckRecordQuestion(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || IsVisible || tray!=null || registered.Count!=0 ||
            Portable.Data!=Path.Combine(ClassicDesktopCheck.Root,"env","data")) throw new IOException("Isolated desktop required");
        var host=new Window {Width=446,Height=192,Title="FlyPin · 录屏",Topmost=true};
        host.Show();
        try
        {
            await Task.Delay(200);
            int i=0;
            foreach (var (title,question) in new[]{("重新录制","从头录制并放弃前面的片段？"),
                ("退出录屏","放弃本次录制及所有片段？"),("剪辑录屏","放弃此次录制？")})
            foreach (bool accept in new[]{false,true})
            {
                var answer=RecordingRetake.Confirm(host,title,question);
                await Task.Delay(320);
                var modal=app.Windows.Single(w=>w.Owner==host && w.IsVisible && w.Title==title);
                var controls=modal.GetVisualDescendants().OfType<Button>().Where(b=>b.IsEffectivelyVisible).ToArray();
                var yes=controls.Single(b=>b.Content as string=="是");
                var no=controls.Single(b=>b.Content as string=="否");
                var text=modal.GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Text==question);
                var left=no.TranslatePoint(default,modal)!.Value;
                var right=yes.TranslatePoint(default,modal)!.Value;
                bool Rounded(Size actual,int w,int h)=>Math.Abs(actual.Width-w)*modal.RenderScaling<=1 &&
                    Math.Abs(actual.Height-h)*modal.RenderScaling<=1;
                ClassicDesktopCheck.Check(yes.IsDefault && !yes.IsCancel && no.IsCancel && !no.IsDefault &&
                    Rounded(modal.ClientSize,410,149) && Rounded(no.Bounds.Size,76,33) && Rounded(yes.Bounds.Size,85,33) &&
                    left.X+76<=right.X && right.X+85<=410 && right.Y+33<=149 && text.Bounds.Height>0 &&
                    text.TextLayout.TextLines.Count==1 && !text.TextLayout.TextLines.Any(l=>l.HasCollapsed),
                    $"F09-09 {title} {modal.ClientSize} no={left} yes={right} prompt={question}");
                if (!accept) await ClassicDesktopCheck.Snap(modal,"question-"+(++i));
                var key=accept?Key.Enter:Key.Escape;
                if (OperatingSystem.IsWindows())
                {
                    var id=modal.TryGetPlatformHandle()!.Handle;
                    if (!QuestionMessage(id,256,accept?13:27,1) || !QuestionMessage(id,257,accept?13:27,unchecked((int)0xc0000001)))
                        throw new IOException("Private modal key failed");
                }
                else
                {
                    // Route through Avalonia's real focused element without sending global input.
                    var target=modal.FocusManager?.GetFocusedElement() as Control ?? throw new IOException("Missing focus");
                    if (target!=yes) throw new IOException("Default answer not focused: "+target);
                    target.RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=key });
                    if (!answer.IsCompleted) target.RaiseEvent(new KeyEventArgs { RoutedEvent=KeyUpEvent,Key=key });
                }
                ClassicDesktopCheck.Check(await answer.WaitAsync(TimeSpan.FromSeconds(3))==accept && !modal.IsVisible,
                    $"F09-09 {title} {key} result={accept}");
            }
        }
        finally { host.Close(); }
    }

    internal async Task CheckTraySets(IClassicDesktopStyleApplicationLifetime app)
    {
        void Check(bool ok, string step) => ClassicDesktopCheck.Check(ok,step);
        using var pixels=new SKBitmap(200,120,SKColorType.Bgra8888,SKAlphaType.Premul);
        pixels.Erase(SKColors.Teal);
        for(int i=0;i<3;i++) PinSelection(pixels,new PixelRect(30+i*250,80,200,120),[],null);
        await Task.Delay(190);
        NativeMenuItem[] Menu() => BuildClassicTrayMenu().Items.OfType<NativeMenuItem>().Where(x=>x.IsVisible).ToArray();
        NativeMenuItem[] List() => Menu().Single(x=>x.Header=="当前贴图（3）").Menu!.Items.OfType<NativeMenuItem>().ToArray();
        var all=Menu().Where(item=>item is not NativeMenuItemSeparator).Select(item=>item.Header??string.Empty).ToList();
        File.WriteAllLines(Path.Combine(ClassicDesktopCheck.Root,"tray.txt"),all);
        int copy = all.FindIndex(x=>x.StartsWith("截图并复制",StringComparison.Ordinal));
        Check(all.IndexOf("配置…")>=0 && all.IndexOf("检查更新…")==all.IndexOf("配置…")+1 &&
            !all.Contains("检查与修复组件…") && !all.Contains("回退到旧版…") &&
            all[^2]=="使用说明" && all[^1]=="退出 FlyPin" &&
            copy>=0 && copy<all.IndexOf("截图历史…"),"F10-06 classic tray order without extra maintenance items");
        ToggleTrayPin(pins[1],false);
        Check(List().Select(i=>i.IsChecked).SequenceEqual(new[]{true,false,true}),"F10-07 visibility checkmarks on 3 pins");
        ChangePinSet(null,"A");
        ShowPinSet(null);
        Check(pins.All(p=>!p.IsVisible) && Menu().Any(x=>x.Header=="显示全部贴图"),"F10-07 mixed visibility hides all");
        ShowPinSet(null);
        Check(pins.All(p=>p.IsVisible),"F10-07 show all");
        ToggleTrayPin(pins[0],false);
        ToggleTrayPin(pins[2],false);
        ChangePinSet(null,"B");
        ShowPinSet("A");
        Check(List().Select(i=>i.IsChecked).SequenceEqual(new[]{true,false,true}),"F10-07 switch to visible group A");
        ChangePinSet("B","second");
        ShowPinSet("second");
        var menu=Menu().Single(i=>i.Header=="贴图组").Menu!;
        Check(List().Select(i=>i.IsChecked).SequenceEqual(new[]{false,true,false}) &&
              menu.Items.OfType<NativeMenuItem>().Single(i=>i.Header=="重命名贴图组").Menu!.Items.Count==2,
              "F04-26 rename and switch to B");
        MoveToGroup(pins[0],"second");
        ChangePinSet("second",null);
        Check(pins.Count==3 && pins[0].Groups.Length==0 && pins[2].Groups.SequenceEqual(new[]{"A"}),
            "F04-26 moving replaces original group and removing a group keeps pins");
        ShowPinSet(null);
        ShowPinSet(null);
        foreach(var pin in pins.ToArray()) pin.Close();
        await Task.Delay(130);
        Check(pins.Count==0 && closedPins.Count>0,"F10-10 isolated closed pins ready");
        var bounds=new PixelRect(0,0,1280,800);
        var sample=new PixelRect(40,40,200,120);
        var space=new RegionSpace(bounds,bounds.Size,[bounds],ReviewAnchor.CurrentBackend);
        var history=Path.Combine(Portable.Data,"history");
        bool[] State() => [LegacyReview.Scan(history,CancellationToken.None).Item1.Count!=0,
            RegionHistory.Load(Portable.Data,space).Areas.Length!=0,File.Exists(LegacyReview.BaselinePath),closedPins.Count>0];
        await LegacyReview.SaveLimit(Portable.Data,12);
        await LegacyReview.SaveLimit(Portable.Data,12,true);
        for(int target=-1;target<4;target++)
        {
            var initial=State();
            if (!initial[0]) await LegacyReview.Archive(Portable.Data,pixels,null,CancellationToken.None);
            if (!initial[1]) await RegionHistory.Remember(Portable.Data,space.Entry(sample));
            if (!initial[2]) await LegacyReview.SaveBaseline(LegacyReview.Scan(history,CancellationToken.None)
                .Item1.Single().WorkbenchData().Seed,null,CancellationToken.None);
            if(!State().All(x=>x)) throw new IOException("Missing individual store before " + target);
            ClearLocalHistory();
            await Task.Delay(90);
            var window=app.Windows.Single(w=>w.Title=="清除本地记录");
            var fields=window.GetVisualDescendants().OfType<CheckBox>().ToArray();
            var button=window.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="清除所选记录");
            if (fields.Length!=4 || button.IsEnabled) throw new IOException("History choices not empty");
            fields[Math.Max(target,0)].IsChecked=true;
            if(!button.IsEnabled) throw new IOException("Cannot clear chosen group");
            if (target<0) window.Close(false);
            else button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && (CaptureDialog!=null || target>=0 && State()[target]);i++) await Task.Delay(20);
            if (target<0) await Task.Delay(140);
            Check(State().SequenceEqual(Enumerable.Range(0,4).Select(i=>i!=target)),
                target<0 ? "F10-10 cancel has no effect" : "F10-10 only selected store cleared " + target);
        }
    }

    internal async Task CheckRecordingFolders(IClassicDesktopStyleApplicationLifetime app, CancellationToken stop)
    {
        void Check(bool ok,string text) => ClassicDesktopCheck.Check(ok,text);
        string root=ClassicDesktopCheck.Root;
        if (Portable.Data!=Path.Combine(root,"env","data")) throw new IOException("requires isolated profile");
        Show();
        var destination=Directory.CreateDirectory(Path.Combine(root,"my exports")).FullName;
        Folder.Text=destination;
        var web = new List<string>();
        TestLessonPage=web.Add;
        var menu=BuildClassicTrayMenu();
        var tray=menu.Items.OfType<NativeMenuItem>().Single(i=>i.Header=="网页录课…");
        typeof(NativeMenuItem).GetMethods(System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)
            .Single(m=>m.Name.EndsWith(".RaiseClicked",StringComparison.Ordinal)).Invoke(tray,null);
        await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
        while(openingRecorder) await Task.Delay(15,stop);
        var media=BuildMediaMenu();
        var lesson=media.Items.OfType<MenuItem>().Single(i=>i.Header as string=="网页录课…");
        lesson.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        while(openingRecorder) await Task.Delay(15,stop);
        string page=Path.Combine(root,"env","tools","recorder.html");
        using var resource=typeof(SaveWindow).Assembly.GetManifestResourceStream("FlyPin.Recorder.html")!;
        using var output=new MemoryStream();
        resource.CopyTo(output);
        Check(web.SequenceEqual([page,page]) && File.ReadAllBytes(page).SequenceEqual(output.ToArray()) && pinEditor==null,
            "F09-01 both tray and workbench prepare env/tools/recorder.html before launch");
        TestLessonPage=null;
        string Setup(bool fast)
        {
            string session=RecordingRecovery.NewSession(destination,fast);
            Directory.CreateDirectory(session);
            File.WriteAllText(Path.Combine(session,"session.lock"),"");
            File.WriteAllBytes(Path.Combine(session,"clip-000000-0000000012.mkv"),[1,2,3]);
            return session;
        }
        var normal=Setup(false);
        var prior=Setup(true);
        var size=new PixelSize(320,160);
        var draft=new RecordingDraft(normal,size,12,false,false,destination);
        Check(Path.GetDirectoryName(normal)==Path.Combine(root,"env","temp") &&
            Path.GetDirectoryName(prior)==destination && Path.GetDirectoryName(draft.Suggested)==destination,
            "F09-18 private edit workspace, chosen export path unchanged");
        var sessions=RecordingRecovery.FindAvailable(destination);
        Check(sessions.Length==2 && sessions.All(s=>s.Destination==destination) &&
            sessions.Select(s=>s.Path).ToHashSet().SetEquals([normal,prior]),"F09-18 interrupted drafts from temp and older destination");
        TestRecordingRecovery=true;
        foreach(bool shortcut in new[]{true,false})
        {
            if (shortcut)
            {
                var action=new KeyEventArgs { RoutedEvent=KeyDownEvent, Key=Key.E, KeyModifiers=KeyModifiers.Shift |
                    (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) };
                RaiseEvent(action);
                Check(action.Handled,"F09-18 workbench recovery shortcut");
            }
            else media.Items.OfType<MenuItem>().Single(i=>i.Header as string=="恢复录屏…")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Window? Active()=>app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title?.StartsWith("恢复录屏")==true);
            while (Active()==null && capturing) await Task.Delay(20,stop);
            var dialog=Active() ?? throw new IOException("Recovery window not reached");
            Check(dialog.GetVisualDescendants().OfType<ComboBox>().Single().ItemCount==2 &&
                pinEditor==null,"F09-18 recovery reached from "+(shortcut?"keyboard":"menu"));
            dialog.Close();
            while(capturing) await Task.Delay(25,stop);
        }
        Check(RecordingRecovery.FindAvailable(destination).Length==2,"F09-18 recovery cancel keeps both source sessions");
        var timeline=new RecordingCueTrack(normal,size,()=>[]);
        RecordingDraft.Cleanup(normal,timeline);
        Check(!Directory.Exists(normal) && Directory.Exists(prior) && File.Exists(page),
            "F09-18 discard only removes completed temp draft");
        TestRecordingRecovery=false;
    }

    internal async Task CheckHistoryLayers()
    {
        void Check(bool ok, string step) => ClassicDesktopCheck.Check(ok,step);
        var folder=Path.Combine(Portable.Data,"history");
        await LegacyReview.SaveLimit(Portable.Data,8);
        var display=new PixelRect(0,0,304,242);
        var r=new PixelRect(20,50,140,104);
        using var frame=new SKBitmap(display.Width,display.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.White);
        frame.SetPixel(0,0,SKColors.Blue);
        PinMark[] marks=[new(PinTool.Cover,0xff000000,4,[new(13,15),new(68,78)])];
        async Task<SelectionDelivery> Select(CaptureShape? shape=null, RegionPicker.HistoryPageInfo? page=null)
        {
            SelectionDelivery? result=null;
            await UseSelection(frame,display,r,null,false,null,shape:shape,marks:marks,
                directAction:RegionAction.Edit,deliver:x=>result=x,historyPage:page);
            return result??throw new IOException("No history delivery");
        }
        LegacyReview[] Entries() => LegacyReview.Scan(folder,CancellationToken.None).Item1.ToArray();
        using var rectangle=await Select();
        var first=Entries().Single();
        var data=first.WorkbenchData();
        using var raw=SKBitmap.Decode(data.Seed.Baseline);
        Check(raw.Width==140 && raw.Height==104 && raw.GetPixel(0,0)==SKColors.White && data.Marks.Length==1 &&
            data.Marks[0].Tool==PinTool.Cover && raw.GetPixel(22,22)==SKColors.White &&
            rectangle.Image.GetPixel(22,22)==SKColors.Black, "F02-24 rectangular history retains only crop and editable cover");
        var original=File.ReadAllBytes(first.Path);
        var page=new RegionPicker.HistoryPageInfo(r,rectangle.Anchor,false,"原始备注");
        using var clean=await Select(page:page);
        Check(Entries().Length==1,"F05-02 no entry for unedited page");
        using var edited=await Select(page:page with {Edited=true});
        var second=Entries().Single(e=>e.Path!=first.Path);
        Check(Entries().Length==2 && second.Note=="原始备注" && second.WorkbenchData().Marks.Length==1 &&
            File.ReadAllBytes(first.Path).SequenceEqual(original),"F05-02 one new edited page preserves note and original bytes");
        var oval=new CaptureShape(CaptureShapeMode.Ellipse,r.Size,[]);
        using var masked=await Select(oval);
        var clipped=Entries().Single(e=>e.Path!=first.Path && e.Path!=second.Path).WorkbenchData();
        using var flat=SKBitmap.Decode(clipped.Seed.Baseline);
        Check(masked.Original==null && masked.Marks.Length==0 && clipped.Marks.Length==0 &&
            flat.GetPixel(0,0).Alpha==0 && flat.GetPixel(42,50)==SKColors.Black,
            "F02-24 ellipse stores visible pixels without hidden corners or raw layer");
        await LoadReviewInWorkbench(second,CancellationToken.None);
        Check(editorMarks.Length==1 && source!.GetPixel(22,22)==SKColors.Black && uncropped!.GetPixel(22,22)==SKColors.White,
            "F05-09 opening history restores editable image");
        SaveEditorBaseline(this,new RoutedEventArgs());
        for (int i=0;i<100 && savingBaseline;i++) await Task.Delay(25);
        if(!baselineStored) throw new IOException("No baseline "+Message.Text);
        workbenchNote!.Focus();
        await Task.Delay(90);
        workbenchNote.Text="修改后的备注";
        PreviewArea.Focus();
        await Task.Delay(60);
        await baselineWrites;
        Check(LegacyReview.Inspect(LegacyReview.BaselinePath).Note=="修改后的备注","F05-17 update saved note on blur");
        var current=ActiveBoard() ?? throw new IOException("No ink");
        CommitBoard(current.Clear());
        for (int i=0;i<100 && editingInk;i++) await Task.Delay(25);
        var reopened=LegacyReview.Inspect(LegacyReview.BaselinePath);
        Check(reopened.WorkbenchData().Marks.Length==0 && reopened.Note=="修改后的备注" && Entries().Length==3 &&
            second.WorkbenchData().Marks.Length==1 && source!.GetPixel(22,22)==SKColors.White,
            "F05-17 edits update only stored baseline, history untouched");
        CommitBoard(current.Undo());
        for (int i=0;i<100 && editingInk;i++) await Task.Delay(25);
        Check(LegacyReview.Inspect(LegacyReview.BaselinePath).WorkbenchData().Marks.Length==1,
            "F02-24 undo persists on original baseline");
    }

    internal async Task CheckMediaBranch(string suite)
    {
        Show();
        await Task.Delay(170);
        if (suite=="cards") await CheckCardsAndJoin(ClassicDesktopCheck.Root);
        else if (suite=="pin") await CheckClassicPin(ClassicDesktopCheck.Root);
        else await CheckClassicScroll(ClassicDesktopCheck.Root);
    }

    internal async Task CheckVisualDetails(IClassicDesktopStyleApplicationLifetime app)
    {
        ShowPreferences();
        await Task.Delay(220);
        var settings = app.Windows.OfType<ClassicPreferences>().Single();
        await ClassicDesktopCheck.Snap(settings,"settings");
        settings.Close(false);
        await Task.Delay(130);
        ShowReviewHistory();
        await Task.Delay(210);
        var historyWindow = app.Windows.Single(w=>w.Title=="截图历史");
        await ClassicDesktopCheck.Snap(historyWindow,"history");
        var more = historyWindow.GetVisualDescendants().OfType<Button>().Single(b=>b.Content as string=="更多 ▾");
        void Tools() => historyWindow.GetVisualDescendants().OfType<TextBox>().Single(t=>t.Name=="search").RaiseEvent(new KeyEventArgs{
            Key=Key.M, KeyModifiers=KeyModifiers.Alt, RoutedEvent=InputElement.KeyDownEvent});
        Tools();
        for (int i=0;i<24 && more.Opacity<1;++i) await Task.Delay(20);
        ClassicDesktopCheck.Check(more.Opacity==1 && more.Content as string=="收起 ▴", $"F05-07 Alt+M reveals recovery and extra actions ({more.Content} opacity {more.Opacity})");
        Tools();
        ClassicDesktopCheck.Check(more.Content as string=="更多 ▾","F05-07 close extra tools without leaving history");
        historyWindow.Close();
        await Task.Delay(100);
        using var pixels = new SKBitmap(43,21);
        pixels.Erase(SKColors.Green);
        LoadSelection(pixels,null,[],null,null);
        var questions = new QuestionWindow(this);
        questions.Show();
        await Task.Delay(140);
        var remove = questions.FindControl<Button>("RemovePasted")!;
        var row = questions.FindControl<StackPanel>("Attachments")!;
        var draft = questions.FindControl<TextBox>("Draft")!;
        draft.Text = "保留草稿";
        ClassicDesktopCheck.Check(remove.IsEnabled && row.Children.Count==1, "F08-12 initial removable attachment");
        var menu = draft.ContextMenu!.Items.OfType<MenuItem>().ToList();
        ClassicDesktopCheck.Check(menu.Any(i=>i.Header as string=="粘贴图片"), "F08-15 image paste in draft menu");
        remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ClassicDesktopCheck.Check(!remove.IsEnabled && row.Children.Count==0 && draft.Text=="保留草稿", "F08-12 remove only the attachment");
        menu.Single(i=>i.Header as string=="添加原图").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        ClassicDesktopCheck.Check(remove.IsEnabled && row.Children.Count==1 && draft.Text=="保留草稿", "F08-12 add source through context menu");
        questions.Close();
    }

    internal async Task CheckVisualGallery(IClassicDesktopStyleApplicationLifetime app)
    {
        var path = Environment.GetEnvironmentVariable("FLYPIN_CLASSIC_SAMPLE") ??
            throw new IOException("Provide the synthetic 1024x544 list comprehension sample");
        using var image = DesktopCapture.ReadImage(path);
        if (image.Width != 1024 || image.Height != 544) throw new IOException("Unexpected sample dimensions");
        async Task Capture(Window window,string name)
        {
            await Task.Delay(180);
            await ClassicDesktopCheck.Snap(window, name);
            File.AppendAllText(Path.Combine(ClassicDesktopCheck.Root,"gallery.txt"),
                $"{name} {window.Title} {window.ClientSize}{Environment.NewLine}");
            window.Close();
            await Task.Delay(140);
        }
        var task = ShowImageSave(image,null);
        await Task.Delay(140);
        if (task.IsCompleted) await task;
        var dialog = pinEditor!;
        dialog.Stem.Text = "FlyPin_notes";
        dialog.Folder.Text = OperatingSystem.IsWindows() ? @"C:\" : Path.GetPathRoot(Portable.Data);
        await dialog.pendingPreview;
        await Capture(dialog,"save");
        await task;
        if (Environment.GetEnvironmentVariable("FLYPIN_GALLERY_WINDOW")=="save") return;

        ShowPreferences();
        await Task.Delay(200);
        await Capture(app.Windows.OfType<ClassicPreferences>().Single(),"settings");

        var chat = new QuestionWindow(this);
        chat.Show();
        await Capture(chat,"questions");

        ShowReviewHistory();
        await Task.Delay(190);
        await Capture(app.Windows.Single(w=>w.Title=="截图历史"),"history");

        var delay = DelayedCapture.Choose(this,CancellationToken.None);
        await Task.Delay(170);
        await Capture(app.Windows.Single(w=>w.Title=="自定义截图"),"delay");
        await delay;
    }

    internal Task CheckScrollingDetails() => CheckScrollBehavior(ClassicDesktopCheck.Root);
    internal Task CheckHistoryManagement() => CheckClassicHistory(ClassicDesktopCheck.Root);

    internal async Task CheckArchiveAndLocations()
    {
        void Check(bool ok,string step) => ClassicDesktopCheck.Check(ok,step);
        var root = ClassicDesktopCheck.Root;
        var list = Enumerable.Range(0,11).Select(i =>
            Directory.CreateDirectory(Path.Combine(Portable.Data,"目录 "+i,"同名")).FullName).ToArray();
        history.Update(h => {
            h.Favorites = [StoredPlace(list[0]), list[1], list[0] + Path.DirectorySeparatorChar];
            h.Recent = [list[1], .. list.Skip(2)];
        });
        using var image = new SKBitmap(160,90,SKColorType.Bgra8888,SKAlphaType.Premul);
        image.Erase(SKColors.White);
        PinMark[] marks=[new(PinTool.Cover,0xff000000,4,[new(13,15),new(68,78)])];
        using var visible = RenderSelectedPixels(image,null,marks);
        async Task Drain()
        {
            for (int i=0; pendingArchives!=0 && i<160; i++) await Task.Delay(30);
            Check(pendingArchives==0, "F03-21 archive writer finished");
        }
        var output=Path.Combine(root,"成品");
        Check(NewArchiveTicket()==null && !CaptureArchiveOptions.Read().Enabled, "F03-21 disabled by default");
        var prefs = new CaptureArchiveOptions(true, ArchiveTrigger.Save,output,"图片.png",false,0);
        prefs.Store();
        var ticket=NewArchiveTicket()!;
        ticket.Save(ArchiveTrigger.Edit,visible);
        Check(!Directory.Exists(output), "F03-21 save only, no file on edit");
        var task=ShowImageSave(visible,ticket);
        await Task.Delay(260);
        if(task.IsCompleted) await task;
        var dialog=pinEditor!;
        await Drain();
        using(var saved=SKBitmap.Decode(Path.Combine(output,"图片.png")))
            Check(saved.GetPixel(20,20)==SKColors.Black && dialog.IsVisible && !IsVisible,
                "F03-21 on entering save, flattened pixels from the selection");
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var expected = (string.IsNullOrEmpty(desktop) ? list : list.Prepend(desktop)).Take(8).ToArray();
        var controls=dialog.savePlaces!.Children.OfType<Button>().ToArray();
        Check(controls.Length==9 && controls.Last().Content?.ToString()=="添加目录" &&
            controls.Take(8).Select(b=>ToolTip.GetTip(b)?.ToString()).SequenceEqual(expected),
            "F03-05 eight unique folders ordered by desktop, favorites and recent plus add");
        controls[4].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(dialog.Folder.Text==expected[4], "F03-05 same name selects exact folder");
        var target=dialog.Folder.Text!;
        await dialog.ToggleFavoriteAsync();
        Check(ResolvePlace(ImageSaveHistory.Load().Favorites.First())==target,"F03-05 persists added path");
        var sentinel=Path.Combine(target,"保留.txt");
        File.WriteAllText(sentinel,"ok");
        await dialog.ToggleFavoriteAsync();
        Check(File.ReadAllText(sentinel)=="ok" && !ImageSaveHistory.Load().Favorites.Contains(StoredPlace(target)),
            "F03-06 removing a favorite preserves actual files");
        dialog.Close(false);
        await task;
        ticket.Save(ArchiveTrigger.Save,visible);
        ticket.Save(ArchiveTrigger.Copy,visible);
        await Drain();
        Check(Directory.GetFiles(output).Length==1, "F03-21 cancel, repeat save and copy do not duplicate");
        (prefs with {Triggers=ArchiveTrigger.Edit}).Store();
        var next=NewArchiveTicket()!;
        next.Save(ArchiveTrigger.Save,visible);
        Check(!next.Wants(ArchiveTrigger.Save) && next.Wants(ArchiveTrigger.Edit),"F03-21 edit only");
        next.Save(ArchiveTrigger.Edit,visible);
        await Drain();
        Check(Directory.GetFiles(output).Length==2, "F03-21 first edit writes a second image");
        var bad=Path.Combine(root,"file");
        File.WriteAllText(bad,"retained");
        (prefs with {Folder=Path.Combine(bad,"child")}).Store();
        var retry=NewArchiveTicket()!;
        retry.Save(ArchiveTrigger.Save,visible);
        await Drain();
        Check(retry.Wants(ArchiveTrigger.Save) && File.ReadAllText(bad)=="retained" &&
            Directory.GetFiles(output).Length==2, "F03-21 failed save releases ticket and never cleans files");
        prefs.Store();
        retry.Save(ArchiveTrigger.Save,visible);
        await Drain();
        Check(Directory.GetFiles(output).Length==3 && !retry.Wants(ArchiveTrigger.Save), "F03-21 successful retry consumes one ticket");
    }

    internal async Task CheckQuickNotice()
    {
        void Check(bool ok,string step) => ClassicDesktopCheck.Check(ok,step);
        string folder = Path.Combine(ClassicDesktopCheck.Root,"快存");
        using var image = new SKBitmap(144,84,SKColorType.Bgra8888,SKAlphaType.Premul);
        image.Erase(SKColors.Green);
        var spec = new PreviewSpec(144,84,0,"",92,false,true);
        var options = new QuickOptions(folder,"截图_%uuid%.png",false,true);
        options.Store();
        Check(await QuickWrite(this,image,spec),"F03-19 quick export");
        string result=Directory.GetFiles(folder).Single();
        Check(Guid.TryParseExact(Path.GetFileNameWithoutExtension(result).Substring(3),"N",out _) &&
            quickLocation==result && !IsVisible && pinEditor==null &&
            quickNotice is { IsVisible:true, ShowActivated:false, ShowInTaskbar:false },
            "F03-20 UUID output, notification and matching path without showing main window");
        await ClassicDesktopCheck.Snap(quickNotice!, "quick");
        var popup = quickNotice!;
        await Task.Delay(2600);
        Check(!popup.IsVisible && quickNotice==null, "F03-20 automatic close");
        (options with {Notify=false}).Store();
        Check(await QuickWrite(this,image,spec) && quickLocation==null && quickNotice==null &&
            !IsVisible && Message.Text!.Contains("已保存") && Directory.GetFiles(folder).Length==2,
            "F03-20 suppressed notification retains status only");
    }

    internal async Task CheckSaveLayout(IClassicDesktopStyleApplicationLifetime app)
    {
        void Check(bool ok, string step) => ClassicDesktopCheck.Check(ok,step);
        var folder = Path.Combine(ClassicDesktopCheck.Root, "测试 图片");
        using var image = new SKBitmap(460,236, SKColorType.Bgra8888, SKAlphaType.Premul);
        image.Erase(new SKColor(112,154,165));
        var task=ShowImageSave(image,null);
        await Task.Delay(250);
        if (task.IsCompleted) await task;
        var dialog=pinEditor ?? throw new IOException("Save not opened");
        dialog.Folder.Text=folder;
        dialog.Stem.Text="capture";
        dialog.Format.SelectedIndex=1;
        dialog.JpegQuality.Value=99;
        await dialog.pendingPreview;
        await Task.Delay(120);
        var step = ((Grid)dialog.JpegQuality.Parent!).GetVisualDescendants()
            .OfType<RepeatButton>().First(b=>
                Avalonia.Automation.AutomationProperties.GetName(b)=="增加");
        step.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await dialog.pendingPreview;
        dialog.UpdateLayout();
        var input = dialog.JpegQuality.GetVisualDescendants().OfType<TextBox>().First();
        File.WriteAllText(Path.Combine(ClassicDesktopCheck.Root,"geometry.txt"),
           $"quality {input.Bounds} value {input.Text} left {dialog.PreviewArea.Bounds} panel {dialog.Save.Bounds} cancel {dialog.CancelExport.Bounds}");
        await ClassicDesktopCheck.Snap(dialog,"save-controls");
        Check(dialog.JpegQuality.Value==100 && input.Bounds.Width>=40 && input.Text=="100",
            "F03-15 stacked step buttons, quality 100 fits");
        Check(dialog.PixelsWide.Bounds.Height<=26 && dialog.PixelsHigh.Bounds.Height<=26 &&
            dialog.Save.Bounds.Bottom<dialog.CancelExport.Bounds.Top && dialog.Save.Bounds.Width>=335,
            "F03-02 compact size fields, save and cancel alignment");
        async Task Choose(string label)
        {
            var write=dialog.SaveImageAsync();
            Window? prompt=null;
            for(int i=0; i<80 && prompt==null && !write.IsCompleted;i++)
            {
                await Task.Delay(20);
                prompt=app.Windows.FirstOrDefault(w=>w.Title=="创建保存目录");
            }
            if (prompt==null) throw new IOException("Directory prompt missing: "+dialog.Message.Text);
            prompt.GetVisualDescendants().OfType<Button>().First(b=>(string?)b.Content==label)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await write;
        }
        await Choose("取消");
        Check(!Directory.Exists(folder) && dialog.IsVisible && (string?)dialog.Save.Content=="保存图片",
            "F03 directory cancel preserves form and leaves disk unchanged");
        await Choose("创建目录");
        await task;
        using var saved = SKBitmap.Decode(Path.Combine(folder,"capture.jpg"));
        Check(saved is { Width:460, Height:236 } && !IsVisible, "F03 create directory and save JPEG with non-ASCII path");
    }

    internal async Task CheckAccessAndMedia(IClassicDesktopStyleApplicationLifetime app)
    {
        void Check(bool ok, string step) => ClassicDesktopCheck.Check(ok,step);
        var original = new PixelRect(-1536,0,1536,864);
        var screen = new PixelRect(0,0,1920,1080);
        var retina = new ReviewAnchor(screen, new PixelSize(3840,2160), new PixelRect(120,320,740,600),
            ReviewAnchor.CurrentBackend);
        if (!DesktopCapture.UsesPortal)
        {
            Check(ResolveRecordingAnchor(retina,[screen])==retina, "F09-04 preserve recording pixel scale");
            bool Reject(ReviewAnchor a)
            {
                try { ResolveRecordingAnchor(a,[original,screen]); return false; }
                catch (IOException) { return true; }
            }
            Check(Reject(retina with { Display=new PixelRect(2,2,1360,700) }) &&
                Reject(retina with { Backend="window" }) && Reject(retina with { Shape="oval" }),
                "F09-04 reject moved, window-grant and irregular regions");
            if(!OperatingSystem.IsMacOS())
            {
                var virtualDesktop = DesktopCapture.Combined([original,screen]);
                var combined = new ReviewAnchor(virtualDesktop,virtualDesktop.Size,new PixelRect(100,200,500,274),
                    ReviewAnchor.CurrentBackend);
                var resolved=ResolveRecordingAnchor(combined,[original,screen]);
                Check(resolved.Display==original && resolved.Selection==combined.Selection &&
                    Reject(combined with {Selection=new PixelRect(1300,60,520,406)}),
                    "F09-04 project left monitor and reject crossed region");
            }
        }
        else
        {
            bool rejected=false;
            try { ResolveRecordingAnchor(retina,[screen]); } catch(IOException) { rejected=true; }
            Check(rejected,"F09-04 Wayland requires new authorization");
        }
        var task=ShowDesktopNotice("FlyPin 已在运行，可单击托盘图标截图。","FlyPin");
        await Task.Delay(200);
        var notice=app.Windows.Single(w=>w.Title=="FlyPin");
        Check(!IsVisible && notice.IsVisible && CaptureDialog!=null, "F10-02 duplicate notice without workbench");
        notice.Close();
        await task;
        Check(CaptureDialog==null && !IsVisible,"F10-02 return to tray after notice");
    }
    internal async Task CheckWorkbench()
    {
        void Check(bool ok, string step) => ClassicDesktopCheck.Check(ok,step);
        async Task Settle()
        {
            for (int i=0; editingInk && i<120; i++) await Task.Delay(20);
            if (editingInk) throw new TimeoutException("Workbench stroke");
            await pendingPreview;
        }
        async Task StrokeKey(Key key, KeyModifiers mods = KeyModifiers.Control)
        {
            var e = new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = mods };
            BoardKey(this,e);
            if (!e.Handled) throw new InvalidOperationException("Shortcut " + key);
            await Settle();
        }
        var blank = new SKBitmap(620,264,SKColorType.Bgra8888,SKAlphaType.Premul);
        blank.Erase(SKColors.White);
        SetSource(blank);
        Show();
        await Task.Delay(160);
        await Settle();
        Check(boardButtons.Count==17 && boardButtons.Values.All(b=>b.Bounds.Width>0), "F02-21 all drawing tools in workbench");
        var center = ToSource(new Point(PreviewArea.Bounds.Width/2,PreviewArea.Bounds.Height/2),false);
        Check(center!=null && Math.Abs(center.Value.X-310)<1 && Math.Abs(center.Value.Y-132)<1, "F02-21 centered preview coordinates");
        boardButtons[PinTool.Arrow].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var model = ActiveBoard() ?? throw new IOException("Tool did not activate");
        Check(model.Tool==PinTool.Arrow && model.Begin(new MarkPoint(520,88)), "F02-22 draw directly on canvas");
        CommitBoard(model.End(new MarkPoint(140,88)));
        await Settle();
        Check(editorMarks.Length==1 && uncropped!=null && source!.GetPixel(270,88)!=SKColors.White &&
            uncropped.GetPixel(270,88)==SKColors.White, "F02-24 separate layer base");
        await StrokeKey(Key.Z);
        Check(editorMarks.Length==0 && source!.GetPixel(270,88)==SKColors.White, "F02-20 workbench undo");
        await StrokeKey(Key.Y);
        Check(editorMarks.Length==1 && source!.GetPixel(270,88)!=SKColors.White, "F02-20 workbench redo");
        SelectBoardTool(PinTool.Text);
        OpenBoardText(new MarkPoint(100,142),new Point(128,138));
        boardText!.Text="test block";
        CloseBoardText(true);
        await Settle();
        Check(editorMarks.Length==2 && editorMarks[1].Label?.Text=="test block","F02-22 inline text");
        await ClassicDesktopCheck.Snap(this,"workbench-ink");
        await StrokeKey(Key.Z,KeyModifiers.Control|KeyModifiers.Shift);
        Check(editorMarks.Length==0,"F02-20 clear");
        await StrokeKey(Key.Z);
        Check(editorMarks.Length==2,"F02-20 undo clear");
        var oldPixels = source!.GetPixel(270,88);
        var task = ShowImageSave(source,null);
        await Task.Delay(190);
        var dialog = pinEditor ?? throw new IOException("Save missing");
        dialog.Rotate(null,new RoutedEventArgs());
        dialog.ResetSize(null,new RoutedEventArgs());
        await dialog.pendingPreview;
        Check(dialog.source!.GetPixel(270,88)==oldPixels && dialog.uncropped==null && dialog.editorMarks.Length==0,
            "F03 reset preserves flattened annotations");
        await ClassicDesktopCheck.Snap(dialog,"save-reset");
        dialog.Close();
        await task;
        Check(editorMarks.Length==2 && source!.GetPixel(270,88)==oldPixels,"F02-22 return with editable layers");
    }
    internal async Task CheckDesktopRead()
    {
        // Diagnostic only. Never serialize or retain a screen image.
        var (screens,index) = DesktopCapture.Displays(Screens);
        using var image = await DesktopCapture.Grab(screens[index],false,CancellationToken.None);
        ClassicDesktopCheck.Check(image!=null && image.Width>0,"screen read");
    }
    internal async Task CheckClassic(IClassicDesktopStyleApplicationLifetime app)
    {
        var root = ClassicDesktopCheck.Root;
        void Check(bool ok,string step) => ClassicDesktopCheck.Check(ok,step);
        Check(!IsVisible && workbench, "F10-01 startup shell hidden");
        Check(ShortcutProfile.Read(Portable.Data).SequenceEqual(ShortcutProfile.Defaults), "F10-18 fresh hotkey defaults");
        var menu = BuildClassicTrayMenu();
        Check(menu.Items.OfType<NativeMenuItem>().Any(i => i.Header == "打开工作台"),"F10-06 workbench in tray");
        using var frame = new SKBitmap(1024,544, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var surface = new SKCanvas(frame))
        using (var ink = new SKPaint { Color = new SKColor(37,82,93),IsAntialias = true })
        using (var font = new SKFont(SKTypeface.Default,28))
        {
            surface.Clear(SKColors.White);
            surface.DrawText("FlyPin    /    1.0.1",95,146,SKTextAlign.Left,font,ink);
            surface.DrawText("squares = [x ** 2 for x in range(10)]",95,239,SKTextAlign.Left,font,ink);
        }
        var box = new PixelRect(61,100,873,295);
        var marks = await RegionPicker.CheckClassicOverlay(frame,box);
        SetSource(new SKBitmap(77,33));
        var previous = source;
        workbenchNote!.Text = "draft";
        async Task<SelectionDelivery> Prepare(RegionAction kind)
        {
            SelectionDelivery? delivery = null;
            await UseSelection(frame,new PixelRect(-40,0,1024,544),box,null,false,null,
                directAction:kind, marks:marks, deliver:value=>delivery=value);
            return delivery ?? throw new IOException("Missing selection delivery");
        }
        using (var save = await Prepare(RegionAction.Save))
        {
            Check(save.Marks.Length==1 && save.Original!=null && (save.Bounds.X==21 || DesktopCapture.UsesPortal),
                "F04-01 original and editable layer retained");
            var task = DeliverSelection(save);
            await Task.Delay(300);
            var dialog = pinEditor ?? throw new IOException("No dialog");
            Check(dialog.IsVisible && !IsVisible && dialog.Title=="保存图片", "F03-01 save opens standalone window");
            dialog.Folder.Text = root;
            dialog.Stem.Text = "selection-output";
            await dialog.pendingPreview;
            await ClassicDesktopCheck.Snap(dialog,"save");
            await dialog.SaveImageAsync();
            await task;
            using var actual = SKBitmap.Decode(Path.Combine(root,"selection-output.png"));
            Check(actual != null && actual.Width==box.Width && actual.Height==box.Height &&
                actual.GetPixel(410,56)==save.Image.GetPixel(410,56) &&
                actual.GetPixel(410,56)!=save.Original!.GetPixel(410,56), "F03 PNG includes arrow on untouched base");
            Check(!IsVisible && source==previous && workbenchNote.Text=="draft", "F03 return preserves hidden draft");
        }
        using (var pin = await Prepare(RegionAction.Pin))
        {
            await DeliverSelection(pin);
            Check(pins.Count == 1 && pins[0].IsVisible && !IsVisible && source==previous, "F04-01 pin without a save window");
            var layers = pins[0].ExportSnapshot(PinOutput.Layers);
            Check(layers.Layers != null, "F04-22 pin layers re-export");
            pins[0].ExitSession(false);
        }
        ShowPreferences();
        await Task.Delay(260);
        var settings = app.Windows.OfType<ClassicPreferences>().Single();
        Check(settings.Navigation.Children.Count==12 && !IsVisible, "F10-11 settings with twelve categories");
        await ClassicDesktopCheck.Snap(settings,"settings");
        settings.DismissButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(120);
        Check(!settings.IsVisible && !IsVisible, "F10-12 settings cancel returns to tray");
        using var edit = await Prepare(RegionAction.Edit);
        await DeliverSelection(edit);
        Check(IsVisible && editorMarks.Length==1 && uncropped!= null,"F02-22 explicit workbench open");
        await ClassicDesktopCheck.Snap(this,"workbench");
        ExportWorkbench();
        await Task.Delay(200);
        var cancel = pinEditor ?? throw new IOException("Workbench export did not open");
        Check(cancel.CurrentFolder == root, "F03 last save folder recalled");
        cancel.CancelExport.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(110);
        Check(IsVisible && pinEditor == null && editorMarks.Length==1, "F03 export cancel returns to workbench");
    }
}
