using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace FlyPin.Desktop;

// Explorer's /select parser can open the correct directory but leave no
// item selected. Give the shell the folder and its exact child separately.
internal static partial class WindowsQuickReveal
{
    static partial void Observe(string status);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int length);
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { internal uint Size, Tick; }
    [DllImport("user32")] private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("ole32")] private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32")] private static extern void CoUninitialize();
    [DllImport("shell32", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, nint context, out nint item, uint requested, nint attributes);
    [DllImport("shell32", ExactSpelling = true)]
    private static extern nint ILFindLastID(nint item);
    [DllImport("shell32", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(nint folder, uint count, in nint child, uint flags);

    // Parse off the dispatcher, keeping COM initialization, use of the
    // borrowed child pointer and cleanup on the same worker thread.
    internal static bool TrySelect(string path)
    {
        if (Path.GetDirectoryName(path) is not { Length: > 0 } directory) return false;
        try
        {
            if (CoInitializeEx(0, 0) < 0) return false; // COINIT_MULTITHREADED
            nint folder = 0, file = 0;
            try
            {
                if (SHParseDisplayName(directory, 0, out folder, 0, 0) != 0 || folder == 0 ||
                    SHParseDisplayName(path, 0, out file, 0, 0) != 0 || file == 0) return false;
                var child = ILFindLastID(file);
                return child != 0 && SHOpenFolderAndSelectItems(folder, 1, in child, 0) == 0;
            }
            finally
            {
                Marshal.FreeCoTaskMem(file);
                Marshal.FreeCoTaskMem(folder);
                CoUninitialize();
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    // A newly created Explorer view can ignore even a successful PIDL
    // selection request. Only fill an empty selection in the exact view
    // while it is foreground. Never activate a window or replace user input.
    internal static void CompleteSelection(string path, bool native)
    {
        if (!OperatingSystem.IsWindows() || Path.GetDirectoryName(path) is not { } directory) return;
        Observe(native ? "SHOpen success" : "Explorer fallback");
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref input)) return;
        uint tick = input.Tick;
        bool Idle() => GetLastInputInfo(ref input) && input.Tick == tick;
        var wait = Stopwatch.StartNew();
        var name = new StringBuilder(64);
        try
        {
            if (Type.GetTypeFromProgID("Shell.Application") is not { } type) return;
            dynamic shell = Activator.CreateInstance(type)!;
            while (wait.ElapsedMilliseconds < 4500)
            {
                Thread.Sleep(100);
                if (!Idle()) { Observe("input changed"); return; }
                var hwnd = GetForegroundWindow();
                if (hwnd == 0 || GetClassName(hwnd, name, name.Capacity) == 0 ||
                    name.ToString() != "CabinetWClass") continue;
                dynamic windows = shell.Windows();
                int count = windows.Count;
                for (int i = 0; i < count; i++)
                {
                    dynamic browser = windows.Item(i);
                    if (browser is null || (long)browser.HWND != hwnd.ToInt64()) continue;
                    dynamic view = browser.Document;
                    if (view is null) continue;
                    dynamic folder = view.Folder;
                    if (folder is null || !directory.Equals((string)folder.Self.Path, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (view.SelectedItems().Count != 0) { Observe("existing selection"); return; }
                    dynamic item = folder.ParseName(Path.GetFileName(path));
                    if (item is null) continue;
                    if (!path.Equals((string)item.Path, StringComparison.OrdinalIgnoreCase) || !File.Exists(path) ||
                        !directory.Equals((string)view.Folder.Self.Path, StringComparison.OrdinalIgnoreCase) ||
                        view.SelectedItems().Count != 0 || GetForegroundWindow() != hwnd || !Idle()) return;
                    const int select = 1, ensureVisible = 8, focus = 16;
                    view.SelectItem(item, select | ensureVisible | focus);
                    Observe("SelectItem on empty foreground view");
                    return;
                }
            }
            Observe("no ready foreground view");
        }
        catch (Exception error)
        {
            // Shell automation is optional. The original open request has
            // already been sent and must not spawn a second Explorer window.
            Observe($"view unavailable {error.GetType().Name} hr={error.HResult:X8}");
        }
    }
}
