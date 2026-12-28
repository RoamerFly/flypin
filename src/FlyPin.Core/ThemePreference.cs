namespace FlyPin.Core;

public static class ThemePreference
{
    public const int SystemIndex = 0, LightIndex = 1, DarkIndex = 2;
    private const string FileName = "theme.txt";

    private static int Parse(string value) => value.Trim() switch
    {
        "System" => SystemIndex,
        "Light" => LightIndex,
        "Dark" => DarkIndex,
        _ => throw new InvalidDataException("界面主题无法识别。")
    };

    public static int Read(string data)
    {
        try
        {
            using var input = File.Open(Path.Combine(data, FileName), FileMode.Open,
                FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length > 32) throw new InvalidDataException("界面主题文件过大。");
            using var reader = new StreamReader(input);
            return Parse(reader.ReadToEnd());
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }

        // Profiles without an explicit Windows preference previously used Light.
        return LegacyPreferences.Load(data).Value("Theme") is string old ? Parse(old) : LightIndex;
    }

    public static void Write(string data, int index)
    {
        var value = index switch
        {
            SystemIndex => "System",
            LightIndex => "Light",
            DarkIndex => "Dark",
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };
        Directory.CreateDirectory(data);
        var path = Path.Combine(data, FileName);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, value);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
