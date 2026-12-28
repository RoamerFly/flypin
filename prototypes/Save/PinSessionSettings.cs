using System.Text.Json;
using System.Text.Json.Serialization;
using FlyPin.Core;

namespace FlyPin.Desktop;

internal sealed record PinSessionSettings(bool RestoreSession, bool ConfirmPinClose,
    bool DoubleClickCloses = true, int PinOpacity = 100)
{
    private const string FileName = ProfilePreferences.PinSessionFile;
    private static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static PinSessionSettings Load(string data)
    {
        try
        {
            using var input = File.Open(Path.Combine(data, FileName), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete);
            if (input.Length > 4096) throw new InvalidDataException("贴图会话设置文件过大。");
            var settings = JsonSerializer.Deserialize<PinSessionSettings>(input, Json)
                ?? throw new InvalidDataException("贴图会话设置为空。");
            if (settings.PinOpacity is < 20 or > 100) throw new InvalidDataException("贴图不透明度应为 20–100%。");
            return settings;
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (JsonException error) { throw new InvalidDataException("贴图会话设置无法识别。", error); }

        // A malformed current file must not silently re-enable recovery or cleanup.
        var legacy = LegacyPreferences.Load(data);
        bool Read(string name, bool fallback) => legacy.Value(name)?.Trim() switch
        {
            null => fallback,
            "true" or "1" => true,
            "false" or "0" => false,
            _ => throw new InvalidDataException("旧版贴图会话设置无法识别。")
        };
        int opacity = int.TryParse(legacy.Value("PinOpacity"), out var n) && n is >= 20 and <= 100 ? n : 100;
        return new(Read("RestoreSession", true), Read("ConfirmPinClose", false), Read("DoubleClickPin", true), opacity);
    }

    // Migration applies on restart. Reading a staged choice here must never
    // trigger the cleanup associated with manually turning off recovery.
    internal static PinSessionSettings ForImport(string data, string staging)
    {
        bool Exists(string folder)
        {
            var path = Path.Combine(folder, FileName);
            if (new FileInfo(path).LinkTarget != null || Directory.Exists(path))
                throw new IOException("贴图会话设置不能是链接或目录。");
            return File.Exists(path);
        }
        return Load(Exists(data) || !Exists(staging) ? data : staging);
    }

    internal void Store(string data)
    {
        Directory.CreateDirectory(data);
        string path = Path.Combine(data, FileName);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, this, Json);
                output.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
