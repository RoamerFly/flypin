using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

// Explorer's /select parser can open the correct directory but leave no
// item selected. Give the shell the folder and its exact child separately.
internal static class WindowsQuickReveal
{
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
}
