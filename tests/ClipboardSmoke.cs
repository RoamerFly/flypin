using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    [DllImport("kernel32")] static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32")] static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32")] static extern UIntPtr GlobalSize(IntPtr memory);
    [DllImport("ole32")] static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    static void VerifyNativePng(DataObject data, Bitmap expected)
    {
        // Request bytes using the native OLE format a Windows paste target requests.
        var target=(System.Runtime.InteropServices.ComTypes.IDataObject)data;
        var format=new FORMATETC { cfFormat=unchecked((short)DataFormats.GetFormat("PNG").Id), lindex=-1,
            dwAspect=DVASPECT.DVASPECT_CONTENT, tymed=TYMED.TYMED_HGLOBAL };
        STGMEDIUM medium;
        target.GetData(ref format,out medium);
        try
        {
            Check(medium.tymed==TYMED.TYMED_HGLOBAL,"native PNG storage");
            int length=checked((int)GlobalSize(medium.unionmember).ToUInt64());
            var bytes=new byte[length];
            var pointer=GlobalLock(medium.unionmember);
            Check(pointer!=IntPtr.Zero,"lock native PNG payload");
            try { Marshal.Copy(pointer,bytes,0,length); }
            finally { GlobalUnlock(medium.unionmember); }
            using(var stream=new MemoryStream(bytes))
            using(var image=new Bitmap(stream)) Match(expected,image,"native clipboard PNG",1);
        }
        finally { ReleaseStgMedium(ref medium); }
        File.WriteAllText(Path.Combine(output,"clipboard.txt"),
            "PASS: native OLE IDataObject PNG HGLOBAL decoded and compared pixel by pixel including alpha; Bitmap also advertised.");
    }
}
