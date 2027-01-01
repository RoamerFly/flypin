#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckVoiceMac(IClassicDesktopStyleApplicationLifetime app)
    {
        static string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        string mode=Env("FLYPIN_SPEECH_CASE")??"";
        string rid=Env("RID")??"";
        string workspace=Env("GITHUB_WORKSPACE")??"";
        if (!OperatingSystem.IsMacOS() || Env("GITHUB_ACTIONS")!="true" || Env("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Env("RUNNER_OS")!="macOS" || Env("FLYPIN_CHECK_INCREMENT")!="voice-mac" ||
            rid is not ("osx-arm64" or "osx-x64") || !Path.IsPathFullyQualified(workspace) ||
            Root!=Path.Combine(workspace,"artifacts","parity",rid,"mac-voice",mode) ||
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)!=
                Path.Combine(workspace,"artifacts","checks","bin","FlyPin.Save","release") ||
            app.MainWindow!=this || !workbench || IsVisible || tray!=null || registered.Count!=0 || canReactivate ||
            DesktopSpeech.MacSpeechProbe!=null || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() || new DirectoryInfo(Root).LinkTarget!=null)
            throw new IOException("Disposable hosted Mac speech desktop required");
        var (language,locale,sample)=mode switch
        {
            "english" or "play-en" => (2,"en-US","The blue door opens into a quiet garden."),
            "chinese" or "play-zh" => (0,"zh-CN","春天到了，花园里开了三朵花。"),
            "stop" => (2,"en-US","The blue door opens into the garden. Three birds sit on the fence."),
            "close" => (0,"zh-CN","春天到了，小朋友来到花园里，看到三朵花正在慢慢开放。"),
            "missing" => (3,"ja-JP","こんにちは。"),
            _ => throw new IOException("Unexpected speech case")
        };
        if (mode=="english")
        {
            const string list="Karen en_AU # hi\nAlbert en_US # hi";
            if (DesktopSpeech.MacVoice(list+"\nSamantha en_US # hello","en-US")!="Samantha" ||
                DesktopSpeech.MacVoice(list,"en-US")!="Albert" ||
                DesktopSpeech.MacVoice("Karen en_AU # hi","en-US")!="Karen" ||
                DesktopSpeech.MacVoice("Eddy zh_CN # hi\nTingting zh_CN # hi","zh-CN")!="Tingting")
                throw new IOException("Unexpected narration voice priority");
        }
        bool file=mode is "english" or "chinese", interrupt=mode is "stop" or "close";
        string audio=Path.Combine(Root,"sample.aiff");
        int lookups=0,outputs=0;
        string? chosen=null,available=null;
        var started=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        string Listing(string raw,string requested)
        {
            if (++lookups!=1 || requested!=locale || string.IsNullOrWhiteSpace(raw))
                throw new IOException("Expected one native voice inventory for "+locale);
            // Preserve every real line unless deliberately isolating missing Japanese.
            if (mode!="missing") return available=raw;
            var lines=raw.Split('\n');
            var keep=lines.Where(line=>!Regex.IsMatch(line,@"\sja[_-][A-Z]{2}\s+#")).ToArray();
            File.WriteAllText(Path.Combine(Root,"inventory.txt"),
                keep.Length==lines.Length ? "ja naturally absent" : $"ja hidden for test ({lines.Length-keep.Length})");
            return string.Join("\n",keep);
        }
        void Output(ProcessStartInfo info)
        {
            if (++outputs!=1 || mode=="missing" || info.FileName!="/usr/bin/say" || !info.RedirectStandardInput ||
                info.ArgumentList.Count!=2 || info.ArgumentList[0]!="-v" || available==null)
                throw new IOException("Unexpected speech command");
            chosen=info.ArgumentList[1];
            if (string.IsNullOrWhiteSpace(chosen) || !available.Split('\n').Any(line=>
                Regex.IsMatch(line,"^"+Regex.Escape(chosen)+@"\s+"+locale.Replace("-","[_-]")+@"\s+#")))
                throw new IOException("No exact voice for "+locale);
            File.WriteAllText(Path.Combine(Root,"selected.txt"),chosen);
            if (!file) return;
            if (Path.GetDirectoryName(audio)!=Root || File.Exists(audio) || new FileInfo(audio).LinkTarget!=null)
                throw new IOException("Private new speech file required");
            info.ArgumentList.Add("-o");
            info.ArgumentList.Add(audio);
        }
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(27));
        using var pixels=new SKBitmap(120,60);
        pixels.Erase(SKColors.White);
        Show();
        var dialog=new LanguageWindow("",()=>pixels.Copy(),this,null,LanguageTask.Overlay);
        DesktopSpeech.MacSpeechProbe=new(Listing,Output,pid=>started.SetResult(pid));
        try
        {
            dialog.Show(this);
            var read=dialog.PrepareLocalReading(sample,language);
            void Press()
            {
                if (!read.IsEffectivelyVisible || !read.IsEffectivelyEnabled) throw new IOException("Speech button not ready");
                read.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            var prior=dialog.ReadingStatus;
            var clock=Stopwatch.StartNew();
            Press();
            if (mode!="missing") Check(Equals(read.Content,"停止朗读"),mode+" changed to Stop");
            while (!started.Task.IsCompleted && Equals(read.Content,"停止朗读")) await Task.Delay(20,limit.Token);
            long began=clock.ElapsedMilliseconds;
            using var observer=interrupt && started.Task.IsCompleted ? Process.GetProcessById(await started.Task) : null;
            if (observer!=null)
            {
                await Task.Delay(850,limit.Token);
                Check(!observer.HasExited && observer.ProcessName=="say" && Equals(read.Content,"停止朗读"),
                    $"F08-08 {mode} native say active before cancellation pid={observer.Id}");
                clock.Restart();
                if (mode=="close") dialog.Close(); else Press();
                await observer.WaitForExitAsync(limit.Token);
                Check(clock.ElapsedMilliseconds<2200 && observer.HasExited,
                    $"F08-08 {mode} exited={observer.HasExited} elapsed={clock.ElapsedMilliseconds}ms");
            }
            while (!Equals(read.Content,"朗读")) await Task.Delay(25,limit.Token);
            string? status=dialog.ReadingStatus;
            if (mode=="missing")
            {
                string warning=$"本机尚未安装“{CultureInfo.GetCultureInfo(locale).DisplayName}”语音，请在系统语言设置中安装对应语音。";
                Check(status==warning && lookups==1 && outputs==0 && !started.Task.IsCompleted && !File.Exists(audio),
                    "F08-08 missing: "+File.ReadAllText(Path.Combine(Root,"inventory.txt"))+" "+status);
            }
            else
            {
                Check(lookups==1 && outputs==1 && chosen!=null && started.Task.IsCompleted && status==prior &&
                    (file ? File.Exists(audio) : !File.Exists(audio)) && (!interrupt || observer!=null),
                    $"F08-08 {mode} {locale} voice={chosen} status={status}");
                if (mode is "play-en" or "play-zh")
                    Check(clock.ElapsedMilliseconds-began>=500,$"F08-08 {mode} normal say duration={clock.ElapsedMilliseconds-began}ms");
            }
            Check(dialog.IsVisible==(mode!="close") && Equals(read.Content,"朗读"),mode+" window and read button restored");
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            DesktopSpeech.MacSpeechProbe=null;
            Hide();
        }
    }
}
#endif
