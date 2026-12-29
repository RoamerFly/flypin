using Avalonia;

namespace FlyPin.Desktop;

internal static class ScrollDriverChecks
{
    private sealed class Counter : IScrollWheel
    {
        public int Steps;
        public bool Disposed;
        public void Dispose() => Disposed = true;
        public void Step(bool horizontal, int direction)
        {
            if (Disposed || !horizontal || direction != -1) throw new IOException("Unexpected scroll command");
            Steps++;
        }
    }

    public static async Task<int> Main()
    {
        var area = new PixelRect(-1440, -90, 1440, 900);
        var size = new PixelSize(2880,1800);
        var box = new PixelRect(80, 100, 600, 400);
        if (ScrollDriver.Center(area, size, box) != new PixelPoint(-1250, 60))
            throw new IOException("Wrong mixed-scale center");
        var wheel = new Counter();
        using var cancel = new CancellationTokenSource();
        using (var session = new ScrollDriver(area, size, box, null, true, -1, cancel.Token, wheel))
        {
            int[] shifts = [0, 0, -20, 0, 0, 0];
            foreach (int shift in shifts)
            {
                await session.Step();
                if ((session.Observe(shift) != null) != (wheel.Steps == 6))
                    throw new IOException("Did not stop after three unchanged frames");
            }
            await session.Step();
            if (session.Observe(12) != null || session.Observe(null) == null)
                throw new IOException("Unexpected stop on rollback or missing stop on alignment failure");
            cancel.Cancel();
            try { await session.Step(); throw new IOException("Sent after cancellation"); }
            catch (OperationCanceledException) { }
        }
        if (!wheel.Disposed || wheel.Steps != 7) throw new IOException("Scroll session not closed");
        var temp = Directory.CreateTempSubdirectory("FlyPin-Long-");
        try
        {
            File.WriteAllText(Path.Combine(temp.FullName, "settings.xml"),
                "<Preferences><LongHorizontal>true</LongHorizontal><LongIncludeCursor>false</LongIncludeCursor></Preferences>");
            var prefs = LongCaptureSettings.Read(temp.FullName);
            if (prefs != new LongCaptureSettings(true,false,false,true)) throw new IOException("Lost old long preferences");
            LongCaptureSettings.Defaults.Store(temp.FullName);
            if (LongCaptureSettings.Read(temp.FullName) != LongCaptureSettings.Defaults)
                throw new IOException("Could not reset long preferences");
        }
        finally { temp.Delete(true); }
        Console.WriteLine("PASS synthetic wheel, reverse, idle stop, cancellation, mixed scale and long capture preferences");
        return 0;
    }
}
