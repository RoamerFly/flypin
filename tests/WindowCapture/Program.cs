using System.Runtime.InteropServices;
using System.Text;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using WinRT;

// Windows-only diagnostic. Only report the colour of the generated Edge fixture.
internal static class Program
{
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow(nint window, in Guid iid);
    }

    [DllImport("user32", CharSet=CharSet.Unicode)]
    private static extern int GetWindowText(nint handle, StringBuilder text, int limit);

    [DllImport("d3d11")]
    private static extern int D3D11CreateDevice(nint adapter, int driver, nint software, uint flags,
        nint levels, int count, int sdk, out nint device, nint feature, nint context);

    [DllImport("d3d11")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint device);

    private static IDirect3DDevice Device()
    {
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(0,1,0,32,0,0,7,out var device,0,0));
        nint dxgi=0, projected=0;
        try
        {
            var iid=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device,in iid,out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out projected));
            return MarshalInterface<IDirect3DDevice>.FromAbi(projected);
        }
        finally
        {
            if (projected!=0) Marshal.Release(projected);
            if (dxgi!=0) Marshal.Release(dxgi);
            Marshal.Release(device);
        }
    }

    private static GraphicsCaptureItem Open(nint handle)
    {
        var factory=GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid=new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
        var ptr=factory.CreateForWindow(handle,iid);
        try { return GraphicsCaptureItem.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
    }

    private static string Colour(byte[] pixels,int width,int height)
    {
        bool green=true,blue=true;
        for (int y=height/2-32;y<height/2+32;y++)
        for (int x=width/2-48;x<width/2+48;x++)
        {
            int i=(y*width+x)*4;
            green &= pixels[i]<=12 && pixels[i+1]>=243 && pixels[i+2]<=12;
            blue &= pixels[i]>=243 && pixels[i+1]<=12 && pixels[i+2]<=12;
        }
        return green ? "green" : blue ? "blue" : "other";
    }

    private static async Task<int> Main(string[] args)
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected || args.Length!=2 ||
            !nint.TryParse(args[0],out var handle) || !Guid.TryParseExact(args[1],"N",out _)) return 2;
        bool Matches()
        {
            var text=new StringBuilder(256);
            return GetWindowText(handle,text,text.Capacity)>0 &&
                text.ToString().Contains("FlyPin-Edge-"+args[1]+" ",StringComparison.Ordinal);
        }
        if (!Matches() || !GraphicsCaptureSession.IsSupported()) return 3;
        var item=Open(handle);
        var size=item.Size;
        if (size.Width<96 || size.Height<64 || (long)size.Width*size.Height>32000000) return 4;
        using var device=Device();
        using var pool=Direct3D11CaptureFramePool.CreateFreeThreaded(device,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,2,size);
        using var capture=pool.CreateCaptureSession(item);
        capture.IsCursorCaptureEnabled=false;
        var pixels=new byte[size.Width*size.Height*4];
        var buffer=pixels.AsBuffer();
        capture.StartCapture();
        Console.WriteLine($"ready {size.Width} {size.Height}");
        while (Console.ReadLine()=="sample")
        {
            if (!Matches()) return 3;
            using var frame=pool.TryGetNextFrame();
            if (frame==null) { Console.WriteLine("none"); continue; }
            if (frame.ContentSize.Width!=size.Width || frame.ContentSize.Height!=size.Height) return 4;
            using var image=await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
            if (image.PixelWidth!=size.Width || image.PixelHeight!=size.Height ||
                image.BitmapPixelFormat!=BitmapPixelFormat.Bgra8) return 5;
            image.CopyToBuffer(buffer);
            Console.WriteLine(Colour(pixels,size.Width,size.Height));
        }
        return 0;
    }
}
