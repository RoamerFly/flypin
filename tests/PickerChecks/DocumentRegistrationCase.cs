#nullable enable
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal Task<string> RunDesktopCase(string directory, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        DocumentRegistrationCase.Run(directory);
        return Task.FromResult("Windows private hive, optional handlers, defaults and foreign choices preserved, conflict rejected");
    }
}

internal static class DocumentRegistrationCase
{
    private const string Document = "FlyPin.Desktop.Document";
    private const string Video = "FlyPin.Desktop.Video";
    private const string Open = @"\shell\open\command";
    private static readonly (string Extension, string Id)[] Types =
        [(".flypin", Document), (".mp4", Video), (".webm", Video)];

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegLoadAppKeyW(string file, out SafeRegistryHandle root, uint access,
        uint options, uint reserved);

    internal static void Run(string directory)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        // RegLoadAppKey creates a fresh, unnamed application hive. Never fall back to a predefined root.
        var scratch = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(directory),
            "FlyPin Test " + Guid.NewGuid().ToString("N")));
        const uint readWriteDelete = 0x20019 | 0x20006 | 0x10000;
        const uint processAppKey = 1;
        int status = RegLoadAppKeyW(Path.Combine(scratch.FullName, "classes.hiv"), out var handle,
            readWriteDelete, processAppKey, 0);
        using (handle)
        {
            if (status != 0) throw new Win32Exception(status);
            if (handle.IsInvalid) throw new IOException("Missing private application hive handle");
            using var classes = RegistryKey.FromHandle(handle);
            Check(classes, Path.Combine(scratch.FullName, "FlyPin.exe"));
        }
    }

    [SupportedOSPlatform("windows")]
    private static void Check(RegistryKey classes, string exe)
    {
        foreach (var (extension, _) in Types)
        {
            using var key = classes.CreateSubKey(extension);
            key.SetValue("", "Existing.Default", RegistryValueKind.String);
            using var choices = key.CreateSubKey("OpenWithProgids");
            choices.SetValue("Existing.Viewer", "", RegistryValueKind.String);
        }

        bool Apply(bool? enabled) => WindowsDocumentRegistration.Apply(classes, exe, enabled);
        if (Apply(null)) throw new InvalidOperationException("Unexpected initial registration");
        Verify(classes, exe, false);
        if (!Apply(true) || !Apply(null)) throw new InvalidOperationException("Registration did not persist");
        Verify(classes, exe, true);
        if (Apply(false) || Apply(null)) throw new InvalidOperationException("Registration was not removed");
        Verify(classes, exe, false);

        if (!Apply(true)) throw new InvalidOperationException("Cannot re-enable registration");
        const string changed = @"""another viewer.exe"" ""%1""";
        using (var command = classes.OpenSubKey(Video + Open, writable: true)
                   ?? throw new InvalidOperationException("Missing video command"))
            command.SetValue("", changed, RegistryValueKind.String);
        try { Apply(false); }
        catch (IOException)
        {
            // A conflict on the video key must also leave the earlier document entries intact.
            Verify(classes, exe, true, changed);
            return;
        }
        throw new InvalidOperationException("Removing a changed command should have failed");
    }

    [SupportedOSPlatform("windows")]
    private static void Verify(RegistryKey classes, string exe, bool enabled, string? videoCommand = null)
    {
        static void Expect(RegistryKey? key, string name, string value)
        {
            if (key is null || key.GetValue(name) as string != value || key.GetValueKind(name) != RegistryValueKind.String)
                throw new InvalidOperationException($"Unexpected value {key?.Name}\\{name}");
        }

        foreach (var (extension, id) in Types)
        {
            using var key = classes.OpenSubKey(extension);
            using var choices = key?.OpenSubKey("OpenWithProgids");
            Expect(key, "", "Existing.Default");
            Expect(choices, "Existing.Viewer", "");
            if (enabled) Expect(choices, id, "");
            else if (choices!.GetValue(id) != null) throw new InvalidOperationException($"Stale choice {extension}");
        }
        foreach (var id in new[] { Document, Video })
        {
            using var prog = classes.OpenSubKey(id);
            if (!enabled)
            {
                if (prog != null) throw new InvalidOperationException($"Unexpected registration {id}");
                continue;
            }
            Expect(prog, "Owner", exe);
            using var command = classes.OpenSubKey(id + Open);
            Expect(command, "", id == Video && videoCommand != null ? videoCommand : $"\"{exe}\" \"%1\"");
        }
    }
}
