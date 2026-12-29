#if CLASSIC_NATIVE
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

// This build has no imported print-dialog, printer or spooler functions.
// Keep the real DEVMODE edits, chooser routing, page filtering, layout and DIB.
internal static partial class PrintWindows
{
    internal sealed class Receiver : IDisposable
    {
        internal readonly List<string> Calls=[];
        internal readonly HashSet<nint> Memory=[];
        internal string Choice="";
        internal nint Owner;
        internal int Orientation,Paper,Fields;
        internal uint Flags;
        internal int Min,Max;
        internal bool Extended;
        internal nint Dc;
        internal SKRectI Destination;
        internal int Width,Height;
        internal uint Center;
        internal bool Preview;
        internal bool Landscape;
        internal void Begin(Window owner,string choice,bool landscape,bool preview=false)
        {
            if (Memory.Count!=0 || Dc!=0) throw new IOException("Previous driver resources were not released");
            Calls.Clear();
            Choice=choice;
            Owner=owner.TryGetPlatformHandle()?.Handle ?? 0;
            Preview=preview;
            Landscape=landscape;
            Flags=0;
            Destination=default;
            Width=Height=0;
            Center=0;
        }
        internal nint Allocate()
        {
            var memory=Marshal.AllocHGlobal(220);
            Marshal.Copy(new byte[220],0,memory,220);
            Memory.Add(memory);
            return memory;
        }
        internal void Free(nint value)
        {
            if (!Memory.Remove(value)) throw new IOException("Double release of a driver handle");
            Marshal.FreeHGlobal(value);
        }
        internal void Choose(nint owner,ref nint mode,ref nint names,ref nint dc,ref uint flags,int min,int max,bool extended)
        {
            if (owner!=Owner || !Memory.Contains(mode) || !Memory.Contains(names))
                throw new IOException("Wrong owner or missing defaults");
            Calls.Add("choose");
            Orientation=Marshal.ReadInt16(mode,76);
            Paper=Marshal.ReadInt16(mode,78);
            Fields=Marshal.ReadInt32(mode,72);
            Flags=flags;
            Min=min;
            Max=max;
            Extended=extended;
            // Emulate a driver replacing both global handles on a printer
            // change, even if the user then chooses Apply or Cancel.
            Free(mode); Free(names);
            mode=Allocate(); names=Allocate();
            dc=Dc=(nint)0x247;
            if (Choice=="file") flags|=0x20;
            if (Preview) flags|=2;
        }
        public void Dispose()
        {
            foreach(var h in Memory.ToArray()) Free(h);
            TestReceiver=null;
        }
    }

    internal static Receiver? TestReceiver;
    private static Receiver Current=>TestReceiver ?? throw new IOException("No test printer selected");
    private static bool PrintDlgW(ref Dialog dialog)
    {
        if (dialog.Flags==0x400)
        {
            Current.Calls.Add("defaults");
            dialog.Mode=Current.Allocate();
            dialog.Names=Current.Allocate();
            Marshal.WriteInt16(dialog.Mode,68,220);
            Marshal.WriteInt32(dialog.Mode,72,0x10e);
            Marshal.WriteInt16(dialog.Mode,78,254); // driver-defined paper
            return true;
        }
        Current.Choose(dialog.Owner,ref dialog.Mode,ref dialog.Names,ref dialog.DC,ref dialog.Flags,dialog.Min,dialog.Max,false);
        if (Current.Preview) dialog.From=dialog.To=2;
        return Current.Choice is "print" or "file";
    }
    private static int PrintDlgExW(ref ExtendedDialog dialog)
    {
        if (dialog.StartPage!=uint.MaxValue || dialog.Copies!=1 || dialog.Owner==0)
            throw new IOException("Wrong extended print page");
        Current.Choose(dialog.Owner,ref dialog.Mode,ref dialog.Names,ref dialog.DC,ref dialog.Flags,
            (int)dialog.Min,(int)dialog.Max,true);
        dialog.Action=Current.Choice switch {"cancel"=>0u,"apply"=>2u,_=>1u};
        return 0;
    }
    private static int CommDlgExtendedError()=>0;
    private static nint GlobalLock(nint handle)=>Current.Memory.Contains(handle)?handle:0;
    private static bool GlobalUnlock(nint handle)=>Current.Memory.Contains(handle);
    private static nint GlobalFree(nint handle) { Current.Free(handle); return 0; }
    private static bool DeleteDC(nint dc)
    {
        if (Current.Dc!=dc) throw new IOException("Wrong device released");
        Current.Dc=0;
        Current.Calls.Add("release");
        return true;
    }
    private static int GetDeviceCaps(nint dc,int index)
    {
        if (dc==0 || dc!=Current.Dc || Current.Choice!="print") throw new IOException("Unconfirmed device query");
        if (Current.Preview) return index switch {8=>2382,10=>1684,88 or 90=>144,_=>0};
        return Current.Landscape ? index switch {
            8=>1020,10=>820,88 or 90=>100,110=>1100,111=>850,112=>40,113=>15,_=>0 }
            : index switch {8=>800,10=>1060,88 or 90=>100,110=>850,111=>1100,112=>25,113=>20,_=>0};
    }
    private static int StartDocW(nint dc,ref Doc doc)
    {
        Current.Calls.Add("start");
        return doc.Title=="FlyPin 截图" && doc.Output==0 && dc==Current.Dc ? 1 : 0;
    }
    private static int StartPage(nint dc) { Current.Calls.Add("page"); return 1; }
    private static int StretchDIBits(nint dc,int x,int y,int width,int height,int sx,int sy,int sw,int sh,
        nint pixels,ref Dib dib,int usage,int operation)
    {
        Current.Calls.Add("pixels");
        if (dc!=Current.Dc || dib.Height!=-sh || dib.Width!=sw || dib.Bits!=32 ||
            dib.Planes!=1 || operation!=0x00CC0020 || sx!=0 || sy!=0 || pixels==0) return 0;
        Current.Destination=SKRectI.Create(x,y,width,height);
        Current.Width=sw;
        Current.Height=sh;
        Current.Center=(uint)Marshal.ReadInt32(pixels,4*(sw*(sh/2)+sw/2))&0xffffffu;
        return sh;
    }
    private static int EndPage(nint dc) { Current.Calls.Add("end-page"); return 1; }
    private static int EndDoc(nint dc) { Current.Calls.Add("end"); return 1; }
    private static int AbortDoc(nint dc) { Current.Calls.Add("abort"); return 1; }
}

public partial class SaveWindow
{
    internal async Task CheckPrintWin(IClassicDesktopStyleApplicationLifetime app)
    {
        ProfileTestDesktop.Require();
        string[] all=["selection","board","pin","preview"];
        var ids=Environment.GetEnvironmentVariable("FLYPIN_PRINT_WIN")?.Split(',',StringSplitOptions.TrimEntries) ?? all;
        if (ids.Except(all).Any() || ids.Distinct().Count()!=ids.Length || app.MainWindow!=this || !workbench ||
            app.Windows.Any(w=>w.IsVisible) || canReactivate || tray!=null || registered.Count!=0 || source!=null ||
            pins.Count!=0 || TestPrintConfirmation!=null || PrintWindows.TestReceiver!=null ||
            Portable.Data!=Path.Combine(Root,"env","data") || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Private empty print workbench required");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token=deadline.Token;
        using var receiver=PrintWindows.TestReceiver=new PrintWindows.Receiver();
        pinSession=new PinSessionSettings(false,false);
        static SKBitmap Sample(int w,int h,SKColor color)
        {
            var bitmap=new SKBitmap(w,h,SKColorType.Bgra8888,SKAlphaType.Premul);
            bitmap.Erase(color);
            return bitmap;
        }
        Task Wait(Func<bool> ready,string reason)=>InkUndoCase.Until(ready,reason,token);
        foreach (string id in ids)
        {
            bool preview=id=="preview",pin=id=="pin",selection=id=="selection";
            PinWindow? card=null;
            Window? dialog=null;
            Window owner=this;
            Button? select=null;
            try
            {
                if (selection) Hide();
                if (pin)
                {
                    using var original=Sample(100,150,SKColors.Teal);
                    card=PinWindow.FromReview(EditorInkRenderer.Png(original),[],Report);
                    AddPin(card);
                    await Wait(()=>card.IsVisible && card.Bounds.Width>0,"pin ready");
                    owner=card;
                }
                else if (!selection)
                {
                    if (!IsVisible) Show();
                    var sheet=preview ? Sample(1119,1540,SKColors.Red) : Sample(150,100,SKColors.Red);
                    if (preview)
                    {
                        using var canvas=new SKCanvas(sheet);
                        using var blue=new SKPaint {Color=SKColors.Blue};
                        canvas.DrawRect(new SKRect(0,770,1119,1540),blue);
                    }
                    SetSource(sheet);
                    await Wait(()=>Save.IsEnabled && IsEnabled && pendingPreview.IsCompleted,"image ready");
                    PreviewArea.Focus();
                    if (preview)
                    {
                        InkUndoCase.KeyPress(this,Key.P,KeyModifiers.Control|KeyModifiers.Shift);
                        Window? Preview()=>app.Windows.FirstOrDefault(w=>w.IsVisible && w.Title=="打印预览");
                        await Wait(()=>Preview()!=null,"preview opened");
                        owner=dialog=Preview()!;
                        dialog.UpdateLayout();
                        ComboBox Field(string text)=>dialog.GetVisualDescendants().OfType<ComboBox>()
                            .Single(c=>c.ItemsSource?.Cast<string>().First()==text);
                        Field("A4").SelectedIndex=2;
                        Field("纵向").SelectedIndex=1;
                        Field("单页适应").SelectedIndex=1;
                        select=dialog.GetVisualDescendants().OfType<Button>().Single(c=>c.Content as string=="选择打印机…");
                    }
                }
                string[] choices=id=="board" ? ["cancel","apply","file","print"] : ["cancel","print"];
                foreach(string choice in choices)
                {
                    receiver.Begin(owner,choice,pin,preview);
                    if (selection)
                    {
                        using var item=new SelectionDelivery(RegionAction.Print,Sample(150,100,SKColors.Blue),null,
                            [],new PixelRect(20,34,150,100),null,null);
                        await DeliverSelection(item);
                    }
                    else if (card!=null) card.TransformSelect("更多操作","打印…");
                    else if (select!=null) select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else InkUndoCase.KeyPress(this,Key.P,KeyModifiers.Control);
                    await Wait(()=>receiver.Calls.Contains("release") && !printBusy && (preview ?
                        choice=="print" ? !preparingPrint : select!.IsEffectivelyEnabled : !preparingPrint),
                        id+" "+choice+" incomplete "+string.Join(",",receiver.Calls));
                    bool extended=!preview && receiver.Owner!=0;
                    Check(receiver.Extended==extended && receiver.Orientation==(pin?1:2) &&
                        receiver.Paper==(preview?8:254) && receiver.Fields==(preview?0x103:0x10f) &&
                        receiver.Min==1 && receiver.Max==(preview?2:1) && receiver.Memory.Count==0 && receiver.Dc==0 &&
                        (receiver.Flags&0x140104)==0x140104 && ((receiver.Flags&8)==0)==preview &&
                        ((receiver.Flags&0x800000)!=0)==extended,
                        $"F03-23 {id} {choice} owner={receiver.Owner} extended={extended} orientation={receiver.Orientation} "+
                        $"paper={receiver.Paper} fields={receiver.Fields:X} flags={receiver.Flags:X} handles released");
                    if (choice!="print")
                    {
                        Check(receiver.Calls.SequenceEqual(["defaults","choose","release"]) &&
                            (!selection || !IsVisible) && (dialog==null || dialog.IsVisible && select!.IsEffectivelyEnabled),
                            "F03-23 "+id+" "+choice+" no page and no document submitted");
                        continue;
                    }
                    var expected=preview ? SKRectI.Create(0,0,2382,1684) : pin ? SKRectI.Create(260,35,500,750) :
                        SKRectI.Create(25,280,750,500);
                    uint color=selection || preview ? 0x0000ffu : pin ? 0x008080u : 0xff0000u;
                    Check(receiver.Calls.SequenceEqual(["defaults","choose","start","page","pixels","end-page","end","release"]) &&
                        receiver.Destination==expected && receiver.Center==color &&
                        receiver.Width==(preview?3573:pin?100:150) && receiver.Height==(preview?2526:pin?150:100),
                        $"F03-23 {id} confirmed only, selected device {receiver.Destination} expected {expected} "+
                        $"top-down DIB {receiver.Width}x{receiver.Height} RGB {receiver.Center:X6}"+
                        (preview?" F03-24 A3 landscape only page 2":" Letter on changed device"));
                }
            }
            finally
            {
                if (dialog?.IsVisible==true) dialog.Close();
                card?.ExitSession(false);
            }
        }
    }
}
#endif
