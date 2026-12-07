using System;
using System.Collections;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

internal static partial class PinSmoke
{
    static void WaitRecording(Func<bool> predicate, int timeout, string error)
    {
        var elapsed = Stopwatch.StartNew();
        while (!predicate() && elapsed.ElapsedMilliseconds < timeout)
        {
            Application.DoEvents();
            Thread.Sleep(25);
        }
        Check(predicate(), error);
    }

    static void RecordRecovery(string mode)
    {
        bool camera = mode == "camera-recovery", audio = mode == "recording-recovery";
        var assembly = app.GetType().Assembly;
        var options = Activator.CreateInstance(assembly.GetType("RecordingOptions"));
        if (camera) options.GetType().GetField("Camera").SetValue(options, "FF CAMERA");
        if (audio) options.GetType().GetField("SystemAudio").SetValue(options, true);
        using (var fixture = new Form { Name = "recoveryTarget", Text = "FlyPin 断连验收测试图",
            StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.None, TopMost = true,
            ClientSize = new Size(520,300), BackColor = Color.Navy })
        {
            fixture.Show();
            fixture.Refresh();
            Application.DoEvents();
            var area = fixture.RectangleToScreen(fixture.ClientRectangle);
            string video = Path.Combine(output, mode + (camera || audio ? ".mp4" : ".mkv"));
            try
            {
                if (camera) RecordCameraRecovery(assembly, area, options, video);
                else if (audio) RecordAudioRecovery(assembly, area, options, video);
                else RecordEncoderRecovery(assembly, area, options, video);
            }
            finally
            {
                if (camera && File.Exists(video)) File.Delete(video);
            }
            File.WriteAllText(Path.Combine(output, mode + ".txt"), camera ?
                "PASS: real USB FF CAMERA produced frames. Terminated only this test's encoder, recovered MP4 video, reopened camera for a second recording." :
                audio ? "PASS: forced a stop on the actual WASAPI loopback stream, controller auto-paused, user resumed, two clips and test tone decoded in exported MP4." :
                "PASS: hard exit of the test encoder retained a decodable lossless segment for the recording editor.");
        }
    }

    static void InterruptEncoder(object recorder)
    {
        var process = (Process)Field(recorder,"process");
        process.Kill();
        process.WaitForExit();
        Check(recorder.GetType().GetProperty("InterruptedInput",Members).GetValue(recorder,null) != null,
            "encoder termination was not reported");
    }

    static void RecordEncoderRecovery(System.Reflection.Assembly assembly, Rectangle area, object options, string video)
    {
        var type = assembly.GetType("ScreenRecorder");
        using (var recorder = (IDisposable)Activator.CreateInstance(type,area,video,options))
        {
            WaitRecording(() => (int)type.GetProperty("Frames").GetValue(recorder,null) >= 30,10000,
                "lossless recording had insufficient frames");
            InterruptEncoder(recorder);
            Call(recorder,"Finish");
            var decoded = HardwareDecode(video,"-map 0:v -pix_fmt rgb24 -f rawvideo");
            int stride = area.Width * area.Height * 3;
            Check(decoded.Length % stride == 0 && decoded.Length / stride >= 12,
                "interrupted lossless segment had insufficient decodable frames");
            Check((int)type.GetProperty("Frames").GetValue(recorder,null) == decoded.Length / stride,
                "editor frame count did not match the recovered segment");
        }
    }

    static void RecordAudioRecovery(System.Reflection.Assembly assembly, Rectangle area, object options, string video)
    {
        using (var session = (IDisposable)Activator.CreateInstance(assembly.GetType("RecordingSession"), area, options))
        using (var player = new WasapiOut())
        using (var timer = new System.Windows.Forms.Timer { Interval = 80 })
        {
            player.Init(new SampleToWaveProvider(new SignalGenerator(48000,2) { Frequency = 997, Gain = .06 }));
            player.Play();
            Call(session, "Resume");
            int step = 0, prefix = 0;
            var limit = Stopwatch.StartNew();
            timer.Tick += (s,e) =>
            {
                var bar = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text == "FlyPin · 录屏" && f.Visible);
                if (bar == null) return;
                Check(limit.ElapsedMilliseconds < 20000, "audio controller recovery timed out");
                var state = session.GetType();
                var frames = (int)state.GetProperty("CurrentFrame").GetValue(session,null);
                var active = (bool)state.GetProperty("Active").GetValue(session,null);
                var pause = (Button)bar.Controls["pause"];
                if (step == 0 && frames >= 15)
                {
                    step++;
                    var encoder = Field(session,"live");
                    var track = ((IEnumerable)Field(encoder,"audio")).Cast<object>().Single();
                    Call(Field(track,"capture"),"StopRecording");
                }
                else if (step == 1 && !active && pause.Enabled && pause.Text == "继续" &&
                         bar.Controls.OfType<Label>().Any(l => l.Text.Contains("音频设备中断")))
                {
                    prefix = frames;
                    Check(prefix >= 15, "lost frames from interrupted audio clip");
                    step++;
                    HitButton(bar,"pause");
                }
                else if (step == 2 && active && frames >= prefix + 16)
                {
                    step++;
                    HitButton(bar,"stop");
                }
            };
            timer.Start();
            var controls = app.GetType().GetMethod("RecordSegments", System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic);
            Check((bool)controls.Invoke(null,new[]{(object)area,session,null}) && step==3, "controller never resumed");
            timer.Stop();
            int full = (int)session.GetType().GetProperty("Frames").GetValue(session,null);
            var overlay = Enum.ToObject(assembly.GetType("RecordingOverlay"),0);
            Call(session,"Export",video,0,full,1.0,CancellationToken.None,overlay);
            Check(full >= prefix + 16 && AudioSamples(video).Length >= 96000 &&
                PeakTone(AudioSamples(video),997) > .003,"missing audio or video in recovered export");
        }
    }

    static void RecordCameraRecovery(System.Reflection.Assembly assembly, Rectangle area, object options, string video)
    {
        var type = assembly.GetType("ScreenRecorder");
        for (int attempt = 0; attempt < 2; attempt++)
        using (var recorder = (IDisposable)Activator.CreateInstance(type,area,video,options))
        {
            try
            {
                WaitRecording(() => (int)type.GetProperty("Frames").GetValue(recorder,null) >= 14,15000,
                    "camera recording had insufficient frames");
            }
            catch (Exception error)
            {
                throw new IOException(error.Message + " (attempt " + attempt + ", frames " +
                    type.GetProperty("Frames").GetValue(recorder,null) + "). " + Field(recorder,"log"),error);
            }
            if (attempt == 0) InterruptEncoder(recorder);
            Call(recorder,"Finish");
            var frame = HardwareDecode(video,"-map 0:v -frames:v 1 -pix_fmt rgb24 -f rawvideo");
            Check(frame.Length == area.Width * area.Height * 3,"camera recovery did not produce a decodable file");
            int width = area.Width, height = area.Height;
            double difference = 0;
            for (int y = height - 51; y < height - 5; y++)
                for (int x = width - 87; x < width - 5; x++)
                    for (int channel = 0; channel < 3; channel++)
                        difference += Math.Abs(frame[(y * width + x) * 3 + channel] -
                                               frame[(y * width + 25) * 3 + channel]);
            Check(difference / (46 * 82 * 3) > 14,"camera picture-in-picture missing from recovered file");
            Check((int)type.GetProperty("Frames").GetValue(recorder,null) >= 12,"less than one GOP of recovered video");
            Check((bool)type.GetProperty("RecoveredInput",Members).GetValue(recorder,null) == (attempt == 0),
                "camera open/termination status after retry");
        }
    }
}
