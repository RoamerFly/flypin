#if CLASSIC_NATIVE
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Avalonia.Controls.ApplicationLifetimes;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal Task CheckPreferenceTransfer(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data != Path.Combine(Root,"env","data") || app.MainWindow != this ||
            IsVisible || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Require empty isolated profile");
        return new PreferenceEditor(this,new ClassicPreferences()).TransferContract();
    }

    private sealed partial class PreferenceEditor
    {
        // Same names, scalar formats and nested setup as 5aa87bb Preferences.ForExport().
        // Use non-default values to ensure a missing mapping cannot pass by coincidence.
        private const string SamplePreferences = """
            <Preferences>
              <Theme>Dark</Theme><CloseToTray>false</CloseToTray><Animations>false</Animations>
              <EditorSky>false</EditorSky><Hotkeys>false</Hotkeys><PauseFullscreen>true</PauseFullscreen>
              <ConfirmPinClose>true</ConfirmPinClose><DoubleClickPin>false</DoubleClickPin>
              <RestoreSession>false</RestoreSession><PinOpacity>53</PinOpacity>
              <ArrowWidth>15</ArrowWidth><BoxWidth>6</BoxWidth><InkArgb>-1644826</InkArgb>
              <TextPixels>18.75</TextPixels><PenWidth>45</PenWidth><MosaicSize>22</MosaicSize>
              <FeedbackFormat>2</FeedbackFormat><CaptureTextButtons>true</CaptureTextButtons>
              <CaptureCursor>true</CaptureCursor><CaptureDetectElements>false</CaptureDetectElements>
              <NestedCaptureCursor>false</NestedCaptureCursor><OcrDirectCopy>true</OcrDirectCopy>
              <CaptureDoubleClick>Pin</CaptureDoubleClick><CaptureMiddleClick>QuickSave</CaptureMiddleClick>
              <CheckUpdatesOnStartup>false</CheckUpdatesOnStartup><HideFromCapture>false</HideFromCapture>
              <GuideMode>2</GuideMode><MagnifierZoom>29</MagnifierZoom><GuideCursor>false</GuideCursor>
              <GuideCenter>false</GuideCenter><GuideEdges>false</GuideEdges><GuideMagnifier>false</GuideMagnifier>
              <GuideThirds>true</GuideThirds><CaptureToolbarLayout>actionAsk,ink-arrow:menu,ink-box:hide</CaptureToolbarLayout>
              <QuickFolder>quick</QuickFolder><QuickName>相册.png</QuickName><QuickOverwrite>true</QuickOverwrite>
              <QuickNotify>false</QuickNotify><AutoSave>true</AutoSave><AutoOverwrite>true</AutoOverwrite>
              <AutoClean>false</AutoClean><AutoCleanDays>41</AutoCleanDays><AutoEvents>Copy Ocr Long</AutoEvents>
              <AutoFolder>archive</AutoFolder><AutoName>备份.png</AutoName>
              <HistoryLimit>53</HistoryLimit><RegionHistoryLimit>24</RegionHistoryLimit>
              <LongHorizontal>true</LongHorizontal><LongTrimReverse>true</LongTrimReverse>
              <LongIncludeCursor>false</LongIncludeCursor><LongShortcuts>false</LongShortcuts>
              <YoudaoLanguage>fr</YoudaoLanguage><CustomTranslation>true</CustomTranslation>
              <SaveFolder>图片 &amp; 图表</SaveFolder><CaptureKey>F6</CaptureKey><PinKey>Ctrl+7</PinKey>
              <DelayKey>Alt+8</DelayKey><RestoreKey>Ctrl+9</RestoreKey><ClosePinsKey/><CopyKey>Ctrl+F8</CopyKey>
              <CaptureSetup><Placement>2</Placement><X>-155</X><Y>27</Y><Width>854</Width>
                <Height>526</Height><LockRatio>true</LockRatio><DelaySeconds>2.5</DelaySeconds></CaptureSetup>
              <ProtectedVisionKey>fixture-1</ProtectedVisionKey><ProtectedTranslationKey>fixture-2</ProtectedTranslationKey>
              <ProtectedYoudaoKey>fixture-3</ProtectedYoudaoKey><YoudaoAppId>fixture-4</YoudaoAppId>
              <VisionEndpoint>https://fixture-5.invalid</VisionEndpoint><VisionModel>fixture-6</VisionModel>
              <TranslationAddress>https://fixture-7.invalid</TranslationAddress><TranslationModel>fixture-8</TranslationModel>
              <ChatInstructions>fixture-9</ChatInstructions><SkippedUpdateVersion>fixture-10</SkippedUpdateVersion>
            </Preferences>
            """;

        internal async Task TransferContract()
        {
            async Task Import(string content)
            {
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(content));
                draft = await ReadImportedDraft(input,draft);
            }
            switch (Environment.GetEnvironmentVariable("FLYPIN_PREFERENCE_TRANSFER"))
            {
                case "privacy":
                    bool? ExportPrivacy() => (bool?)XElement.Load(new MemoryStream(ExportDraft())).Element("HideFromCapture");
                    void ReloadPrivacy() { original = ReadPreferences(); draft = original.Copy(); }
                    ReloadPrivacy();
                    Check(!DesktopWindowPrivacy.Supported && !draft.Privacy && ExportPrivacy()==false,
                        "F10-22 empty profile exports disabled");
                    const string enable = "<Preferences><HideFromCapture>true</HideFromCapture></Preferences>";
                    await Import(enable);
                    Check(ExportPrivacy()==true && !draft.Privacy && !DesktopWindowPrivacy.Preference.Read(Data),
                        "F10-22 true in draft only, unavailable switch remains off");
                    ReloadPrivacy();
                    Check(ExportPrivacy()==false,"F10-22 cancel discards import");
                    await Import(enable);
                    await CommitPreferences(_=>throw new InvalidOperationException());
                    ReloadPrivacy();
                    await Import("<Preferences><Theme>Dark</Theme></Preferences>");
                    Check(!draft.Privacy && ExportPrivacy()==true && DesktopWindowPrivacy.Preference.Read(Data),
                        "F10-22 true survives apply, reopen and omitted field");
                    ReloadPrivacy();
                    await Import(enable.Replace("true","false"));
                    await CommitPreferences(_=>throw new InvalidOperationException());
                    ReloadPrivacy();
                    Check(!draft.Privacy && ExportPrivacy()==false && !DesktopWindowPrivacy.Preference.Read(Data),
                        "F10-22 explicit false survives apply and reopen");
                    break;
                case "fields":
                    draft.Instructions = "sentinel-only";
                    await Import(SamplePreferences);
                    var bytes = ExportDraft();
                    var xml = XElement.Load(new MemoryStream(bytes));
                    var old = XElement.Parse(SamplePreferences);
                    int verified = 0;
                    foreach (var field in old.Elements())
                    {
                        var current = xml.Element(field.Name);
                        if (field.Value.Contains("fixture-"))
                        {
                            Check(current == null, "F10-14 excluded " + field.Name);
                            continue;
                        }
                        if (field.Name == "CaptureToolbarLayout")
                            Check(current?.Value.StartsWith(field.Value+",", StringComparison.Ordinal)==true,
                                "F10-14 legacy layout keeps custom order, menu and hidden; appends missing actions");
                        else if (!XNode.DeepEquals(current,field) && !(current != null && !field.HasElements && current.Value==field.Value))
                            throw new InvalidDataException("Changed " + field.Name);
                        verified++;
                    }
                    Check(!xml.Value.Contains("fixture-") && !xml.Value.Contains("sentinel-only") &&
                        draft.Instructions == "sentinel-only" && draft.VisionAddress == "" && draft.Model == "" &&
                        draft.Translation.AppId == "" && draft.Translation.Token == "" && draft.Translation.YoudaoKey == "" &&
                        draft.Translation.Address == "" && draft.Translation.Model == "" && draft.VisionKey == "",
                        "F10-14 no imported or exported authorization, service redirect, update skip or prompt");
                    Check(!Directory.EnumerateFileSystemEntries(Data).Any(), $"F10-14 {verified} legacy fields in draft and XML, no writes");
                    File.WriteAllBytes(Path.Combine(Root,"returned.xml"),bytes);
                    File.WriteAllText(Path.Combine(Root,"source.xml"),SamplePreferences);
                    break;

                case "malformed":
                    draft.Keys[0] = "F10";
                    draft.SaveFolder = "unchanged";
                    string saved = Path.Combine(Data,"theme.txt");
                    File.WriteAllText(saved,"Light");
                    var before = ExportDraft();
                    string[] broken = [
                        "<Preferences><Theme>Dark", "<other><Theme>Light</Theme></other>",
                        "<!DOCTYPE Preferences><Preferences><Theme>Dark</Theme></Preferences>",
                        "<Preferences><Theme>Dark</Theme><Theme>System</Theme></Preferences>",
                        "<Preferences><InkArgb>-1</InkArgb><PenWidth>129</PenWidth></Preferences>",
                        "<Preferences><AutoClean>false</AutoClean><AutoCleanDays>366</AutoCleanDays></Preferences>",
                        "<Preferences><PinOpacity>18</PinOpacity></Preferences>",
                        "<Preferences><CaptureSetup><Width>0</Width></CaptureSetup></Preferences>",
                        "<Preferences><Theme>Dark</Theme><SaveFolder>other</SaveFolder><CaptureKey>F6</CaptureKey><PinKey>F6</PinKey></Preferences>"
                    ];
                    foreach (var s in broken)
                    {
                        bool rejected=false;
                        try { await Import(s); }
                        catch (Exception e) when (e is XmlException or IOException or InvalidDataException or FormatException
                            or ArgumentException or InvalidOperationException) { rejected=true; }
                        if (!rejected || !before.SequenceEqual(ExportDraft()) || File.ReadAllText(saved)!="Light" ||
                            Directory.EnumerateFileSystemEntries(Data).Count()!=1)
                            throw new InvalidOperationException("Bad XML changed profile, case " + Array.IndexOf(broken,s));
                    }
                    Check(true,$"F10-14 {broken.Length} invalid files rejected with original disk and draft unchanged");
                    break;

                case "f8":
                    await Import(SamplePreferences.Replace("Ctrl+F8","F8"));
                    Check(draft.Keys.SequenceEqual(new[]{"F6","Ctrl+7","Alt+8","Ctrl+9","","F8"}) &&
                        XElement.Load(new MemoryStream(ExportDraft())).Element("CopyKey")?.Value=="F8" &&
                        !Directory.EnumerateFileSystemEntries(Data).Any(),
                        "F10-14 1.0.1 standalone F8 survives the XML draft and export with original five siblings");
                    break;

                case "days":
                    await Import("<Preferences><Delay>9</Delay><AutoCleanDays>41</AutoCleanDays><AutoClean>false</AutoClean></Preferences>");
                    draft.Archive.Store();
                    draft.Archive = CaptureArchiveOptions.Read();
                    Check(draft.Plan.Seconds==9 && draft.Archive.KeepDays==0 && draft.Archive.ConfiguredDays==41,
                        "F10-14 Delay fallback and inactive interval after reload, cleanup stays disabled");
                    await Import("<Preferences><AutoClean>true</AutoClean></Preferences>");
                    Check(draft.Archive.KeepDays==41 && draft.Archive.WithDays(23).WithDays(0).ConfiguredDays==23,
                        "F10-14 re-enable uses stored interval, disabling keeps last edit");
                    break;
                default: throw new ArgumentException("Missing transfer subset");
            }
        }
    }
}
#endif
