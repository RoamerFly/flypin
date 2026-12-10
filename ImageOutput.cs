using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;

internal static class ImageOutput
{
    internal const string DefaultName="FlyPin_$yyyy-MM-dd_HH-mm-ss$.png";
    static readonly Regex tokens=new Regex(@"\$([^$]*)\$|%([^%]*)%|[$%]");
    internal static string Folder(string folder)
    {
        if(string.IsNullOrWhiteSpace(folder)) return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,folder));
    }
    internal static string Name(string template,Size size,DateTime time)
    {
        if(string.IsNullOrWhiteSpace(template)) throw new InvalidDataException("请填写保存文件名。");
        string name=tokens.Replace(template,m=>{
            if(m.Value=="$$") return "$";
            if(m.Value=="%%") return "%";
            if(m.Groups[1].Success) return time.ToString(m.Groups[1].Value,CultureInfo.InvariantCulture);
            switch(m.Value)
            {
                case "%width%": return size.Width.ToString(CultureInfo.InvariantCulture);
                case "%height%": return size.Height.ToString(CultureInfo.InvariantCulture);
                case "%uuid%": return Guid.NewGuid().ToString("N");
                default: throw new InvalidDataException("无法识别文件名变量："+m.Value);
            }
        });
        if(name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || name.TrimEnd(' ','.')!=name ||
            Regex.IsMatch(name,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",RegexOptions.IgnoreCase) ||
            string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name)))
            throw new InvalidDataException("请输入有效的文件名，文件夹请在目录栏填写。");
        Format(name);
        return name;
    }
    static ImageFormat Format(string file)
    {
        switch(Path.GetExtension(file).ToLowerInvariant())
        {
            case ".png": return ImageFormat.Png;
            case ".jpg": case ".jpeg": return ImageFormat.Jpeg;
            case ".bmp": return ImageFormat.Bmp;
            case ".gif": return ImageFormat.Gif;
            case ".tiff": case ".tif": return ImageFormat.Tiff;
            default: throw new InvalidDataException("请选择 PNG、JPEG、BMP、TIFF 或 GIF 扩展名。");
        }
    }
    internal static string QuickSave(Bitmap image,Preferences prefs)
    {
        return SaveFile(image,Folder(prefs.QuickFolder),prefs.QuickName,prefs.QuickOverwrite);
    }
    internal static void SavePng(Bitmap image,string path)
    {
        string temp=Path.Combine(Path.GetDirectoryName(path),".flypin-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            image.Save(temp,ImageFormat.Png);
            if(File.Exists(path)) File.Replace(temp,path,null);
            else File.Move(temp,path);
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    internal static string SaveFile(Bitmap image,string dir,string template,bool overwrite)
    {
        string name=Name(template,image.Size,DateTime.Now);
        Directory.CreateDirectory(dir);
        string stem=Path.GetFileNameWithoutExtension(name),ext=Path.GetExtension(name);
        string temp=Path.Combine(dir,".flypin-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                image.Save(stream,Format(name));
            for(int i=0;;i++)
            {
                string dest=Path.Combine(dir,i==0 ? name : stem+"_"+i+ext);
                try {File.Move(temp,dest); return dest;}
                catch(IOException ex)
                {
                    int code=ex.HResult & 65535;
                    if(code!=80 && code!=183) throw;
                    if(overwrite){File.Replace(temp,dest,null);return dest;}
                }
            }
        }
        finally {if(File.Exists(temp)) File.Delete(temp);}
    }
    internal static bool Print(Form owner,Bitmap image)
    {
        using(var doc=new PrintDocument {DocumentName="FlyPin 截图",OriginAtMargins=true})
        using(var dialog=new PrintDialog {Document=doc,UseEXDialog=true,AllowPrintToFile=false})
        {
            doc.DefaultPageSettings.Margins=new Margins(50,50,50,50);
            doc.DefaultPageSettings.Landscape=image.Width>image.Height;
            doc.PrintPage+=(s,e)=>{
                // Graphics is already in the selected orientation and relative to the margins.
                // Some drivers report PageSettings.PrintableArea in portrait coordinates.
                var area=RectangleF.Intersect(new RectangleF(0,0,e.MarginBounds.Width,e.MarginBounds.Height),
                                              e.Graphics.VisibleClipBounds);
                float scale=Math.Min((float)area.Width/image.Width,(float)area.Height/image.Height);
                if(scale<=0) throw new InvalidOperationException("可打印区域为空，请更换纸张或打印机。");
                float w=image.Width*scale,h=image.Height*scale;
                var rect=new RectangleF(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h);
                e.Graphics.FillRectangle(Brushes.White,rect);
                e.Graphics.DrawImage(image,rect);
                e.HasMorePages=false;
            };
            if(dialog.ShowDialog(owner)!=DialogResult.OK) return false;
            doc.Print(); return true;
        }
    }
}
