using FlyPin.Core;

internal static class RecordingInkChecks
{
    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("FlyPin 录屏标注-");
        try
        {
            var dir = new DirectoryInfo(Path.Combine(root.FullName, "session"));
            var track = new RecordingInkTimeline(dir.FullName, () => [0]);
            void Check(params (int Frame, int Value)[] expected)
            {
                var inputs = RecordingInkTimeline.RecoveryInputs(dir).OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
                if (inputs.Length != expected.Length) throw new IOException("Overlay input count mismatch");
                for (int i = 0; i < inputs.Length; i++)
                    if (inputs[i].Name != $"ink-{expected[i].Frame:D10}.png" ||
                        File.ReadAllBytes(inputs[i].FullName).Single() != expected[i].Value)
                        throw new IOException("Wrong overlay time or content");
            }
            track.Publish(0, [9]);
            track.Publish(0, [2]);
            if (Directory.Exists(dir.FullName)) throw new IOException("Created a session before starting");
            dir.Create();
            track.Attach();
            track.Publish(7, [3]);
            track.Publish(8, [4]);
            track.Publish(9, [5]);
            track.Pause(8);
            Check((0, 2), (7, 3), (8, 5));
            track.Publish(8, [6]);
            Check((0, 2), (7, 3), (8, 6));
            File.WriteAllText(Path.Combine(dir.FullName, "unowned.txt"), "keep");
            track.RemoveWrittenFiles();
            if (dir.GetFiles().Single().Name != "unowned.txt") throw new IOException("Unexpected cleanup");
            track.Publish(3, [7]);
            Check((0, 0), (3, 7));
            File.Delete(Path.Combine(dir.FullName, "ink-0000000000.png"));
            try { RecordingInkTimeline.RecoveryInputs(dir); }
            catch (IOException) { return; }
            throw new IOException("Accepted a partial recording track without frame zero");
        }
        finally { root.Delete(true); }
    }
}
