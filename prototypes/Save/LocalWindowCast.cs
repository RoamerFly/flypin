using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

internal interface ILiveWindow : IAsyncDisposable
{
    CancellationToken Revoked { get; }
    Task<SKBitmap?> Read(bool first,CancellationToken cancel);
}

internal sealed class LocalWindowCast : ILiveWindow
{
    internal static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
    private readonly Process worker;
    private readonly CancellationTokenSource ended=new();
    private readonly byte[] header=new byte[8];
    private readonly LiveFrameBuffer frames=new();
    internal DesktopCapture.WinSource? Source { get; private set; }
    internal MacPointer.LiveSource? MacSource { get; private set; }
    internal PixelRect? Selection { get; set; }
    private Action? x11FocusFailed;
    // Read owns both pipes. Queue a single action for the next UI read so
    // an outstanding frame can never be mistaken for a focus reply.
    internal void RequestX11Focus(Action failed) => x11FocusFailed=failed;
    public CancellationToken Revoked=>ended.Token;

    private LocalWindowCast()
    {
        var exe=Environment.ProcessPath ?? throw new IOException("无法启动窗口读取进程。");
        var info=new ProcessStartInfo(exe) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true };
        if (Path.GetFileNameWithoutExtension(exe)=="dotnet") info.ArgumentList.Add(typeof(Program).Assembly.Location);
        info.ArgumentList.Add("--live-window-worker");
        worker=Process.Start(info) ?? throw new IOException("无法启动窗口读取进程。");
        worker.Exited+=(_,_)=>ended.Cancel();
        worker.EnableRaisingEvents=true;
    }

    private void AbortRead()
    {
        // Some redirected Windows pipes cannot interrupt an outstanding read.
        // Terminating just this worker releases both the pipe and its native handles.
        try { if (!worker.HasExited) worker.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static async Task<int> Choose(Window owner,string[] labels,CancellationToken cancel,bool review)
    {
        var dialog=new Window { Title=review ? "窗口复拍 · 选择窗口" : "实时窗口贴图 · 选择窗口",Width=520,Height=410,MinWidth=360,MinHeight=260,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Topmost=true };
        var list=new ListBox { ItemsSource=labels };
        var ok=new Button { Content="选择区域",IsEnabled=false };
        var back=new Button { Content="取消" };
        var row=new StackPanel { Orientation=Orientation.Horizontal,Spacing=10,HorizontalAlignment=HorizontalAlignment.Right,
            Children={back,ok} };
        var grid=new Grid { RowDefinitions=new RowDefinitions("Auto,*,Auto"),RowSpacing=12,Margin=new Thickness(18) };
        var instructions=new StackPanel { Spacing=4 };
        instructions.Children.Add(new TextBlock { Text=review ? "框选跟随区域，按比例适应窗口缩放。关闭跟随窗口即可停止共享。" : "选择窗口后框选区域。按 F 定格并停止共享。",
            TextWrapping=Avalonia.Media.TextWrapping.Wrap });
        if (!review)
            instructions.Children.Add(new TextBlock { Text="画面停住时，右键贴图，选择「更多操作 → 切回源窗口」。最小化源窗口会停止共享。",
                TextWrapping=Avalonia.Media.TextWrapping.Wrap,FontSize=13 });
        grid.Children.Add(instructions);
        Grid.SetRow(list,1);
        Grid.SetRow(row,2);
        grid.Children.Add(list);
        grid.Children.Add(row);
        dialog.Content=grid;
        void Accept() { if (list.SelectedIndex>=0) dialog.Close(list.SelectedIndex+1); }
        list.SelectionChanged+=(_,_)=>ok.IsEnabled=list.SelectedIndex>=0;
        list.DoubleTapped+=(_,_)=>Accept();
        ok.Click+=(_,_)=>Accept();
        back.Click+=(_,_)=>dialog.Close();
        dialog.AddHandler(InputElement.KeyDownEvent,(_,e)=>{
            if (e.Key==Key.Escape) dialog.Close();
            else if (e.Key==Key.Enter && !back.IsKeyboardFocusWithin) Accept();
            else if (e.Key is Key.Home or Key.End)
            {
                list.SelectedIndex=e.Key==Key.Home ? 0 : labels.Length-1;
                list.ScrollIntoView(list.SelectedIndex);
                ok.Focus();
            }
            else return;
            e.Handled=true;
        },Avalonia.Interactivity.RoutingStrategies.Tunnel);
        dialog.Opened+=(_,_)=>list.Focus();
        using var registration=cancel.Register(()=>Dispatcher.UIThread.Post(()=>{ if (dialog.IsVisible) dialog.Close(); }));
        return await dialog.ShowDialog<int>(owner)-1;
    }

    private bool reviewFrames;

    internal static async Task<LocalWindowCast?> Open(Window owner,CancellationToken cancel,bool review=false,
        LivePinTarget? target=null)
    {
        if (OperatingSystem.IsMacOS()) MacPointer.CheckLiveAccess();
        var cast=new LocalWindowCast { reviewFrames=review };
        bool selected=false;
        try
        {
            using var stop=cancel.Register(cast.AbortRead);
            var stream=cast.worker.StandardOutput.BaseStream;
            await stream.ReadExactlyAsync(cast.header.AsMemory(0,4),cancel);
            int length=BitConverter.ToInt32(cast.header);
            if (length is <2 or >4194304) throw new IOException("窗口列表过大。");
            var data=new byte[length];
            await stream.ReadExactlyAsync(data,cancel);
            var names=JsonSerializer.Deserialize<string[]>(data);
            if (names==null || names.Length==0) throw new IOException("没有可共享的可见窗口。");
            using var until=CancellationTokenSource.CreateLinkedTokenSource(cancel,cast.Revoked);
            string request;
            if (target != null)
            {
                if (review) throw new IOException("复拍需要重新选择窗口。");
                request=target.Window.Request;
            }
            else
            {
                int index=await Choose(owner,names,until.Token,review);
                if (index<0 || until.IsCancellationRequested) return null;
                request=index.ToString();
            }
            await cast.worker.StandardInput.WriteLineAsync(request);
            selected=true;
            return cast;
        }
        catch (EndOfStreamException) when (OperatingSystem.IsMacOS())
        { throw new IOException("无法打开窗口列表，请检查屏幕录制权限并重新启动 FlyPin。"); }
        catch (EndOfStreamException) { throw new IOException(OperatingSystem.IsWindows() ? "无法打开窗口列表。" : "无法打开窗口列表，请检查 XComposite 扩展、libXcomposite 和 libXmu。"); }
        finally { if (!selected) await cast.DisposeAsync(); }
    }

    // Like 1.0.1 GrabAgain, request foreground only for the exact live
    // client. A successful focus reply is never a visibility guarantee.
    internal static async Task<bool> RevealForRetake(Window owner, LivePinTarget target, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux() || DesktopCapture.UsesPortal || target.Window.Process==0) return false;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            await using var cast=await Open(owner,limit.Token,target:target);
            if (cast==null) return false;
            using var stop=limit.Token.Register(cast.AbortRead);
            await cast.worker.StandardInput.WriteLineAsync("focus");
            await cast.worker.StandardOutput.BaseStream.ReadExactlyAsync(cast.header.AsMemory(0,1),limit.Token);
            return cast.header[0]==1;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or
            InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            token.ThrowIfCancellationRequested();
            return false;
        }
    }

    public async Task<SKBitmap?> Read(bool first,CancellationToken cancel)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        using var stop=deadline.Token.Register(AbortRead);
        try
        {
            string request=Selection is { } r
                ? FormattableString.Invariant($"area {r.X} {r.Y} {r.Width} {r.Height}") : "frame";
            bool withSource=!reviewFrames && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) && first && Selection==null;
            var stream=worker.StandardOutput.BaseStream;
            if (x11FocusFailed is { } failed)
            {
                x11FocusFailed=null;
                await worker.StandardInput.WriteLineAsync("focus");
                await stream.ReadExactlyAsync(header.AsMemory(0,1),deadline.Token);
                if (header[0]==0) failed();
            }
            await worker.StandardInput.WriteLineAsync(reviewFrames ? "review-frame" : withSource ? "frame-source" : request);
            await stream.ReadExactlyAsync(header,deadline.Token);
            int width=BitConverter.ToInt32(header),height=BitConverter.ToInt32(header,4);
            DesktopCapture.CheckImageSize(width,height);
            int length=checked(width*height*4);
            if (!await frames.ReadChanged(stream,width,height,first,deadline.Token)) return null;
            if (withSource && OperatingSystem.IsMacOS())
            {
                var identity=new byte[24];
                await stream.ReadExactlyAsync(identity,deadline.Token);
                MacSource=new MacPointer.LiveSource(BitConverter.ToUInt32(identity),BitConverter.ToInt32(identity,4),
                    BitConverter.ToDouble(identity,8),BitConverter.ToDouble(identity,16));
            }
            else if (withSource)
            {
                var identity=new byte[16];
                await stream.ReadExactlyAsync(identity,deadline.Token);
                Source=new DesktopCapture.WinSource((nint)BitConverter.ToInt64(identity),
                    BitConverter.ToUInt32(identity,8),BitConverter.ToUInt32(identity,12),width,height);
            }
            var frame=new SKBitmap(width,height,SKColorType.Bgra8888,SKAlphaType.Opaque);
            Marshal.Copy(frames.Pixels,0,frame.GetPixels(),length);
            return DesktopCapture.MakeOpaque(frame);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        { throw new IOException("读取窗口画面超时。"); }
        catch (IOException) when (cancel.IsCancellationRequested) { throw new OperationCanceledException(cancel); }
        catch (IOException) when (deadline.IsCancellationRequested) { throw new IOException("读取窗口画面超时。"); }
        catch (IOException) when (OperatingSystem.IsMacOS())
        { throw new IOException("请检查屏幕录制权限、窗口可见性和尺寸，重新选择窗口。"); }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            var exited=worker.WaitForExitAsync();
            var status=await Task.WhenAny(exited,Task.Delay(150))==exited ? worker.ExitCode : -1;
            cancel.ThrowIfCancellationRequested();
            throw new IOException(status switch {
                3 => "窗口已关闭、隐藏、最小化或尺寸发生变化。请还原窗口后重新选择。",
                4 => "窗口未能提供画面。请切回源窗口后重试。",
                5 => "源窗口未响应。请等待窗口恢复后再试。",
                _ => "无法继续读取窗口，请重新选择。"
            });
        }
        catch (IOException) { throw new IOException("窗口已关闭、隐藏或尺寸发生变化，请重新选择窗口。"); }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            worker.StandardInput.Close();
            var exit=worker.WaitForExitAsync();
            if (await Task.WhenAny(exit,Task.Delay(350))!=exit && !worker.HasExited) worker.Kill();
            await exit;
        }
        finally { worker.Dispose(); }
    }
}
