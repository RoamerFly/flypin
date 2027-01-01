using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static class MissingEncoderCapture
{
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern nint GetShellWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetWindowText(nint h, StringBuilder text, int count);
    [DllImport("user32")] static extern nint WindowFromPoint(Point p);
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint extra);
    [DllImport("user32")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] static extern nint GetClipboardOwner();
    [DllImport("user32")] static extern bool OpenClipboard(nint h);
    [DllImport("user32")] static extern bool CloseClipboard();
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern uint RegisterClipboardFormat(string format);
    [DllImport("user32")] static extern nint GetClipboardData(uint format);
    [DllImport("kernel32")] static extern nint GlobalLock(nint block);
    [DllImport("kernel32")] static extern nuint GlobalSize(nint block);
    [DllImport("kernel32")] static extern bool GlobalUnlock(nint block);

    const int Width=320, Height=160;
    static readonly Color[] Colors = [Color.FromArgb(38,93,152), Color.FromArgb(204,84,48),
                                    Color.FromArgb(65,167,119), Color.FromArgb(227,184,61)];
    static int Owner(nint h) { GetWindowThreadProcessId(h,out int pid); return pid; }
    static void Check(bool ok,string message) { if (!ok) throw new InvalidDataException(message); }
    static string Text(nint h)
    {
        var result=new StringBuilder(160);
        GetWindowText(h,result,result.Capacity);
        return result.ToString();
    }

    static string Validate(Bitmap image)
    {
        Check(image.Size==new Size(Width,Height),$"Wrong crop {image.Size}");
        var rgb=new byte[Width*Height*3];
        for (int y=0,i=0;y<Height;y++)
        for (int x=0;x<Width;x++)
        {
            var c=image.GetPixel(x,y);
            var expected=Colors[(x<Width/2?0:1)+(y<Height/2?0:2)];
            if (c.R!=expected.R || c.G!=expected.G || c.B!=expected.B)
                throw new InvalidDataException($"Unexpected pixel at {x},{y}: {c}");
            rgb[i++]=c.R; rgb[i++]=c.G; rgb[i++]=c.B;
        }
        return Convert.ToHexStringLower(SHA256.HashData(rgb));
    }

    // Only inspect a new bitmap whose clipboard owner is our child process.
    static Bitmap? ReadPng(int pid)
    {
        if (!OpenClipboard(0)) return null;
        try
        {
            Check(Owner(GetClipboardOwner())==pid,"Clipboard owner changed");
            nint block=GetClipboardData(RegisterClipboardFormat("PNG"));
            if (block==0) return null;
            nuint length=GlobalSize(block);
            Check(length is >0 and <1048576,"Unexpected PNG size");
            var bytes=new byte[(int)length];
            var address=GlobalLock(block);
            Check(address!=0,"Cannot lock PNG");
            try { Marshal.Copy(address,bytes,0,bytes.Length); }
            finally { GlobalUnlock(block); }
            using var stream=new MemoryStream(bytes);
            using var image=new Bitmap(stream);
            return new Bitmap(image);
        }
        finally { CloseClipboard(); }
    }

    internal static async Task Run(string app,string evidence,Form form,Point start)
    {
        string encoder=Path.Combine(app,"env","bin","ffmpeg.exe");
        Check(!File.Exists(encoder) && File.Exists(Path.Combine(Path.GetDirectoryName(app)!,"ffmpeg-held.bin")) &&
            !Directory.Exists(Path.Combine(app,"env","data")) && GetShellWindow()!=0,"Expected a fresh hosted fixture");
        var screen=Screen.PrimaryScreen!.Bounds;
        var end=new Point(start.X+Width,start.Y+Height);
        Check(screen.Location==Point.Empty && screen.Contains(start) && screen.Contains(end),"Invalid test area");
        nint scene=(nint)form.Invoke(new Func<nint>(() => {
            var p=form.PointToClient(start);
            form.Paint+=(_,e)=>{
                for(int i=0;i<4;i++)
                {
                    using var brush=new SolidBrush(Colors[i]);
                    e.Graphics.FillRectangle(brush,p.X+(i%2)*Width/2,p.Y+(i/2)*Height/2,Width/2,Height/2);
                }
            };
            form.Activate();
            form.Refresh();
            return form.Handle;
        }))!;
        await Task.Delay(600);
        Check(WindowFromPoint(start)==scene && WindowFromPoint(end)==scene,"Test scene obscured");
        using var original=new Bitmap(Width,Height);
        using (var g=Graphics.FromImage(original)) g.CopyFromScreen(start,Point.Empty,original.Size);
        string originalDigest=Validate(original);
        uint before=GetClipboardSequenceNumber();
        using var child=Process.Start(new ProcessStartInfo(Path.Combine(app,"FlyPin.exe"),"--capture-copy")
            { UseShellExecute=false, WorkingDirectory=Directory.GetCurrentDirectory() })!;
        try
        {
            async Task Wait(Func<bool> predicate,string label,int seconds)
            {
                var watch=Stopwatch.StartNew();
                while (!predicate())
                {
                    if(child.HasExited) throw new IOException($"FlyPin exit {child.ExitCode} at {label}");
                    if(watch.Elapsed.TotalSeconds>seconds)
                        throw new TimeoutException($"{label} foreground={Text(GetForegroundWindow())} clipboardChanged={before!=GetClipboardSequenceNumber()}");
                    await Task.Delay(80);
                }
            }
            nint picker=0;
            await Wait(()=>{
                picker=GetForegroundWindow();
                return Owner(picker)==child.Id && Text(picker)=="选择截图区域";
            },"foreground picker",24);
            await Task.Delay(1200);
            async Task Move(int step)
            {
                var p=new Point(start.X+Width*step/16,start.Y+Height*step/16);
                Check(GetForegroundWindow()==picker && WindowFromPoint(p)==picker,"Picker lost focus or position");
                mouse_event(0x8001,(uint)((p.X*2+1)*32768/screen.Width),(uint)((p.Y*2+1)*32768/screen.Height),0,0);
                await Task.Delay(85);
                Check(Cursor.Position==p,$"Actual cursor {Cursor.Position}, expected {p}");
            }
            await Move(-2);
            await Move(-1);
            await Move(0);
            Check(GetForegroundWindow()==picker && GetAsyncKeyState(1)>=0,"Unexpected mouse state");
            mouse_event(2,0,0,0,0);
            try
            {
                await Task.Delay(180);
                Check(GetAsyncKeyState(1)<0,"Left button not pressed");
                for(int i=1;i<=16;i++) await Move(i);
            }
            finally { mouse_event(4,0,0,0,0); }
            await Wait(()=>GetClipboardSequenceNumber()!=before && Owner(GetClipboardOwner())==child.Id &&
                GetForegroundWindow()!=picker,"direct copy on mouse release",12);
            using var png=ReadPng(child.Id);
            using var bitmap=png==null ? (Bitmap?)form.Invoke(new Func<Bitmap?>(()=>
                Owner(GetClipboardOwner())==child.Id ? Clipboard.GetImage() as Bitmap : null)) : null;
            string digest=Validate(png ?? bitmap ?? throw new IOException("Missing clipboard bitmap"));
            Check(digest==originalDigest && !File.Exists(encoder) && !child.HasExited,"Copy changed test conditions");
            File.WriteAllText(Path.Combine(evidence,"missing-encoder-capture.json"),JsonSerializer.Serialize(new {
                command="--capture-copy",missingBeforeAndAfter=true,foregroundPicker=true,ownerVerified=true,
                startX=start.X,startY=start.Y,width=Width,height=Height,exactRgbPixels=Width*Height,
                format=png!=null?"PNG":"Bitmap",source=originalDigest,clipboard=digest
            }));
            Console.WriteLine($"::notice title=Windows missing FFmpeg::foreground drag and direct copy {Width}x{Height} RGB {digest}");
        }
        finally
        {
            if (!child.HasExited) { child.Kill(true); child.WaitForExit(5000); }
        }
    }
}
