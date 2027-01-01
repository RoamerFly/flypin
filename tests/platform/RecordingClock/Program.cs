using FlyPin.Desktop;

var time = new ManualTime();
var clock = new RecordingClock(time);
void Expect(string text)
{
    if (clock.Display() != text) throw new Exception($"Expected {text}, got {clock.Display()}");
}

Expect("00:00:00");
for (int clip = 1; clip <= 12; clip++)
{
    clock.Start();
    time.Advance(750);
    clock.Pause($"PAUSED {clip} {clip * 13}");
    time.Advance(20_000);
    if (clock.Elapsed.Ticks != clip * 13L * TimeSpan.TicksPerSecond / 12)
        throw new Exception("Paused duration must match frame count");
}
Expect("00:00:13");
clock.Start();
time.Advance(1500);
Expect("00:00:14");
foreach (var message in new[] { "PAUSED", "PAUSED 13 -1", "PAUSED 13 156", "PAUSED 15 180", "PAUSED 13 2147483648" })
{
    try { clock.Pause(message); throw new Exception("Accepted invalid acknowledgement"); }
    catch (IOException) { Expect("00:00:14"); }
}
clock.Pause("PAUSED 13 1080000");
Expect("25:00:00");
Console.WriteLine("PASS 12 short clips, idle gaps, invalid replies and 25-hour display");

sealed class ManualTime : TimeProvider
{
    private long ticks;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => ticks;
    internal void Advance(long milliseconds) => ticks += milliseconds;
}
