using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;

static class Portable
{
    public static string Data;
}

class Program
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    static void Wait(string marker)
    {
        var clock = Stopwatch.StartNew();
        while (!File.Exists(marker))
        {
            Check(clock.ElapsedMilliseconds < 20000, "Timeout " + marker);
            Thread.Sleep(10);
        }
    }

    static int Main(string[] args)
    {
        Portable.Data = Directory.GetCurrentDirectory();
        var file = Path.Combine(Portable.Data, "image-save.xml");
        var id = args.Single();
        var view = ImageSaveHistory.Load();
        if (id == "reader")
        {
            File.WriteAllText("reader-ready", "");
            Wait("replacing");
            File.WriteAllText("reading", "");
            var reopened = ImageSaveHistory.Load();
            Check(reopened.LastFolder == "initial" && reopened.Favorites.SequenceEqual(new[] { "initial" }),
                "Reader opened an empty profile during replacement");
            return 0;
        }
        if (id == "replace")
        {
            using (File.Open(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                File.Move(file, file + ".old");
                try
                {
                    File.WriteAllText("replacing", "");
                    Wait("reading");
                    Thread.Sleep(70);
                }
                finally { File.Move(file + ".old", file); }
            }
            return 0;
        }
        if (id == "seed")
        {
            view.Favorites.Add("initial");
            view.Remember("initial", ".jpg");
            return 0;
        }
        if (id == "delayed")
        {
            File.WriteAllText("waiting", "");
            view.Remember("delayed", ".png");
            return 0;
        }
        if (id == "hold")
        {
            view.Update(next => {
                File.WriteAllText("held", "");
                Wait("release");
            });
            return 0;
        }
        if (id == "reject")
        {
            byte[] before = File.ReadAllBytes(file);
            bool failed = false;
            try { view.Remember("should-not-write", ".png"); }
            catch (IOException) { failed = true; }
            catch (UnauthorizedAccessException) { failed = true; }
            Check(failed && before.SequenceEqual(File.ReadAllBytes(file)), "Old profile overwritten");
            Check(!Directory.GetFiles(".", "*.tmp").Any(), "Temporary file left behind");
            return 0;
        }
        Check(view.Favorites.SequenceEqual(new[] { "initial" }), "Expected same initial snapshot");
        File.WriteAllText("ready-" + id, "");
        Wait("go");
        if (id == "remove")
            view.Update(next => next.Favorites.Remove("initial"));
        else
        {
            view.Favorites.Add("legacy-" + id);
            view.Remember("folder-" + id, ".jpg");
            view.Update(next => next.Favorites.Add("new-" + id));
        }
        return 0;
    }
}
