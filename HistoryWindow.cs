using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class HistoryWindow : AuroraWindow
{
    sealed class Entry
    {
        internal readonly string PathName,Stamp,Label,SearchText,Id;
        internal Entry(string path)
        {
            PathName=path;
            string name=Path.GetFileNameWithoutExtension(path);
            int split=name.IndexOf("--",StringComparison.Ordinal);
            Id=split<0 ? name : name.Substring(0,split);
            DateTime when;
            if(name.Length<23 || !DateTime.TryParseExact(name.Substring(0,23),"yyyy-MM-dd_HH-mm-ss-fff",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out when)) when=File.GetLastWriteTime(path);
            Stamp=when.ToString("yyyy-MM-dd  HH:mm:ss",CultureInfo.InvariantCulture);
            Label=split<0 ? Stamp : name.Substring(split+2);
            SearchText=Stamp+" "+name;
        }
        public override string ToString(){return Label;}
    }

    readonly TextBox search=new TextBox {Name="search",AccessibleName="搜索日期、时间或名称"};
    readonly ListBox list=new ListBox {Name="records",Dock=DockStyle.Fill,SelectionMode=SelectionMode.MultiExtended,
        BorderStyle=BorderStyle.None,DrawMode=DrawMode.OwnerDrawFixed,IntegralHeight=false,BackColor=Aurora.Panel,ForeColor=Aurora.Light};
    readonly PictureBox preview=new PictureBox {Name="preview",Dock=DockStyle.Fill,BackColor=Aurora.Night,SizeMode=PictureBoxSizeMode.Zoom};
    readonly Label detail=new Label {Name="detail",AutoEllipsis=true,Dock=DockStyle.Fill,ForeColor=Aurora.Muted,TextAlign=ContentAlignment.MiddleLeft};
    readonly Label count=new Label {Name="count",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft};
    readonly SoftButton open,rename,export,exportPdf,remove;
    Entry[] entries;
    bool filtering,exporting;
    readonly Timer thumbTimer=new Timer {Interval=65};
    readonly Dictionary<string,Bitmap> thumbs=new Dictionary<string,Bitmap>();
    readonly Queue<string> thumbOrder=new Queue<string>();
    bool readingThumb;
    internal string OpenFile {get;private set;}

    internal HistoryWindow()
    {
        Text="截图历史";Banner=Text;StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new Size(822,456);MinimumSize=new Size(640,390);
        var layout=new TableLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(14,8,14,8),ColumnCount=2,RowCount=4};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,35));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,65));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,45));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,31));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,43));
        Controls.Add(layout);
        var find=new Panel {Dock=DockStyle.Fill,Padding=new Padding(0,1,0,5)};
        find.Controls.Add(new JadeField(search));
        find.Controls.Add(new Label {Text="搜索日期或名称",Width=130,Dock=DockStyle.Left,
            ForeColor=Aurora.Light,TextAlign=ContentAlignment.MiddleLeft});
        layout.Controls.Add(find,0,0);layout.SetColumnSpan(find,2);
        list.ItemHeight=Math.Max(56,Font.Height*2+12);
        DarkScrollbars(list);list.DrawItem+=DrawRow;
        layout.Controls.Add(list,0,1);layout.Controls.Add(preview,1,1);
        layout.Controls.Add(count,0,2);layout.Controls.Add(detail,1,2);
        var bar=new FlowLayoutPanel {Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false};
        layout.Controls.Add(bar,0,3);layout.SetColumnSpan(bar,2);
        open=Button(bar,"打开截图","open",()=>{OpenFile=Selection()[0].PathName;DialogResult=DialogResult.OK;});
        open.Primary=true;
        export=Button(bar,"导出 PNG…","export",ChooseExport);
        exportPdf=Button(bar,"导出 PDF…","exportPdf",ChoosePdf);
        rename=Button(bar,"重命名","rename",Rename);
        remove=Button(bar,"删除…","delete",Delete);
        list.DoubleClick+=(s,e)=>{if(open.Enabled) open.PerformClick();};
        list.SelectedIndexChanged+=(s,e)=>{if(!filtering) ShowSelection();};
        search.TextChanged+=(s,e)=>Filter(null);
        Reload(null);
        thumbTimer.Tick+=LoadVisibleThumb;
        Shown+=(s,e)=>{search.Focus();thumbTimer.Start();};
        FormClosing+=(s,e)=>{if(exporting && e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
    }
    static SoftButton Button(Control bar,string label,string id,Action action)
    {
        var b=new SoftButton {Text=label,Name=id,Width=104,Height=34};
        b.Click+=(s,e)=>action();bar.Controls.Add(b);return b;
    }
    Entry[] Selection(){return list.SelectedItems.Cast<Entry>().ToArray();}
    void DrawRow(object sender,DrawItemEventArgs e)
    {
        if(e.Index<0) return;
        bool selected=(e.State & DrawItemState.Selected)!=0;
        using(var fill=new SolidBrush(Aurora.Panel)) e.Graphics.FillRectangle(fill,e.Bounds);
        if(selected && e.Bounds.Width>8)
        {
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            using(var shape=Aurora.Rounded(Rectangle.Inflate(e.Bounds,-3,-2),9))
            using(var fill=new SolidBrush(Aurora.Mix(Aurora.Panel,Aurora.Mint,.17f))) e.Graphics.FillPath(fill,shape);
        }
        var entry=(Entry)list.Items[e.Index];
        Bitmap thumb;
        if(thumbs.TryGetValue(entry.PathName,out thumb) && thumb!=null)
            e.Graphics.DrawImageUnscaled(thumb,e.Bounds.Left+9+(60-thumb.Width)/2,e.Bounds.Top+(e.Bounds.Height-thumb.Height)/2);
        var row=new Rectangle(e.Bounds.Left+78,e.Bounds.Top+4,Math.Max(1,e.Bounds.Width-85),e.Bounds.Height/2);
        var flags=TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(e.Graphics,entry.Label==entry.Stamp ? entry.Stamp.Substring(12) : entry.Label,Font,row,
            selected ? Aurora.Mint : Aurora.Light,flags);
        row.Y+=Font.Height+2;
        TextRenderer.DrawText(e.Graphics,entry.Label==entry.Stamp ? entry.Stamp.Substring(0,10) : entry.Stamp,Font,row,Aurora.Muted,flags);
        e.DrawFocusRectangle();
    }
    async void LoadVisibleThumb(object sender,EventArgs e)
    {
        if(readingThumb || list.Items.Count==0 || list.TopIndex<0) return;
        int end=Math.Min(list.Items.Count,list.TopIndex+2+list.ClientSize.Height/list.ItemHeight);
        for(int i=list.TopIndex;i<end;i++)
        {
            var item=(Entry)list.Items[i];
            if(thumbs.ContainsKey(item.PathName)) continue;
            readingThumb=true;
            Bitmap thumb=null;
            try
            {
                thumb=await Task.Run(()=>{
                    using(var review=Review.Load(item.PathName)) using(var image=review.Sheet())
                    {
                        double scale=Math.Min(60d/image.Width,42d/image.Height);
                        return new Bitmap(image,new Size(Math.Max(1,(int)(image.Width*scale)),Math.Max(1,(int)(image.Height*scale))));
                    }
                });
            }
            catch(Exception) { /* A damaged or removed file can still be selected and deleted. */ }
            finally {readingThumb=false;}
            if(IsDisposed || Disposing){if(thumb!=null) thumb.Dispose();return;}
            if(thumbOrder.Count>=128)
            {
                string old=thumbOrder.Dequeue();
                if(thumbs[old]!=null) thumbs[old].Dispose();
                thumbs.Remove(old);
            }
            thumbOrder.Enqueue(item.PathName);thumbs[item.PathName]=thumb;
            list.Invalidate();return;
        }
    }
    void Reload(string selected)
    {
        entries=CaptureLibrary.Files(CaptureLibrary.Folder).Select(path=>new Entry(path)).ToArray();
        Filter(selected);
    }
    void Filter(string selected)
    {
        var terms=search.Text.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);
        var visible=entries.Where(i=>terms.All(t=>i.SearchText.IndexOf(t,StringComparison.OrdinalIgnoreCase)>=0)).ToArray();
        filtering=true;list.BeginUpdate();
        try
        {
            list.Items.Clear();list.Items.AddRange(visible);
            if(visible.Length!=0) list.SelectedIndex=Math.Max(0,Array.FindIndex(visible,i=>i.PathName==selected));
        }
        finally {list.EndUpdate();filtering=false;}
        ShowSelection();
    }
    void ShowSelection()
    {
        var old=preview.Image;preview.Image=null;if(old!=null) old.Dispose();
        int n=list.SelectedItems.Count;
        count.Text=string.Format("{0} / {1} 张　已选 {2} 张",list.Items.Count,entries.Length,n);
        rename.Enabled=open.Enabled=n==1;
        remove.Enabled=export.Enabled=exportPdf.Enabled=n>0;
        if(n==0)
        {
            detail.Text=entries.Length==0 ? "截图完成后会出现在这里" : "没有符合条件的截图";
            return;
        }
        var item=(Entry)list.SelectedItem;
        try
        {
            using(var review=Review.Load(item.PathName)) preview.Image=review.Sheet();
            detail.Text=item.Stamp+"　·　"+preview.Image.Width+" × "+preview.Image.Height+" px";
        }
        catch(Exception ex){open.Enabled=false;detail.Text="无法预览："+ex.Message;}
    }
    void Rename()
    {
        var item=Selection()[0];
        string name=JadeDialog.Ask(this,"重命名截图","截图名称").Trim();
        if(name.Length==0) return;
        if(name.Length>72 || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || name.EndsWith("."))
        {JadeDialog.Show(this,"名称最多 72 个字符，请勿使用路径符号或末尾的点。","重命名截图");return;}
        string dest=Path.Combine(CaptureLibrary.Folder,item.Id+"--"+name+".flypin");
        try
        {
            if(!string.Equals(item.PathName,dest,StringComparison.OrdinalIgnoreCase)) File.Move(item.PathName,dest);
            Reload(dest);
        }
        catch(Exception ex){JadeDialog.Show(this,ex.Message,"重命名截图");}
    }
    void Delete()
    {
        var selected=Selection();
        if(JadeDialog.Show(this,"从历史中删除选中的 "+selected.Length+" 张截图？","删除截图历史",MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
        var failures=new List<string>();
        foreach(var item in selected)
        {
            try {File.Delete(item.PathName);}
            catch(Exception ex){failures.Add(item.Label+"："+ex.Message);}
        }
        Reload(null);
        if(failures.Count>0) JadeDialog.Show(this,failures.Count+" 张未能删除。\n"+failures[0],"删除截图历史");
    }
    void ChooseExport()
    {
        using(var picker=new FolderBrowserDialog {Description="选择截图 PNG 的导出目录"})
            if(picker.ShowDialog(this)==DialogResult.OK) ExportTo(picker.SelectedPath);
    }
    async void ChoosePdf()
    {
        var selected=Selection();
        string path;
        using(var picker=new SaveFileDialog { Filter="PDF 文档|*.pdf",FileName="截图历史" })
        {
            if(picker.ShowDialog(this)!=DialogResult.OK) return;
            path=picker.FileName;
        }
        exporting=true;Controls[0].Enabled=false;
        try
        {
            await Task.Run(()=>ExportPdf(path,selected.Select(item=>item.PathName).ToArray()));
            detail.Text="已导出 "+selected.Length+" 页 PDF";
        }
        catch(Exception ex){ JadeDialog.Show(this,ex.Message,"导出截图 PDF"); }
        finally { exporting=false;Controls[0].Enabled=true; }
    }
    internal static void ExportPdf(string path, string[] sources)
    {
        ImagePdf.SavePages(path,sources.Length,index=>{
            using(var review=Review.Load(sources[index])) return review.Sheet();
        });
    }
    async void ExportTo(string dir)
    {
        var selected=Selection();
        exporting=true;Controls[0].Enabled=false;
        try
        {
            int saved=0;string failure=null;
            await Task.Run(()=>{
                foreach(var item in selected)
                {
                    try
                    {
                        using(var r=Review.Load(item.PathName)) using(var png=r.Sheet())
                        {
                            string name=Path.GetFileNameWithoutExtension(item.PathName).Replace("$","$$").Replace("%","%%");
                            ImageOutput.SaveFile(png,dir,name+".png",false);
                        }
                        saved++;
                    }
                    catch(Exception ex){if(failure==null) failure=item.Label+"："+ex.Message;}
                }
            });
            detail.Text="已导出 "+saved+" / "+selected.Length+" 张";
            if(failure!=null) JadeDialog.Show(this,detail.Text+"。\n"+failure,"导出截图");
        }
        finally {exporting=false;Controls[0].Enabled=true;}
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys key)
    {
        if(exporting) return true;
        if(key==(Keys.Control|Keys.F)){search.Focus();search.SelectAll();return true;}
        if(list.Focused && key==(Keys.Control|Keys.A))
        {
            filtering=true;list.BeginUpdate();
            try {for(int i=0;i<list.Items.Count;i++) list.SetSelected(i,true);}
            finally {list.EndUpdate();filtering=false;}
            ShowSelection();return true;
        }
        if(list.Focused && key==Keys.F2){if(rename.Enabled)rename.PerformClick();return true;}
        if(list.Focused && key==Keys.Delete){if(remove.Enabled)remove.PerformClick();return true;}
        if(key==Keys.Enter && open.Enabled){open.PerformClick();return true;}
        if(key==Keys.Escape){DialogResult=DialogResult.Cancel;return true;}
        return base.ProcessCmdKey(ref msg,key);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)
        {
            thumbTimer.Dispose();
            foreach(var thumb in thumbs.Values) if(thumb!=null) thumb.Dispose();
            thumbs.Clear();
            if(preview.Image!=null){preview.Image.Dispose();preview.Image=null;}
        }
        base.Dispose(disposing);
    }
}
