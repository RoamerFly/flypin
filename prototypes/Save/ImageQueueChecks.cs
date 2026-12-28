using Avalonia.Interactivity;
using Avalonia.Threading;
using SkiaSharp;

namespace FlyPin.Desktop;

public partial class QuestionWindow
{
    // Only installed by the loopback smoke fixture. Record fixed stage names,
    // never request content, addresses, credentials or file paths.
    private Action<string>? fixtureTrace;

    internal static int FixtureTurns
    {
        get
        {
            if (!int.TryParse(Environment.GetEnvironmentVariable("FLYPIN_TEST_IMAGE_TURNS"),out var turns)) return 48;
            if (turns is < 48 or > 1200 || turns%12!=0) throw new IOException("Invalid image turn count");
            return turns;
        }
    }

    internal async Task ExerciseImageQueue(ushort port,List<WeakReference> tiles,List<WeakReference> previews,string report,int cycle=0)
    {
        connection=ChatConnection.Create($"http://127.0.0.1:{port}/images","fixture","");
        ClearImages();
        bool large=Environment.GetEnvironmentVariable("FLYPIN_TEST_LARGE_IMAGES")=="1";
        int turns=FixtureTurns;
        bool natural=cycle!=0 || turns>48;
        bool stall=Environment.GetEnvironmentVariable("FLYPIN_TEST_IMAGE_STALL")=="1";
        using var network=Environment.GetEnvironmentVariable("FLYPIN_TEST_IMAGE_TRACE")=="1"
            ? new QueueTransportTrace(Path.GetDirectoryName(report)!) : null;
        bool observe = network != null && Environment.GetEnvironmentVariable("FLYPIN_TEST_IMAGE_OBSERVE") == "1";
        string lastStage = "none";
        if (network!=null)
        {
            int ordinal=(cycle>0 ? cycle-1 : 0)*(turns+2);
            var watch=new System.Diagnostics.Stopwatch();
            string log=Path.Combine(Path.GetDirectoryName(report)!,"stages.txt");
            fixtureTrace=stage=>
            {
                if (stage=="begin") { ordinal++; watch.Restart(); network.Begin(ordinal); }
                Volatile.Write(ref lastStage, stage);
                File.AppendAllText(log,$"CLIENT request={ordinal} stage={stage} ms={watch.ElapsedMilliseconds}\n");
            };
        }
        int collections=GC.CollectionCount(2);
        var transcript=new System.Text.StringBuilder();
        int committed=0;
        int retainedTurns=large ? 3 : ContextTurns;
        void Prepare(int index)
        {
            if (pending.Count!=0) throw new IOException("Unexpected previous image");
            using var image=new SKBitmap(large ? 1024 : 320, large ? 1024 : 180,SKColorType.Bgra8888,SKAlphaType.Opaque);
            var pixels=image.GetPixelSpan();
            new Random(index).NextBytes(pixels);
            for (int i=3;i<pixels.Length;i+=4) pixels[i]=255;
            image.SetPixel(0,0,new SKColor((byte)index,(byte)(7+cycle),(byte)(131+index/256)));
            if (!Attach(image)) throw new IOException("Attachment rejected");
            var item=pending.Single();
            tiles.Add(new WeakReference(item.Data.Tiles.Single()));
            previews.Add(new WeakReference(item.Preview));
            Draft.Text=$"图片{index}";
        }

        async Task WaitForPartial(Task request)
        {
            for (int i=0;i<300;i++)
            {
                if (request.IsCompleted) { await request; throw new IOException("Early completion"); }
                if (Transcript.Text?.Contains("正在测试")==true) return;
                await Task.Delay(25);
            }
            throw new IOException("Missing streamed image reply");
        }

        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        var dispatch=new List<double>();
        for (int i=1;i<=turns;i++)
        {
            if (i!=20) Prepare(i);
            if (i==17)
            {
                var interrupted=SubmitAsync();
                await WaitForPartial(interrupted);
                if (network!=null && !natural)
                {
                    // Diagnostic control only. The 300-turn test must use natural GC.
                    long waiting=GC.GetTotalMemory(true);
                    File.AppendAllText(report,$"WAITING turn=17 heap={waiting} rss={Environment.WorkingSet}\n");
                }
                Prepare(18);
                QueueDraft(null,new RoutedEventArgs());
                Prepare(19);
                QueueDraft(null,new RoutedEventArgs());
                Prepare(20);
                await SubmitAsync();
                await interrupted.WaitAsync(TimeSpan.FromSeconds(8));
                if (queue.Count!=3 || queue.Peek().Text!="图片17" || !Skip.IsVisible ||
                    !Status.Text!.Contains("暂停") || Transcript.Text!.Contains("正在测试"))
                    throw new IOException("Cancelled image queue lost its head");
                await SubmitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                if (Draft.Text!="图片20" || pending.Count!=1 || Attachments.Children.Count!=1)
                    throw new IOException("Independent image draft lost");
                i=19;
            }
            else
            {
                var before=elapsed.Elapsed;
                var sending=SubmitAsync();
                dispatch.Add((elapsed.Elapsed-before).TotalMilliseconds);
                if (stall && i==30)
                {
                    await WaitForPartial(sending);
                    await sending.WaitAsync(TimeSpan.FromSeconds(100));
                    if ((elapsed.Elapsed-before).TotalSeconds<89 || running!=null || queue.Count!=0 ||
                        Draft.Text!="图片30" || pending.Count!=1 || Attachments.Children.Count!=1 ||
                        !Status.Text!.Contains("超时") || !Equals(Send.Content,"重试") ||
                        string.Concat(pages)!=transcript.ToString())
                        throw new IOException("Deadline did not restore the original draft and transcript");
                    File.AppendAllText(report,"PASS deadline restored image draft and rolled back partial reply\n");
                    await SubmitAsync().WaitAsync(TimeSpan.FromSeconds(12));
                }
                else
                {
                    try { await sending.WaitAsync(TimeSpan.FromSeconds(12)); }
                    catch (TimeoutException)
                    {
                        if (!observe)
                        {
                            fixtureTrace?.Invoke("watchdog");
                            throw;
                        }
                        // Keep observing the same task under the app's 90-second deadline.
                        // Do not send another copy or mistake a watchdog timeout for a disconnect.
                        network!.Snapshot(report, Volatile.Read(ref lastStage));
                        await sending.WaitAsync(TimeSpan.FromSeconds(85));
                    }
                }
            }
            if (queue.Count!=0 || history.Count!=Math.Min(i,retainedTurns) || !pages[^1].EndsWith($"reply{i}\n\n"))
                throw new IOException($"Invalid conversation state after {i}");
            while (committed<i)
            {
                committed++;
                transcript.Append($"我  ·  1 张图\n图片{committed}\n\n回答\nreply{committed}\n\n");
            }
            if (i%12==0)
            {
                await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
                if (string.Concat(pages)!=transcript.ToString()) throw new IOException($"Transcript changed at {i}");
                var heap=GC.GetTotalMemory(!natural);
                int live=tiles.Count(w=>w.IsAlive);
                var times=dispatch.Order().ToArray();
                var median=(times[(times.Length-1)/2]+times[times.Length/2])/2;
                File.AppendAllText(report,$"IMAGE turn={i} ms={elapsed.ElapsedMilliseconds} gen2={GC.CollectionCount(2)-collections} limit={GC.GetGCMemoryInfo().TotalAvailableMemoryBytes} heap={heap} rss={Environment.WorkingSet} live_tiles={live} previews={previews.Count(w=>w.IsAlive)} submit_median_ms={median:F2} submit_max_ms={times[^1]:F2}\n");
                if (!natural && live!=retainedTurns) throw new IOException($"Unexpected live image count {live}");
                dispatch.Clear();
            }
        }

        if (turns>=144)
        {
            int old=tiles.Count-48;
            if (GC.CollectionCount(2)==collections || tiles.Take(old).Any(w=>w.IsAlive) ||
                previews.Take(old).Any(w=>w.IsAlive)) throw new IOException("Old attachments survived or no full collection");
        }
        Prepare(turns+1);
        var active=SubmitAsync();
        await WaitForPartial(active);
        Prepare(turns+2);
        QueueDraft(null,new RoutedEventArgs());
        Prepare(turns+3);
        Close();
        await active.WaitAsync(TimeSpan.FromSeconds(8));
        if (!closed || running!=null || queue.Count!=0 || pending.Count!=0 || Attachments.Children.Count!=0 ||
            history.Count!=0 || connection!=null)
            throw new IOException("Window kept image state after close");
    }
}

public partial class SaveWindow
{
    private async Task CheckWindowCycles(ushort port,int count,string report)
    {
        var original=source;
        var windows=new List<WeakReference>();
        var tiles=new List<WeakReference>();
        var previews=new List<WeakReference>();
        var start=GC.CollectionCount(2);
        var allocated=GC.GetTotalAllocatedBytes();
        void Sample(string stage)
        {
            var info=GC.GetGCMemoryInfo();
            var large=info.GenerationInfo[3];
            File.AppendAllText(report,$"{stage} allocated={GC.GetTotalAllocatedBytes()-allocated} gen2={GC.CollectionCount(2)-start} "+
                $"heap={GC.GetTotalMemory(false)} rss={Environment.WorkingSet} windows={windows.Count(w=>w.IsAlive)} "+
                $"tiles={tiles.Count(w=>w.IsAlive)} previews={previews.Count(w=>w.IsAlive)} gc_index={info.Index} "+
                $"committed={info.TotalCommittedBytes} fragmented={info.FragmentedBytes} "+
                $"loh={large.SizeAfterBytes} loh_free={large.FragmentationAfterBytes}\n");
        }
        Sample("START");
        for (int cycle=1;cycle<=count;cycle++)
        {
            AskImage(null,new RoutedEventArgs());
            var window=questions ?? throw new IOException("Missing question window");
            windows.Add(new WeakReference(window));
            await Task.Delay(200);
            await window.ExerciseImageQueue(port,tiles,previews,report,cycle);
            if (questions!=null || source!=original || tiles.Count!=(QuestionWindow.FixtureTurns+3)*cycle)
                throw new IOException("Editor did not recover between cycles");
            await Task.Delay(200);
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            Sample($"CYCLE {cycle}");
        }
        // Allow the most recent two windows to survive until a later collection.
        int older=count-2;
        if (GC.CollectionCount(2)==start || windows.Take(older).Any(w=>w.IsAlive) ||
            tiles.Take(older*(QuestionWindow.FixtureTurns+3)).Any(w=>w.IsAlive) || previews.Take(older*(QuestionWindow.FixtureTurns+3)).Any(w=>w.IsAlive))
            throw new IOException("Older sessions still reachable or no full GC observed");

        if (Environment.GetEnvironmentVariable("FLYPIN_TEST_IDLE")!="1") return;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        foreach (int second in new[] {1,10,30})
        {
            await Task.Delay(Math.Max(0,second*1000-(int)clock.ElapsedMilliseconds));
            Sample($"IDLE {clock.ElapsedMilliseconds}");
        }
        // Diagnostic control only, after the last natural sample.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode=System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2,GCCollectionMode.Forced,blocking:true,compacting:true);
        await Task.Delay(1000);
        Sample("COMPACT");
        if (tiles.Any(w=>w.IsAlive) || previews.Any(w=>w.IsAlive) || windows.Any(w=>w.IsAlive))
            throw new IOException("Closed session still reachable after idle control");
    }

    internal async Task VerifyImageQueue(string output)
    {
        if (!ushort.TryParse(Environment.GetEnvironmentVariable("FLYPIN_TEST_QUEUE_PORT"),out var port) || port==0)
            throw new IOException("Missing loopback fixture");
        if (int.TryParse(Environment.GetEnvironmentVariable("FLYPIN_TEST_CYCLES"),out int cycles) && cycles>0)
        {
            if (cycles is < 3 or > 100) throw new IOException("Expected 3-100 window cycles");
            await CheckWindowCycles(port,cycles,Path.Combine(output,"turns.txt"));
            return;
        }
        var original=source;
        var tiles=new List<WeakReference>();
        var previews=new List<WeakReference>();
        AskImage(null,new RoutedEventArgs());
        var window=questions ?? throw new IOException("No image question window");
        await Task.Delay(200);
        await window.ExerciseImageQueue(port,tiles,previews,Path.Combine(output,"turns.txt"));
        if (questions!=null || source!=original || tiles.Count!=QuestionWindow.FixtureTurns+3)
            throw new IOException("Editor did not recover after close");
        // Keep the closed window reachable. Its image data must still be releasable.
        for (int attempt=0;attempt<6;attempt++)
        {
            await Task.Delay(150);
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (!tiles.Any(w=>w.IsAlive) && !previews.Any(w=>w.IsAlive)) break;
        }
        GC.KeepAlive(window);
        var retained=tiles.Count(w=>w.IsAlive);
        var thumbnails=previews.Count(w=>w.IsAlive);
        string result=$"CLOSED heap={GC.GetTotalMemory(false)} rss={Environment.WorkingSet} live_tiles={retained} previews={thumbnails}";

        File.WriteAllText(Path.Combine(output,"release.txt"),result);
        if (retained!=0 || thumbnails!=0) throw new IOException("Image references retained after close");
        AskImage(null,new RoutedEventArgs());
        if (questions==null || questions==window) throw new IOException("Could not open new conversation");
        questions.Close();
    }
}
