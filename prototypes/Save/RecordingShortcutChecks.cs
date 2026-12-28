using SkiaSharp;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Pure command simulation. Never reads a desktop keyboard or sends events.
    private static void CheckRecordingCommands(string folder)
    {
        using var report = new StreamWriter(Path.Combine(folder,"shortcut-cues.txt")) { AutoFlush = true };
        var commands = new RecordingShortcutCues();
        void Check(bool success, string message)
        {
            if (!success) throw new IOException(message);
            report.WriteLine("PASS " + message);
        }
        string? Simulate(string? key, bool ctrl = false, bool shift = false, bool alt = false,
            bool mac = false, bool inArea = true)
        {
            return commands.Next(inArea,mac,ctrl,shift,alt,candidate =>
            {
                if (!inArea || candidate.Text.Length == 1 && (!ctrl || alt) ||
                    candidate.Text == "Space" && !ctrl && !alt)
                    throw new IOException("Non-command state requested");
                return key == candidate.Text;
            });
        }
        Check(Simulate("Enter") == null && Simulate("Enter") == null,"starting with held key is silent");
        Check(Simulate("A") == null && Simulate("Space") == null && Simulate("A",true,false,true) == null &&
            Simulate("B",true) == null,"text, plain space, AltGr and unlisted combos excluded");
        Check(Simulate("Z",true,true) == "Ctrl + Shift + Z" && Simulate("Z",true,true) == null,
            "Ctrl+Shift+Z once until key up");
        Check(Simulate("C",true,inArea:false) == null && Simulate("C",true) == null &&
            Simulate(null) == null && Simulate("C",true) == "Ctrl + C","foreground gate and re-entry");
        commands.Reset();
        Check(Simulate("F1") == null && Simulate("Esc") == "Esc" && Simulate("Page Down") == "Page Down",
            "pause resets, navigation keys still shown");
        var label = Simulate("V",true,mac:true);
        Check(label == "Cmd + V","macOS command modifier");
        using var image = SKBitmap.Decode(RecordingCuePainter.Paint(320,160,null,null,false,label));
        Check(image.Pixels.Any(p => p.Alpha > 0),"rendered shortcut has visible pixels");
    }
}
