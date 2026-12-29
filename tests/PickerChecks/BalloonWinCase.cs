#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class WindowsTrayNotice
{
    [DllImport("user32",ExactSpelling=true)]
    private static extern nint SendMessageW(nint window,uint message,nuint w,nint l);

    internal static Action<uint,bool> SetReceiver(Window owner,List<string> saved,bool accept)
    {
        const BindingFlags instance=BindingFlags.NonPublic|BindingFlags.Instance;
        var type=Assembly.Load("Avalonia.Win32").GetType("Avalonia.Win32.TrayIconImpl",true)!;
        var platform=PlatformWindow(type);
        if (typeof(TrayIcon).GetProperty("Impl",instance)==null ||
            type.GetField("_uniqueId",instance)?.FieldType!=typeof(int) ||
            type.GetField("_iconAdded",instance)?.FieldType!=typeof(bool) ||
            type.Assembly.GetName().Version!=new Version(12,2,2,0) || platform==0 ||
            GetWindowThreadProcessId(platform,out var process)!=GetCurrentThreadId() || process!=Environment.ProcessId)
            throw new IOException("Unrecognized local Win32 tray adapter");
        var h=owner.TryGetPlatformHandle()?.Handle ?? 0;
        if (h==0 || GetWindowThreadProcessId(h,out process)!=GetCurrentThreadId() || process!=Environment.ProcessId)
            throw new IOException("Test callback requires a dedicated same-process HWND");
        TestAddress=(h,7421);
        TestNotify=(action,request)=>{
            if (request.Size!=976 || request.Handle!=h || request.Id!=7421 || request.Flags!=16 ||
                request.IconFlags!=1 || request.Duration!=2500 || action!=1 || request.Message!=0 ||
                request.Body.Length>255 || request.Title!=(request.Body.Length==0 ? "" : "截图已保存，点击定位文件"))
                throw new IOException("Unexpected NOTIFYICONDATAW for the existing icon");
            saved.Add(request.Body);
            return accept;
        };
        return (code,ours)=>{
            if (owner.TryGetPlatformHandle()?.Handle!=h || !owner.IsVisible)
                throw new IOException("Detached receiver");
            SendMessageW(h,TrayMessage,ours?7421u:7420u,(nint)code);
        };
    }

    internal static void ResetReceiver() { TestAddress=null; TestNotify=null; }
}

public partial class SaveWindow
{
    internal async Task CheckBalloonWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        if (app.MainWindow!=this || !workbench || IsVisible || tray!=null || registered.Count!=0 || closed ||
            source!=null || quickBalloon!=null || quickNotice!=null || testQuickRevealRequest!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Detached test profile required");
        string route=Environment.GetEnvironmentVariable("FLYPIN_BALLOON_WIN")!;
        string a=Path.Combine(Root,"第一张, 预览 #1.png"),b=Path.Combine(Root,"第二张.png");
        File.WriteAllBytes(a,[1]);
        File.WriteAllBytes(b,[2]);
        var commands=new List<ProcessStartInfo>();
        var requests=new List<string>();
        var target=new Window { Title="快存回调接收测试",Width=260,Height=120,ShowInTaskbar=false };
        try
        {
            target.Show();
            testQuickRevealRequest=commands.Add;
            var send=WindowsTrayNotice.SetReceiver(target,requests,route!="refused");
            QuickSaved(a,true);
            if (route=="refused")
            {
                Check(requests.SequenceEqual([a]) && quickNotice?.IsVisible==true && quickBalloon==null &&
                    !IsVisible,"F03-20 shell rejection uses the clickable notice without opening workbench");
                return;
            }
            Check(requests.SequenceEqual([a]) && quickBalloon is { Pending:true } && quickNotice==null && !IsVisible,
                "F03-20 existing icon MODIFY contains title and full path, local receiver only, no new windows");
            switch(route)
            {
                case "click":
                    send(0x405,false);
                    await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                    Check(quickBalloon!.Pending && commands.Count==0,"F03-20 ignores another notification ID");
                    send(0x405,true);
                    send(0x405,true);
                    await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                    Check(!quickBalloon!.Pending && commands.Count==1 && commands[0].Arguments=="/select,\""+a+"\"",
                        "F03-20 native click routes exactly once to matching Explorer request");
                    break;
                case "replace":
                    QuickSaved(b,true);
                    send(0x405,true);
                    await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                    Check(requests.SequenceEqual([a,""]) && quickNotice?.IsVisible==true && quickLocation==b &&
                        commands.Count==0,"F03-20 replacement revokes prior click and shows only the new application notice");
                    break;
                case "burst":
                    var third=Path.Combine(Root,"第三张.png");
                    File.WriteAllBytes(third,[3]);
                    QuickSaved(b,true);
                    QuickSaved(third,true);
                    Check(requests.SequenceEqual([a,""]) && quickNotice?.IsVisible==true && quickLocation==third,
                        "F03-20 three quick saves share one native cancellation, last path stays inline");
                    send(0x405,true);
                    await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                    Check(quickBalloon is { Pending:false } && commands.Count==0 && quickNotice?.IsVisible==true,
                        "F03-20 late click for the first file never reveals or dismisses the third");
                    QuickSaved(b,true);
                    send(0x405,true);
                    await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                    Check(requests.SequenceEqual([a,"",b]) && quickNotice==null && commands.Count==1 &&
                        commands[0].Arguments=="/select,\""+b+"\"","F03-20 acknowledged ID can deliver the next file once");
                    break;
                case "silent":
                    send(0x405,true);
                    QuickSaved(b,false);
                    await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                    Check(quickBalloon==null && quickLocation==null && commands.Count==0 && quickNotice==null,
                        "F03-20 silent save revokes an already posted reveal");
                    break;
                case "timeout":
                    send(0x404,true);
                    send(0x405,true);
                    await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                    Check(!quickBalloon!.Pending && commands.Count==0,"F03-20 timeout releases the click handler");
                    break;
                default: throw new ArgumentException(route);
            }
        }
        finally
        {
            ++quickNoticeSerial;
            quickBalloon?.Dispose();
            quickBalloon=null;
            quickNotice?.Close();
            WindowsTrayNotice.ResetReceiver();
            target.Close();
            testQuickRevealRequest=null;
        }
    }
}
#endif
