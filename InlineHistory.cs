using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal partial class Selector
{
    string[] historyFiles;
    int historyIndex=-1;
    Panel historyPanel;
    Rectangle historyMonitor;
    Canvas historyCanvas;
    Label historyCaption;
    SoftButton olderPage,newerPage;
    Review historyPage;
    bool toolbarWasHidden;
    readonly Dictionary<int,List<Mark>> historyDrafts=new Dictionary<int,List<Mark>>();
    internal bool Browsing {get {return historyPage!=null;}}
    internal bool HistoryEdited {get;private set;}

    void BrowseCapture(int direction)
    {
        if(dragging || grip!=Grip.None || (ActiveCanvas!=null && ActiveCanvas.Capture)) return;
        if(InkPreferences.HistoryLimit==0){RegionHint("截图历史已关闭");return;}
        if(historyFiles==null)
        {
            try {historyFiles=CaptureLibrary.Files(CaptureLibrary.Folder).Take(InkPreferences.HistoryLimit).ToArray();}
            catch(IOException ex){RegionHint(ex.Message);return;}
            catch(UnauthorizedAccessException ex){RegionHint(ex.Message);return;}
        }
        int next=historyIndex+direction;
        if(next<0)
        {
            if(Browsing) LeaveCaptureHistory();
            else RegionHint("当前已是本次截图，按逗号查看历史");
            return;
        }
        int skipped=0;
        for(;next>=0 && next<historyFiles.Length;next+=direction)
        {
            Review loaded;
            try {loaded=Review.Load(historyFiles[next]);}
            catch(Exception){skipped++;continue;}
            if(!Browsing)
            {
                EnsureToolbar();
                toolbarWasHidden=toolbarHidden;toolbarHidden=false;
                if(inkCanvas!=null) inkCanvas.Hide();
                CreateHistoryPanel();
            }
            StorePageDraft();
            ReleasePage();
            historyIndex=next;
            historyPage=loaded;
            List<Mark> draft;
            HistoryEdited=historyDrafts.TryGetValue(next,out draft);
            if(HistoryEdited) loaded.Info.Marks=draft;
            loaded.MarksChanged+=PageChanged;
            historyCanvas.Model=loaded;
            historyCanvas.ResetGesture();
            historyCanvas.Tool="";
            SizeHistoryPanel(loaded.Before.Size);
            historyCanvas.UpdateState();
            olderPage.Enabled=next+1<historyFiles.Length;
            newerPage.Text=next==0 ? "当前画面　." : "较新　.";
            historyCaption.Text=string.Format("截图历史　{0} / {1}　　{2} × {3} px",next+1,historyFiles.Length,loaded.Before.Width,loaded.Before.Height);
            historyPanel.BringToFront();
            SetPageActions();PlaceToolbar();RefreshInkTools();
            if(!Passive) historyCanvas.Focus();
            if(skipped>0) RegionHint("已跳过 "+skipped+" 条无法读取的记录");
            return;
        }
        if(direction<0 && Browsing) LeaveCaptureHistory();
        if(skipped>0 || direction>0)
            RegionHint(skipped>0 ? "没有更多可读取的记录" : historyFiles.Length==0 ? "尚无截图历史" : "已到最早的截图");
    }
    void PageChanged(){HistoryEdited=true;historyCanvas.Invalidate();}
    void CreateHistoryPanel()
    {
        historyMonitor=Rectangle.Intersect(ClientRectangle,RectangleToClient(Screen.FromPoint(Cursor.Position).WorkingArea));
        historyPanel=new Panel {Name="historyPage",BackColor=Aurora.Field,Padding=new Padding(2)};
        var header=new Panel {Dock=DockStyle.Top,Height=44,BackColor=Aurora.Panel,Padding=new Padding(10,4,6,4)};
        AuroraWindow.SkyHeader(header);
        historyCaption=new Label {Dock=DockStyle.Fill,AutoEllipsis=true,ForeColor=Aurora.Light,BackColor=Color.Transparent,
            TextAlign=ContentAlignment.MiddleLeft,Name="historyCaption"};
        var nav=new FlowLayoutPanel {Dock=DockStyle.Right,Width=Math.Min(290,historyMonitor.Width/2),WrapContents=false,BackColor=Color.Transparent};
        olderPage=PageButton(nav,"较早　,","older",()=>BrowseCapture(1));
        newerPage=PageButton(nav,"较新　.","newer",()=>BrowseCapture(-1));
        PageButton(nav,"返回选区","return",LeaveCaptureHistory);
        header.Controls.Add(historyCaption);header.Controls.Add(nav);
        historyCanvas=new Canvas {Name="historyCanvas",AccessibleName="历史截图标注画布",EditorSky=false,NativeSizePreview=true};
        if(Passive) historyCanvas.PassiveCapture();
        historyCanvas.Added+=m=>{InkPreferences.StyleMark(m);historyPage.EditMarks(historyPage.Info.Marks.Count,0,m);RefreshInkTools();};
        historyCanvas.Moved+=(a,b,duplicate)=>{historyPage.MoveMark(a,b,duplicate);RefreshInkTools();};
        historyCanvas.Erased+=RefreshInkTools;
        historyPanel.Controls.Add(historyCanvas);historyPanel.Controls.Add(header);
        Controls.Add(historyPanel);
    }
    void SizeHistoryPanel(Size image)
    {
        int width=Math.Max(1,Math.Min(Math.Min(1080,historyMonitor.Width-28),Math.Max(590,image.Width+36)));
        int height=Math.Max(1,Math.Min(Math.Min(680,historyMonitor.Height-112),Math.Max(195,image.Height+80)));
        historyPanel.Bounds=new Rectangle(historyMonitor.Left+(historyMonitor.Width-width)/2,
            historyMonitor.Top+Math.Max(0,(historyMonitor.Height-height-54)/2),width,height);
    }
    SoftButton PageButton(Control parent,string name,string id,Action action)
    {
        var button=new SoftButton {Text=name,Name=id,Size=new Size(Math.Min(88,Math.Max(32,(parent.Width-12)/3)),30),Margin=new Padding(2)};
        if(Passive) button.KeepMouseFocus();
        button.Click+=(s,e)=>action();parent.Controls.Add(button);return button;
    }
    void StorePageDraft()
    {
        if(Browsing && HistoryEdited) historyDrafts[historyIndex]=historyPage.Info.Marks;
    }
    void ReleasePage()
    {
        if(!Browsing) return;
        historyCanvas.Model=null;
        historyPage.MarksChanged-=PageChanged;
        historyPage.Dispose();historyPage=null;
    }
    Review TakeHistoryPage()
    {
        var page=historyPage;
        historyCanvas.Model=null;
        page.MarksChanged-=PageChanged;
        historyPage=null;
        return page;
    }
    void DisposeHistoryPage()
    {
        ReleasePage();
        if(historyPanel!=null) historyPanel.Dispose();
        historyPanel=null;historyCanvas=null;historyIndex=-1;HistoryEdited=false;
    }
    void LeaveCaptureHistory()
    {
        StorePageDraft();DisposeHistoryPage();
        toolbarHidden=toolbarWasHidden;
        SetPageActions();
        if(selected.IsEmpty) {toolbar.Hide();RefreshInkTools();}
        else
        {
            if(inkCanvas!=null && inkCanvas.Tool.Length!=0) inkCanvas.Show();
            PlaceToolbar();RefreshInkTools();
        }
        if(!Passive) Focus();
        Invalidate(true);
    }
    bool HistoryCommand(Keys key)
    {
        if(key!=Keys.Escape) return false;
        if(!InkKey(key)) LeaveCaptureHistory();
        return true;
    }
    Rectangle HistoryPinBounds()
    {
        var at=historyPage.Info.Anchor;
        if(at!=null && at.Area.Size==historyPage.Before.Size && desktop.Contains(at.Area) && Desktop.VisibleArea(at.Area))
            return at.Area;
        var work=Screen.FromControl(historyCanvas).WorkingArea;
        var size=historyPage.Before.Size;
        double scale=Math.Min(1,Math.Min((double)work.Width/size.Width,(double)work.Height/size.Height));
        var fit=new Size(Math.Max(1,(int)(size.Width*scale)),Math.Max(1,(int)(size.Height*scale)));
        return new Rectangle(work.Left+(work.Width-fit.Width)/2,work.Top+(work.Height-fit.Height)/2,fit.Width,fit.Height);
    }
}
