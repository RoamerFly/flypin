using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;

internal partial class Workbench
{
    // Keep the recording UI in the portable app. No listener, account or extension is required.
    internal static string PrepareTabRecorder()
    {
        string folder = Directory.CreateDirectory(Path.Combine(Portable.Root, "tools")).FullName;
        string path = Path.Combine(folder, "recorder.html");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var page = Assembly.GetExecutingAssembly().GetManifestResourceStream("FlyPin.Recorder.html"))
            {
                if (page == null) throw new IOException("缺少网页录课组件。");
                using (var file = File.Create(temp)) page.CopyTo(file);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
            return path;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    void OpenTabRecorder()
    {
        string path = PrepareTabRecorder();
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
