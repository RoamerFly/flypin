using System;
using System.Collections;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

internal static partial class PinSmoke
{
    [System.Runtime.InteropServices.DllImport("user32")]
    static extern IntPtr GetForegroundWindow();

    static string NativeCues(Form fixture, Rectangle area, out bool clicks, out bool keys)
    {
        var type=app.GetType().Assembly.GetType("RecordingCues");
        var sampler=Activator.CreateInstance(type,true);
        var old=Cursor.Position;
        clicks=false; keys=false;
        var point=fixture.PointToScreen(new Point(75,75));
        var landed=Point.Empty;
        var sampled=(Point?)null;
        fixture.Activate();
        Application.DoEvents();
        bool hitFixture=WindowFromPoint(point)==fixture.Handle;
        try
        {
            if(hitFixture)
            {
                Cursor.Position=point;
                Call(sampler,"Prime");
                mouse_event(2,0,0,0,UIntPtr.Zero);
                try
                {
                    Thread.Sleep(30);
                    Call(sampler,"Sample",area);
                    landed=Cursor.Position;
                    sampled=(Point?)Field(sampler,"click");
                    clicks=sampled==new Point(point.X-area.X,point.Y-area.Y);
                }
                finally{mouse_event(4,0,0,0,UIntPtr.Zero);}
            }
            if(GetForegroundWindow()==fixture.Handle)
            {
                Call(sampler,"Prime");
                keybd_event((byte)Keys.F8,0,0,UIntPtr.Zero);
                try
                {
                    Thread.Sleep(30);
                    Call(sampler,"Sample",area);
                    keys=(string)Field(sampler,"shortcut")=="F8";
                }
                finally{keybd_event((byte)Keys.F8,0,2,UIntPtr.Zero);}
            }
        }
        finally{Cursor.Position=old;}
        return "Windows input sampler, synthetic click on fixture: "+clicks+", F8 in fixture: "+keys+"."+
            (clicks ? "" : " Hit fixture: "+hitFixture+", requested "+point+", landed "+landed+", sampled "+sampled+".");
    }

    static void RecordNativeInputChecks()
    {
        using(var fixture = new Form { StartPosition=FormStartPosition.CenterScreen, FormBorderStyle=FormBorderStyle.None,
            TopMost=true, ClientSize=new Size(520,300), Text="FlyPin 键鼠输入验收", BackColor=Color.Navy })
        {
            fixture.Show();
            for(int i=0;i<8;i++) { Application.DoEvents(); Thread.Sleep(25); }
            var area=fixture.RectangleToScreen(fixture.ClientRectangle);
            bool clicked,pressed;
            var result=NativeCues(fixture,area,out clicked,out pressed);
            File.WriteAllText(Path.Combine(output,"recording-input.txt"),result);
            Check(clicked && pressed,result);
        }
    }
    static byte[] HardwareDecode(string file, string arguments)
    {
        var info = new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"env/bin/ffmpeg.exe"),
            "-v error -i "+(char)34+file+(char)34+" "+arguments+" pipe:1") {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true };
        using(var process=Process.Start(info))
        using(var stream=new MemoryStream())
        {
            var error=process.StandardError.ReadToEndAsync();
            process.StandardOutput.BaseStream.CopyTo(stream);
            process.WaitForExit();
            Check(process.ExitCode==0,error.Result);
            return stream.ToArray();
        }
    }
    static float[] AudioSamples(string file)
    {
        var raw=HardwareDecode(file,"-map 0:a -ac 1 -ar 48000 -f f32le");
        var samples=new float[raw.Length/4];
        Buffer.BlockCopy(raw,0,samples,0,raw.Length);
        return samples;
    }
    static double Level(float[] samples) { return Math.Sqrt(samples.Average(x => (double)x*x)); }
    static double PeakTone(float[] samples,int hz)
    {
        const int window=12000;
        double best=0;
        for(int start=0;start+window<=samples.Length;start+=window)
        {
            double sin=0,cos=0;
            for(int i=0;i<window;i++)
            {
                double angle=2*Math.PI*hz*i/48000.0;
                sin+=samples[start+i]*Math.Sin(angle);
                cos+=samples[start+i]*Math.Cos(angle);
            }
            best=Math.Max(best,Math.Sqrt(sin*sin+cos*cos)*2/window);
        }
        return best;
    }
    static void RecordRealHardware()
    {
        string outputMovie=Path.Combine(output,"local-hardware-test.mp4");
        string micName, speakerName;
        double micLevel, loopTone, mixedTone, pipDelta;
        string nativeCues;
        var recording=app.GetType().Assembly;
        var optionsType=recording.GetType("RecordingOptions");
        var recorderType=recording.GetType("ScreenRecorder");
        using(var devices=new MMDeviceEnumerator())
        using(var microphone=devices.EnumerateAudioEndPoints(DataFlow.Capture,DeviceState.Active)
            .First(device=>device.FriendlyName.IndexOf("Realtek",StringComparison.OrdinalIgnoreCase)>=0))
        using(var speaker=devices.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia))
        using(var player=new WasapiOut(speaker,AudioClientShareMode.Shared,false,90))
        using(var fixture=new Form {StartPosition=FormStartPosition.CenterScreen,FormBorderStyle=FormBorderStyle.None,
            TopMost=true, ClientSize=new Size(520,300), BackColor=Color.FromArgb(32,90,146), Text="FlyPin 合成测试画面"})
        try
        {
            var options=Activator.CreateInstance(optionsType);
            optionsType.GetField("Microphone").SetValue(options,true);
            optionsType.GetField("SystemAudio").SetValue(options,true);
            optionsType.GetField("MicrophoneId").SetValue(options,microphone.ID);
            optionsType.GetField("SystemAudioId").SetValue(options,speaker.ID);
            optionsType.GetField("Camera").SetValue(options,"FF CAMERA");
            micName=microphone.FriendlyName;
            speakerName=speaker.FriendlyName;
            var signal=new SignalGenerator(48000,2){Frequency=997,Gain=.07,Type=SignalGeneratorType.Sin};
            player.Init(new SampleToWaveProvider(signal));
            fixture.Show();
            fixture.Refresh();
            Application.DoEvents();
            bool clicked,pressed;
            nativeCues=NativeCues(fixture,fixture.RectangleToScreen(fixture.ClientRectangle),out clicked,out pressed);
            using(var recorder=(IDisposable)Activator.CreateInstance(recorderType,
                new object[]{fixture.RectangleToScreen(fixture.ClientRectangle),outputMovie,options}))
            {
                player.Play();
                var wait=Stopwatch.StartNew();
                while(wait.ElapsedMilliseconds<4700 && !(bool)recorderType.GetProperty("Exited").GetValue(recorder,null))
                {
                    Application.DoEvents();
                    Thread.Sleep(22);
                }
                Call(recorder,"Finish");
                var inputs=((IEnumerable)Field(recorder,"audio")).Cast<object>().ToArray();
                Check(inputs.Length==2,"recording did not open two physical endpoints");
                var loop=AudioSamples((string)Field(inputs[0],"PathName"));
                var mic=AudioSamples((string)Field(inputs[1],"PathName"));
                var mixed=AudioSamples(outputMovie);
                micLevel=Level(mic);
                loopTone=PeakTone(loop,997);
                mixedTone=PeakTone(mixed,997);
                Check(mic.Length>96000 && micLevel>0.000001,"Realtek captured silent/short track");
                Check(loopTone>.006 && mixedTone>.003 && mixed.Length>72000,"997 Hz test tone missing in mix");
                var frame=HardwareDecode(outputMovie,"-map 0:v -frames:v 1 -pix_fmt rgb24 -f rawvideo");
                Check(frame.Length==520*300*3,"unexpected recording frame size");
                double difference=0;
                for(int y=249;y<295;y++)for(int x=433;x<515;x++)
                    for(int c=0;c<3;c++) difference+=Math.Abs(frame[(520*y+x)*3+c]-frame[(520*y+25)*3+c]);
                pipDelta=difference/(46*82*3);
                Check(pipDelta>14,"USB camera did not appear in the bottom-right corner");
            }
            File.WriteAllText(Path.Combine(output,"hardware-recording.txt"),string.Format(CultureInfo.InvariantCulture,
                "PASS: {0} microphone RMS {1:F6}, {2} loopback 997 Hz amplitude {3:F5}, mixed 997 Hz amplitude {4:F5}; " +
                "FF CAMERA DirectShow PIP corner average channel difference {5:F2}. Source recording discarded locally.",
                micName,micLevel,speakerName,loopTone,mixedTone,pipDelta)+Environment.NewLine+nativeCues);
        }
        finally
        {
            player.Stop();
            if(File.Exists(outputMovie)) File.Delete(outputMovie);
        }
    }
}
