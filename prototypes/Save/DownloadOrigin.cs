using System.Runtime.InteropServices;
using System.Text;

namespace FlyPin.Desktop;

internal static class DownloadOrigin
{
    // Mark the closed, newly created temporary file before its same-directory rename.
    // Do not pass a signed URL, credentials or the request path to the OS.
    internal static void Mark(string path, Uri source)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                !source.IsAbsoluteUri || source.Scheme is not ("http" or "https") ||
                source.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
                throw new IOException();
            string host = source.HostNameType == UriHostNameType.IPv6 ? source.Host : source.IdnHost;
            string origin = $"{source.Scheme}://{host}/";
            if (OperatingSystem.IsWindows())
            {
                byte[] marker = Encoding.ASCII.GetBytes($"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={origin}\r\n");
                using var stream = new FileStream(file.FullName + ":Zone.Identifier", FileMode.CreateNew,
                    FileAccess.ReadWrite, FileShare.None);
                stream.Write(marker);
                stream.Flush(flushToDisk: true);
                stream.Position = 0;
                var actual = new byte[marker.Length];
                stream.ReadExactly(actual);
                if (!actual.AsSpan().SequenceEqual(marker)) throw new IOException();
            }
            else if (OperatingSystem.IsMacOS()) Mac.Mark(file.FullName, origin);
            else if (OperatingSystem.IsLinux())
            {
                const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                using var handle = File.OpenHandle(file.FullName);
                var mode = File.GetUnixFileMode(handle);
                if ((mode & execute) != 0) File.SetUnixFileMode(handle, mode & ~execute);
                if ((File.GetUnixFileMode(handle) & execute) != 0) throw new IOException();
            }
            else throw new PlatformNotSupportedException();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or TypeInitializationException or DllNotFoundException or EntryPointNotFoundException
            or BadImageFormatException or UriFormatException)
        {
            throw new IOException("无法保留下载来源标记或安全文件权限，未保存更新包。请改用系统浏览器下载。", error);
        }
    }

    private static class Mac
    {
        private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private static readonly nint Foundation = NativeLibrary.Load(CF);
        private static readonly nint Services = NativeLibrary.Load("/System/Library/Frameworks/CoreServices.framework/CoreServices");

        [DllImport(CF)] private static extern nint CFURLCreateFromFileSystemRepresentation(nint allocator,
            byte[] bytes, nint count, byte directory);
        [DllImport(CF)] private static extern nint CFURLCreateWithBytes(nint allocator, byte[] bytes,
            nint count, uint encoding, nint baseUrl);
        [DllImport(CF)] private static extern nint CFDictionaryCreate(nint allocator, nint[] keys,
            nint[] values, nint count, nint keyCallbacks, nint valueCallbacks);
        [DllImport(CF)] private static extern byte CFURLSetResourcePropertyForKey(nint url, nint key,
            nint value, nint error);
        [DllImport(CF)] private static extern void CFURLClearResourcePropertyCacheForKey(nint url, nint key);
        [DllImport(CF)] private static extern byte CFURLCopyResourcePropertyForKey(nint url, nint key,
            out nint value, nint error);
        [DllImport(CF)] private static extern nuint CFGetTypeID(nint value);
        [DllImport(CF)] private static extern nuint CFDictionaryGetTypeID();
        [DllImport(CF)] private static extern nint CFDictionaryGetCount(nint dictionary);
        [DllImport(CF)] private static extern void CFRelease(nint value);

        private static nint Required(nint value) => value != 0 ? value : throw new IOException();
        private static nint Key(nint library, string name) =>
            Required(Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name)));

        internal static void Mark(string path, string origin)
        {
            var name = Encoding.UTF8.GetBytes(path);
            var address = Encoding.UTF8.GetBytes(origin);
            nint key = Key(Foundation, "kCFURLQuarantinePropertiesKey");
            nint file = 0, website = 0, properties = 0, saved = 0;
            try
            {
                file = Required(CFURLCreateFromFileSystemRepresentation(0, name, name.Length, 0));
                website = Required(CFURLCreateWithBytes(0, address, address.Length, 0x08000100, 0));
                properties = Required(CFDictionaryCreate(0,
                    [Key(Services, "kLSQuarantineTypeKey"), Key(Services, "kLSQuarantineOriginURLKey")],
                    [Key(Services, "kLSQuarantineTypeWebDownload"), website], 2,
                    NativeLibrary.GetExport(Foundation, "kCFTypeDictionaryKeyCallBacks"),
                    NativeLibrary.GetExport(Foundation, "kCFTypeDictionaryValueCallBacks")));
                if (CFURLSetResourcePropertyForKey(file, key, properties, 0) == 0) throw new IOException();
                // Discard the URL's cached properties before confirming the filesystem kept the mark.
                CFURLClearResourcePropertyCacheForKey(file, key);
                if (CFURLCopyResourcePropertyForKey(file, key, out saved, 0) == 0 || saved == 0 ||
                    CFGetTypeID(saved) != CFDictionaryGetTypeID() || CFDictionaryGetCount(saved) == 0)
                    throw new IOException();
            }
            finally
            {
                if (saved != 0) CFRelease(saved);
                if (properties != 0) CFRelease(properties);
                if (website != 0) CFRelease(website);
                if (file != 0) CFRelease(file);
            }
        }
    }
}
