using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace FlyPin.Desktop;

internal static class DesktopSpeech
{
    // Indexes match LanguageService.Names. The completed translation's language
    // remains authoritative if the user changes the next request's target.
    private static readonly string[] Locales =
        ["zh-CN","zh-TW","en-US","ja-JP","ko-KR","fr-FR","de-DE","es-ES","ru-RU"];

    internal static string? Locale(string text, int? language)
    {
        if (language is int selected && selected >= 0 && selected < Locales.Length) return Locales[selected];
        if (text.Any(c => c is >= '\u3040' and <= '\u30ff')) return "ja-JP";
        if (text.Any(c => c is >= '\uac00' and <= '\ud7a3')) return "ko-KR";
        if (text.Any(c => c is >= '\u3400' and <= '\u9fff')) return "zh-CN";
        return null; // For unlabelled OCR keep the system default.
    }

    private static IOException MissingVoice(string locale) =>
        new($"本机尚未安装“{CultureInfo.GetCultureInfo(locale).DisplayName}”语音，请在系统语言设置中安装对应语音。");

    internal static int WindowsVoice(string locale, IReadOnlyList<string> voices)
    {
        int lcid = CultureInfo.GetCultureInfo(locale).LCID, fallback = -1;
        for (int i = 0; i < voices.Count; i++)
        foreach (string id in voices[i].Split(';', StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int value)) continue;
            if (value == lcid) return i;
            if ((value & 1023) == (lcid & 1023) && fallback < 0) fallback = i;
        }
        return fallback >= 0 ? fallback : throw MissingVoice(locale);
    }

    internal static async Task ReadAsync(string text, int? language, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(text)) throw new IOException("没有可以朗读的文字。");
        // Some local engines interpret double brackets as pronunciation or
        // speech commands even in plain text. Never send engine control bytes.
        if (text.Contains("[[", StringComparison.Ordinal)) text = text.Replace('[', '［');
        if (text.Any(ch => char.IsControl(ch) && ch is not ('\n' or '\r' or '\t')))
            text = new string(text.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
        string? locale = Locale(text, language);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(30 + text.Length / 2, 60, 1800)));
        try
        {
            if (OperatingSystem.IsWindows())
                await SpeakWindowsAsync(text, locale, deadline.Token);
            else
                await SpeakUnix(text, locale, deadline.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("朗读超时，请分段朗读。");
        }
    }

    [SupportedOSPlatform("windows")]
    private static Task SpeakWindowsAsync(string text, string? locale, CancellationToken token) =>
        Task.Run(() => SpeakWindows(text, locale, token), token);

    [SupportedOSPlatform("windows")]
    private static void SpeakWindows(string text, string? locale, CancellationToken token)
    {
        const int asynchronous = 1, purge = 2, plainText = 16;
        try
        {
            var type = Type.GetTypeFromProgID("SAPI.SpVoice", throwOnError: true)!;
            dynamic voice = Activator.CreateInstance(type)!;
            try
            {
                if (locale != null)
                {
                    dynamic voices = voice.GetVoices("", "");
                    try
                    {
                        var codes = new string[(int)voices.Count];
                        for (int i = 0; i < codes.Length; i++)
                        {
                            dynamic candidate = voices.Item(i);
                            try { codes[i] = (string)candidate.GetAttribute("Language") ?? ""; }
                            catch (COMException) { codes[i] = ""; }
                            finally { Marshal.FinalReleaseComObject((object)candidate); }
                        }
                        object selected = voices.Item(WindowsVoice(locale, codes));
                        try { voice.Voice = selected; }
                        finally { Marshal.FinalReleaseComObject(selected); }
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
        catch (Exception ex) when (ex is not (OperationCanceledException or IOException))
        {
            token.ThrowIfCancellationRequested();
            throw new IOException("无法使用 Windows 朗读，请检查系统语音包和音频输出。");
        }
    }

    internal static string MacVoice(string listing, string locale)
    {
        string? fallback = null;
        foreach (string line in listing.Split('\n'))
        {
            var match = Regex.Match(line, @"^(.+?)\s+([a-z]{2,3})[_-]([A-Z]{2})\s+#");
            if (!match.Success) continue;
            string language = match.Groups[2].Value;
            string voice = match.Groups[1].Value.Trim();
            if (locale == language + "-" + match.Groups[3].Value) return voice;
            if (locale.StartsWith(language + "-", StringComparison.Ordinal)) fallback ??= voice;
        }
        return fallback ?? throw MissingVoice(locale);
    }

    private static async Task<string> FindMacVoice(string program, string locale, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-v", "?" }
        };
        using var child = Process.Start(start) ?? throw MissingVoice(locale);
        try
        {
            var listing = child.StandardOutput.ReadToEndAsync(cancel);
            var errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null, cancel);
            await Task.WhenAll(listing, errors, child.WaitForExitAsync(cancel));
            if (child.ExitCode != 0) throw MissingVoice(locale);
            return MacVoice(await listing, locale);
        }
        finally
        {
            if (!child.HasExited)
                try { child.Kill(); } catch (InvalidOperationException) { }
        }
    }

    internal static string EspeakVoice(string locale, bool ng) =>
        locale.StartsWith("zh-", StringComparison.Ordinal) ? (ng ? "cmn" : "zh") : locale.Split('-')[0];

    private static async Task SpeakUnix(string text, string? locale, CancellationToken token)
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
        }
        if (locale != null)
        {
            info.ArgumentList.Add("-v");
            info.ArgumentList.Add(mac ? await FindMacVoice(program, locale, token)
                : EspeakVoice(locale, program.EndsWith("-ng", StringComparison.Ordinal)));
        }
        token.ThrowIfCancellationRequested();
        using var child = new Process { StartInfo = info };
        string failure = locale == null ? "本机朗读失败，请检查语音包和音频输出。" :
            $"本机朗读失败，请检查“{CultureInfo.GetCultureInfo(locale).DisplayName}”语音包和音频输出。";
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
