using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FlyPin.Desktop;

// Never read credentials during startup or when a profile is imported. Loading
// a connection only fills the form. Applying the connection is a separate step.
internal static class QuestionVault
{
    private const int Limit = 16 * 1024;
    private const string Unavailable = "无法使用系统凭据库。请检查访问权限，或取消勾选后仅在本次会话中使用。";
    private static string Scope(string directory)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        return "FlyPin/Question/" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
    }

    internal static void Save(string directory, ChatConnection value, Action<string, byte[]>? write = null)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(new { address = value.Address.AbsoluteUri,
            model = value.Model, token = value.Token });
        try
        {
            if (data.Length > Limit) throw new IOException("连接信息超过凭据库限制，请缩短后重试。");
            if (write != null) write(Scope(directory), data);
            else Access(Scope(directory), data, false);
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    internal static ChatConnection Load(string directory, Func<string, byte[]?>? read = null)
    {
        var data = read != null ? read(Scope(directory)) : Access(Scope(directory), null, false);
        if (data == null) throw new IOException("本机尚未保存此资料目录的问答连接。");
        try
        {
            if (data.Length is 0 or > Limit) throw new InvalidDataException();
            using var doc = JsonDocument.Parse(data);
            var obj = doc.RootElement;
            return ChatConnection.Create(obj.GetProperty("address").GetString()!, obj.GetProperty("model").GetString()!,
                obj.GetProperty("token").GetString()!);
        }
        catch (Exception) { throw new IOException("保存的连接无法读取，请重新填写。"); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    internal static void Forget(string directory, Action<string>? delete = null)
    {
        if (delete != null) delete(Scope(directory));
        else Access(Scope(directory), null, true);
    }

    private static byte[]? Access(string account, byte[]? value, bool remove)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return Windows(account, value, remove);
            if (OperatingSystem.IsMacOS()) return Keychain(account, value, remove);
            if (OperatingSystem.IsLinux()) return SecretService(account, value, remove);
            throw new IOException(Unavailable);
        }
        catch (IOException) { throw; }
        catch (Exception) { throw new IOException(Unavailable); }
    }

    // CRED_TYPE_GENERIC and CRED_PERSIST_LOCAL_MACHINE bind this record to
    // the signed-in Windows account on this machine. Do not use a roaming store.
    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags, Type;
        public nint Target, Comment;
        public long LastWritten;
        public int Size;
        public nint Data;
        public uint Persist, AttributesCount;
        public nint Attributes, Alias, User;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string target, uint type, uint flags, out nint credential);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CredWriteW(ref Credential credential, uint flags);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint pointer);

    private static byte[] ReadBytes(nint ptr, int length)
    {
        if (ptr == 0 || length is < 1 or > Limit) throw new IOException(Unavailable);
        var bytes = new byte[length];
        Marshal.Copy(ptr, bytes, 0, length);
        return bytes;
    }

    private static byte[]? Windows(string account, byte[]? value, bool remove)
    {
        if (remove)
        {
            if (!CredDeleteW(account, 1, 0) && Marshal.GetLastPInvokeError() != 1168)
                throw new IOException(Unavailable);
            return null;
        }
        if (value == null)
        {
            if (!CredReadW(account, 1, 0, out var ptr))
            {
                if (Marshal.GetLastPInvokeError() == 1168) return null;
                throw new IOException(Unavailable);
            }
            try
            {
                var row = Marshal.PtrToStructure<Credential>(ptr);
                return ReadBytes(row.Data, row.Size);
            }
            finally { CredFree(ptr); }
        }
        if (value.Length > 2560) throw new IOException("连接信息超过 Windows 凭据库限制，请缩短后重试。");
        var handle = GCHandle.Alloc(value, GCHandleType.Pinned);
        var item = new Credential { Type = 1, Size = value.Length, Data = handle.AddrOfPinnedObject(), Persist = 2 };
        try
        {
            item.Target = Marshal.StringToCoTaskMemUni(account);
            if (!CredWriteW(ref item, 0)) throw new IOException(Unavailable);
        }
        finally { handle.Free(); Marshal.FreeCoTaskMem(item.Target); }
        return null;
    }

    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    [DllImport(Security)]
    private static extern int SecKeychainFindGenericPassword(nint keychain, int serviceLength, byte[] service,
        int accountLength, byte[] account, out int length, out nint bytes, out nint item);
    [DllImport(Security)]
    private static extern int SecKeychainAddGenericPassword(nint keychain, int serviceLength, byte[] service,
        int accountLength, byte[] account, int length, byte[] bytes, out nint item);
    [DllImport(Security)]
    private static extern int SecKeychainItemModifyAttributesAndData(nint item, nint attributes, int length, byte[] value);
    [DllImport(Security)]
    private static extern int SecKeychainItemDelete(nint item);
    [DllImport(Security)]
    private static extern int SecKeychainItemFreeContent(nint attributes, nint bytes);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(nint item);

    private static byte[]? Keychain(string target, byte[]? value, bool remove)
    {
        var service = "FlyPin.Question"u8.ToArray();
        var account = Encoding.UTF8.GetBytes(target);
        int result = SecKeychainFindGenericPassword(0, service.Length, service, account.Length, account,
            out int size, out nint bytes, out nint item);
        try
        {
            if (result == -25300)
            {
                if (value == null) return null;
                result = SecKeychainAddGenericPassword(0, service.Length, service, account.Length, account,
                    value.Length, value, out item);
            }
            else if (result == 0)
            {
                if (remove) result = SecKeychainItemDelete(item);
                else if (value == null) return ReadBytes(bytes, size);
                else result = SecKeychainItemModifyAttributesAndData(item, 0, value.Length, value);
            }
            if (result != 0) throw new IOException(Unavailable);
            return null;
        }
        finally
        {
            if (bytes != 0) SecKeychainItemFreeContent(0, bytes);
            if (item != 0) CFRelease(item);
        }
    }

    // The Secret Service client accepts the secret only on stdin. No secret
    // appears in process arguments, environment variables, or diagnostics.
    private static byte[]? SecretService(string account, byte[]? value, bool remove)
    {
        const string tool = "/usr/bin/secret-tool";
        if (!File.Exists(tool))
            throw new IOException("未找到 secret-tool，请安装 Secret Service 客户端，或仅在本次会话中使用。");
        var options = new ProcessStartInfo(tool)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true
        };
        options.ArgumentList.Add(remove ? "clear" : value == null ? "lookup" : "store");
        if (value != null) options.ArgumentList.Add("--label=FlyPin 截图问答");
        foreach (var item in new[] { "application", "FlyPin", "profile", account }) options.ArgumentList.Add(item);
        using var child = Process.Start(options) ?? throw new IOException(Unavailable);
        using var output = new MemoryStream();
        try
        {
            var read = child.StandardOutput.BaseStream.CopyToAsync(output);
            var drain = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
            var write = value == null ? Task.CompletedTask : child.StandardInput.BaseStream.WriteAsync(value).AsTask();
            if (!write.Wait(5000)) throw new IOException(Unavailable);
            child.StandardInput.Close();
            if (!child.WaitForExit(30000) || !Task.WaitAll([read, drain], 3000) || child.ExitCode != 0 || output.Length > Limit)
                throw new IOException(Unavailable);
            return value != null || remove ? null : output.ToArray();
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            CryptographicOperations.ZeroMemory(output.GetBuffer());
        }
    }
}
