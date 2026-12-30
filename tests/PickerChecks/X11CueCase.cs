#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using System.Diagnostics;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckX11Cues(IClassicDesktopStyleApplicationLifetime app)
    {
        RequirePinXvfb();
        if (app.MainWindow != this || IsVisible || !RecordingHost.LocalX11 || DesktopCapture.UsesPortal)
            throw new InvalidOperationException("Expected a fresh isolated X11 host");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var token = timeout.Token;
        async Task<string> Input(params string[] args)
        {
            var start = new ProcessStartInfo("/usr/bin/xdotool") { RedirectStandardOutput = true };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var p = Process.Start(start)!;
            await p.WaitForExitAsync(token);
            if (p.ExitCode != 0) throw new IOException("Failed Xvfb fixture action " + args[0]);
            return (await p.StandardOutput.ReadToEndAsync(token)).Trim();
        }
        var peer = new ProcessStartInfo("/usr/bin/python3") { RedirectStandardOutput = true,
            ArgumentList = { "-IBu","-c","""
import gi
gi.require_version('Gtk','3.0')
from gi.repository import Gtk,GdkX11,Gdk
page=Gtk.Window(title='FlyPin isolated cue page')
page.set_decorated(False)
page.set_default_size(480,280)
page.move(100,140)
area=Gtk.DrawingArea()
area.connect('draw',lambda _,cr:(cr.set_source_rgb(.2,.2,.2),cr.paint(),False)[-1])
area.add_events(Gdk.EventMask.BUTTON_PRESS_MASK)
area.connect('button-press-event',lambda _,e:print('click',e.button))
page.add(area)
page.show_all()
print(page.get_window().get_xid())
Gtk.main()
""" } };
        var target = new PixelRect(100,140,480,280);
        var options = new RecordingOptions(new(true,null,null,null,null,null),target,Root,
            false,false,true,false,false,null,[]);
        var overlay = new RecordingInkBoard(480,280,_=>{},target,1);
        using var page = Process.Start(peer)!;
        try
        {
            var id = await page.StandardOutput.ReadLineAsync(token) ?? throw new IOException("No GTK receiver");
            if (!uint.TryParse(id,out _)) throw new IOException("GTK receiver unavailable");
            options.Show();
            await Task.Delay(300,token);
            var toggle = options.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Name=="inputCues");
            Check(!options.Clicks && options.SupportsCommands && toggle.IsEnabled &&
                toggle.Content?.ToString()=="显示点击和快捷键提示","F09-14 single X11 option, off by default");
            var at = toggle.PointToScreen(new Point(9,toggle.Bounds.Height/2));
            await Input("mousemove",at.X.ToString(),at.Y.ToString(),"click","1");
            await Task.Delay(200,token);
            Check(options.Clicks,"F09-14 real click enabled input hints");
            options.Hide();
            await Input("windowactivate","--sync",id,"windowmove",id,"100","140");
            await Task.Delay(200,token);
            string? failure = null;
            var seen = new List<string>();
            void Report(PixelPoint? point,bool right,string? text)
            {
                if (!overlay.ShowLiveCue(options,point,right,text)) failure="No live surface";
                seen.Add(text ?? (right?"right":"left") + "@" + point!.Value.X + "," + point.Value.Y);
            }
            using var hints = new DesktopCapture.RecordingClicks(new(0,0,1600,1000),target,new(1600,1000),
                (pt,right)=>Report(pt,right,null),label=>Report(null,false,label),e=>failure=e);
            async Task Verify(string name,params string[] expected)
            {
                await Task.Delay(180,token);
                Check(failure == null && seen.SequenceEqual(expected),name+" cues="+string.Join("/",seen)+" error="+failure);
                seen.Clear();
            }
            async Task Chord(string key)
            {
                await Input("keydown",key);
                try { await Task.Delay(140,token); }
                finally { await Input("keyup",key); }
                await Task.Delay(90,token);
            }
            if (options.Clicks) hints.Start(target);
            await Chord("a"); await Chord("space"); await Chord("ctrl+alt+c");
            await Verify("F09-14 text, space and AltGr excluded");
            foreach (var button in new[]{"1","3"})
            {
                await Input("mousemove","280","230","mousedown",button);
                await Task.Delay(135,token);
                await Input("mouseup",button);
                await Verify("F09-14 click",button=="1"?"left@180,90":"right@180,90");
                Check(await page.StandardOutput.ReadLineAsync(token)=="click "+button,"underlying GTK receiver "+button);
            }
            string active=await Input("getactivewindow");
            string focused=await Input("getwindowfocus","-f");
            Check(active==id,$"GTK active={active} focused={focused} expected={id}");
            Console.WriteLine($"::notice title=x11 cue focus::GTK={id} focus={focused} active={active}");
            await Chord("ctrl+c");
            await Verify("F09-14 shortcut","Ctrl + C");
            Check(overlay.IsVisible && await Input("getactivewindow")==id,"transparent cue retained GTK focus");
            using (var bitmap=await DesktopCapture.Grab(target,false,token) ?? throw new IOException("No page pixels"))
            {
                int white=0;
                for(int y=240;y<272;y++) for(int x=160;x<320;x++)
                {
                    var c=bitmap.GetPixel(x,y);
                    if (c.Red>202 && c.Green>202 && c.Blue>202) white++;
                }
                Check(white>=15,"F09-14 visible keycap pixels="+white);
            }
            await Chord("ctrl+shift+z"); await Chord("Right");
            await Verify("F09-14 combined and navigation","Ctrl + Shift + Z","Right");
            hints.Stop();
            overlay.ClearLiveCues();
            await Chord("ctrl+v");
            await Verify("F09-14 pause");
            Check(!overlay.IsVisible,"paused surface cleared");
            await Input("keydown","F5");
            hints.Start(target);
            await Task.Delay(140,token);
            await Input("keyup","F5");
            await Verify("held on resume");
            await Chord("F5"); await Verify("F09-14 resumed","F5");
            await Input("windowmove",id,"800","140");
            await Chord("ctrl+x"); await Verify("F09-14 outside region");
        }
        finally
        {
            overlay.ReleaseOverlay();
            options.Close();
            if (!page.HasExited) page.Kill();
        }
    }
}
#endif
