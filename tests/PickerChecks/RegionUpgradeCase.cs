using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using System.Text.Json;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // Reuse the verified new-profile drag. These are upgraded profiles and
    // damaged overrides, never the user's actual installation.
    internal static async Task CheckUpgradedRelease(IClassicDesktopStyleApplicationLifetime app)
    {
        string saved = Portable.Data;
        if (saved != Path.Combine(Path.GetFullPath(Root),"env","data"))
            throw new IOException("Requires a fresh isolated profile");

        var entries = new[] {"Copy","Pin","Ocr","Translate","Ask","Annotate","QuickSave","Edit","Scroll","ScrollHorizontal","Record"};
        string imported = JsonSerializer.Serialize(new {
            TextButtons=false,
            Items=entries.Select(kind=>new { Action=kind, Place=kind is "Scroll" or "ScrollHorizontal" or "Record" ? "More" : "Bar" })
        });
        using var source = new SKBitmap(1024,640,SKColorType.Bgra8888,SKAlphaType.Premul);
        source.Erase(SKColors.DarkSlateBlue);
        try
        {
            string[] profiles = ["legacy", "prototype", "damaged", "opt-out"];
            var requested=Environment.GetEnvironmentVariable("FLYPIN_RELEASE_PROFILE");
            if (!string.IsNullOrEmpty(requested) && !profiles.Contains(requested))
                throw new IOException("Unknown test profile");
            foreach (string profile in profiles)
            {
                if (!string.IsNullOrEmpty(requested) && requested!=profile) continue;
                string folder = Directory.CreateDirectory(Path.Combine(Root,profile,"env","data")).FullName;
                Portable.Data = folder;
                if (profile=="legacy")
                    File.WriteAllText(Path.Combine(folder,"settings.xml"),
                        "<Preferences><CaptureTextButtons>true</CaptureTextButtons>" +
                        "<CaptureToolbarLayout>actionPin,ink-arrow,actionAsk:menu</CaptureToolbarLayout></Preferences>");
                if (profile=="prototype")
                    File.WriteAllText(Path.Combine(folder,RegionToolbarSettings.FileName),imported);
                if (profile is "damaged" or "opt-out")
                    File.WriteAllText(Path.Combine(folder,ProfilePreferences.RegionReleaseFile),profile=="damaged" ? "bad" : "0");
                var initial = Directory.GetFiles(folder).ToDictionary(f=>f,File.ReadAllBytes);
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                var actions = new List<RegionAction>();
                int taken=0;
                var result=Select(source,new PixelRect(0,0,source.Width,source.Height),
                    action:actions.Add,picked:_=>taken++,revoked:limit.Token);
                Window? host=null;
                try
                {
                    while ((host=app.Windows.SingleOrDefault(w=>w.IsVisible && w.Title=="选择截图区域"))==null)
                    {
                        if (result.IsCompleted) throw new IOException("No selector: "+await result);
                        await Task.Delay(20,limit.Token);
                    }
                    await Task.Delay(100,limit.Token);
                    host.UpdateLayout();
                    var p=host.GetVisualDescendants().OfType<RegionPicker>().Single();
                    var area=p.ContentRect();
                    var visual=p.GetPresentationSource()?.RootVisual ?? throw new IOException("Missing root");
                    Point At(double x,double y)=>p.TranslatePoint(
                        new Point(area.X+area.Width*x,area.Y+area.Height*y),visual)!.Value;
                    using var pointer = new Pointer(877,PointerType.Mouse,true);
                    p.RaiseEvent(new PointerPressedEventArgs(p,pointer,visual,At(.125,.125),1,
                        new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                    p.RaiseEvent(new PointerEventArgs(PointerMovedEvent,p,pointer,visual,At(.875,.625),2,
                        new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),0));
                    p.RaiseEvent(new PointerReleasedEventArgs(p,pointer,visual,At(.875,.625),3,
                        new(0,PointerUpdateKind.LeftButtonReleased),0,MouseButton.Left));
                    if (profile=="opt-out")
                    {
                        var delivered=await result.WaitAsync(limit.Token);
                        // A direct release returns the rectangle without an action override.
                        // The caller chooses Copy or Ask according to the active attachment.
                        Check(delivered==new PixelRect(128,80,768,320) && taken==1 && actions.Count==0 &&
                            !host.IsVisible && !p.toolbarOnRelease && !app.Windows.Any(w=>w.IsVisible),
                            $"F01-04 direct release leaves default action to owner ({delivered}, taken {taken}, overrides {actions.Count})");
                    }
                    else
                    {
                        host.UpdateLayout();
                        Check(!result.IsCompleted && taken==0 && actions.Count==0 && host.IsVisible &&
                            p.recalled==new PixelRect(128,80,768,320) && p.Child is {IsVisible:true} &&
                            app.Windows.All(w=>w==host || !w.IsVisible),
                            "F01-04 "+profile+" leaves only selector and toolbar on release");
                        if (profile=="legacy")
                            Check(p.toolbar.TextButtons && p.toolbar.Items[0].Action==RegionAction.Pin &&
                                !p.toolButtons.ContainsKey(RegionAction.Ask),"F01-04 legacy custom order and text labels");
                        if (profile=="prototype")
                            Check(p.toolbar.Items[0].Action==RegionAction.Box && p.toolButtons.ContainsKey(RegionAction.Edit) &&
                                p.toolButtons.ContainsKey(RegionAction.Save) && p.toolbar.Items.Length==20 && !p.guideWarning,
                                "F01-04 migrate prototype defaults, separate save and workbench");
                        p.RaiseEvent(new KeyEventArgs { RoutedEvent=KeyDownEvent,Key=Key.Escape });
                        Check(await result.WaitAsync(limit.Token)==null && actions.Count==0 && taken==0,
                            "F01-04 "+profile+" escape discards without opening other windows");
                    }
                    Check(Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories).Count()==initial.Count &&
                        initial.All(pair=>File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)),
                        "F01-04 "+profile+" preserves original settings and files");
                }
                finally
                {
                    if (host?.IsVisible==true) host.Close();
                    await result.WaitAsync(TimeSpan.FromSeconds(2));
                }
            }
        }
        finally { Portable.Data=saved; }
    }
}
