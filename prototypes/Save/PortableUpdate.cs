using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private bool updateCheck;
    private string offeredVersion="";
    private bool reviewedUpdate;

    private int offerGeneration;
    private string lastUpdateFailure = "";

    internal void ReportUpdateFailure(string notice)
    {
        lastUpdateFailure = notice;
        Report(notice);
    }

    private async void CheckClassicUpdate()
    {
        if (closed || updateCheck || capturing || savingImage || pinExport || quickBusy ||
            !IsEnabled || HasCaptureChild(this)) return;
        try
        {
            if (await ShowClassicUpdate(this) is string version)
                CheckPortableUpdate(false, version);
        }
        catch (Exception error) { if (!closed) ReportUpdateFailure(error.Message); }
    }

    private static bool StartupEnabled()
    {
        bool? local=PortableLaunch.ReadStartupCheck(Portable.Data);
        if (local.HasValue) return local.Value;
        string? legacy=HistorySettings.LegacyValue(Portable.Data,"CheckUpdatesOnStartup");
        return legacy==null || System.Xml.XmlConvert.ToBoolean(legacy.Trim());
    }

    private static string LegacySkipped()
    {
        try { return HistorySettings.LegacyValue(Portable.Data,"SkippedUpdateVersion") ?? ""; }
        catch (Exception) when (File.Exists(Path.Combine(Portable.Data,"update-startup.txt")))
        {
            // A newly saved preference must work even if the legacy XML is damaged.
            return "";
        }
    }

    private async void ShowUpdateSettings()
    {
        if (!PortableLaunch.Managed || closed || updateCheck || !IsEnabled || OwnedWindows.Any(w=>w.IsVisible)) return;
        ActivateEditor(false);
        try { await ConfigureUpdates(this); }
        catch (Exception error) { if (!closed) Report(error.Message); }
    }

    private async Task ConfigureUpdates(Window owner)
    {
        var enabled=new CheckBox { Content="启动时检查本地更新" };
        var status=new TextBlock { TextWrapping=TextWrapping.Wrap };
        try
        {
            enabled.IsChecked=StartupEnabled();
            string skipped=PortableLaunch.ReadSkipped(Portable.Data,LegacySkipped());
            status.Text=skipped.Length==0 ? "未跳过任何版本。" : $"已跳过 {skipped} 的启动提醒。";
        }
        catch (Exception)
        {
            enabled.IsChecked=false;
            status.Text="无法读取原设置，启动检查已暂停。可重新选择后保存。";
        }
        var cancel=new Button { Content="取消",IsCancel=true };
        var save=new Button { Content="保存",IsDefault=true };
        save.Classes.Add("accent");
        var dialog=new Window {
            Title="FlyPin 更新设置",Width=430,SizeToContent=SizeToContent.Height,CanResize=false,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Content=new StackPanel { Margin=new Thickness(20),Spacing=12,Children={
                enabled,
                new TextBlock { Text="只检查安装目录中已有的更新包。关闭后，仍可按 Ctrl+Shift+U 手动检查。",TextWrapping=TextWrapping.Wrap },
                status,
                new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
                    Spacing=10,Children={cancel,save} }
            }}
        };
        cancel.Click+=(_,_)=>dialog.Close(false);
        save.Click+=(_,_)=>{
            try
            {
                PortableLaunch.SaveStartupCheck(Portable.Data,enabled.IsChecked==true);
                dialog.Close(true);
            }
            catch (Exception)
            {
                status.FontWeight=FontWeight.SemiBold;
                status.Text="无法保存，请检查资料目录的写入权限后重试。";
            }
        };
        if (!await ShowSettingsDialog(dialog, owner) || closed) return;
        offerGeneration++;
        UpdateNotice.IsVisible=false;
        if (enabled.IsChecked==true)
        {
            reviewedUpdate=false;
            CheckLocalOffer();
        }
    }

    internal async void CheckLocalOffer()
    {
        if (!PortableLaunch.Managed) return;
        await ScheduleLocalOffer(Task.Delay, skipped => PortableLaunch.OfferAsync(Portable.Data, skipped), CheckClassicUpdate);
    }

    // The classic startup timer waits for an idle desktop before consulting the
    // inbox. If a capture starts during that check, re-read the offer after 15s.
    private async Task ScheduleLocalOffer(Func<TimeSpan,Task> delay, Func<string,Task<string>> read, Action show)
    {
        int generation = ++offerGeneration;
        bool Current() => !closed && !reviewedUpdate && generation == offerGeneration && StartupEnabled();
        bool Busy() => capturing || savingImage || pinExport || quickBusy || loadingImage || updateCheck ||
            CaptureDialog != null || !IsEnabled || HasCaptureChild(this);
        try
        {
            var interval = TimeSpan.FromSeconds(5);
            while (Current())
            {
                await delay(interval);
                if (!Current()) return;
                if (Busy()) continue;
                string version = await read(LegacySkipped());
                if (!Current() || version.Length == 0 || version == PortableLaunch.ReadSkipped(Portable.Data,LegacySkipped()))
                    return;
                if (Busy())
                {
                    interval = TimeSpan.FromSeconds(15);
                    continue;
                }
                offeredVersion = version;
                UpdateLabel.Text = "发现本地更新 " + version;
                UpdateNotice.IsVisible = true;
                show();
                return;
            }
        }
        catch (Exception) { } // Startup stays usable. Manual checks report errors.
    }

    private void SkipOffer(object? sender,Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (updateCheck || offeredVersion.Length==0) return;
        try { SaveSkip(offeredVersion); }
        catch (Exception) { Report("无法保存跳过设置，请检查资料目录的写入权限。"); }
    }

    private void SaveSkip(string version)
    {
        PortableLaunch.Skip(Portable.Data,version);
        UpdateNotice.IsVisible=false;
        Report("已跳过 "+version+"。仍可从托盘手动检查更新。");
    }

    private void ReviewOffer(object? sender,Avalonia.Interactivity.RoutedEventArgs args) => CheckClassicUpdate();

    private bool CanRestart()
    {
        if (closed) return false;
        if (HasOtherDocuments)
        {
            Report("请先关闭其他图片和视频编辑窗口，再从主窗口更新。");
            return false;
        }
        if (!IsEnabled || capturing || savingImage || quickBusy || pinExport || pinEditor!=null ||
            questions!=null || pins.Count!=0 || choosingLive!=null || CaptureDialog!=null ||
            OwnedWindows.Any(w=>w.IsVisible))
        {
            Report("请先完成截图、录制或保存，关闭贴图和问答窗口后再更新。");
            return false;
        }
        return true;
    }

    private async void CheckPortableUpdate(bool rollback=false, string? reviewedVersion=null)
    {
        if (!rollback && reviewedVersion == null) { CheckClassicUpdate(); return; }
        if (!PortableLaunch.Managed || updateCheck || !CanRestart()) return;
        updateCheck=true;
        if (!rollback) reviewedUpdate=true;
        try
        {
            ActivateEditor(false);
            Report(rollback ? "正在核对旧版备份…" : "正在验证更新包…");
            using var pending=await PortableLaunch.PrepareAsync(rollback);
            if (!CanRestart()) return;
            if (!rollback && pending.VersionText != reviewedVersion)
                throw new IOException("本地更新版本已变化，请重新检查更新。");
            Message.Text=$"版本 {pending.VersionText} 已通过验证。";
            DesktopTheme.Status(Message, true);
            var cancel=new Button { Content="取消",IsCancel=true,IsDefault=true };
            var accept=new Button { Content=rollback ? "重启并回退" : "重启并更新" };
            accept.Classes.Add("accent");
            var skip=new Button { Content="跳过此版本",IsVisible=!rollback };
            var dialog=new Window
            {
                Title=rollback ? "FlyPin 版本回退" : PortableLaunch.ManagedBundle ? "FlyPin 更新" : "FlyPin 便携更新",Width=rollback ? 480 : 410,SizeToContent=SizeToContent.Height,CanResize=false,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Content=new StackPanel { Margin=new Thickness(20),Spacing=16,Children={
                    new TextBlock { Text=(rollback ? pending.RollbackPrompt+"\n" : $"版本 {pending.VersionText} 已通过验证。重启将关闭当前窗口。")+
                        (source==null ? "" : "请先保存需要保留的图片和编辑。"),TextWrapping=TextWrapping.Wrap },
                    new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
                        Spacing=10,Children={skip,cancel,accept} }
                }}
            };
            bool skipped=false;
            skip.Click+=(_,_)=>{ skipped=true; dialog.Close(false); };
            accept.Click+=(_,_)=>dialog.Close(true);
            cancel.Click+=(_,_)=>dialog.Close(false);
            if (!await ShowSettingsDialog(dialog,this))
            {
                if (closed) return;
                if (skipped) SaveSkip(pending.VersionText);
                else Report(rollback ? "已取消回退。" : "已取消更新。");
                return;
            }
            if (!CanRestart()) return;
            pending.Accept();
            Close();
        }
        catch (Exception error) { if (!closed) ReportUpdateFailure(error.Message); }
        finally { updateCheck=false; }
    }
}
