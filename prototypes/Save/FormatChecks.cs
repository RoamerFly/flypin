namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private void VerifyQuickOutput(string output)
    {
        var when = new DateTime(2026,12,28,4,5,6);
        var options = new QuickOptions(output,"图_$yyyyMMdd$_%width%x%height%_$$%%.png",false,true);
        if (options.Name(42,7,when) != "图_20261228_42x7_$%.png") throw new IOException("Quick template");
        foreach (string bad in new[] { "../a.png", @"a\b.png","CON.jpg","%wrong%.tiff","a.pdf","$yyyy.png","a:.png" })
        {
            try { (options with { Template = bad }).Name(42,7,when); }
            catch (IOException) { continue; }
            throw new IOException("Accepted unsafe template "+bad);
        }
        int w = source!.Height, h = source.Width;
        var spec = new PreviewSpec(w,h,1,"",92,false,true);
        foreach (string suffix in new[] { ".png",".jpeg",".bmp",".tiff",".gif" })
        {
            var current = options with { Template = "quick"+suffix };
            string path = ExportQuick(source,spec,current,when);
            var original = File.ReadAllBytes(path);
            string second = ExportQuick(source,spec,current,when);
            if (Path.GetFileName(second) != "quick_1"+suffix || !File.ReadAllBytes(path).SequenceEqual(original))
                throw new IOException("Quick suffix or existing contents changed");
            File.WriteAllText(path,"replace");
            if (ExportQuick(source,spec,current with { Overwrite = true },when) != path ||
                !File.ReadAllBytes(path).SequenceEqual(original)) throw new IOException("Quick replacement");
        }
    }

    internal void VerifyFormats(string output)
    {
        Folder.Text = output;
        Rotate(null, new Avalonia.Interactivity.RoutedEventArgs());
        VerifyQuickOutput(output);
        foreach (string extension in Extensions)
        {
            Format.SelectedIndex = Array.IndexOf(Extensions, extension);
            if (!Save.IsEnabled || encoded == null || JpegOptions.IsVisible != (extension == ".jpg"))
                throw new IOException($"Unavailable format {extension} {Message.Text}");
            Stem.Text = extension == ".tif" ? "旋转.TIFF" : "旋转.JPEG";
            string path = WriteImage();
            if (Path.GetFileName(path) != "旋转" + extension || !File.ReadAllBytes(path).SequenceEqual(encoded))
                throw new IOException("Saved bytes or suffix did not match preview");
            var reopened = new SaveWindow();
            try
            {
                reopened.Show();
                if (extension == ".tif")
                {
                    reopened.LoadImage(path);
                    reopened.Stem.Text = "再次保存";
                    if (!File.ReadAllBytes(reopened.WriteImage()).SequenceEqual(encoded))
                        throw new IOException("TIFF alpha changed after reopening");
                    using var truncated = new MemoryStream(encoded, 0, encoded.Length - 1);
                    try
                    {
                        using var invalid = RasterExport.ReadTiff(truncated);
                        throw new InvalidOperationException("Truncated TIFF opened");
                    }
                    catch (IOException) { }
                }
                if (reopened.Format.SelectedIndex != Format.SelectedIndex ||
                    reopened.JpegOptions.IsVisible != JpegOptions.IsVisible)
                    throw new IOException("Lost format after reopen");
            }
            finally { reopened.Close(); }
            if (extension != ".jpg") continue;
            foreach (int quality in new[] { 1, 100 })
            {
                Stem.Text = "质量" + quality;
                JpegQuality.Value = quality;
                WriteImage();
            }
        }
    }
}
