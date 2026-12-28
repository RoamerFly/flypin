using System.Xml.Linq;
using Avalonia;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed partial record LegacyReview
{
    // ReviewInfo/Marks follows the original XML names. Additional attributes
    // preserve fractional coordinates and the newer freehand highlighter.
    internal static XElement WriteMark(PinMark mark)
    {
        string kind = mark.Tool switch
        {
            PinTool.Magnify => "magnify", PinTool.Spotlight => "spotlight", PinTool.Ignore => "ignore",
            PinTool.Box => "box", PinTool.Ellipse => "ellipse", PinTool.Arrow => "arrow",
            PinTool.Pen or PinTool.Highlight => "pen", PinTool.HighlightBox => "highlight",
            PinTool.Polyline => "polyline", PinTool.Curve => "curve", PinTool.Cover => "cover",
            PinTool.Watermark => "watermark", PinTool.Text => "text", PinTool.Number => "number",
            PinTool.Mosaic => "mosaic", _ => throw new InvalidDataException("无法保存该标注类型。")
        };
        static XElement Point(string name,MarkPoint value)
        {
            int x = (int)Math.Round(value.X), y = (int)Math.Round(value.Y);
            return new(name, value.X == x ? null : new XAttribute("fx",value.X),
                value.Y == y ? null : new XAttribute("fy",value.Y), new XElement("X",x),new XElement("Y",y));
        }
        var xml = new XElement("Mark", mark.Tool == PinTool.Highlight ? new XAttribute("highlighter",true) : null,
            new XElement("Kind",kind),new XElement("ColorArgb",unchecked((int)mark.Color)),new XElement("CustomFill",true),
            new XElement("Width",mark.Width),Point("A",mark.Points[0]),Point("B",mark.Points[^1]));
        if (mark.Tool is PinTool.Pen or PinTool.Highlight or PinTool.Polyline or PinTool.Curve)
            xml.Add(new XElement("Stroke",mark.Points.Select(p => Point("Point",p))));
        if (mark.Tool == PinTool.Mosaic) xml.Add(new XElement("BlockSize",mark.Width));
        if (mark.Tool == PinTool.Arrow) xml.Add(new XElement("ArrowStyle",mark.ArrowStyle));
        if (mark.Tool == PinTool.Magnify) xml.Add(new XElement("Magnification",mark.Factor));
        if (mark.Label is { } label)
            xml.Add(new XElement("Text",label.Text), new XElement("TextSize",label.EffectiveSize),
                new XElement("NumberSize",label.Size), new XElement("NumberOrientation",label.Orientation),
                new XElement("NumberShape",label.Shape), new XElement("NumberStyle",label.Style),
                new XElement("OpacityPercent",label.Opacity));
        return xml;
    }

    internal static string BaselinePath => System.IO.Path.Combine(Portable.Data, "baseline.flypin");

    internal static async Task SaveBaseline(ReviewSeed seed,byte[]? retake, CancellationToken cancel)
    {
        var path = BaselinePath;
        var folder = Portable.Data;
        Directory.CreateDirectory(folder);
        using var writer = await AcquireWriter(path,cancel);
        if (new FileInfo(path).LinkTarget != null || Directory.Exists(path))
            throw new IOException("本机基准不能是链接或目录。");
        // Write and read back both layers before replacing the last good slot.
        var fresh = WriteArchive(folder,DateTime.Now,seed.Info,seed.Baseline,retake,cancel);
        try
        {
            var check = fresh.Seed();
            if (check.Size != seed.Size) throw new IOException("基准尺寸不一致。");
            if (retake != null)
            {
                var after = Load(fresh.Path,true);
                using var codec = SKCodec.Create(new MemoryStream(after.Png));
                if (codec.Info.Width != seed.Size.Width || codec.Info.Height != seed.Size.Height)
                    throw new IOException("复拍与基准尺寸不一致。");
            }
            cancel.ThrowIfCancellationRequested();
            if (File.Exists(path) && !File.Exists(path + ".bak")) File.Copy(path,path + ".bak",false);
            File.Move(fresh.Path,path,true);
        }
        finally { File.Delete(fresh.Path); }
    }

    internal (ReviewSeed Seed,PinMark[] Marks,byte[]? After) WorkbenchData()
    {
        Verify();
        using var zip = Open(Path);
        var info = Metadata(zip);
        var before = Decode(zip,info,false);
        using var codec = SKCodec.Create(new MemoryStream(before.Png));
        byte[]? after = before.HasRetake ? Decode(zip,info,true).Png : null;
        info.Elements("AutomaticFile").Remove();
        info.Elements("PinVersion").Remove();
        return (new(info,before.Png,new PixelSize(codec.Info.Width, codec.Info.Height)), before.Marks, after);
    }
}
