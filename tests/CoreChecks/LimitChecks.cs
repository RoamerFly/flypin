using System.Xml;
using FlyPin.Core;

internal static class LimitChecks
{
    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("FlyPin-保留数量-");
        try
        {
            var data = directory.FullName;
            var xml = Path.Combine(data, "settings.xml");
            var images = Path.Combine(data, "history-limit.txt");
            var regions = Path.Combine(data, "region-limit.txt");
            void Expect(int imageCount, int regionCount)
            {
                if (HistoryLimits.Read(data) != imageCount || HistoryLimits.Read(data, true) != regionCount)
                    throw new IOException("Unexpected history or region retention limit");
            }

            Expect(100, 100);
            foreach (var broken in new[] {
                "<Preferences><HistoryLimit>100000</HistoryLimit></Preferences>",
                "<Preferences><HistoryLimit>0</HistoryLimit><HistoryLimit>1</HistoryLimit></Preferences>",
                "<Preferences><HistoryLimit><count>2</count></HistoryLimit></Preferences>",
                "<!DOCTYPE Preferences><Preferences/>", "<broken>"
            })
            {
                File.WriteAllText(xml, broken);
                try { HistoryLimits.Read(data); }
                catch (Exception e) when (e is InvalidDataException or XmlException) { continue; }
                throw new IOException("Corrupt legacy preference accepted");
            }
            const string original = "<Preferences><HistoryLimit> 72 </HistoryLimit><RegionHistoryLimit>63</RegionHistoryLimit></Preferences>";
            File.WriteAllText(xml, original);
            Expect(72, 63);
            foreach (string invalid in new[] { "1\0", "-1", "+1", "", "12.0", new string('0', 33) })
            {
                File.WriteAllText(images, invalid);
                try { HistoryLimits.Read(data); }
                catch (InvalidDataException) { continue; }
                throw new IOException("Corrupt override was ignored");
            }
            HistoryLimits.Write(data, 0);
            Expect(0, 63);
            HistoryLimits.Write(data, 99999, true);
            Expect(0, 99999);
            foreach (int invalid in new[] { -1, 100000 })
            {
                try { HistoryLimits.Write(data, invalid); }
                catch (ArgumentOutOfRangeException) { continue; }
                throw new IOException("Invalid retention limit was saved");
            }
            if (File.ReadAllText(images) != "0" || File.ReadAllText(regions) != "99999" ||
                File.ReadAllText(xml) != original) throw new IOException("Retention settings changed unexpectedly");

            var blocked = directory.CreateSubdirectory("blocked");
            blocked.CreateSubdirectory("history-limit.txt");
            bool failed = false;
            try { HistoryLimits.Write(blocked.FullName, 2); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; }
            if (!failed || blocked.EnumerateFiles().Any() || !Directory.Exists(Path.Combine(blocked.FullName, "history-limit.txt")))
                throw new IOException("Failed override replacement changed the destination or left a temp file");
        }
        finally { directory.Delete(recursive: true); }
    }
}
