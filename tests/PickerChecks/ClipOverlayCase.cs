#if CLASSIC_NATIVE
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private sealed partial class VideoExportDialog
    {
        internal async Task CheckClipOverlay(CancellationToken token)
        {
            // 5aa87bb RecordingEdit.cs:58-71, RecordingSession.cs:127-169.
            // The timer measures the START of the previewed frame and the
            // progress strip reaches the END of it, relative to the trim.
            string[] titles=["0.25 倍速","0.5 倍速","原速","1.5 倍速","2 倍速","4 倍速"];
            double[] rates=[.25,.5,1,1.5,2,4];
            Check(speed.Items.Cast<string>().SequenceEqual(titles) && speed.SelectedIndex==2 &&
                speed.Width==110 && speed.Height==36 && AutomationProperties.GetName(speed)=="导出速度" &&
                speed.IsEffectivelyVisible && speed.IsEffectivelyEnabled &&
                clock.Content as string=="显示计时" && progress.Content as string=="显示进度条" &&
                clock.IsEffectivelyVisible && progress.IsEffectivelyVisible &&
                clock.IsEffectivelyEnabled && progress.IsEffectivelyEnabled &&
                clock.IsChecked==false && progress.IsChecked==false,
                "F09-22 six ordered speeds, original speed selected, clock and progress initially off");

            void Move(Key key)=>cursor.RaiseEvent(new KeyEventArgs { Key=key,RoutedEvent=InputElement.KeyDownEvent });
            Move(Key.PageDown);
            PressClip(startHere);
            Move(Key.End);
            Move(Key.PageUp);
            PressClip(endHere);
            Move(Key.PageUp);
            Move(Key.Right);

            async Task Observe(int frame,bool timer,bool bar,int first=12,int after=36)
            {
                await pending.WaitAsync(token);
                if (shown==null || preview.Source!=shown)
                    throw new IOException("Missing session preview: "+frameStatus.Text);
                using var encoded=new MemoryStream();
                shown.Save(encoded,new PngBitmapEncoderOptions());
                using var pixels=SKBitmap.Decode(encoded.ToArray()) ?? throw new IOException("Unreadable session preview");
                int actual=ReadClipNumber(bit=>pixels.GetPixel(pixels.Width*(2*bit+1)/12,pixels.Height/2).Green);
                SKColor Pixel(int x,int y)=>pixels.GetPixel((2*x+1)*pixels.Width/384,(2*y+1)*pixels.Height/216);
                bool Mint(int x)
                {
                    var c=Pixel(x,107);
                    return c.Green>160 && c.Green>c.Red+65 && c.Blue>c.Red+32;
                }
                double rate=rates[speed.SelectedIndex];
                int elapsed=Math.Max(0,frame-first);
                int width=bar ? (int)Math.Round(192d*Math.Min(1,(elapsed+1d)/(after-first))) : 0;
                int filled=Enumerable.Range(0,192).TakeWhile(Mint).Count();
                int ms=(int)Math.Floor(elapsed*1000/(12*rate));
                string digits=timer ? DecodeClipClock(Pixel) : "";
                string range=$"保留 {first/12d:0.00} 秒 至 {after/12d:0.00} 秒     导出时长 {(after-first)/(12*rate):0.00} 秒";
                // The first band is dark on frame 24. A stale timer would
                // leave white segments there after its switch was cleared.
                bool clear=timer || Enumerable.Range(6,7).All(y=>Pixel(6,y).Green<90);
                Check(actual==frame && clock.IsChecked==timer && progress.IsChecked==bar &&
                    selection.Text==range && Math.Abs(cursor.Value*12-frame)<.00001 &&
                    (!timer || digits==ms.ToString("D9")) && clear &&
                    Math.Abs(filled-width)<=2 && (bar || filled==0) &&
                    !Enumerable.Range(filled,192-filled).Any(Mint),
                    $"F09-22 {rate}x frame {actual}/{frame}, timer {digits} expected {(timer?ms:-1)} ms, "+
                    $"strip {filled}/{width} pixels, {selection.Text}");
            }
            await Observe(24,false,false);
            clock.IsChecked=true;
            await Observe(24,true,false);
            progress.IsChecked=true;
            foreach (int index in new[]{2,0,1,3,4,5})
            {
                speed.SelectedIndex=index;
                await Observe(24,true,true);
                if (index==3) await Snap(this,"clip-overlay");
            }
            Move(Key.End);
            await Observe(47,true,true);
            Move(Key.Home);
            await Observe(0,true,true);
            Move(Key.PageDown);
            Move(Key.PageDown);
            await Observe(24,true,true);
            PressClip(reset);
            await Observe(24,true,true,0,48);
            clock.IsChecked=false;
            await Observe(24,false,true,0,48);
            progress.IsChecked=false;
            await Observe(24,false,false,0,48);
        }

        // Read the nine digits independently from the finished 192x108
        // session image as displayed, without consulting filter arguments.
        private static string DecodeClipClock(Func<int,int,SKColor> pixel)
        {
            int[] patterns=[0x3f,0x06,0x5b,0x4f,0x66,0x6d,0x7d,0x07,0x7f,0x6f];
            (int X,int Y)[] probes=[(1,0),(3,1),(3,5),(1,6),(0,5),(0,1),(1,3)];
            string result="";
            foreach (int left in new[]{6,11,18,23,30,35,42,47,52})
            {
                int bits=0;
                for (int i=0;i<probes.Length;i++)
                    if (pixel(left+probes[i].X,6+probes[i].Y).Green>140) bits|=1<<i;
                int value=Array.IndexOf(patterns,bits);
                result+=value<0 ? $"[{bits:X2}]" : value.ToString();
            }
            return result;
        }
    }
}
#endif
