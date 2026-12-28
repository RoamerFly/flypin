#if CLASSIC_NATIVE
using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using FlyPin.Core;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyExportRetry(string output)
    {
        if (Portable.Data != Path.Combine(Path.GetFullPath(output),"env","data") ||
            Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("Private test host required");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(28));
        var token = stop.Token;
        string tool = Path.Combine(AppContext.BaseDirectory,"env","bin",OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
        var session = Directory.CreateDirectory(Path.Combine(output,".FlyPin-"+Guid.NewGuid().ToString("N"))).FullName;
        string clip = Path.Combine(session,"clip-000000-0000000120.mkv");
        // Only a synthetic filter source. The editor consumes this as one sealed session clip.
        var info = new ProcessStartInfo(tool) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            ArgumentList = { "-nostdin","-n","-v","error","-f","lavfi","-i","testsrc2=s=640x360:r=12:d=10",
                "-an","-c:v","ffv1",clip }
        };
        if (!await VideoExport.Encode(info,token)) throw new IOException("Synthetic recording fixture failed");
        var recording = new RecordingDraft(session,new PixelSize(640,360),120,false,false);
        Show();
        var editing = EditStoppedRecording(recording);
        VideoExportDialog? dialog;
        while ((dialog = desktop.Windows.OfType<VideoExportDialog>().SingleOrDefault(w=>w.IsVisible)) == null)
        {
            if (editing.IsCompleted) throw new IOException("Missing recording editor " + await editing);
            await Task.Delay(10,token);
        }
        if (Environment.GetEnvironmentVariable("FLYPIN_CHECK_EXPORT_BLOCKED") == "1")
        {
            await dialog.VerifyLostFolder(output,session,token);
            await editing.WaitAsync(token);
            return;
        }
        var retry = await dialog.VerifyDraftRetry(output,clip,token);
        Check(await editing.WaitAsync(token) == retry && dialog.LastExport == retry && !dialog.Discarded &&
            !dialog.IsVisible && !editingVideo && IsEnabled,"F09-24 success returned the retried output and closed only the editor");
        var frame = await VideoPreview.ReadAsync(retry,1,token);
        using (frame.Bitmap)
            Check(Math.Abs(frame.DurationSeconds-4)<.06 && frame.FrameRate is >= 23.9 and <= 24.1,
                $"F09-24 decoded retry at 1 second, duration {frame.DurationSeconds:0.###}s, {frame.FrameRate} fps");
    }

    private sealed partial class VideoExportDialog
    {
        private const string MissingDestination = "保存目录不可用，剪辑已保留。请换个位置重试。";

        internal async Task VerifyLostFolder(string output,string session,CancellationToken token)
        {
            await pending.WaitAsync(token);
            string folder = Directory.CreateDirectory(Path.Combine(output,"临时目标")).FullName;
            var encoding = Export(Path.Combine(folder,"新片段.mp4"));
            while (!encoding.IsCompleted && !Directory.EnumerateFiles(session,"*.mp4").Any())
                await Task.Delay(5,token);
            if (encoding.IsCompleted) throw new IOException("No live encoding");
            // Remove only the empty fixture destination, after export has started.
            Directory.Delete(folder,recursive:false);
            await encoding.WaitAsync(token);
            Check(IsVisible && LastExport == null && feedback.Text == MissingDestination && export.IsEnabled &&
                Directory.GetFiles(session).Length == 1,"F09-24 destination vanished while encoding, retry hint visible and draft retained");
            await Snap(this,"missing-destination");
            Discarded = true;
            Close(false);
        }

        internal async Task<string> VerifyDraftRetry(string folder,string clip,CancellationToken token)
        {
            static byte[] Digest(string file)
            {
                using var source = File.OpenRead(file);
                return SHA256.HashData(source);
            }
            string session = Path.GetDirectoryName(clip)!;
            byte[] original = Digest(clip);
            var handle = TryGetPlatformHandle()?.Handle;
            await pending.WaitAsync(token);
            if (preview.Source == null) throw new IOException("Missing draft preview " + frameStatus.Text);
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Seek(Key key) => cursor.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent,Key=key });
            Seek(Key.PageDown);
            Click(startHere);
            Seek(Key.End);
            Seek(Key.PageUp);
            Click(endHere);
            speed.SelectedIndex = 4;
            clock.IsChecked = progress.IsChecked = true;
            await pending.WaitAsync(token);
            var position = cursor.Value;
            bool Unchanged() => IsVisible && TryGetPlatformHandle()?.Handle == handle && LastExport == null && !Discarded &&
                start.Text == "1" && end.Text == "9" && SelectedSpeed == 2 && cursor.Value == position &&
                clock.IsChecked == true && progress.IsChecked == true && preview.Source != null &&
                workspace.IsEnabled && export.IsEnabled && dismiss.IsEnabled && dismiss.Content as string == "放弃录制";
            bool Pristine() => Directory.GetFiles(session).SequenceEqual([clip]) && Digest(clip).SequenceEqual(original);
            Check(Unchanged(),"F09-24 draft preview with 1 to 9 seconds, 2x, timer and progress");
            string cancelled = Path.Combine(folder,"取消.mp4");
            var encoding = Export(cancelled);
            // The temporary MP4 exists only after FFmpeg has begun writing.
            while (!encoding.IsCompleted && !Directory.EnumerateFiles(session,"*.mp4").Any())
                await Task.Delay(5,token);
            Check(!encoding.IsCompleted && dismiss.Content as string == "取消导出" &&
                dismiss.IsEffectivelyEnabled && !workspace.IsEnabled && !export.IsEnabled,
                "F09-24 cancel available during live encoding with edit controls locked");
            Click(dismiss);
            await encoding.WaitAsync(token);
            Check(Unchanged() && feedback.Text?.Contains("已取消导出") == true && !File.Exists(cancelled) && Pristine(),
                "F09-24 cancelled encoder released output, clip intact, same editor and trim restored");

            string occupied = Path.Combine(folder,"已有.mp4");
            File.WriteAllText(occupied,"original");
            await Export(occupied).WaitAsync(token);
            Check(Unchanged() && feedback.Text?.Contains("同名") == true && File.ReadAllText(occupied) == "original" && Pristine(),
                "F09-24 existing destination rejected without overwriting");
            // A regular file in the parent path makes the final move fail without touching user permissions.
            string blocked = Path.Combine(folder,"不可写位置");
            File.WriteAllText(blocked,"untouched");
            await Export(Path.Combine(blocked,"输出.mp4")).WaitAsync(token);
            Check(Unchanged() && feedback.Text == MissingDestination &&
                File.ReadAllText(blocked) == "untouched" && Pristine(),
                "F09-24 write failure retained controls, settings, original clip and existing files with no temporary output");
            await Snap(this,"retry");
            string retry = Path.Combine(folder,"重试.mp4");
            await Export(retry).WaitAsync(token);
            Check(LastExport == retry && new FileInfo(retry).Length > 0 && Pristine() &&
                File.ReadAllText(occupied) == "original","F09-24 retry wrote only new MP4, no manifests or scratch output left");
            return retry;
        }
    }
}
#endif
