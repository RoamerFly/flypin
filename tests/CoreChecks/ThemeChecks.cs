using FlyPin.Core;

internal static class ThemeChecks
{
    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("FlyPin-主题-");
        try
        {
            var data = root.FullName;
            var xml = Path.Combine(data, "settings.xml");
            var file = Path.Combine(data, "theme.txt");
            if (ThemePreference.Read(data) != ThemePreference.SystemIndex || File.Exists(file))
                throw new IOException("Fresh profile did not follow the system theme");
            string[] names = ["System", "Light", "Dark"];
            for (int i = 0; i < names.Length; i++)
            {
                File.WriteAllText(xml, $"<Preferences><Theme>{names[i]}</Theme></Preferences>");
                if (ThemePreference.Read(data) != i || File.Exists(file))
                    throw new IOException("Legacy theme was changed or ignored");
            }
            var original = File.ReadAllText(xml);
            for (int i = 0; i < names.Length; i++)
            {
                ThemePreference.Write(data, i);
                if (ThemePreference.Read(data) != i || File.ReadAllText(file) != names[i] ||
                    File.ReadAllText(xml) != original) throw new IOException("Theme did not persist independently");
            }
            try { ThemePreference.Write(data, 3); throw new IOException("Invalid theme index accepted"); }
            catch (ArgumentOutOfRangeException) { }
            if (ThemePreference.Read(data) != 2) throw new IOException("Invalid write changed the current theme");
            File.WriteAllText(file, "Future");
            try { ThemePreference.Read(data); throw new IOException("Unknown theme silently imported the old preference"); }
            catch (InvalidDataException) { }
            if (File.ReadAllText(file) != "Future" || root.EnumerateFiles("*.tmp").Any())
                throw new IOException("Theme read changed the unknown override");
        }
        finally { root.Delete(recursive: true); }
    }
}
