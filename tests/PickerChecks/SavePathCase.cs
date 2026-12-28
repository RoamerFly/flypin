using System.Xml.Linq;
using FlyPin.Core;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckSavePaths()
    {
        string active = Portable.Data;
        if (active != Path.Combine(Path.GetFullPath(Root),"env","data") || IsVisible || canReactivate)
            throw new IOException("Detached save-path profile required");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        string Make(params string[] parts) => Directory.CreateDirectory(Path.Combine(Root,Path.Combine(parts))).FullName;
        string desktop = Make("Desktop"), pictures = Make("Pictures"), home = Make("Home");
        string historyPath = Make("last"), export = Make("default");
        string file = Path.Combine(active,"image-save.xml");
        string settings = Path.Combine(active,"settings.xml");
        string Initial() => InitialSaveFolder(ImageSaveHistory.Load(),desktop,pictures,home);
        async Task Expect(string folder, string label)
        {
            Folder.Text = Initial();
            Check(CurrentFolder==folder && await FolderPickerStart(deadline.Token)==folder,
                "F03-04 "+label+" / matching picker start");
        }

        try
        {
            if (File.Exists(file) || File.Exists(settings)) throw new IOException("Expected new profile");
            // These cases use a separate profile so they can run independently
            // of migration and missing-directory probes on a fresh desktop.
            string changed=Make("changed");
            try
            {
                Portable.Data=changed;
                new XElement("Preferences",new XElement("SaveFolder",export)).Save(Path.Combine(changed,"settings.xml"));
                var imported = XElement.Parse(System.Text.Encoding.UTF8.GetString(
                    ProfilePreferences.Prepare(changed)["image-save.xml"]));
                Check(imported.Element("DefaultFolder")?.Value==export && imported.Element("LastFolder")?.Value=="",
                    "F03-04 legacy preference alone is not a successful save");
                var both = new ImageSaveHistory();
                both.Remember(historyPath,".jpg");
                both.SetDefaultFolder(pictures);
                var reopened=ImageSaveHistory.Load();
                Check(reopened.LastFolder==historyPath && reopened.ConfiguredFolder()==pictures &&
                    reopened.LastFormat==".jpg" && Initial()==historyPath,
                    "F03-04 editing the default does not supersede an existing last save");
                both.SetDefaultFolder("");
                Check(ImageSaveHistory.Load().ConfiguredFolder()=="" && Initial()==historyPath,
                    "F03-04 clearing the default preserves history and overrides legacy preference");
            }
            finally { Portable.Data=active; }
            if (Environment.GetEnvironmentVariable("FLYPIN_PATH_EDIT_ONLY")=="1") return;
            await Expect(desktop,"empty profile chooses desktop");
            var first = new ImageSaveHistory();
            var revert = first.SetDefaultFolder(export);
            await Expect(export,"first settings change creates history");
            revert();
            Check(!File.Exists(file) && !first.DefaultFolderSpecified && first.LastFolder=="" && Initial()==desktop,
                "F03-04 first change undo restores absence");

            new XElement("Preferences",new XElement("SaveFolder",export)).Save(settings);
            await Expect(export,"1.0.1 settings.xml SaveFolder without history");
            var prefs = ImageSaveHistory.Load();
            prefs.Remember(historyPath,".jpg");
            await Expect(historyPath,"available previous save precedes configured folder");
            var migrated = XElement.Parse(System.Text.Encoding.UTF8.GetString(
                ProfilePreferences.Prepare(active)["image-save.xml"]));
            Check(migrated.Element("DefaultFolder")?.Value==export &&
                migrated.Element("LastFolder")?.Value==historyPath && !prefs.DefaultFolderSpecified,
                "F03-04 import keeps legacy export default and separate last path");
            Directory.Delete(historyPath);
            await Expect(export,"removed last path falls back to legacy default");
            Folder.Text = historyPath;
            Check(await FolderPickerStart(deadline.Token)==null && !Directory.Exists(historyPath),
                "F03-04 stale absolute path omitted from picker, no recreation");
            Directory.Delete(export);
            await Expect(desktop,"both old folders removed");

            string newer = Make("new default");
            prefs.SetDefaultFolder(newer);
            string later = Make("later");
            prefs.Remember(later,".bmp");
            await Expect(later,"later successful save wins");
            Directory.Delete(later);
            await Expect(newer,"explicit default survives later save and reload");
            var undo = prefs.SetDefaultFolder(pictures);
            undo();
            Check(Initial()==newer && prefs.LastFolder==later && prefs.DefaultFolder==newer &&
                prefs.LastFormat==".bmp","F03-04 default edit rollback restores prior preference and history");
            var previous = File.ReadAllBytes(file);
            bool refused = false;
            try { prefs.SetDefaultFolder(new string('x',70_000)); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Xml.XmlException or IOException)
            { refused = true; }
            Check(refused && File.ReadAllBytes(file).SequenceEqual(previous) && prefs.DefaultFolder==newer,
                "F03-04 failed oversized preference write leaves old bytes and active settings intact");

            string relocated = Make("moved","env","data");
            string destination = Make("moved","env","data","截图");
            prefs.Remember(@"env\data\截图",".png");
            File.Copy(file,Path.Combine(relocated,"image-save.xml"));
            Portable.Data=relocated;
            await Expect(destination,"moved portable env/data resolves Windows separators");
            Folder.Text="env/data/截图";
            Check(await FolderPickerStart(deadline.Token)==destination,
                "F03-04 current portable edit takes priority in picker");
            Folder.Text=pictures;
            Check(await FolderPickerStart(deadline.Token)==pictures,"F03-04 edited absolute path wins in picker");
            string foreign = OperatingSystem.IsWindows() ? "/tmp/not-a-local-drive" : @"C:\old\Screenshots";
            var absent = new ImageSaveHistory { LastFolder=foreign };
            Check(InitialSaveFolder(absent,desktop,pictures,home)==desktop &&
                InitialSaveFolder(absent,"",pictures,home)==pictures &&
                InitialSaveFolder(absent,"","",home)==home &&
                !Directory.EnumerateFileSystemEntries(desktop).Any(),
                "F03-04 reject foreign path and allow systems without desktop");
        }
        finally { Portable.Data=active; }
    }
}
