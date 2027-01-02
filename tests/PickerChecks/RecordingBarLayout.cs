using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

internal static class RecordingBarLayout
{
    // Client-area coordinates in 5aa87bb CaptureTools and RecordingInkToolbar.
    internal static string Verify(Window bar,string caption,bool quick=false)
    {
        var buttons=bar.GetVisualDescendants().OfType<Button>().Where(b=>b.IsEffectivelyVisible).ToArray();
        var status=bar.GetVisualDescendants().OfType<TextBlock>().Single(b=>b.Name=="recordingStatus").Text ?? "";
        var prefix=caption=="暂停" ? "录制中" : "已暂停";
        if (!System.Text.RegularExpressions.Regex.IsMatch(status.Replace(" ",""),"^"+prefix+@"[0-9]{2}:[0-5][0-9]:[0-5][0-9][0-9]+×[0-9]+$"))
            throw new IOException("Recording status: "+status);
        var positions=new List<string>();
        void At(string label,int x,int y,int w,int h=33)
        {
            var button=buttons.Single(b=>b.Content as string==label ||
                (label=="换色" && AutomationProperties.GetName(b)==label));
            var origin=button.TranslatePoint(default,bar);
            if (origin!=new Point(x,y) || button.Bounds.Size!=new Size(w,h))
                throw new IOException($"{label} {origin}/{button.Bounds.Size}, expected {x},{y}/{w},{h}");
            positions.Add($"{label}={x},{y}/{w},{h}");
        }
        if (!quick)
        {
            At(caption,3,28,80,34);
            At("重录",85,28,76,34);
            At("停止并剪辑",165,28,138,34);
        }
        At("操作桌面",3,66,94);
        At("画笔",100,66,61);
        At("箭头",164,66,61);
        At("矩形",228,66,61);
        At("椭圆",292,66,61);
        At("序号",356,66,61);
        At("换色",3,103,82);
        At("默认粗细",88,103,92);
        At("撤销",184,103,70);
        At("重做",257,103,70);
        At("清空",330,103,76);
        return "F09-09 "+status+" "+string.Join(" ",positions);
    }
}
