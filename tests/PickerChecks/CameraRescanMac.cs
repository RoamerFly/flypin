#if CLASSIC_NATIVE
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Diagnostics;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckCameraRescanMac(IClassicDesktopStyleApplicationLifetime app)
    {
        string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        const string variable="FLYPIN_TEST_CAMERA_LIST";
        var repo=Env("GITHUB_WORKSPACE")!;
        if (!OperatingSystem.IsMacOS() || Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Env("RID") is not ("osx-arm64" or "osx-x64") || Env(variable)!=null ||
            Root!=Path.Combine(repo,"artifacts","parity",Env("RID")!,"camera-rescan-mac") ||
            app.MainWindow!=this || tray!=null || registered.Count!=0 || IsVisible ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Expected the private hosted Mac profile");

        var helper=Path.Combine(Root,"FlyPin.TestCamera");
        if (File.Exists(helper)) throw new IOException("Stale camera test binary");
        var src=Path.Combine(repo,"prototypes","Recording","mac_camera.m");
        async Task Compile(bool fixture)
        {
            var info=new ProcessStartInfo("/usr/bin/xcrun"){
                UseShellExecute=false, ArgumentList={"clang","-fobjc-arc","-mmacosx-version-min=13.0",src}
            };
            if (!fixture) info.ArgumentList.Add("-fsyntax-only");
            else
            {
                info.ArgumentList.Add("-DFLYPIN_CAMERA_FIXTURE");
                foreach (string name in new[]{"Foundation","AVFoundation","CoreMedia","CoreVideo","CoreImage","CoreGraphics"})
                {
                    info.ArgumentList.Add("-framework");
                    info.ArgumentList.Add(name);
                }
                info.ArgumentList.Add("-o");
                info.ArgumentList.Add(helper);
            }
            using var proc=Process.Start(info) ?? throw new IOException("Cannot compile helper");
            await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(16));
            if (proc.ExitCode!=0) throw new IOException("Camera helper compilation failed");
        }
        // Compile the production branch, but execute only the test branch
        // without AVFoundation device enumeration or permission requests.
        await Compile(false);
        await Compile(true);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        int calls=0;
        Task<Dictionary<string,string>> Read()
        {
            calls++;
            return CameraDevices.MacList(helper);
        }
        var options=new RecordingOptions(new(true,null,null,null,null,null),new(20,30,640,360),Root,
            false,false,false,false,false,null,[],cameraQuery:Read);
        var modal=ShowCapturableDialog<bool>(options,this);
        try
        {
            await InkUndoCase.Until(()=>options.IsVisible && options.ClientSize.Width>320,"native camera options",stop.Token);
            options.UpdateLayout();
            T Field<T>(string name) where T:Control =>
                options.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
            var load=Field<Button>("loadCameras");
            var start=Field<Button>("start");
            var refresh=Field<Button>("refreshDevices");
            var camera=Field<ComboBox>("cameraDevice");
            var corner=Field<ComboBox>("cameraCorner");
            var notice=Field<TextBlock>("deviceNotice");
            bool Has(string text)=>notice.Text?.Contains(text)==true;
            async Task Scan(Button button,string mode)
            {
                Environment.SetEnvironmentVariable(variable,mode);
                int before=calls;
                if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || !options.IsVisible)
                    throw new IOException("Cannot click "+button.Name+" for "+mode);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await InkUndoCase.Until(()=>calls==before+1 && (modal.IsCompleted || refresh.IsEffectivelyEnabled),
                    "camera "+mode,stop.Token);
            }
            Check(calls==0 && start.IsEnabled,"F09-08 no automatic camera lookup");
            await Scan(load,"empty");
            Check(load.Content as string=="未发现摄像头，点击重试" && start.IsEnabled,"F09-08 empty device list");
            await Scan(load,"denied");
            Check(Has("访问被拒绝") && load.IsVisible && start.IsEnabled,"F09-08 denied is not empty; screen-only available");
            await Scan(load,"ok");
            camera.IsDropDownOpen=false;
            camera.SelectedIndex=2;
            corner.SelectedIndex=2;
            const string second="av:dHdv";
            bool Original()=>options.Camera==second && options.Corner==2 && corner.IsEnabled;
            Check(Original() && !Has("访问被拒绝"),"F09-08 second same-name camera selected at top right");
            foreach (var (mode,warning) in new[]{("restricted","系统限制"),("failure","读取失败"),("malformed","读取失败")})
            {
                await Scan(refresh,mode);
                Check(Original() && Has(warning) && !Has("已断开"),"F09-08 "+mode+" retained ID and corner");
            }
            await Scan(start,"denied");
            Check(Original() && options.IsVisible && !modal.IsCompleted && Has("访问被拒绝"),
                "F09-08 denied before start leaves selection open");
            await Scan(refresh,"unplug");
            Check(options.Camera==null && !corner.IsEnabled && !start.IsEnabled && Has("摄像头已断开"),
                "F09-08 only a confirmed removal disables recording");
            await Scan(refresh,"ok");
            Check(Original() && !Has("已断开") && !Has("访问被拒绝") && start.IsEnabled,
                "F09-08 reconnect selected same ID and corner");
            await Scan(start,"ok");
            Check(await modal.WaitAsync(stop.Token) && options.Camera==second && options.Corner==2 && calls==10,
                "F09-08 selected camera rechecked without opening a real camera");
            Console.WriteLine("::notice title=Mac camera rescan::10 native fixture --list calls, denied, restricted, empty, failed, malformed, same-name removal and reconnect, retained top right, accepted only after recheck");
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable,null);
            if (options.IsVisible) options.Close(false);
        }
    }
}
#endif
