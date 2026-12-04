using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class OcrClipboard
{
    const uint UnicodeText = 13;
    [DllImport("user32")] static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32")] static extern bool CloseClipboard();
    [DllImport("user32")] static extern bool EmptyClipboard();
    [DllImport("user32")] static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("kernel32")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32")] static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("kernel32")] static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32")] static extern UIntPtr GlobalSize(IntPtr memory);
    [DllImport("kernel32")] static extern bool GlobalUnlock(IntPtr memory);

    internal static async Task<string> Copy(Form owner, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "没有可复制的文字";
        char[] buffer = (text + "\0").ToCharArray();
        IntPtr memory = GlobalAlloc(2, (UIntPtr)checked(buffer.Length * 2));
        if (memory == IntPtr.Zero) return "剪贴板内存不足";
        bool written = false;
        try
        {
            IntPtr data = GlobalLock(memory);
            if (data == IntPtr.Zero) return "无法准备剪贴板文字";
            try { Marshal.Copy(buffer, 0, data, buffer.Length); }
            finally { GlobalUnlock(memory); }
            for (int attempt = 0; attempt < 20 && owner.Visible && !owner.IsDisposed; attempt++)
            {
                if (OpenClipboard(owner.Handle))
                {
                    try
                    {
                        if (written)
                        {
                            IntPtr value = GetClipboardData(UnicodeText);
                            IntPtr ptr = value == IntPtr.Zero || GlobalSize(value).ToUInt64() < (ulong)buffer.Length * 2
                                ? IntPtr.Zero : GlobalLock(value);
                            if (ptr != IntPtr.Zero)
                            {
                                try
                                {
                                    if (Marshal.ReadInt16(ptr, text.Length * 2) == 0 &&
                                        Marshal.PtrToStringUni(ptr, text.Length) == text) return null;
                                }
                                finally { GlobalUnlock(value); }
                            }
                            return "剪贴板内容已变化，可点复制重试";
                        }
                        if (!EmptyClipboard() || SetClipboardData(UnicodeText, memory) == IntPtr.Zero)
                            return "写入剪贴板失败，可点复制重试";
                        memory = IntPtr.Zero; // Windows owns the movable block after SetClipboardData.
                        written = true;
                    }
                    finally { CloseClipboard(); }
                }
                await Task.Delay(80);
            }
            return "剪贴板正忙，可点复制重试";
        }
        finally { if (memory != IntPtr.Zero) GlobalFree(memory); }
    }
}
