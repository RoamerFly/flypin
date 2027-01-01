using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;

static class ComponentSmoke
{
    static void Require(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    static int Main(string[] args)
    {
        try { Check(args); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    static string ReadSample(Type type, Font font, bool page = false)
    {
        using (font)
        using (var image = page ? new Bitmap(360, 230) : new Bitmap(480, 120))
        using (var graphics = Graphics.FromImage(image))
        {
            graphics.Clear(Color.White);
            if (page)
            {
                for (int y = 3; y < image.Height; y += 54)
                    graphics.DrawString("截图验证  " + y, font, Brushes.Black, 26, y);
            }
            else graphics.DrawString("截图验证", font, Brushes.Black, 25, 20);
            var read = type.Assembly.GetType("Recognition", true).GetMethod("Read");
            return (string)read.Invoke(null, new object[] { image, false });
        }
    }

    static FileStream OpenForDamage(string path)
    {
        // Windows can briefly retain the image mapping after the baseline OCR process exits.
        for (int attempt = 0; ; attempt++)
        {
            try { return File.Open(path, FileMode.Open, FileAccess.ReadWrite); }
            catch (IOException ex)
            {
                if ((ex.HResult & 65535) != 32 || attempt >= 40) throw;
                System.Threading.Thread.Sleep(100);
            }
        }
    }

    static void CheckTable(Type type)
    {
        using (var image = new Bitmap(485, 128))
        using (var graphics = Graphics.FromImage(image))
        using (var font = new Font("Arial", 24))
        {
            graphics.Clear(Color.White);
            for (int x = 2; x <= 482; x += 160) graphics.DrawLine(Pens.Black, x, 2, x, 122);
            for (int y = 2; y <= 122; y += 60) graphics.DrawLine(Pens.Black, 2, y, 482, y);
            var values = new[] { "120", "350", "814", "720", "560", "948" };
            for (int i = 0; i < values.Length; i++)
                graphics.DrawString(values[i], font, Brushes.Black, 15 + 160 * (i % 3), 10 + 60 * (i / 3));
            var read = type.Assembly.GetType("Recognition", true).GetMethod("Read");
            var text = (string)read.Invoke(null, new object[] { image, true });
            Require(text.Replace("\r", "").Replace(" ", "") == "120\t350\t814\n720\t560\t948", "table: " + text);
            Console.WriteLine("PASS: six numeric table cells");
        }
    }

    static void Check(string[] args)
    {
        Directory.SetCurrentDirectory(AppDomain.CurrentDomain.BaseDirectory);
        var type = Assembly.LoadFrom("FlyPin.exe").GetType("ComponentRepair", true);
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        Func<Dictionary<string, string>> inspect = () =>
            (Dictionary<string, string>)type.GetMethod("Inspect", flags).Invoke(null, null);
        Action<string> repair = zip => type.GetMethod("Restore", flags).Invoke(null, new object[] { zip });
        Require(inspect().Count == 0, "pristine package");
        string baseline = ReadSample(type, new Font("Microsoft YaHei", 42));
        const string exe = "env/bin/ffmpeg.exe", model = "env/ocr/models/chi_sim.traineddata",
                     node = "env/bin/node.exe", data = "env/data/component-fixture.txt";
        File.WriteAllText(data, "unchanged");
        File.Delete(exe);
        File.WriteAllText(model, "broken");
        using (var stream = OpenForDamage(node))
        {
            stream.Position = 60;
            int pe = new BinaryReader(stream).ReadInt32();
            stream.Position = pe + 4;
            new BinaryWriter(stream).Write((ushort)0x14c);
        }
        var missing = inspect();
        Require(missing.Count == 3 && missing.ContainsKey(exe) && missing.ContainsKey(model) &&
                missing.ContainsKey(node), "mixed damage");
        using (var original = new ZipArchive(File.OpenRead(args[0])))
        using (var bad = new ZipArchive(File.Create("bad.zip"), ZipArchiveMode.Create))
        {
            using (var input = original.GetEntry(exe).Open())
            using (var output = bad.CreateEntry(exe, CompressionLevel.NoCompression).Open())
                input.CopyTo(output);
            bad.CreateEntry(node).Open().Dispose();
        }
        try { repair("bad.zip"); throw new Exception("accepted damaged archive"); }
        catch (TargetInvocationException ex) { Require(ex.InnerException is InvalidDataException, "bad archive"); }
        Require(!File.Exists(exe) && inspect().Count == 3, "partial installation");
        repair(args[0]);
        Require(inspect().Count == 0 && File.ReadAllText(data) == "unchanged", "repair");
        Require(Directory.GetFiles("env", "*.part", SearchOption.AllDirectories).Length == 0, "temp cleanup");
        Require(ReadSample(type, new Font("Microsoft YaHei", 42)) == baseline, "OCR regression after repair");
        Require(baseline.Replace(" ", "") == "截图验证", "42 pt OCR: " + baseline);
        foreach (int pt in new[] { 12, 16, 24 })
        {
            var font = pt == 24 ? new Font("Microsoft YaHei UI", pt, FontStyle.Bold) : new Font("Microsoft YaHei", pt);
            string line = ReadSample(type, font);
            Require(line.Replace(" ", "") == "截图验证", pt + " pt OCR: " + line);
        }
        CheckTable(type);
        Require(Directory.GetFiles("env/temp", "flypin-ocr-*").Length == 0, "OCR file cleanup");
        Console.WriteLine("PASS: 12, 16, 24 and 42 pt single-line OCR and temporary file cleanup");
        string result = ReadSample(type, new Font("Microsoft YaHei UI", 24, FontStyle.Bold), true);
        Require(result.Replace(" ", "").Contains("截图验证"), "offline OCR: " + result);
        Console.WriteLine("PASS: offline Chinese OCR via repaired FlyPin runtime");
        Console.WriteLine("PASS: packaged repair, missing FFmpeg, x86 Node, damaged OCR model, invalid archive, data preservation");
    }
}
