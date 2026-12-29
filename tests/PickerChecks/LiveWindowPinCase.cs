#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private const string LiveProbeDesktop="FLYPIN_PRIVATE_LIVE_DESKTOP";
    private const string LiveProbeEnd="FLYPIN_PRIVATE_LIVE_END";

    private static void RequireLiveDesktop()
    {
        if (ProfileTestDesktop.Require()!=Environment.GetEnvironmentVariable(LiveProbeDesktop) ||
            !Console.IsInputRedirected || !Console.IsOutputRedirected)
            throw new IOException("Expected the parent's private non-input desktop and redirected pipes");
    }

    // PrintWindow(..., PW_RENDERFULLCONTENT) can return a composited surface
    // without sending WM_PRINT to the client. Count actual frame requests on
    // the production reader's stdin instead, without changing a single line.
    private sealed class LiveRequestProbe(TextReader input,Semaphore requests) : TextReader
    {
        public override string? ReadLine()
        {
            var line=input.ReadLine();
            if (line is "frame-source" or "frame" || line?.StartsWith("area ",StringComparison.Ordinal)==true)
                requests.Release();
            return line;
        }
    }

    internal static int RunPrivateLiveWindowWorker()
    {
        RequireLiveDesktop();
        if (!OperatingSystem.IsWindows() ||
            !Guid.TryParseExact(Environment.GetEnvironmentVariable(LiveProbeEnd),"N",out var id)) return 2;
        using var ended=EventWaitHandle.OpenExisting("FlyPin-Live-"+id.ToString("N"));
        using var requests=Semaphore.OpenExisting("FlyPin-Live-Reads-"+id.ToString("N"));
        Console.SetIn(new LiveRequestProbe(Console.In,requests));
        try { return DesktopCapture.RunWinWindowWorker(); }
        finally { ended.Set(); }
    }

    internal static int RunPrivateLivePinFixture()
    {
        RequireLiveDesktop();
        return PrivateLiveClient.Run();
    }

    internal async Task CheckLiveWindowPin(IClassicDesktopStyleApplicationLifetime app)
    {
        var desktop=ProfileTestDesktop.Require();
        if (!OperatingSystem.IsWindows() || app.MainWindow!=this || !workbench || IsVisible || canReactivate ||
            capturing || tray!=null || registered.Count!=0 || pins.Count!=0 || source!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected an isolated, unused Windows workbench");
        string[] all=["cover","minimize","close","freeze"];
        var routes=Environment.GetEnvironmentVariable("FLYPIN_LIVE_WINDOW_PIN")?.Split(',') ?? all;
        if (routes.Except(all).Any() || routes.Distinct().Count()!=routes.Length)
            throw new ArgumentException("Expected cover,minimize,close,freeze");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(28));
        var token=deadline.Token;
        var previous=pinSession;
        var oldDesktop=Environment.GetEnvironmentVariable(LiveProbeDesktop);
        var oldEnd=Environment.GetEnvironmentVariable(LiveProbeEnd);
        var crop=PrivateLiveClient.Crop;
        static MenuItem Item(ContextMenu menu,string text)=>menu.Items.OfType<MenuItem>().Single(m=>m.Header as string==text);
        static void Click(MenuItem item)=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        static SKBitmap Sample(PixelSize size)
        {
            var image=new SKBitmap(size.Width,size.Height,SKColorType.Bgra8888,SKAlphaType.Premul);
            image.Erase(SKColors.Silver);
            return image;
        }
        bool Frame(PinWindow pin,int tone)
        {
            using var frame=SKBitmap.Decode(pin.LivePng());
            if (frame.Width!=crop.Width || frame.Height!=crop.Height) return false;
            for (int y=0;y<crop.Height;y++)
                for (int x=0;x<crop.Width;x++)
                    if (frame.GetPixel(x,y)!=(x<27 && y<13 ? SKColors.White : PrivateLiveClient.Tones[tone])) return false;
            return true;
        }
        try
        {
            pinSession=new PinSessionSettings(false,false);
            Environment.SetEnvironmentVariable(LiveProbeDesktop,desktop);
            foreach (var route in routes)
            {
                string label="F04-34 "+route+" ";
                var id=Guid.NewGuid().ToString("N");
                using var ended=new EventWaitHandle(false,EventResetMode.ManualReset,"FlyPin-Live-"+id);
                using var requests=new Semaphore(0,int.MaxValue,"FlyPin-Live-Reads-"+id);
                Environment.SetEnvironmentVariable(LiveProbeEnd,id);
                var path=Environment.ProcessPath ?? throw new IOException("Native apphost required");
                var start=new ProcessStartInfo(path) { UseShellExecute=false,CreateNoWindow=true,
                    RedirectStandardInput=true,RedirectStandardOutput=true };
                if (Path.GetFileNameWithoutExtension(path)=="dotnet") start.ArgumentList.Add(typeof(ClassicDesktopCheck).Assembly.Location);
                start.ArgumentList.Add("--live-pin-fixture");
                using var client=Process.Start(start) ?? throw new IOException(label+"client unavailable");
                nint hwnd=0;
                long Send(uint action)=>PrivateLiveClient.Send(client,hwnd,action);
                SnapWindow Client()
                {
                    var windows=new Dictionary<int,SnapWindow>();
                    DesktopCapture.WindowsBoxes(windows);
                    return windows.Values.Single(w=>w.Handle==hwnd && w.ProcessId==client.Id);
                }
                async Task Until(Func<bool> ready,string step)
                {
                    try { await InkUndoCase.Until(ready,step,token); }
                    catch (Exception ex)
                    {
                        throw new IOException($"{label}{step}, status={Message.Text}, pins={pins.Count}, capturing={capturing}, readerEnded={ended.WaitOne(0)}",ex);
                    }
                }
                try
                {
                    if (!long.TryParse(await client.StandardOutput.ReadLineAsync(token),out var raw) || raw==0)
                        throw new IOException(label+"private client failed to map");
                    hwnd=(nint)raw;
                    var window=Client();
                    var rect=window.Bounds;
                    if (rect!=PrivateLiveClient.Initial) throw new IOException(label+"unexpected source "+rect);
                    var target=LivePinTarget.FromHit(window,rect.TransformTo(rect.Size),crop)
                        ?? throw new IOException(label+"original client proof missing");
                    var anchor=new ReviewAnchor(rect,rect.Size,crop,ReviewAnchor.CurrentBackend) { ActiveWindow=target };
                    if (route=="freeze")
                    {
                        SetSource(Sample(crop.Size));
                        Check(!Item(BuildMediaMenu(),"实时窗口贴图").IsEnabled,label+"unbound image disables the workbench entry");
                    }
                    SetSource(Sample(crop.Size),anchor:anchor);
                    Report("");
                    if (!IsVisible) Show();
                    await pendingPreview.WaitAsync(token);
                    var button=workbenchCommands["长截图 / 录屏…"];
                    await Until(()=>button.IsEffectivelyVisible && button.Bounds.Width>0,"workbench");
                    button.BringIntoView();
                    var menu=BuildMediaMenu();
                    var live=Item(menu,"实时窗口贴图");
                    menu.Open(button);
                    try
                    {
                        await Until(()=>live.IsEffectivelyVisible && live.IsEffectivelyEnabled && live.Bounds.Width>0,"live command");
                        Click(live);
                    }
                    finally { if (menu.IsOpen) menu.Close(); }
                    await Until(()=>pins.Count==1 && pins.Single().IsLive,"first client frame");
                    var pin=pins.Single();
                    var view=(Border)pin.Content!;
                    var popup=view.ContextMenu!;
                    var freeze=Item(popup,"转为图片贴图");
                    Check(pin.MatchesLiveSource && pin.IsVisible && Frame(pin,0) && freeze.IsVisible &&
                        Message.Text=="正在共享所选窗口 · 按 F 定格，关闭贴图停止共享。" &&
                        !OwnedWindows.Any(w=>w.IsVisible) && CurrentReviewAnchor()==anchor,
                        label+$"workbench client PID {client.Id}, HWND {hwnd}, crop {crop}, exact first frame and active hint");

                    if (route=="cover")
                    {
                        Send(PrivateLiveClient.Move);
                        Send(PrivateLiveClient.Next);
                        await Until(()=>pin.LiveReplacements>0 && Frame(pin,1),"changed crop after move");
                        Check(Client().Bounds==PrivateLiveClient.Moved && pin.MatchesLiveSource,
                            label+"moved original, exact shifted content at the unchanged client crop");
                        var overlay=(nint)Send(PrivateLiveClient.Cover);
                        var moved=PrivateLiveClient.Moved;
                        var at=new PixelPoint(moved.X+crop.X+80,moved.Y+crop.Y+45);
                        await Until(()=>ThroughProbe.Hit(at)==overlay,"actual occluding HWND");
                        int before=pin.LiveReplacements;
                        Send(PrivateLiveClient.Next);
                        await Until(()=>pin.LiveReplacements>before && Frame(pin,2),"new crop underneath cover");
                        Check(ThroughProbe.Hit(at)==overlay && pin.MatchesLiveSource && pin.IsLive,
                            label+"source changed while fully covered, no occluding pixels");
                        pin.ExitSession(false);
                        await Until(()=>pins.Count==0 && ended.WaitOne(0),"close live pin and stop reader");
                    }
                    else
                    {
                        if (route=="freeze")
                        {
                            popup.Open(view);
                            try
                            {
                                await Until(()=>freeze.IsEffectivelyVisible && freeze.IsEffectivelyEnabled && freeze.Bounds.Width>0,
                                    "freeze menu");
                                // Change the client and click synchronously on the same UI turn.
                                // No periodic reader can update the displayed bitmap in between.
                                Send(PrivateLiveClient.Next);
                                Click(freeze);
                            }
                            finally { if (popup.IsOpen) popup.Close(); }
                        }
                        else if (route=="minimize")
                        {
                            Send(PrivateLiveClient.Minimize);
                            Check(PrivateLiveClient.IsIconic(hwnd),label+"source genuinely minimized");
                        }
                        else
                        {
                            Send(PrivateLiveClient.Retire);
                            await client.WaitForExitAsync(token);
                            Check(client.ExitCode==0,label+"source destroyed and client exited");
                        }
                        await Until(()=>!pin.IsLive && ended.WaitOne(0),"reader stopped");
                        bool manual=route=="freeze";
                        Check(pin.IsVisible && !freeze.IsVisible && !pin.MatchesLiveSource && Frame(pin,manual ? 1 : 0) &&
                            Message.Text==(manual ? "已停止窗口共享，保留最后一帧。" :
                                "已保留最后一帧。窗口已关闭、隐藏、最小化或尺寸发生变化。请还原窗口后重新选择。"),
                            label+(manual ? "menu captured the newest frame and stopped" : "retained last valid frame and recovery hint")+
                            " "+Message.Text);
                        if (route=="minimize")
                        {
                            Send(PrivateLiveClient.Restore);
                            await Until(()=>!PrivateLiveClient.IsIconic(hwnd),"restore client after automatic stop");
                        }
                    }
                    if (route!="close")
                    {
                        int reads=0;
                        while (requests.WaitOne(0)) reads++;
                        int delivered=1+pin.LiveReplacements+pin.LiveDuplicates;
                        long prints=Send(PrivateLiveClient.Count)-1;
                        Send(PrivateLiveClient.Next);
                        await Task.Delay(310,token);
                        Check(reads>=delivered && reads>=(route=="cover" ? 3 : 2) && !requests.WaitOne(0) &&
                            ended.WaitOne(0) && pin.LiveReplacements+pin.LiveDuplicates+1==delivered &&
                            (route=="cover" ? pins.Count==0 : !pin.IsLive && Frame(pin,route=="freeze" ? 1 : 0)),
                            label+$"reader exited, {reads} requests, {delivered} frames, WM_PRINT={prints}; no reads after new pixels for three polling intervals");
                    }
                }
                finally
                {
                    choosingLive?.Cancel();
                    foreach (var pin in pins.ToArray()) pin.ExitSession(false);
                    if (!client.HasExited) client.Kill();
                    await client.WaitForExitAsync();
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(LiveProbeDesktop,oldDesktop);
            Environment.SetEnvironmentVariable(LiveProbeEnd,oldEnd);
            pinSession=previous;
        }
    }

    // A different PID is required by LivePinTarget. This test client draws
    // only its own synthetic surface. WM_PRINT is diagnostic, since not all
    // Windows configurations send it when retrieving the rendered surface.
    private static class PrivateLiveClient
    {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct NativeClass
        {
            public uint Style;
            public nint Callback;
            public int ClassBytes,WindowBytes;
            public nint Instance,Icon,Cursor,Brush,Menu;
            public string Name;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Box(int x,int y,int right,int bottom)
        {
            public int X=x,Y=y,Right=right,Bottom=bottom;
        }
        private delegate nint Handler(nint hwnd,uint message,nint w,nint l);
        [DllImport("kernel32",CharSet=CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
        [DllImport("user32",CharSet=CharSet.Unicode)] private static extern ushort RegisterClass(ref NativeClass type);
        [DllImport("user32",CharSet=CharSet.Unicode)] private static extern nint CreateWindowEx(uint extended,string type,
            string caption,uint style,int x,int y,int width,int height,nint parent,nint menu,nint instance,nint data);
        [DllImport("user32")] private static extern nint SetThreadDpiAwarenessContext(nint context);
        [DllImport("user32")] private static extern int GetMessageW(nint msg,nint window,uint first,uint last);
        [DllImport("user32")] private static extern nint DispatchMessageW(nint msg);
        [DllImport("user32")] private static extern nint DefWindowProcW(nint hwnd,uint message,nint w,nint l);
        [DllImport("user32")] private static extern void PostQuitMessage(int code);
        [DllImport("user32")] private static extern nuint SetTimer(nint window,nuint id,uint ms,nint callback);
        [DllImport("user32")] private static extern bool ShowWindow(nint hwnd,int action);
        [DllImport("user32")] private static extern bool DestroyWindow(nint hwnd);
        [DllImport("user32")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,uint flags);
        [DllImport("user32")] private static extern nint GetDC(nint hwnd);
        [DllImport("user32")] private static extern int ReleaseDC(nint hwnd,nint dc);
        [DllImport("user32")] private static extern bool ValidateRect(nint hwnd,nint rect);
        [DllImport("user32")] private static extern bool InvalidateRect(nint hwnd,nint rect,bool erase);
        [DllImport("user32")] private static extern int FillRect(nint dc,ref Box rect,nint brush);
        [DllImport("gdi32")] private static extern nint CreateSolidBrush(uint color);
        [DllImport("gdi32")] private static extern bool DeleteObject(nint obj);
        [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint process);
        [DllImport("user32")] private static extern nint SendMessageTimeoutW(nint hwnd,uint message,nuint w,nint l,
            uint flags,uint timeout,out nuint result);
        [DllImport("user32")] internal static extern bool IsIconic(nint hwnd);

        internal static readonly PixelRect Crop=new(54,39,238,152);
        internal static readonly PixelRect Initial=new(65,84,384,246),Moved=new(472,123,384,246);
        internal static readonly SKColor[] Tones=[SKColors.DodgerBlue,SKColors.Gold,SKColors.LimeGreen,SKColors.Tomato];
        internal const uint Count=0,Move=1,Cover=2,Next=3,Minimize=4,Restore=5,Retire=6;
        private const uint Command=0x8000+41;

        internal static long Send(Process client,nint hwnd,uint action)
        {
            ProfileTestDesktop.Require();
            if (client.HasExited || GetWindowThreadProcessId(hwnd,out uint pid)==0 || pid!=client.Id ||
                SendMessageTimeoutW(hwnd,Command,action,0,2,1200,out var reply)==0 || reply==0)
                throw new IOException($"Private live client command {action} failed");
            return checked((long)reply);
        }

        private static void Fill(nint dc,Box rect,SKColor color)
        {
            var brush=CreateSolidBrush((uint)(color.Red | color.Green<<8 | color.Blue<<16));
            try { FillRect(dc,ref rect,brush); }
            finally { DeleteObject(brush); }
        }

        internal static int Run()
        {
            SetThreadDpiAwarenessContext(-4);
            nint source=0,cover=0;
            int tone=0,prints=0;
            void Draw(nint dc,bool covered)
            {
                Fill(dc,new(0,0,Initial.Width,Initial.Height),covered ? SKColors.Magenta : SKColors.Black);
                if (covered) return;
                Fill(dc,new(Crop.X,Crop.Y,Crop.Right,Crop.Bottom),Tones[tone]);
                Fill(dc,new(Crop.X,Crop.Y,Crop.X+27,Crop.Y+13),SKColors.White);
            }
            Handler callback=(hwnd,msg,w,l)=>
            {
                if (msg==0x000F)
                {
                    var dc=GetDC(hwnd);
                    if (dc!=0) { Draw(dc,hwnd==cover); ReleaseDC(hwnd,dc); }
                    ValidateRect(hwnd,0);
                    return 0;
                }
                if (msg is 0x0317 or 0x0318 && w!=0)
                {
                    if (hwnd==source) prints++;
                    Draw(w,hwnd==cover);
                    return 1;
                }
                if (hwnd==source && msg==Command)
                {
                    switch ((uint)w)
                    {
                        case Move:
                            if (!SetWindowPos(source,0,Moved.X,Moved.Y,0,0,0x15)) return 0;
                            break;
                        case Cover:
                            if (!SetWindowPos(cover,-1,Moved.X,Moved.Y,Moved.Width,Moved.Height,0x50)) return 0;
                            return cover;
                        case Next:
                            tone=(tone+1)%Tones.Length;
                            InvalidateRect(source,0,false);
                            break;
                        case Minimize: ShowWindow(source,6); break;
                        case Restore: ShowWindow(source,4); break;
                        case Retire: return DestroyWindow(source) ? 1 : 0;
                        case Count: break;
                        default: return 0;
                    }
                    return prints+1;
                }
                if (hwnd==source && msg==0x0113) { DestroyWindow(hwnd); return 0; }
                if (hwnd==source && msg==2) PostQuitMessage(0);
                return DefWindowProcW(hwnd,msg,w,l);
            };
            var type=new NativeClass { Instance=GetModuleHandle(null),Name="FlyPinLiveFixture",
                Callback=Marshal.GetFunctionPointerForDelegate(callback) };
            if (RegisterClass(ref type)==0) return 2;
            nint Window(string title)=>CreateWindowEx(0x08000000,type.Name,title,0x80000000,
                Initial.X,Initial.Y,Initial.Width,Initial.Height,0,0,type.Instance,0);
            source=Window("FlyPin private source");
            cover=Window("FlyPin private cover");
            if (source==0 || cover==0 || SetTimer(source,1,28000,0)==0) return 3;
            ShowWindow(source,4);
            Console.WriteLine((long)source);
            Console.Out.Flush();
            var message=Marshal.AllocHGlobal(64);
            try
            {
                while (GetMessageW(message,0,0,0)>0) DispatchMessageW(message);
            }
            finally
            {
                DestroyWindow(cover);
                Marshal.FreeHGlobal(message);
                GC.KeepAlive(callback);
            }
            return 0;
        }
    }
}
#endif
