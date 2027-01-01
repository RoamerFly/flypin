using Avalonia;
using Avalonia.Media.Imaging;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;

// Exercise only the actual package's conversion and its Avalonia PNG encoder.
// No editor window, hotkey registration, user profile or clipboard.
static class PreviewPixels
{
    [STAThread]
    static int Main(string[] args)
    {
        AppBuilder.Configure<Application>().UsePlatformDetect().SetupWithoutStarting();
        var assembly = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "FlyPin.Save.dll"));
        var method = assembly.GetType("FlyPin.Desktop.SaveWindow", true).GetMethod(
            "CopyPreview", BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(SKBitmap) }, null)
            ?? throw new MissingMethodException("SaveWindow.CopyPreview(SKBitmap)");
        var outcomes = new List<object>();
        bool failed = false;
        foreach (var name in args[1..])
        {
            var spec = name.Split('-');
            var color = Enum.Parse<SKColorType>(spec[0]);
            var alpha = Enum.Parse<SKAlphaType>(spec[1]);
            SKColor[] sample = [
                new(249,64,11,255), new(8,122,220,255), new(128,64,32,128),
                new(33,66,99,85), new(0,0,0,0), new(255,0,0,128)
            ];
            using var parent = new SKBitmap(8,4,color,alpha);
            for (int i=0; i<sample.Length; ++i)
                parent.SetPixel(1+i%3,1+i/3,sample[i]);
            using var source = new SKBitmap();
            if (!parent.ExtractSubset(source, SKRectI.Create(1,1,3,2)) ||
                source.ColorType!=color || source.AlphaType!=alpha || source.RowBytes<=12)
                throw new IOException("Wrong source layout");
            using var bitmap = (Bitmap)method.Invoke(null, new object[] {source});
            using var stream = new MemoryStream();
            bitmap.Save(stream, new PngBitmapEncoderOptions());
            using var pixels = SKBitmap.Decode(stream.ToArray());
            if (pixels.Width!=3 || pixels.Height!=2) throw new IOException("Size changed");
            var comparisons = new List<object>();
            int errors = 0;
            for (int i=0; i<sample.Length; ++i)
            {
                int x=i%3, y=i/3;
                var input = source.GetPixel(x,y);
                var result = pixels.GetPixel(x,y);
                comparisons.Add(new { x,y, expected=input.ToString(), actual=result.ToString() });
                if (input!=result) errors++;
            }
            outcomes.Add(new { name, stride=source.RowBytes, errors, comparisons });
            failed |= errors>0;
        }
        if (outcomes.Count==0) throw new IOException("No cases");
        File.WriteAllText(args[0], JsonSerializer.Serialize(outcomes, new JsonSerializerOptions {WriteIndented=true}));
        return failed ? 1 : 0;
    }
}
