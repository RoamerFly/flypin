using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class ExplorerIntegration
{
    const string MenuPath = @"Software\Classes\SystemFileAssociations\";
    const string Verb = @"\shell\FlyPin.PinImage";

    [DllImport("shell32.dll")] static extern void SHChangeNotify(int type,uint flags,IntPtr first,IntPtr second);

    internal static bool Installed()
    {
        using(var key=Registry.CurrentUser.OpenSubKey(MenuPath+".png"+Verb)) return key!=null;
    }

    internal static void Apply(RegistryKey root,string executable,bool enabled)
    {
        foreach(var extension in Workbench.PinImageExtensions)
        {
            string path=MenuPath+extension+Verb;
            if(!enabled)
            {
                root.DeleteSubKeyTree(path,false);
                continue;
            }
            using(var key=root.CreateSubKey(path))
            {
                key.SetValue("","用 FlyPin 置顶图片");
                key.SetValue("Icon","\""+executable+"\",0");
                key.SetValue("MultiSelectModel","Single");
                using(var command=key.CreateSubKey("command")) command.SetValue("","\""+executable+"\" --pin-file \"%1\"");
            }
        }
    }

    internal static void Apply(bool enabled)
    {
        Apply(Registry.CurrentUser,Application.ExecutablePath,enabled);
        SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero);
    }
}

// A message-only window hands Explorer's local file request to the existing desktop instance.
internal sealed class PinFileReceiver : NativeWindow, IDisposable
{
    const int CopyData=0x004A, PinFile=0x4650494E, MaxPayload=65536;
    static readonly IntPtr MessageOnly=new IntPtr(-3);
    static readonly string WindowName="FlyPin.PinFile."+CurrentSid();
    readonly Action<string> receive;
    [StructLayout(LayoutKind.Sequential)] struct Payload { public IntPtr Type; public int Size; public IntPtr Data; }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string className,string title);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr window,int message,IntPtr sender,ref Payload request,
        uint flags,uint timeout,out IntPtr result);

    static string CurrentSid()
    {
        using(var user=WindowsIdentity.GetCurrent()) return user.User.Value;
    }

    internal PinFileReceiver(Action<string> receive)
    {
        this.receive=receive;
        CreateHandle(new CreateParams { Parent=MessageOnly,Caption=WindowName });
    }
    internal static bool Forward(string path)
    {
        var bytes=Encoding.Unicode.GetBytes(path);
        if(bytes.Length==0 || bytes.Length>MaxPayload) return false;
        var buffer=Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes,0,buffer,bytes.Length);
            var request=new Payload {Type=new IntPtr(PinFile),Size=bytes.Length,Data=buffer};
            for(int attempt=0;attempt<15;attempt++)
            {
                var receiver=FindWindowEx(MessageOnly,IntPtr.Zero,null,WindowName);
                if(receiver!=IntPtr.Zero)
                {
                    IntPtr result;
                    return SendMessageTimeout(receiver,CopyData,IntPtr.Zero,ref request,2,2000,out result)!=IntPtr.Zero &&
                        result==new IntPtr(1);
                }
                Thread.Sleep(75);
            }
            return false;
        }
        finally {Marshal.FreeHGlobal(buffer);}
    }
    protected override void WndProc(ref Message message)
    {
        if(message.Msg==CopyData && message.LParam!=IntPtr.Zero)
        {
            var payload=(Payload)Marshal.PtrToStructure(message.LParam,typeof(Payload));
            if(payload.Type==new IntPtr(PinFile) && payload.Data!=IntPtr.Zero && payload.Size>0 &&
                payload.Size<=MaxPayload && payload.Size%2==0)
            {
                string path=Marshal.PtrToStringUni(payload.Data,payload.Size/2);
                if(path.IndexOf('\0')<0 && path.IndexOfAny(Path.GetInvalidPathChars())<0 &&
                    Path.IsPathRooted(path) && Workbench.IsPinImagePath(path))
                {
                    try {receive(path);message.Result=new IntPtr(1);}
                    catch(InvalidOperationException) { }
                }
            }
            return;
        }
        base.WndProc(ref message);
    }
    public void Dispose() { DestroyHandle(); }
}

internal partial class Workbench
{
    internal void QueueImageFile(string path)
    {
        BeginInvoke((Action)(()=>{
            try
            {
                if(PinImageFile(path)==null) JadeDialog.Show("无法打开这张图片。","FlyPin 图片贴图");
            }
            catch(Exception error) { JadeDialog.Show(error.Message,"FlyPin 图片贴图"); }
        }));
    }
}
