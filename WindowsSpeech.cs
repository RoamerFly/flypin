using System;
using System.Globalization;
using System.Runtime.InteropServices;

internal sealed class WindowsSpeech : IDisposable
{
    readonly dynamic voice;

    internal WindowsSpeech(string language)
    {
        voice = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice", true));
        try
        {
            var name = language == "zh-CHS" ? "zh-CN" : language == "zh-CHT" ? "zh-TW" : language;
            var culture = CultureInfo.CreateSpecificCulture(name);
            dynamic tokens = voice.GetVoices("", "");
            dynamic selected = null;
            for (int i = 0; i < (int)tokens.Count; i++)
            {
                dynamic candidate = tokens.Item(i);
                var languages = ((string)candidate.GetAttribute("Language")).Split(';');
                foreach (var value in languages)
                {
                    int lcid;
                    if (!int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out lcid)) continue;
                    if (lcid == culture.LCID)
                    {
                        voice.Voice = candidate;
                        return;
                    }
                    if ((lcid & 1023) == (culture.LCID & 1023)) selected = candidate;
                }
            }
            if (selected == null)
                throw new InvalidOperationException("Windows 还没有“" + culture.DisplayName + "”语音。请在系统语言设置中安装对应语音。");
            voice.Voice = selected;
        }
        catch
        {
            Marshal.FinalReleaseComObject((object)voice);
            throw;
        }
    }
    internal void Play(string text) { voice.Speak(text, 17); }
    internal bool Playing { get { return (int)voice.Status.RunningState == 2; } }
    internal void Stop() { voice.Speak("", 19); }
    internal void SaveWave(string text, string path)
    {
        dynamic stream = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpFileStream", true));
        object previous = voice.AudioOutputStream;
        try
        {
            stream.Open(path, 3, false);
            voice.AudioOutputStream = stream;
            voice.Speak(text, 16);
        }
        finally
        {
            voice.AudioOutputStream = previous;
            stream.Close();
            Marshal.FinalReleaseComObject((object)stream);
        }
    }
    public void Dispose()
    {
        try { Stop(); }
        finally { Marshal.FinalReleaseComObject((object)voice); }
    }
}
