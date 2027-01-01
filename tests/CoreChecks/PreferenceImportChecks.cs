using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using FlyPin.Core;

internal static class PreferenceImportChecks
{
    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("FlyPin-旧设置-");
        try
        {
            string data = root.FullName, settings = Path.Combine(data, "settings.xml"), places = Path.Combine(data, "image-save.xml");
            if (ProfilePreferences.Prepare(data).Count != 0) throw new IOException("Missing preferences generated defaults");
            const string old = """
                <Preferences>
                 <Theme>Dark</Theme><HistoryLimit>0</HistoryLimit><RegionHistoryLimit>54</RegionHistoryLimit>
                 <CaptureKey>Ctrl+F4</CaptureKey><CopyKey/><Hotkeys>true</Hotkeys><PauseFullscreen>false</PauseFullscreen>
                 <CaptureSetup><Placement>2</Placement><X>-30</X><DelaySeconds>2.5</DelaySeconds><Extra>excluded</Extra></CaptureSetup>
                 <QuickFolder>env\data\图片</QuickFolder><QuickName>%width%.png</QuickName><QuickNotify>false</QuickNotify>
                 <CheckUpdatesOnStartup>true</CheckUpdatesOnStartup><VisionEndpoint>excluded</VisionEndpoint>
                 <ProtectedVisionKey>excluded</ProtectedVisionKey><Startup>excluded</Startup>
                </Preferences>
                """;
            const string history = """
                <ImageSaveHistory><LastFolder>D:\图片</LastFolder><LastFormat>.jpg</LastFormat>
                <Recent><string>D:\图片</string></Recent><Favorites><string extra="excluded">E:\收藏</string>
                <Other>excluded</Other></Favorites></ImageSaveHistory>
                """;
            File.WriteAllText(settings, old);
            File.WriteAllText(places, history);
            var files = ProfilePreferences.Prepare(data);
            string Value(string name) => Encoding.UTF8.GetString(files[name]);
            if (files.Count != 9 || files.Keys.Any(k => Value(k).Contains("excluded")) ||
                Value("theme.txt") != "Dark" || Value("history-limit.txt") != "0" || Value("region-limit.txt") != "54" ||
                Value("global-f1") != "1" || Value("pause-fullscreen") != "0" ||
                JsonSerializer.Deserialize<string[]>(files["shortcuts.json"]) is not ["Ctrl+F4", "Ctrl+2", "Alt+1", "Ctrl+3", "Alt+2", ""])
                throw new IOException("Preference selection changed");
            using var plan = JsonDocument.Parse(files["capture-setup.json"]);
            using var quick = JsonDocument.Parse(files["quick-save.json"]);
            var folders = XElement.Parse(Value("image-save.xml"));
            if (plan.RootElement.GetProperty("X").GetInt32() != -30 || plan.RootElement.GetProperty("Seconds").GetDecimal() != 2.5m ||
                quick.RootElement.GetProperty("Folder").GetString() != @"env\data\图片" || quick.RootElement.GetProperty("Notify").GetBoolean() ||
                folders.Element("Favorites")?.Element("string")?.Value != @"E:\收藏" || folders.Element("LastFormat")?.Value != ".jpg" ||
                File.ReadAllText(settings) != old || File.ReadAllText(places) != history || root.EnumerateFiles().Count() != 2)
                throw new IOException("Legacy settings conversion or source preservation failed");
            decimal ImportedDelay(string value)
            {
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(
                    $"<Preferences><Delay>7</Delay><CaptureSetup><DelaySeconds>{value}</DelaySeconds></CaptureSetup></Preferences>"));
                using var capture = JsonDocument.Parse(ProfilePreferences.PrepareSettings(input)["capture-setup.json"]);
                return capture.RootElement.GetProperty("Seconds").GetDecimal();
            }
            var comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            if (ImportedDelay("") != 7 || ImportedDelay("0") != 0 || ImportedDelay("0.1") != 0.1m ||
                ImportedDelay("60.0") != 60 || ImportedDelay("42") != 42 ||
                CaptureDelay.Parse("2,5", comma) != 2.5m || CaptureDelay.Parse("2.5", comma) != 2.5m)
                throw new IOException("Capture delay precision, locale or fallback changed");
            foreach (string invalid in new[] { "-0.1", "60.1", "1.05", "5,000", "1e1" })
                try { ImportedDelay(invalid); throw new IOException("Invalid delay accepted: " + invalid); }
                catch (InvalidDataException) { }
            File.WriteAllText(settings, "<Preferences><Theme>Dark</Theme><Theme>Light</Theme></Preferences>");
            try { ProfilePreferences.Prepare(data); throw new IOException("Duplicate setting accepted"); }
            catch (InvalidDataException) { }
        }
        finally { root.Delete(recursive: true); }
    }
}
