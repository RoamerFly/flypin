using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static class RegionHistory
{
    internal static string FilePath {get {return Path.Combine(Portable.Data,"capture-regions.txt");}}
    internal static Rectangle[] Read(int limit)
    {
        if(limit<=0 || !File.Exists(FilePath)) return new Rectangle[0];
        var result=new List<Rectangle>();
        foreach(string line in File.ReadLines(FilePath))
        {
            var fields=line.Split(',');
            int x,y,w,h;
            if(fields.Length!=4 || !Number(fields[0],out x) || !Number(fields[1],out y) ||
                !Number(fields[2],out w) || !Number(fields[3],out h) || w<2 || h<2 ||
                (long)x+w>int.MaxValue || (long)y+h>int.MaxValue) continue;
            result.Add(new Rectangle(x,y,w,h));
            if(result.Count>=limit) break;
        }
        return result.ToArray();
    }
    static bool Number(string field,out int value)
    {
        return int.TryParse(field,NumberStyles.Integer,CultureInfo.InvariantCulture,out value);
    }
    internal static void Remember(Rectangle area,int limit)
    {
        if(limit<=0 || area.Width<2 || area.Height<2) return;
        var regions=new[]{area}.Concat(Read(limit)).Distinct().Take(limit);
        string path=FilePath,tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllLines(tmp,regions.Select(r=>string.Format(CultureInfo.InvariantCulture,"{0},{1},{2},{3}",r.X,r.Y,r.Width,r.Height)));
            if(File.Exists(path)) File.Replace(tmp,path,null);
            else File.Move(tmp,path);
        }
        finally {if(File.Exists(tmp)) File.Delete(tmp);}
    }
}

internal partial class Selector
{
    internal int RegionLimit;
    Rectangle[] pastRegions;
    int regionIndex=-1;
    void RecallRegion(int direction)
    {
        if(dragging || grip!=Grip.None) return;
        if(pastRegions==null)
        {
            try {pastRegions=RegionHistory.Read(RegionLimit);}
            catch(IOException ex) {RegionHint(ex.Message);return;}
            catch(UnauthorizedAccessException ex) {RegionHint(ex.Message);return;}
        }
        int index=regionIndex;
        for(int n=0;n<pastRegions.Length;n++)
        {
            index=index<0 ? 0 : (index+direction+pastRegions.Length)%pastRegions.Length;
            var area=pastRegions[index];
            if(!desktop.Contains(area) || !Desktop.VisibleArea(area)) continue;
            area.Offset(-desktop.X,-desktop.Y);
            if(HasInk && JadeDialog.Show(this,"切换历史选区会清除当前选区中的标注。继续？","切换选区",MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
            if(inkCanvas!=null) ResetOverlayInk();
            path.Clear();blocks.Clear();
            mode=0;
            regionIndex=index;
            Stage(area);
            return;
        }
        RegionHint(RegionLimit==0 ? "历史选区已关闭" : "当前屏幕上没有可用的历史选区");
    }
    void RegionHint(string text)
    {
        var anchor=new Rectangle(PointToClient(Cursor.Position),new Size(1,14));
        ClearToolbarTip();
        ShowCaptureCaption(text,toolbar!=null && toolbar.Visible ? toolbar.Bounds : anchor,anchor);
        captionExpiry.Start();
    }
}
