using System.Diagnostics;
using System.Security.Cryptography;
using Display = WindowsRecordingLayout.Monitor;

// A private test directory contains env/{checks,recorder,bin} and nothing
// from an installed copy. No desktop, audio device or network is opened.
internal static class WindowsLayoutRepair
{
    private static void Check(bool value,string message)
    {
        if (!value) throw new InvalidDataException(message);
    }

    internal static async Task Run()
    {
        var root = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!;
        string ffmpeg = RecorderProcess.BundledEncoder;
        string recorder = Path.Combine(root.FullName,"recorder","FlyPin.Recording.dll");
        string dotnet = Environment.ProcessPath!;
        Check(OperatingSystem.IsWindows() && Path.GetFileName(dotnet)=="dotnet.exe" &&
              root.Name=="env" && root.Parent!.Name.StartsWith("flypin-offline-") &&
              File.Exists(recorder) && File.Exists(ffmpeg),"Expected isolated offline fixture");
        using (var input=File.OpenRead(ffmpeg))
            Check(Convert.ToHexString(SHA256.HashData(input))==
                "09948D4CDD0650DA6FF5A87577469F2A218DC2615AE379F8F734D24C49DE0F73","Unrecognized test encoder");
        string work=Directory.CreateTempSubdirectory("FlyPin-offline-clips-").FullName;
        Check(Path.GetDirectoryName(work)==root.Parent!.FullName,"Only use the current scratch directory");
        Console.WriteLine("F09-15 isolated evidence "+work);
        async Task<byte[]> Execute(string executable,string[] commands,params string[] options)
        {
            var info=new ProcessStartInfo(executable)
            {
                UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true,
                RedirectStandardOutput=true, WorkingDirectory=work
            };
            foreach (string option in options) info.ArgumentList.Add(option);
            using var child=Process.Start(info)!;
            try
            {
                using var bytes=new MemoryStream();
                var reading=child.StandardOutput.BaseStream.CopyToAsync(bytes);
                foreach(string command in commands) await child.StandardInput.WriteLineAsync(command);
                child.StandardInput.Close();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
                await reading;
                Check(child.ExitCode==0,"Offline process error "+child.ExitCode);
                return bytes.ToArray();
            }
            finally { if (!child.HasExited) { child.Kill(); child.WaitForExit(); } }
        }
        string source=Path.Combine(work,"source.mkv");
        await Execute(ffmpeg,[],"-v","error","-n","-nostdin",
            "-f","lavfi","-i","color=c=0x2a5db0:s=64x32:r=12:d=1",
            "-f","lavfi","-i","color=c=0xd636bc:s=64x32:r=12:d=0.5",
            "-f","lavfi","-i","anullsrc=r=48000:cl=mono:d=1.5",
            "-filter_complex","[0:v][1:v]concat=n=2:v=1:a=0[out]","-map","[out]","-map","2:a",
            "-c:v","ffv1","-pix_fmt","yuv420p","-c:a","pcm_s16le",source);
        byte[] inputBytes=File.ReadAllBytes(source);
        async Task Verify(string path,int count)
        {
            byte[] video=await Execute(ffmpeg,[],"-nostdin","-v","error","-i",path,
                "-an","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1");
            byte[] audio=await Execute(ffmpeg,[],"-nostdin","-v","error","-i",path,
                "-vn","-ac","1","-ar","48000","-f","s16le","pipe:1");
            const int frame=64*32*3;
            Check(video.Length==count*frame && audio.Length==count*8000,"Unexpected picture or PCM duration");
            for (int n=0;n<video.Length;n+=3)
            {
                bool blue=video[n+2]>150 && video[n]<70 && video[n+1]<115;
                bool pink=video[n]>180 && video[n+1]<75 && video[n+2]>160;
                Check(n<12*frame ? blue : pink,"Wrong clip boundary at "+n/frame);
            }
        }
        await Verify(source,18);
        foreach (string test in new[] {"ordinary","interrupted","conflict","zero","legacy","invalid"})
        {
            string directory=Path.Combine(work,test);
            string Pending()=>Directory.GetFiles(directory,"*.part.mkv").Single();
            bool Intact()=>File.ReadAllBytes(Pending()).SequenceEqual(inputBytes);
            using (var store=new ClipStore(directory,true,"64x32"))
            {
                string slot=store.Begin();
                File.Copy(source,slot);
                if (test=="invalid") File.Move(slot,slot[..^9]+"-limit9999999999.part.mkv");
                if (test is not ("legacy" or "invalid"))
                {
                    var screen=new Display("test",0,0,1024,768,0);
                    var boundary=new WindowsRecordingLayout(()=>[screen]);
                    boundary.Progress(12);
                    if (test!="zero") boundary.Progress(15);
                    screen=screen with { Width=1920,Height=1080 };
                    int? keep=boundary.Finish(store,18);
                    Check(keep==(test=="zero" ? 0 : 12) && Intact(),"Boundary not persisted with the raw clip");
                    if (test=="ordinary")
                    {
                        await store.SealAsync(12);
                        Check(!Directory.GetFiles(directory,"*.part.mkv").Any(),"Committed take was left pending");
                    }
                    if (test=="conflict")
                    {
                        string collision=Path.Combine(directory,"clip-000000-0000000012.mkv");
                        byte[] sentinel=[61,72,88];
                        File.WriteAllBytes(collision,sentinel);
                        bool refused=false;
                        try { await store.SealAsync(12); }
                        catch (IOException) { refused=true; }
                        Check(refused && Intact() && File.ReadAllBytes(collision).SequenceEqual(sentinel) &&
                            !Directory.GetFiles(directory,"*.layout.mkv").Any(),"Failed seal modified a source or target");
                        File.Delete(collision);
                    }
                }
            }
            if (test!="ordinary")
            {
                var commands=test=="conflict" ? new[] {"recover-copy","seal","quit"} : ["recover","quit"];
                byte[] bytes=await Execute(dotnet,commands,recorder,directory,"False","--restore","--region","0","0","64","32");
                var response=System.Text.Encoding.UTF8.GetString(bytes).Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
                string result=test switch {
                    "zero"=>"NO_STABLE_SCREEN","invalid"=>"NO_UNIQUE_FRAGMENT",
                    "legacy"=>"RECOVERED 1 18",_=>"RECOVERED 1 12" };
                Check(response[0]=="READY 0 0 1" && response[^1]==result && Intact() &&
                      (test!="conflict" || response.Contains("REBUILT")),test+" recovery: "+string.Join(",",response));
            }
            var sealedFiles=Directory.GetFiles(directory,"clip-*.mkv");
            if (test is "zero" or "invalid")
                Check(sealedFiles.Length==0,"Unexpected publication");
            else await Verify(sealedFiles.Single(),test=="legacy" ? 18 : 12);
            Console.WriteLine("PASS F09-15 "+test+" "+(sealedFiles.Length==0 ? "untouched original only" :
                test=="legacy" ? "18 original frames" : "12 blue frames, 48000 PCM samples, no transition"));
        }
    }
}
