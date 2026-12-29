#if CLASSIC_NATIVE
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using Evidence = FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class LanguageWindow
{
    // Seed a finished reply without sending a translation request.
    internal Button PrepareLocalReading(string sample, int target)
    {
        language.SelectedIndex = target;
        spokenLanguage = target;
        ShowTranslatedText(sample);
        var button = this.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "readTranslation");
        button.IsEnabled = true;
        return button;
    }

    internal string? ReadingStatus => feedback.Text;
}

public partial class SaveWindow
{
    [SupportedOSPlatform("windows")]
    private sealed class SpeechFile : IDisposable
    {
        private readonly dynamic stream;
        private bool open;
        internal bool Closed { get; private set; }

        internal SpeechFile(object speaker, string path)
        {
            if (Path.GetDirectoryName(path) != Evidence.Root || File.Exists(path) || Directory.Exists(path) ||
                new FileInfo(path).LinkTarget != null || File.GetAttributes(Evidence.Root).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Only fresh private speech files are allowed");
            stream = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpFileStream",true)!)!;
            try
            {
                stream.Open(path,3,false);
                open = true;
                dynamic voice = speaker;
                voice.AudioOutputStream = stream;
                // Refuse to start if assignment silently left another output selected.
                if (!ReferenceEquals((object)voice.AudioOutputStream,(object)stream))
                    throw new IOException("SAPI did not retain the private stream");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            try { if (open) stream.Close(); }
            finally { Marshal.FinalReleaseComObject((object)stream); }
            Closed = true;
        }
    }

    private static void CheckVoiceWave(string path, string label)
    {
        using var file = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None);
        using var reader = new BinaryReader(file);
        if (file.Length is < 44 or > 16_777_216 || reader.ReadUInt32() != 0x46464952 ||
            reader.ReadUInt32()+8 != file.Length || reader.ReadUInt32() != 0x45564157)
            throw new IOException("Invalid SAPI RIFF/WAVE");
        int rate = 0;
        while (file.Position+8 <= file.Length)
        {
            uint type = reader.ReadUInt32(), size = reader.ReadUInt32();
            long next = file.Position+size;
            if (next > file.Length) throw new IOException("Truncated speech chunk");
            if (type == 0x20746d66 && size >= 16)
            {
                if (reader.ReadUInt16() != 1 || reader.ReadUInt16() == 0) throw new IOException("Expected PCM speech");
                int hz = reader.ReadInt32();
                rate = reader.ReadInt32();
                if (hz < 8000 || rate < hz) throw new IOException("Invalid speech rate");
            }
            if (type == 0x61746164 && rate > 0 && size >= rate/4)
            {
                var pcm = reader.ReadBytes((int)size);
                Evidence.Check(pcm.Distinct().Take(16).Count()==16,
                    $"F08-08 {label} offline SAPI speech, {size} PCM bytes, {1000L*size/rate} ms");
                return;
            }
            file.Position = next+(size&1);
        }
        throw new IOException("No rendered SAPI speech");
    }

    internal async Task CheckVoiceWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string[] all = ["select","wave-en","wave-zh","stop","close","missing","refused"];
        var groups = Environment.GetEnvironmentVariable("FLYPIN_VOICE_WIN")?.Split(',')
            .SelectMany(g => g == "wave" ? new[] { "wave-en","wave-zh" } : new[] { g }).ToArray() ?? all;
        if (groups.Except(all).Any() || groups.Distinct().Count()!=groups.Length ||
            !OperatingSystem.IsWindows() || app.MainWindow != this || !workbench || IsVisible || closed ||
            source != null || capturing || tray != null || registered.Count != 0 || canReactivate ||
            DesktopSpeech.SpeechFixture != null || Portable.Data != Path.Combine(Evidence.Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            new[] { Evidence.Root,Path.Combine(Evidence.Root,"env"),Portable.Data }
                .Any(path => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))
            throw new IOException("Isolated Windows speech test required");
        if (groups.Contains("select"))
            Evidence.Check(DesktopSpeech.WindowsVoice("en-US",["809","411;C09","804"]) == 1 &&
                DesktopSpeech.WindowsVoice("en-US",["809","409;411","C09"]) == 1,
                "F08-08 last same-language SAPI fallback, never displaces an exact match");
        if (groups.All(g => g == "select")) return;

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(28));
        async Task Wait(Func<bool> ready)
        {
            while (!ready()) await Task.Delay(10,limit.Token);
        }
        static void Press(Button b)
        {
            if (!b.IsEffectivelyEnabled || !b.IsEffectivelyVisible)
                throw new IOException("Inactive speech button");
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        // Explicit allow-list of local Windows desktop engines. No default,
        // third-party, per-user, OneCore or online voices are admissible here.
        const string prefix = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Speech\Voices\Tokens\TTS_MS_";
        static bool Allow(string id) =>
            id.Equals(prefix+"EN-US_DAVID_11.0",StringComparison.OrdinalIgnoreCase) ||
            id.Equals(prefix+"EN-US_ZIRA_11.0",StringComparison.OrdinalIgnoreCase) ||
            id.Equals(prefix+"ZH-CN_HUIHUI_11.0",StringComparison.OrdinalIgnoreCase);
        using var pixels = new SKBitmap(120,60,SKColorType.Bgra8888,SKAlphaType.Premul);
        pixels.Erase(SKColors.White);
        Show();
        try
        {
            foreach (var group in groups.Where(g => g != "select"))
            {
                ProfileTestDesktop.Require();
                string path = Path.Combine(Evidence.Root,"speech-"+group+".wav");
                bool interrupt = group is "stop" or "close";
                int target = group switch { "wave-zh" => 0, "missing" => 4, _ => 2 };
                string text = target switch { 0 => "春天到了，花园里开了三朵花。", 4 => "안녕하세요.",
                    _ => "There are three flowers in the garden. " };
                if (interrupt) text = string.Concat(Enumerable.Repeat(text,300));
                var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var purged = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                string? selected = null;
                SpeechFile? output = null;
                var dialog = new LanguageWindow("",() => pixels.Copy(),this,null,LanguageTask.Overlay);
                DesktopSpeech.SpeechFixture = new(Allow, speaker =>
                {
                    if (group == "refused") throw new IOException("测试文件输出不可用");
                    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
                    return output = new SpeechFile(speaker,path);
                }, code => selected=code, started.SetResult, purged.SetResult);
                try
                {
                    dialog.Show(this);
                    var read = dialog.PrepareLocalReading(text,target);
                    Press(read);
                    await Wait(() => started.Task.IsCompleted || Equals(read.Content,"朗读"));
                    if (group == "missing")
                    {
                        string hint = "Windows 还没有“"+CultureInfo.GetCultureInfo("ko-KR").DisplayName+
                            "”语音。请在系统语言设置中安装对应语音。";
                        var alert = dialog.OwnedWindows.OfType<Window>().SingleOrDefault(w => w.Title == "Windows 朗读");
                        if (alert == null || !alert.IsVisible || dialog.ReadingStatus != hint)
                            throw new IOException("F08-08 missing SAPI feedback: "+dialog.ReadingStatus);
                        await InkUndoCase.Until(() => alert.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == hint),
                            "F08-08 missing locale in Windows speech dialog",limit.Token);
                        Press(alert.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content,"确定")));
                        await Wait(() => !alert.IsVisible && read.IsEffectivelyEnabled);
                        Evidence.Check(selected == null && output == null && !started.Task.IsCompleted &&
                            !purged.Task.IsCompleted && !File.Exists(path) && Equals(read.Content,"朗读"),
                            "F08-08 unsupported locale in local catalog opens Windows speech notice and returns to read");
                        continue;
                    }
                    if (group == "refused")
                    {
                        Evidence.Check(selected != null && dialog.ReadingStatus == "测试文件输出不可用" &&
                            !started.Task.IsCompleted && !purged.Task.IsCompleted && !File.Exists(path) &&
                            Equals(read.Content,"朗读"),"F08-08 refused file output never starts speech");
                        continue;
                    }
                    string lcid = target == 0 ? "804" : "409";
                    if (!started.Task.IsCompleted || selected == null ||
                        !selected.Split(';').Any(s => s.Trim().TrimStart('0').Equals(lcid,StringComparison.OrdinalIgnoreCase)))
                        throw new IOException("F08-08 "+group+" no matching local speech output: "+dialog.ReadingStatus);
                    if (interrupt)
                    {
                        if (!await started.Task || !Equals(read.Content,"停止朗读"))
                            throw new IOException("SAPI stream was not active at "+group);
                        if (group == "stop") Press(read); else dialog.Close();
                    }
                    await Wait(() => Equals(read.Content,"朗读"));
                    if (output?.Closed != true || !File.Exists(path) || dialog.IsVisible != (group != "close") ||
                        dialog.ReadingStatus is { Length: >0 })
                        throw new IOException("F08-08 "+group+" speech stream not released: "+dialog.ReadingStatus);
                    if (interrupt)
                    {
                        using var file = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None);
                        Evidence.Check(purged.Task.IsCompletedSuccessfully && await purged.Task,
                            "F08-08 "+group+" purged pending SAPI speech, reset the button and released the WAV");
                    }
                    else
                    {
                        if (purged.Task.IsCompleted) throw new IOException("Natural reading was cancelled");
                        CheckVoiceWave(path,group);
                    }
                }
                finally
                {
                    if (dialog.IsVisible) dialog.Close();
                    DesktopSpeech.SpeechFixture = null;
                }
            }
        }
        finally { if (IsVisible) Hide(); }
    }
}
#endif
