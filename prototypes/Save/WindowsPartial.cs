using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

internal static class WindowsPartial
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong Volume;
        public ulong Low;
        public ulong High;
    }

    private const int FileIdInfoClass = 18;
    private const int FileDispositionInfo = 4;
    private const uint GenericRead = 0x80000000;
    private const uint DeleteAccess = 0x10000;
    private const uint OpenReparsePoint = 0x200000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,
        int kind, out FileIdInfo result, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle,
        int kind, ref byte disposition, int size);

    internal static string? Identity(FileStream file)
    {
        if (!GetFileInformationByHandleEx(file.SafeFileHandle, FileIdInfoClass, out var id,
            Marshal.SizeOf<FileIdInfo>()) || (id.Low == 0 && id.High == 0)) return null;
        return $"{id.Volume:X16}:{id.High:X16}{id.Low:X16}";
    }

    // Keep the object exclusive from ID comparison through deletion. Do not
    // reopen by name or follow a substituted final symlink.
    internal static FileStream Open(string path)
    {
        var handle = CreateFileW(path, GenericRead | DeleteAccess, FileShare.None,
            IntPtr.Zero, FileMode.Open, OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (error == 2) throw new FileNotFoundException();
            throw new IOException("无法检查临时文件。", new Win32Exception(error));
        }
        try { return new FileStream(handle, FileAccess.Read); }
        catch { handle.Dispose(); throw; }
    }

    internal static bool DeleteOnClose(FileStream file)
    {
        byte delete = 1;
        return SetFileInformationByHandle(file.SafeFileHandle, FileDispositionInfo, ref delete, sizeof(byte));
    }
}
