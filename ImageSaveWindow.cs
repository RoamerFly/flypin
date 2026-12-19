using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Serialization;

public class ImageSaveHistory
{
    public string LastFolder = "", LastFormat = ".png";
    public List<string> Recent = new List<string>(), Favorites = new List<string>();
    static string FilePath { get { return Path.Combine(Portable.Data,"image-save.xml"); } }
    internal static ImageSaveHistory Load()
    {
        try {
            var options=new System.Xml.XmlReaderSettings { DtdProcessing=System.Xml.DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=65536 };
            using(var reader=System.Xml.XmlReader.Create(FilePath,options))
                return (ImageSaveHistory)new XmlSerializer(typeof(ImageSaveHistory)).Deserialize(reader);
        } catch { return new ImageSaveHistory(); }
    }
    internal void Remember(string folder,string format)
    {
        LastFolder=folder;LastFormat=format;
        Recent.RemoveAll(p=>string.Equals(p,folder,StringComparison.OrdinalIgnoreCase));
        Recent.Insert(0,folder);Recent=Recent.Take(6).ToList();
        Directory.CreateDirectory(Portable.Data);
        string temp=FilePath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var stream=File.Create(temp))new XmlSerializer(typeof(ImageSaveHistory)).Serialize(stream,this);
            if(File.Exists(FilePath))File.Replace(temp,FilePath,null);else File.Move(temp,FilePath);
        } finally {if(File.Exists(temp))File.Delete(temp);}
    }
}

internal sealed class ImageSaveWindow : AuroraWindow
{
    readonly Bitmap original;
    Bitmap edited;
    readonly SaveImagePreview preview=new SaveImagePreview();
    readonly TextBox folder=new TextBox {Name="saveFolder",AccessibleName="保存路径"},
                     filename=new TextBox {Name="saveFilename",AccessibleName="文件名"};
    readonly JadeSelect format=new JadeSelect("PNG","JPEG","BMP","TIFF","GIF","PDF"),
                        units=new JadeSelect("像素","百分比");
    readonly NumericUpDown width=new NumericUpDown {Name="saveWidth",Minimum=1,Maximum=100000},
                            height=new NumericUpDown {Name="saveHeight",Minimum=1,Maximum=100000},
                            quality=new NumericUpDown {Name="saveQuality",Minimum=1,Maximum=100,Value=90};
    readonly CheckBox aspect=new CheckBox {Text="锁定比例",Checked=true,AutoSize=true};
    readonly Label details=new Label {Dock=DockStyle.Fill,ForeColor=Aurora.Muted},
                   estimate=new Label {AutoSize=true,ForeColor=Aurora.Muted},
                   error=new Label {Dock=DockStyle.Fill,ForeColor=Aurora.ErrorInk};
    readonly FlowLayoutPanel places=new FlowLayoutPanel {Dock=DockStyle.Fill,AutoScroll=true};
    readonly SoftButton save=new SoftButton {Name="saveImage",Text="保存图片",Primary=true,Dock=DockStyle.Fill},
                        crop=new SoftButton {Text="裁剪",AutoSize=true};
    readonly Timer delay=new Timer {Interval=350};
    readonly ImageSaveHistory history;
    static readonly string[] extensions={".png",".jpg",".bmp",".tif",".gif",".pdf"};
    bool updating,busy,estimating;
    int revision;
    internal string SavedPath;

    internal static string Save(Form owner,Bitmap image,string initialFolder="",string name="")
    {
        using(var dialog=new ImageSaveWindow(image,initialFolder,name))
            return dialog.ShowDialog(owner)==DialogResult.OK ? dialog.SavedPath : null;
    }
    internal ImageSaveWindow(Bitmap image,string initialFolder,string name)
    {
        original=(Bitmap)image.Clone(); edited=(Bitmap)image.Clone(); history=ImageSaveHistory.Load();
        Text="保存图片";ClientSize=new Size(1060,720);MinimumSize=new Size(920,650);
        StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;
        var shell=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Padding=new Padding(20)};
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,350));
        Controls.Add(shell);
        var left=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=new Padding(0,0,20,0)};
        left.RowStyles.Add(new RowStyle(SizeType.Percent,100));left.RowStyles.Add(new RowStyle(SizeType.Absolute,46));left.RowStyles.Add(new RowStyle(SizeType.Absolute,28));
        shell.Controls.Add(left,0,0);left.Controls.Add(preview,0,0);preview.Dock=DockStyle.Fill;
        var tools=new FlowLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(0,5,0,0)};
        left.Controls.Add(tools,0,1);left.Controls.Add(details,0,2);
        Action<string,Action> tool=(text,action)=>{var b=new SoftButton {Text=text,AutoSize=true,Height=32};b.Click+=(s,e)=>action();tools.Controls.Add(b);};
        tool("右转",()=>Transform(RotateFlipType.Rotate90FlipNone));
        tool("翻转",()=>Transform(RotateFlipType.RotateNoneFlipX));
        tools.Controls.Add(crop);crop.Click+=(s,e)=>{
            if(!preview.Cropping){preview.Cropping=true;crop.Text="应用裁剪";details.Text="拖动选择要保留的区域，再点击应用裁剪。";preview.Focus();}
            else if(preview.Selection.Width>0 && preview.Selection.Height>0){
                var cut=edited.Clone(preview.Selection,PixelFormat.Format32bppArgb);ReplaceImage(cut);
            } else {preview.Cropping=false;crop.Text="裁剪";preview.Invalidate();}
        };
        tool("还原",()=>ReplaceImage((Bitmap)original.Clone()));
        tool("适应窗口",()=>{preview.Zoom=1;preview.Invalidate();});
        var right=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=13,Margin=Padding.Empty};
        foreach(int size in new[]{26,44,76,26,44,26,44,38,52,36,0,48,0})
            right.RowStyles.Add(size==0 ? new RowStyle(SizeType.Percent,50) : new RowStyle(SizeType.Absolute,size));
        shell.Controls.Add(right,1,0);
        right.Controls.Add(Caption("保存路径"),0,0);
        var pathRow=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
        pathRow.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,70));
        pathRow.Controls.Add(new JadeField(folder),0,0);
        var browse=new SoftButton {Text="更改",Dock=DockStyle.Fill};browse.Click+=(s,e)=>ChooseFolder(false);
        pathRow.Controls.Add(browse,1,0);right.Controls.Add(pathRow,0,1);
        right.Controls.Add(places,0,2);RenderPlaces();
        right.Controls.Add(Caption("文件名与格式"),0,3);
        var nameRow=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
        nameRow.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        nameRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));nameRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,110));
        nameRow.Controls.Add(new JadeField(filename),0,0);format.Dock=DockStyle.Fill;nameRow.Controls.Add(format,1,0);right.Controls.Add(nameRow,0,4);
        right.Controls.Add(Caption("调整大小（宽 × 高）"),0,5);
        var sizes=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,Margin=Padding.Empty};
        sizes.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        sizes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));sizes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));sizes.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,100));
        width.Dock=height.Dock=units.Dock=DockStyle.Fill;width.AccessibleName="输出宽度";height.AccessibleName="输出高度";
        sizes.Controls.Add(width,0,0);sizes.Controls.Add(height,1,0);sizes.Controls.Add(units,2,0);right.Controls.Add(sizes,0,6);
        right.Controls.Add(aspect,0,7);
        var qualityRow=new FlowLayoutPanel {Dock=DockStyle.Fill};qualityRow.Controls.Add(new Label {Text="JPEG 质量",AutoSize=true,Padding=new Padding(0,5,4,0)});
        qualityRow.Controls.Add(quality);quality.Width=72;right.Controls.Add(qualityRow,0,8);
        right.Controls.Add(estimate,0,9);right.Controls.Add(error,0,10);right.Controls.Add(save,0,11);
        var cancel=new SoftButton {Text="取消",DialogResult=DialogResult.Cancel,Dock=DockStyle.Top,Height=32};right.Controls.Add(cancel,0,12);CancelButton=cancel;
        AcceptButton=save;
        folder.Text=Directory.Exists(history.LastFolder) ? history.LastFolder : Directory.Exists(initialFolder) ? initialFolder : ImageOutput.Folder("");
        filename.Text=string.IsNullOrWhiteSpace(name)?"FlyPin_"+DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"):Path.GetFileNameWithoutExtension(name);
        int index=Array.IndexOf(extensions,history.LastFormat);format.SelectedIndex=index<0?0:index;
        format.SelectedIndexChanged+=(s,e)=>Changed();quality.ValueChanged+=(s,e)=>Changed();
        units.SelectedIndexChanged+=(s,e)=>ResetSize();
        width.ValueChanged+=(s,e)=>ChangeOutputSize(true);height.ValueChanged+=(s,e)=>ChangeOutputSize(false);
        aspect.CheckedChanged+=(s,e)=>ChangeOutputSize(true);
        delay.Tick+=async(s,e)=>{delay.Stop();await Estimate();};
        save.Click+=async(s,e)=>await SaveNow();
        FormClosing+=(s,e)=>{if(busy)e.Cancel=true;};
        Shown+=(s,e)=>{filename.Focus();filename.SelectAll();};
        ReplaceImage(edited);
    }
    static Label Caption(string text){return new Label {Text=text,Dock=DockStyle.Fill,ForeColor=Aurora.Muted,TextAlign=ContentAlignment.MiddleLeft};}
    void ChooseFolder(bool favorite)
    {
        using(var picker=new FolderBrowserDialog {SelectedPath=Directory.Exists(folder.Text)?folder.Text:""})
            if(picker.ShowDialog(this)==DialogResult.OK){folder.Text=picker.SelectedPath;
                if(favorite && !history.Favorites.Contains(folder.Text)){history.Favorites.Add(folder.Text);RenderPlaces();}}
    }
    void RenderPlaces()
    {
        foreach(Control child in places.Controls.Cast<Control>().ToArray())child.Dispose();
        var desktop=ImageOutput.Folder("");
        foreach(string path in new[]{desktop}.Concat(history.Favorites??new List<string>()).Concat(history.Recent??new List<string>()).Distinct(StringComparer.OrdinalIgnoreCase).Take(8)){
            string dest=path;
            var button=new SoftButton {Text=path==desktop?"桌面":Path.GetFileName(path.TrimEnd('\\','/')),AutoSize=true,Height=29,MaximumSize=new Size(160,29),AccessibleDescription=path};
            button.Click+=(s,e)=>folder.Text=dest;places.Controls.Add(button);
        }
        var add=new SoftButton {Text="添加目录",AutoSize=true,Height=29};add.Click+=(s,e)=>ChooseFolder(true);places.Controls.Add(add);
    }
    void Transform(RotateFlipType transform){var next=(Bitmap)edited.Clone();next.RotateFlip(transform);ReplaceImage(next);}
    void ReplaceImage(Bitmap next)
    {
        if(edited!=next)edited.Dispose();edited=next;preview.Image=edited;preview.Cropping=false;preview.Selection=Rectangle.Empty;preview.Zoom=1;
        crop.Text="裁剪";ResetSize();preview.Invalidate();
    }
    void ResetSize(){updating=true;width.Value=units.SelectedIndex==0?edited.Width:100;height.Value=units.SelectedIndex==0?edited.Height:100;updating=false;Changed();}
    void ChangeOutputSize(bool fromWidth)
    {
        if(updating)return;updating=true;
        if(aspect.Checked){
            if(units.SelectedIndex==1){if(fromWidth)height.Value=width.Value;else width.Value=height.Value;}
            else if(fromWidth)height.Value=Math.Max(1,Math.Min(height.Maximum,Math.Round(width.Value*edited.Height/edited.Width)));
            else width.Value=Math.Max(1,Math.Min(width.Maximum,Math.Round(height.Value*edited.Width/edited.Height)));
        }
        updating=false;Changed();
    }
    Size OutputSize()
    {
        int w=(int)Math.Max(1,Math.Round(units.SelectedIndex==0?width.Value:edited.Width*width.Value/100));
        int h=(int)Math.Max(1,Math.Round(units.SelectedIndex==0?height.Value:edited.Height*height.Value/100));
        if(w>100000 || h>100000 || (long)w*h>100000000)throw new InvalidDataException("输出尺寸过大，请缩小到一亿像素以内。");
        return new Size(w,h);
    }
    void Changed()
    {
        revision++;quality.Enabled=format.SelectedIndex==1;
        details.Text="原始 "+original.Width+" × "+original.Height+"    编辑后 "+edited.Width+" × "+edited.Height+"    滚轮缩放预览";
        delay.Stop();delay.Start();
    }
    internal static Bitmap ResizeImage(Bitmap image,Size size,bool white)
    {
        if(image.Size==size && !white)return (Bitmap)image.Clone();
        var result=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppArgb);
        using(var g=Graphics.FromImage(result)){
            g.Clear(white?Color.White:Color.Transparent);g.CompositingMode=white?CompositingMode.SourceOver:CompositingMode.SourceCopy;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            using(var attributes=new ImageAttributes()){attributes.SetWrapMode(WrapMode.TileFlipXY);g.DrawImage(image,new Rectangle(Point.Empty,size),0,0,image.Width,image.Height,GraphicsUnit.Pixel,attributes);}
        }
        return result;
    }
    internal static byte[] Encode(Bitmap image,string extension,int quality)
    {
        using(var stream=new MemoryStream()){
            if(extension==".jpg"){
                var codec=ImageCodecInfo.GetImageEncoders().First(c=>c.FormatID==ImageFormat.Jpeg.Guid);
                using(var options=new EncoderParameters(1)){options.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,(long)quality);image.Save(stream,codec,options);}
            } else image.Save(stream,extension==".bmp"?ImageFormat.Bmp:extension==".gif"?ImageFormat.Gif:extension==".tif"?ImageFormat.Tiff:ImageFormat.Png);
            return stream.ToArray();
        }
    }
    async Task Estimate()
    {
        if(estimating||busy){delay.Start();return;}estimating=true;int current=revision;
        try {
            var size=OutputSize();string ext=extensions[format.SelectedIndex];int q=(int)quality.Value;
            estimate.Text="正在计算文件大小…";
            if(ext==".pdf"){estimate.Text="PDF · "+size.Width+" × "+size.Height;return;}
            using(var snapshot=(Bitmap)edited.Clone()){
                long bytes=await Task.Run(()=>{using(var output=ResizeImage(snapshot,size,ext==".jpg"))return Encode(output,ext,q).LongLength;});
                if(!IsDisposed && current==revision)estimate.Text="预计大小 "+(bytes>=1048576?(bytes/1048576d).ToString("0.00")+" MB":(bytes/1024d).ToString("0.00")+" KB")+"  ·  "+size.Width+" × "+size.Height;
            }
        } catch(Exception ex){if(!IsDisposed)estimate.Text=ex.Message;}
        finally {estimating=false;}
    }
    internal async Task SaveNow()
    {
        if(busy)return;
        try {
            string dir=ImageOutput.Folder(folder.Text),ext=extensions[format.SelectedIndex];
            string stem=filename.Text.Trim();
            if(extensions.Any(e=>stem.EndsWith(e,StringComparison.OrdinalIgnoreCase)))stem=Path.GetFileNameWithoutExtension(stem);
            string name=stem+ext;
            // Validate literal names without interpreting filename template tokens.
            if(stem.Length==0 || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || stem.TrimEnd(' ','.')!=stem ||
                System.Text.RegularExpressions.Regex.IsMatch(stem,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new InvalidDataException("请输入有效的文件名，不要包含路径或特殊字符。");
            var size=OutputSize();string target=Path.Combine(dir,name);
            bool overwrite=File.Exists(target);
            if(overwrite && JadeDialog.Show(this,"文件已存在，是否覆盖？\n"+target,"保存图片",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
            busy=true;save.Enabled=false;error.Text="正在保存…";int q=(int)quality.Value;
            using(var snapshot=(Bitmap)edited.Clone())await Task.Run(()=>{
                Directory.CreateDirectory(dir);
                using(var output=ResizeImage(snapshot,size,ext==".jpg")){
                    if(ext==".pdf")ImagePdf.Save(target,output);
                    else {string temp=Path.Combine(dir,".flypin-"+Guid.NewGuid().ToString("N")+".tmp");
                        try {File.WriteAllBytes(temp,Encode(output,ext,q));if(overwrite && File.Exists(target))File.Replace(temp,target,null);else File.Move(temp,target);}
                        finally{if(File.Exists(temp))File.Delete(temp);}
                    }
                }
            });
            SavedPath=target;
            try{history.Remember(dir,ext);}catch(Exception){/* Saving the image succeeded even if history is unavailable. */}
            busy=false;DialogResult=DialogResult.OK;Close();
        }catch(Exception ex){error.Text=ex.Message;}
        finally{busy=false;if(!IsDisposed)save.Enabled=true;}
    }
    protected override void Dispose(bool disposing){if(disposing){delay.Dispose();preview.Image=null;edited.Dispose();original.Dispose();}base.Dispose(disposing);}
}

internal sealed class SaveImagePreview : Control
{
    internal Bitmap Image;
    internal bool Cropping;
    internal Rectangle Selection {get;set;}
    internal double Zoom=1;
    Point start;bool dragging;
    RectangleF ImageRect()
    {
        float scale=(float)(Math.Min((ClientSize.Width-20d)/Image.Width,(ClientSize.Height-20d)/Image.Height)*Zoom);
        return new RectangleF((ClientSize.Width-Image.Width*scale)/2,(ClientSize.Height-Image.Height*scale)/2,Image.Width*scale,Image.Height*scale);
    }
    internal SaveImagePreview(){DoubleBuffered=true;BackColor=Aurora.Field;TabStop=true;SetStyle(ControlStyles.ResizeRedraw,true);}
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);if(Image==null)return;var r=ImageRect();e.Graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;e.Graphics.DrawImage(Image,r);
        if(Cropping && !Selection.IsEmpty){var box=new RectangleF(r.X+Selection.X*r.Width/Image.Width,r.Y+Selection.Y*r.Height/Image.Height,Selection.Width*r.Width/Image.Width,Selection.Height*r.Height/Image.Height);
            using(var pen=new Pen(Aurora.Mint,2))e.Graphics.DrawRectangle(pen,box.X,box.Y,box.Width,box.Height);}
    }
    Point Pixel(Point p){var r=ImageRect();return new Point(Math.Max(0,Math.Min(Image.Width,(int)((p.X-r.X)*Image.Width/r.Width))),Math.Max(0,Math.Min(Image.Height,(int)((p.Y-r.Y)*Image.Height/r.Height))));}
    protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);Focus();if(Cropping && Image!=null && e.Button==MouseButtons.Left){start=Pixel(e.Location);dragging=true;Capture=true;}}
    protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);if(dragging){var p=Pixel(e.Location);Selection=Rectangle.FromLTRB(Math.Min(start.X,p.X),Math.Min(start.Y,p.Y),Math.Max(start.X,p.X),Math.Max(start.Y,p.Y));Invalidate();}}
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);dragging=false;Capture=false;}
    protected override void OnMouseWheel(MouseEventArgs e){base.OnMouseWheel(e);Zoom=Math.Max(.25,Math.Min(8,Zoom*(e.Delta>0?1.2:1/1.2)));Invalidate();}
}
