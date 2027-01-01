using System.Text.Json;
using FlyPin.Core;

internal static class PinPreferenceImportChecks
{
    internal static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("FlyPin-PinPreferences-");
        try
        {
            var source = temp.CreateSubdirectory("legacy").FullName;
            var data = temp.CreateSubdirectory("current").FullName;
            var saved = Path.Combine(data, ProfilePreferences.PinSessionFile);
            File.WriteAllText(Path.Combine(source, "settings.xml"),
                "<Preferences><RestoreSession>0</RestoreSession><ConfirmPinClose>true</ConfirmPinClose></Preferences>");
            byte[] Prepare() => ProfilePreferences.Prepare(source, data)[ProfilePreferences.PinSessionFile];
            using (var choice = JsonDocument.Parse(Prepare()))
                if (choice.RootElement.GetProperty("RestoreSession").GetBoolean() ||
                    !choice.RootElement.GetProperty("ConfirmPinClose").GetBoolean())
                    throw new IOException("Legacy pin preferences lost");

            File.WriteAllText(Path.Combine(data, "settings.xml"),
                "<Preferences><RestoreSession>true</RestoreSession></Preferences>");
            var transfer = new ProfileTransfer(data);
            using var draft = transfer.Begin();
            var selected = Prepare();
            using (var choice = JsonDocument.Parse(selected))
                if (!choice.RootElement.GetProperty("RestoreSession").GetBoolean() ||
                    !choice.RootElement.GetProperty("ConfirmPinClose").GetBoolean())
                    throw new IOException("Existing XML choice was overwritten");
            File.WriteAllBytes(Path.Combine(draft.Staging, ProfilePreferences.PinSessionFile), selected);
            draft.Inspect(default);
            draft.Queue();
            const string local = """{"RestoreSession":false,"ConfirmPinClose":false}""";
            File.WriteAllText(saved, local);
            try { transfer.Activate(); throw new InvalidOperationException("New local settings were replaced"); }
            catch (IOException) { }
            if (File.ReadAllText(saved) != local || ProfilePreferences.Prepare(source, data).ContainsKey(ProfilePreferences.PinSessionFile))
                throw new IOException("Explicit pin preferences were not protected");
        }
        finally { temp.Delete(true); }
    }
}
