using Avalonia;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using SkiaSharp;

namespace FlyPin.Desktop;

internal sealed record PinDocument(byte[] Original, PinMark[] Marks, bool Hidden,
    PinTransform Effects, double Zoom, bool HasRetake = false)
{
    internal sealed record State(PinMark[] Marks,bool Hidden,PinTransform Effects,double Zoom);
}

internal sealed partial record LegacyReview
{
    // Keep a flattened baseline for history exports and retakes. Only the pin
    // editor opens the unredacted layers, which are explicitly identified.
    private static PinDocument ReadLayers(ZipArchive zip)
    {
        var raw = Read(zip,"original.png",144*1024*1024);
        using var codec = SKCodec.Create(new MemoryStream(raw));
        if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Png)
            throw new InvalidDataException("贴图原图格式异常。");
        var size = new PixelSize(codec.Info.Width,codec.Info.Height);
        DesktopCapture.CheckImageSize(size.Width,size.Height);
        PinDocument.State? state;
        try { state = JsonSerializer.Deserialize<PinDocument.State>(Read(zip,"pin.json",8*1024*1024)); }
        catch (JsonException e) { throw new InvalidDataException("贴图编辑数据损坏。",e); }
        if (state == null || !FlyPin.Core.AnnotationData.ValidLayers(state.Marks, size.Width, size.Height) ||
            state.Effects is not { Rotation: >=0 and <=3, Brightness: >=-10 and <=10 } ||
            state.Effects.Crop is { } crop && !crop.Fits(state.Effects.Oriented(size)) ||
            !double.IsFinite(state.Zoom) || state.Zoom <= 0 || state.Zoom > 8)
            throw new InvalidDataException("贴图尺寸、效果或标注超出范围。");
        using var decoded = new SKBitmap(codec.Info);
        if (codec.GetPixels(decoded.Info,decoded.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("贴图原图不完整。");
        PinWindow.CheckInkSize(state.Marks);
        return new(raw,state.Marks,state.Hidden,state.Effects,state.Zoom);
    }

    internal static PinDocument OpenPin(string path,bool retake)
    {
        using var zip = Open(path);
        var info = Metadata(zip);
        if (!retake && info.Element("PinVersion") != null) return ReadLayers(zip);
        var data = Decode(zip,info,retake);
        return new(data.Png,data.Marks,false,default,0,data.HasRetake);
    }

    internal static byte[] EncodePin(byte[] preview,PinDocument document)
    {
        byte[] state = JsonSerializer.SerializeToUtf8Bytes(new PinDocument.State(document.Marks,
            document.Hidden,document.Effects,document.Zoom));
        if (state.Length > 8*1024*1024 || preview.Length > 144*1024*1024 || document.Original.Length > 144*1024*1024)
            throw new IOException("可编辑贴图超出大小限制。");
        using var result = new MemoryStream();
        using (var archive = new ZipArchive(result,ZipArchiveMode.Create,true))
        {
            var xml = new XElement("ReviewInfo",new XElement("Captured",DateTime.Now),
                new XElement("Note","可编辑贴图"),new XElement("Marks"),new XElement("PinVersion",1));
            using (var stream = archive.CreateEntry("review.xml").Open()) xml.Save(stream);
            void Put(string name,byte[] bytes)
            {
                using var entry = archive.CreateEntry(name,CompressionLevel.NoCompression).Open();
                entry.Write(bytes);
            }
            Put("baseline.png",preview);
            Put("original.png",document.Original);
            Put("pin.json",state);
        }
        result.Position = 0;
        using var check = new ZipArchive(result,ZipArchiveMode.Read,true);
        Metadata(check);
        ReadLayers(check);
        return result.ToArray();
    }
}
