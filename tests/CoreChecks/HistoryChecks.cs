using FlyPin.Core;

internal static class HistoryChecks
{
    internal static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("FlyPin-选区-");
        try
        {
            var data = directory.FullName;
            var old = Path.Combine(data, "capture-regions.txt");
            var path = Path.Combine(data, RegionHistoryStore.FileName);
            const string original = "bad\n2147483640,0,20,30\n-150,40,80,24\n-150,40,80,24\n0,0,50,60,extra\n";
            File.WriteAllText(old, original);
            var store = new RegionHistoryStore(data);
            var first = new StoredRegion(new(-150, 40, 80, 24));
            var portal = new StoredRegion(new(10, 0, 40, 20), "portal:0:0:640:480:640:480", "1:40:20");
            if (!store.Read(10).SequenceEqual([first]) || File.Exists(path))
                throw new IOException("Legacy regions must be imported read-only");

            store.Remember(portal, 2);
            store.Remember(first, 2);
            store.Remember(first, 2);
            if (!store.Read(2).SequenceEqual([first, portal]) ||
                !File.ReadAllLines(path).SequenceEqual(["-150,40,80,24", "10,0,40,20,portal:0:0:640:480:640:480,1:40:20"]))
                throw new IOException("Region order, shape or scope changed");

            store.Remember(portal, 0);
            if (store.Read(0).Any() || store.Read(1).Single() != first)
                throw new IOException("Disabled region history changed");
            store.Remember(portal, 1);
            if (store.Read(2).Single() != portal) throw new IOException("Region limit ignored");

            foreach (var bad in new[] { "1,2,3,4,,invalid", "1,2,3,4,,1:40:20,future" })
            {
                var content = "-150,40,80,24\n" + bad + "\n";
                File.WriteAllText(path, content);
                if (store.Read(10).Single() != first) throw new IOException("Bad region was accepted");
                try { store.Remember(portal, 1); throw new IOException("Unknown region record overwritten"); }
                catch (InvalidDataException) { }
                if (File.ReadAllText(path) != content || directory.EnumerateFiles("*.tmp").Any())
                    throw new IOException("Failed save changed region files");
            }
            store.Clear();
            if (store.Read(10).Any() || File.ReadAllText(path) != "" || File.ReadAllText(old) != original)
                throw new IOException("Clear lost or re-imported the old profile");
        }
        finally { directory.Delete(recursive: true); }
    }
}
