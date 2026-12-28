using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace FlyPin.Desktop;

internal static class DesktopSpeech
{
    internal static async Task ReadAsync(string text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(text)) throw new IOException("没有可以朗读的文字。");
        // Some local engines interpret double brackets as pronunciation or
        // speech commands even in plain text. Never send engine control bytes.
        if (text.Contains("[[", StringComparison.Ordinal)) text = text.Replace('[', '［');
        if (text.Any(ch => char.IsControl(ch) && ch is not ('\n' or '\r' or '\t')))
            text = new string(text.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
        bool chinese = text.Any(ch => ch is >= '\u3400' and <= '\u9fff');
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(30 + text.Length / 2, 60, 1800)));
        try
        {
            if (OperatingSystem.IsWindows())
                await SpeakWindowsAsync(text, chinese, deadline.Token);
            else
                await SpeakUnix(text, chinese, deadline.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("朗读超时，请分段朗读。");
        }
    }

    [SupportedOSPlatform("windows")]
    private static Task SpeakWindowsAsync(string text, bool chinese, CancellationToken token) =>
        Task.Run(() => SpeakWindows(text, chinese, token), token);

    [SupportedOSPlatform("windows")]
    private static void SpeakWindows(string text, bool chinese, CancellationToken token)
    {
        const int asynchronous = 1, purge = 2, plainText = 16;
        try
        {
            var type = Type.GetTypeFromProgID("SAPI.SpVoice", throwOnError: true)!;
            dynamic voice = Activator.CreateInstance(type)!;
            try
            {
                if (chinese)
                {
                    dynamic voices = voice.GetVoices("Language=804", "");
                    try
                    {
                        if ((int)voices.Count > 0)
                        {
                            object selected = voices.Item(0);
                            try { voice.Voice = selected; }
                            finally { Marshal.FinalReleaseComObject(selected); }
                        }
                    }
                    finally { Marshal.FinalReleaseComObject((object)voices); }
                }
                token.ThrowIfCancellationRequested();
                voice.Speak(text, asynchronous | plainText);
                while (!(bool)voice.WaitUntilDone(80)) token.ThrowIfCancellationRequested();
                token.ThrowIfCancellationRequested();
            }
            finally
            {
                try
                {
                    if (token.IsCancellationRequested) voice.Speak("", asynchronous | purge | plainText);
                }
                finally { Marshal.FinalReleaseComObject((object)voice); }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw new IOException("无法使用 Windows 朗读，请检查系统语音包和音频输出。");
        }
    }

    private static async Task SpeakUnix(string text, bool chinese, CancellationToken token)
    {
        bool mac = OperatingSystem.IsMacOS();
        string? program = mac ? "/usr/bin/say" :
            new[] { "/usr/bin/espeak-ng", "/usr/bin/espeak", "/usr/local/bin/espeak-ng", "/usr/local/bin/espeak" }
                .FirstOrDefault(File.Exists);
        if (!File.Exists(program)) throw new IOException(mac ? "找不到 macOS 系统朗读工具 say。" :
            "找不到本机朗读工具，请安装 espeak-ng 或 espeak。");
        var info = new ProcessStartInfo(program)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardError = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        if (!mac)
        {
            info.ArgumentList.Add("--stdin");
            info.ArgumentList.Add("-b");
            info.ArgumentList.Add("1");
            if (chinese)
            {
                info.ArgumentList.Add("-v");
                info.ArgumentList.Add(program.EndsWith("-ng", StringComparison.Ordinal) ? "cmn" : "zh");
            }
        }
        token.ThrowIfCancellationRequested();
        using var child = new Process { StartInfo = info };
        const string failure = "本机朗读失败，请检查语音包和音频输出。";
        try
        {
            if (!child.Start()) throw new IOException(failure);
        }
        catch (System.ComponentModel.Win32Exception) { throw new IOException(failure); }
        void Stop()
        {
            try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
        // Closing a buffered stdin can block if the reader stops consuming it.
        // Terminate the reader on cancellation even while an I/O task is pending.
        using var stop = token.Register(Stop);
        try
        {
            // Discard engine diagnostics. Some readers echo input fragments.
            var output = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token);
            var errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            await child.StandardInput.WriteLineAsync(text.AsMemory(), token).ConfigureAwait(false);
            await child.StandardInput.DisposeAsync().ConfigureAwait(false);
            await Task.WhenAll(output, errors, child.WaitForExitAsync(token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (child.ExitCode != 0) throw new IOException(failure);
        }
        catch
        {
            Stop();
            token.ThrowIfCancellationRequested();
            throw new IOException(failure);
        }
    }
}
