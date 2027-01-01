#if CLASSIC_NATIVE
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyDeviceOptions(string output)
    {
        var log=Path.Combine(output,"device-options.txt");
        var selected=Environment.GetEnvironmentVariable("FLYPIN_DEVICE_CASES")?.Split(',');
        RecordingAudioDevice[] devices=[new("output-A","内置输出",true),new("mic-1","桌面麦",false),new("mic-2","桌面麦",false)];
        var failures=new List<Exception>();
        Show();
        if (selected==null || selected.Contains("08-warning"))
        {
            var warning=new TextBlock { Text="摄像头不可用" };
            var toggle=new Button();
            void CheckWarning(bool recording,bool blocked,string suffix)
            {
                RecordingToolbar.CameraHint(warning,toggle,recording,blocked);
                if (ToolTip.GetTip(warning) as string!="请检查摄像头权限和连接。"+suffix)
                    throw new IOException("08-warning unexpected camera recovery hint: "+ToolTip.GetTip(warning));
            }
            toggle.IsVisible=false;
            CheckWarning(true,false,"停止并保存后，可重新录制。");
            CheckWarning(true,true,"");
            toggle.IsVisible=true;
            CheckWarning(true,false,"暂停后点继续，可重试原摄像头。");
            CheckWarning(false,false,"点继续可重试原摄像头。");
            CheckWarning(false,true,"");
            toggle.IsEnabled=false;
            CheckWarning(false,false,"");
            File.AppendAllText(log,"08-warning quick, compact, paused and unavailable camera hints PASS\n");
        }
        foreach(var key in new[] {"06","06-missing","06-label","07","08","08-width","08-height","08-min"})
        {
            if(selected!=null && !selected.Contains(key)) continue;
            var available=devices;
            var video=new Dictionary<string,string>();
            int reads=0;
            bool missing=key=="06-missing";
            var area=key=="08-min" ? new PixelRect(0,0,2,2) : new PixelRect(0,0,key=="08-width"?63:64,key=="08-height"?47:48);
            string? notice=missing ? "音频组件不可用，仍可静音录制。" : null;
            var dialog=new RecordingOptions(new(true,null,null,notice,null,null),area,output,
                false,true,false,!missing,!missing,notice,devices,
                ()=>Task.FromResult(available),()=>++reads==2 ? throw new IOException("摄像头未授权") : Task.FromResult(video));
            var modal=dialog.ShowDialog<bool>(this);
            try
            {
                await Task.Delay(65);
                dialog.UpdateLayout();
                T Get<T>(string name) where T:Control => dialog.GetVisualDescendants().OfType<T>().Single(x=>x.Name==name);
                void Click(string name)=>Get<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                void Check(bool ok,string reason)
                {
                    if(!ok) throw new IOException(key+" "+reason);
                    File.AppendAllText(log,key+" "+reason+" PASS\n");
                }
                var speaker=Get<CheckBox>("systemAudio");
                var mic=Get<CheckBox>("microphone");
                var speakers=Get<ComboBox>("systemAudioDevice");
                var mics=Get<ComboBox>("microphoneDevice");
                var start=Get<Button>("start");
                var load=Get<Button>("loadCameras");
                var hint=Get<TextBlock>("deviceNotice");
                bool shared=OperatingSystem.IsMacOS();
                var camera=Get<ComboBox>("cameraDevice");
                var corner=Get<ComboBox>("cameraCorner");
                switch(key)
                {
                    case "06":
                        Check(!dialog.CanResize && Math.Abs(dialog.ClientSize.Width-455)<=1 && Math.Abs(dialog.ClientSize.Height-406)<=1 &&
                            RecordingHeaderMatches(dialog,"录制选项",455,365) &&
                            dialog.GetVisualDescendants().OfType<Border>().Count(x=>x.Name=="Rail" && x.Width==54 && x.Height==27)==2,
                            $"录制选项窗口 {dialog.ClientSize}");
                        Check(dialog.Source==0 && !speakers.IsEnabled && !mics.IsEnabled,"默认静音");
                        speaker.IsChecked=true;
                        Check(dialog.Source==1 && speakers.IsEnabled!=shared && !mics.IsEnabled,"单系统声音");
                        mic.IsChecked=true;
                        Check(dialog.Source==3 && speakers.IsEnabled!=shared && mics.IsEnabled,"双开关");
                        await ClassicDesktopCheck.Snap(dialog,"device-options");
                        speaker.IsChecked=false;
                        Check(dialog.Source==2 && !speakers.IsEnabled && mics.IsEnabled,"单麦克风");
                        mic.IsChecked=false;
                        Check(dialog.Source==0 && !mics.IsEnabled && start.IsEnabled,"切回静音");
                        break;
                    case "06-label":
                        using(var pointer=new Pointer(101,PointerType.Mouse,true))
                        {
                            var label=Get<TextBlock>("systemAudioLabel");
                            label.RaiseEvent(new PointerPressedEventArgs(label,pointer,dialog,new Point(28,20),1,
                                new PointerPointProperties(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),0,1));
                            Check(dialog.Source==1,"点击标签切换");
                            var quick=Get<CheckBox>("quick");
                            quick.IsChecked=true;
                            Check(quick.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
                                .Any(x=>x.Name=="Tick" && x.IsVisible),"快录勾选");
                            await ClassicDesktopCheck.Snap(dialog,"device-label");
                        }
                        break;
                    case "06-missing":
                        Check(!speaker.IsEnabled && !mic.IsEnabled && Get<Button>("repairDevices").IsVisible &&
                            hint.Text==notice && dialog.Source==0 && start.IsEnabled,"音频缺失仍可静音");
                        break;
                    case "07":
                        speaker.IsChecked=mic.IsChecked=true;
                        if(!shared) speakers.SelectedIndex=1;
                        mics.SelectedIndex=2;
                        Check(mics.Items[1]?.ToString()!=mics.Items[2]?.ToString(),"同名设备可区分");
                        available=devices[..2];
                        Click("start");
                        Check(dialog.IsVisible && !start.IsEnabled && hint.Text!.Contains("麦克风") &&
                            mics.SelectedItem!.ToString()!.Contains("不可用"),"开始前发现设备断开");
                        available=devices;
                        Click("refreshDevices");
                        Check(mics.SelectedIndex==2 && start.IsEnabled,"重新接入保留 ID");
                        available=devices[..2];
                        Click("start");
                        mic.IsChecked=false;
                        Check(start.IsEnabled,"关闭失效来源");
                        mic.IsChecked=true;
                        mics.SelectedIndex=1;
                        Click("start");
                        Check(await modal.WaitAsync(TimeSpan.FromSeconds(1)) && dialog.Audio.Mic=="mic-1" &&
                            dialog.Audio.Output==(shared?null:"output-A"),"重新选择保留另一来源");
                        break;
                    case "08":
                        Check(load.IsEnabled && !corner.IsEnabled && reads==0,"64×48 允许手动加载");
                        await dialog.LoadCameras();
                        Check(load.IsVisible && load.IsEnabled && load.Content!.ToString()!.Contains("未发现"),"空列表重试");
                        await dialog.LoadCameras();
                        Check(hint.Text=="摄像头未授权" && load.IsEnabled,"授权失败仍可重扫");
                        video.Add("cam1","摄像头"); video.Add("cam2","摄像头");
                        await dialog.LoadCameras();
                        camera.IsDropDownOpen=false;
                        Check(camera.IsVisible && camera.SelectedIndex==0 && !corner.IsEnabled,"重试恢复默认关闭");
                        camera.SelectedIndex=2;
                        corner.SelectedIndex=3;
                        Check(corner.IsEnabled && dialog.Camera=="cam2" && dialog.Corner==3,"选择摄像头和位置");
                        video.Remove("cam2");
                        Click("start");
                        Check(dialog.IsVisible && !start.IsEnabled && dialog.Camera==null && !corner.IsEnabled,"摄像头断开阻止误录");
                        camera.SelectedIndex=1;
                        Check(start.IsEnabled && dialog.Camera=="cam1" && corner.IsEnabled,"重选摄像头");
                        break;
                    default:
                        Check(load.IsEnabled && reads==0 && !corner.IsEnabled,"小选区按需加载摄像头");
                        video.Add("cam1","摄像头");
                        await dialog.LoadCameras();
                        camera.IsDropDownOpen=false;
                        camera.SelectedIndex=1;
                        corner.SelectedIndex=3;
                        Check(reads==1 && camera.IsVisible && corner.IsEnabled && dialog.Camera=="cam1" &&
                            dialog.Corner==3 && start.IsEnabled,"小选区选择摄像头并启用左上角画中画");
                        break;
                }
            }
            catch(Exception error) { failures.Add(error);File.AppendAllText(log,error+"\n"); }
            finally { if(dialog.IsVisible) dialog.Close(false); }
        }
        if(failures.Count!=0) throw new AggregateException(failures);
    }
}
#endif
