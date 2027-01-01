#if CLASSIC_NATIVE
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckVoiceLinux(IClassicDesktopStyleApplicationLifetime app)
    {
        static string? Env(string key) => Environment.GetEnvironmentVariable(key);
        if (!OperatingSystem.IsLinux() || Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Env("PULSE_SERVER")!="unix:"+Env("XDG_RUNTIME_DIR")+"/voice" ||
            app.MainWindow!=this || !workbench || IsVisible || tray!=null || registered.Count!=0 || canReactivate ||
            Portable.Data!=Path.Combine(Root,"env","data"))
            throw new IOException("Disposable Linux audio desktop required");
        var mode = Env("FLYPIN_SPEECH_CASE") ?? "";
        var (language, sample) = mode switch
        {
            "english" => (2,"The blue door opens into a quiet garden."),
            "chinese" => (0,"春天到了，花园里开了三朵花。"),
            "missing" => (3,"こんにちは。"),
            "stop" or "close" => (2,string.Concat(Enumerable.Repeat("The garden is full of birds. ",60))),
            _ => throw new IOException("Unexpected speech case")
        };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        using var pixels = new SKBitmap(120,60);
        pixels.Erase(SKColors.White);
        Show();
        var dialog = new LanguageWindow("",() => pixels.Copy(),this,null,LanguageTask.Overlay);
        try
        {
            dialog.Show(this);
            var read = dialog.PrepareLocalReading(sample,language);
            void Press()
            {
                if (!read.IsEffectivelyVisible || !read.IsEffectivelyEnabled) throw new IOException("Speech button not available");
                read.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            var prior = dialog.ReadingStatus;
            Press();
            if (mode!="missing") Check(Equals(read.Content,"停止朗读"),mode+" changed to Stop");
            if (mode is "stop" or "close")
            {
                await InkUndoCase.Until(()=>File.Exists(Path.Combine(Root,"audible")), "virtual output active",limit.Token);
                Check(Equals(read.Content,"停止朗读"),"speech active before "+mode);
                if (mode=="close") dialog.Close(); else Press();
            }
            await InkUndoCase.Until(()=>Equals(read.Content,"朗读"),"speech button restored",limit.Token);
            var feedback = dialog.ReadingStatus;
            bool missing = feedback?.Contains("语音包")==true || feedback?.Contains("尚未安装")==true;
            Check(mode=="missing" ? missing : feedback==prior,mode+" status "+feedback);
            Check(dialog.IsVisible==(mode!="close"),mode+" owner and read button restored");
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            Hide();
        }
    }
}
#endif
