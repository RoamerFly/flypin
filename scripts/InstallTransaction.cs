using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;
using System.Collections.Generic;

// Runs as the installing user. Only names compiled into this package can be
// replaced. Old and new files stay on the destination volume throughout.
internal static class InstallTransaction
{
    sealed class Entry
    {
        internal string Name, Target, Next, Backup, Expected, Previous, Incoming;
    }

    static string work;
    const string DesktopMarker = ".flypin-desktop-install";
#if DESKTOP_BUILD
    static string desktopMode;
#if CLASSIC_IDENTITY
    const string ModePrefix = "classic-";
#else
    const string ModePrefix = "";
#endif

#if CLASSIC_IDENTITY && LEGACY_UPGRADE
    static Dictionary<string, string> legacy;

    // This branch is entered only for the registered FlyPin product. A
    // portable copy has the same executable, but no registration or uninstaller.
    static void PrepareLegacy(string root)
    {
        string uninstall = "\"" + Path.Combine(root, "Uninstall.exe") + "\"";
        var registration = new Dictionary<string, string> {
            { "DisplayName", "FlyPin" }, { "Publisher", "RoamerFly" }, { "DisplayVersion", "1.0.1" },
            { "InstallLocation", root }, { "DisplayIcon", Path.Combine(root, "FlyPin.exe") },
            { "UninstallString", uninstall }, { "QuietUninstallString", uninstall + " /S" }
        };
        using (var user = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.CurrentUser,
                                                                  Microsoft.Win32.RegistryView.Registry32))
        using (var key = user.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\FlyPin"))
        {
            if (key == null || key.SubKeyCount != 0 || key.ValueCount != registration.Count)
                throw new IOException("Expected only the original seven FlyPin registration values");
            foreach (var pair in registration)
                if (key.GetValueKind(pair.Key) != Microsoft.Win32.RegistryValueKind.String ||
                    !String.Equals(key.GetValue(pair.Key) as string, pair.Value, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("FlyPin 1.0.1 registration does not match: " + pair.Key);
        }
        legacy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = new StreamReader(typeof(InstallTransaction).Assembly.GetManifestResourceStream("legacy101")))
        {
            while (!reader.EndOfStream)
            {
                string line = reader.ReadLine();
                string name = line.Substring(66).Replace('/', '\\');
                if (line.Substring(64, 2) != "  " || Path.IsPathRooted(name) ||
                    name.Split('\\').Any(x => x == "." || x == ".." || x.Length == 0))
                    throw new InvalidDataException("Unrecognized migration manifest");
                legacy.Add(name, line.Substring(0, 64).ToUpperInvariant());
                // Retired files participate in the same journal as replacements.
                // Their old bytes stay in the transaction directory until commit.
                if (!Files.Any(f => String.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
                    Add(root, name, "-");
            }
        }
        if (legacy.Count != 15 || !legacy.ContainsKey("FlyPin.exe") || !legacy.ContainsKey("Uninstall.exe"))
            throw new InvalidDataException("Incomplete migration manifest");
    }

    static void CheckLegacyFile(Entry f, string hash)
    {
        // Reject an in-use executable before any replacements. The subsequent
        // move still checks the hash and rolls back if another writer raced us.
        using (var stream = new FileStream(f.Target, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (var sha = SHA256.Create())
            if (BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") != hash)
                throw new IOException("Changed 1.0.1 file: " + f.Name);
    }
#endif

    static bool HasDesktopMarker(string root)
    {
        string marker = Path.Combine(root, DesktopMarker);
        if (!File.Exists(marker)) return false;
        if (new FileInfo(marker).Length > 32 || File.ReadAllText(marker) != desktopMode)
            throw new IOException("Another installation owns this folder");
        return true;
    }

    static void CheckDesktopInstall(string root, bool removing)
    {
        if (HasDesktopMarker(root)) return;
        if (removing) throw new IOException("Missing FlyPin Desktop installation marker");
        // A completed uninstall may have kept data and recordings. An interrupted
        // first install can also leave empty directories after journal recovery.
        // Only an explicitly authorized registered migration may have files here.
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Files)
            for (string dir = Path.GetDirectoryName(f.Target); dir != null && dir != root; dir = Path.GetDirectoryName(dir))
                allowed.Add(dir);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count != 0)
        {
            foreach (string path in Directory.GetFileSystemEntries(pending.Pop()))
            {
                if (path == Path.Combine(root, ".flypin-install.lock")) continue;
                CheckPath(path);
                if (path == Path.Combine(root, @"env\data") || path == Path.Combine(root, @"env\temp")) continue;
#if CLASSIC_IDENTITY && LEGACY_UPGRADE
                if (legacy != null && legacy.ContainsKey(path.Substring(root.Length + 1)) && File.Exists(path))
                    continue;
#endif
                if (!allowed.Contains(path) || !Directory.Exists(path))
                    throw new IOException("FlyPin Desktop needs an empty directory");
                pending.Push(path);
            }
        }
    }
#endif
    static readonly List<Entry> Files = new List<Entry>();
    static string State(string name) { return Path.Combine(work, name); }

    static void CheckPath(string path)
    {
        for (string p = Path.GetFullPath(path); p != null; p = Path.GetDirectoryName(p))
        {
            try
            {
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked installation path: " + p);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    static string Hash(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var hash = SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
    }

    static void Add(string root, string name, string expected)
    {
        var target = Path.Combine(root, name);
        CheckPath(target);
        var id = name.Replace('\\', '+');
        Files.Add(new Entry { Name = name, Target = target, Next = State(id + ".new"),
                              Backup = State(id + ".old"), Expected = expected });
    }

    static void Clean(string marker)
    {
        foreach (var f in Files)
        {
            File.Delete(f.Next);
            File.Delete(f.Backup);
        }
        File.Delete(State(marker));
        Directory.Delete(work);
    }

    static void Recover()
    {
        if (!Directory.Exists(work)) return;
        var paths = Directory.GetFileSystemEntries(work);
        if (paths.Length == 0) { Directory.Delete(work); return; }
        // A truncated journal cannot have been followed by any replacements.
        if (paths.Length == 1 && paths[0] == State("journal.tmp"))
        {
            CheckPath(paths[0]);
            File.Delete(paths[0]);
            Directory.Delete(work);
            return;
        }
        var marker = new[] { "building", "pending", "done" }.Single(s => File.Exists(State(s)));
        var allowed = new HashSet<string>(Files.Select(f => f.Next));
        if (marker != "building") allowed.UnionWith(Files.Select(f => f.Backup));
        allowed.Add(State(marker));
        foreach (var path in paths)
        {
            CheckPath(path);
            if (!allowed.Contains(path) || Directory.Exists(path)) throw new IOException("Unknown staging file");
        }
        var lines = File.ReadAllLines(State(marker));
        if (lines.Length != Files.Count || !lines.Select(line => line.Split('|')[0]).SequenceEqual(Files.Select(f => f.Name)))
            throw new IOException("Use the installer that created this staging directory");
#if DESKTOP_BUILD
        // During replacement the on-disk marker can be temporarily absent.
        // Validate its journaled incoming hash before any rollback or cleanup.
        var ownership = lines[lines.Length - 1].Split('|');
        using (var hash = SHA256.Create())
        {
            var expected = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(desktopMode))).Replace("-", "");
            if (ownership.Length != 3 || ownership[0] != DesktopMarker || ownership[2] != expected)
                throw new IOException("Another installer owns this transaction");
        }
#endif
        if (marker == "pending")
        {
            // A second interruption during rollback must also be recoverable.
            for (int i = Files.Count - 1; i >= 0; --i)
            {
                var f = Files[i];
                var fields = lines[i].Split('|');
                if (fields.Length != 3) throw new InvalidDataException();
                bool backup = File.Exists(f.Backup);
                // A retirement has no replacement file. Until its original
                // moves to .old, an open/edited file must not block rollback.
                if (!backup && (File.Exists(f.Next) || f.Expected == "-")) continue;
                if (backup && Hash(f.Backup) != fields[1]) throw new IOException("Changed backup");
                if (File.Exists(f.Target))
                {
                    string actual = Hash(f.Target);
                    if (!backup && actual == fields[1]) continue;
                    if (actual != fields[2] || (!backup && fields[1] != "-"))
                        throw new IOException("Changed destination: " + f.Name);
                    File.Delete(f.Target);
                }
                if (backup) File.Move(f.Backup, f.Target);
                else if (fields[1] != "-") throw new IOException("Missing backup");
            }
        }
        Clean(marker);
    }

    static void Install(string source)
    {
        Recover();
#if DESKTOP_BUILD
        var root = Path.GetDirectoryName(work);
        CheckDesktopInstall(root, false);
#if CLASSIC_IDENTITY && LEGACY_UPGRADE
        if (legacy != null)
        {
            // After commit the installer may exit before it refreshes the
            // seven registration values. Only replay registration if every
            // installed byte belongs to this package. Never start a second
            // replacement journal with a different list of files.
            if (HasDesktopMarker(root))
            {
                foreach (var f in Files)
                {
                    if (f.Name == DesktopMarker) continue;
                    if (f.Expected == "-")
                    {
                        if (File.Exists(f.Target) || Directory.Exists(f.Target))
                            throw new IOException("Unexpected retired file: " + f.Name);
                    }
                    else if (Hash(f.Target) != (f.Expected ?? Hash(Path.Combine(source, f.Name))))
                        throw new IOException("Incomplete FlyPin migration: " + f.Name);
                }
                return;
            }
            foreach (var f in Files)
            {
                string expected;
                if (legacy.TryGetValue(f.Name, out expected))
                {
                    CheckLegacyFile(f, expected);
                    f.Previous = expected;
                }
                else if (File.Exists(f.Target)) throw new IOException("Unexpected destination: " + f.Name);
                else f.Previous = "-";
            }
        }
#endif
        foreach (string name in new[] { @"env\data", @"env\temp" })
        {
            string folder = Path.Combine(root, name);
            CheckPath(folder);
            Directory.CreateDirectory(folder);
        }
        File.WriteAllText(Path.Combine(source, DesktopMarker), desktopMode);
#endif
        foreach (var f in Files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(f.Target));
            if (f.Previous == null) f.Previous = File.Exists(f.Target) ? Hash(f.Target) : "-";
            f.Incoming = f.Expected ?? Hash(Path.Combine(source, f.Name));
        }
        Directory.CreateDirectory(work);
        using (var stream = new FileStream(State("journal.tmp"), FileMode.CreateNew, FileAccess.Write))
        using (var writer = new StreamWriter(stream, Encoding.UTF8))
        {
            foreach (var f in Files) writer.WriteLine(f.Name + "|" + f.Previous + "|" + f.Incoming);
            writer.Flush();
            stream.Flush(true);
        }
        File.Move(State("journal.tmp"), State("building"));
        try
        {
            foreach (var f in Files)
            {
                if (f.Incoming == "-") continue;
                using (var input = File.OpenRead(Path.Combine(source, f.Name)))
                using (var output = new FileStream(f.Next, FileMode.CreateNew, FileAccess.Write))
                {
                    input.CopyTo(output);
                    output.Flush(true);
                }
                if (Hash(f.Next) != f.Incoming) throw new InvalidDataException(f.Name);
            }
            File.Move(State("building"), State("pending"));
            // Take the launcher offline first. Restore or install it last.
            foreach (var f in Files)
            {
                if (f.Previous != "-")
                {
                    File.Move(f.Target, f.Backup);
                    if (Hash(f.Backup) != f.Previous)
                    {
                        File.Move(f.Backup, f.Target);
                        throw new IOException("Changed during installation: " + f.Name);
                    }
                }
                if (f != Files[0] && f.Incoming != "-") File.Move(f.Next, f.Target);
#if INSTALL_TEST
                if (f.Name == Environment.GetEnvironmentVariable("FLYPIN_TEST_EXIT_AFTER")) Environment.Exit(86);
#endif
            }
            File.Move(Files[0].Next, Files[0].Target);
            File.Move(State("pending"), State("done"));
#if INSTALL_TEST
            if (Environment.GetEnvironmentVariable("FLYPIN_TEST_EXIT_AFTER") == ":commit") Environment.Exit(86);
#endif
        }
        catch
        {
            Recover();
            throw;
        }
        Clean("done");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref int value, uint length);

    static void RunExclusive(string source, string lockPath)
    {
        // A machine reset may leave an empty file. Acquire it exclusively before
        // deciding whether it is ours, and keep that same handle through cleanup.
        using (var handle = new FileStream(lockPath, FileMode.OpenOrCreate,
            FileSystemRights.Read | FileSystemRights.Write | FileSystemRights.Delete,
            FileShare.None, 1, FileOptions.None))
        {
            if (handle.Length != 0) throw new IOException("Unexpected installation lock");
            const int FileDispositionInfo = 4;
            int deleteOnClose = 1;
            if (!SetFileInformationByHandle(handle.SafeFileHandle, FileDispositionInfo, ref deleteOnClose, sizeof(int)))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            Install(source);
        }
    }

    internal static int Main(string[] args)
    {
#if DESKTOP_BUILD
#if CLASSIC_IDENTITY && LEGACY_UPGRADE
        bool migrate = args.Length == 4 && args[2] == "classic-registered" && args[3] == "--from-1.0.1" &&
            args[0] != "--check-removal";
#else
        const bool migrate = false;
#endif
        if ((!migrate && args.Length != 3) || (args[2] != ModePrefix + "isolated" && args[2] != ModePrefix + "registered")) return 2;
        desktopMode = args[2];
#else
        if (args.Length != 2) return 2;
#endif
        try
        {
            string root = Path.GetFullPath(args[1]);
#if DESKTOP_BUILD
            if (Path.GetPathRoot(root) == root) throw new IOException("Cannot install at a drive root");
            root = root.TrimEnd(Path.DirectorySeparatorChar);
#else
            if (File.Exists(Path.Combine(root, DesktopMarker))) throw new IOException("This is a FlyPin Desktop installation");
#endif
            work = Path.Combine(root, ".flypin-install");
            CheckPath(work);
            using (var reader = new StreamReader(typeof(InstallTransaction).Assembly.GetManifestResourceStream("files")))
            {
                while (!reader.EndOfStream)
                {
                    var line = reader.ReadLine().Split('|');
                    Add(root, line[0], line[1]);
                }
            }
            if (Files[0].Name != "FlyPin.exe") throw new InvalidDataException();
            Add(root, "Uninstall.exe", null);
#if DESKTOP_BUILD
#if CLASSIC_IDENTITY && LEGACY_UPGRADE
            if (migrate) PrepareLegacy(root);
#endif
            Add(root, DesktopMarker, null);
            if (args[0] == "--check-removal") { CheckDesktopInstall(root, true); return 0; }
            // Reject a foreign install before obtaining its lock or recovering
            // its journal. CheckDesktopInstall repeats this under the lock.
            HasDesktopMarker(root);
            Directory.CreateDirectory(root);
#else
            // The uninstaller checks every package path before deleting the launcher.
            // Data and cache use their own traversal and may have been relocated.
            if (args[0] == "--check-removal") return 0;
            foreach (string name in new[] { @"env\data", @"env\temp" })
            {
                string folder = Path.Combine(root, name);
                CheckPath(folder);
                Directory.CreateDirectory(folder);
            }
#endif
            string lockPath = Path.Combine(root, ".flypin-install.lock");
            CheckPath(lockPath);
            RunExclusive(args[0], lockPath);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
