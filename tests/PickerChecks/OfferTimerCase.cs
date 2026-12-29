#if CLASSIC_NATIVE
using System.Diagnostics;
using Avalonia.Controls.ApplicationLifetimes;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task CheckOfferTimer(IClassicDesktopStyleApplicationLifetime app)
    {
        if (app.MainWindow!=this || !workbench || IsVisible || canReactivate || tray!=null || registered.Count!=0 ||
            PortableLaunch.Managed || Portable.Data!=Path.Combine(Root,"env","data") ||
            Directory.EnumerateFileSystemEntries(Portable.Data).Any() ||
            Environment.GetEnvironmentVariable("FLYPIN_OFFER_TIMER")!="idle")
            throw new IOException("Requires detached, synthetic update inbox");
        var clock=Stopwatch.StartNew();
        int calls=0,shown=0;
        string version="93.20.1";
        Task<string> Read(string _) { calls++; return Task.FromResult(version); }
        void ShowOffer() { shown++; }
        var durations=new List<double>();
        Task Tick(TimeSpan t) { durations.Add(t.TotalSeconds); return Task.CompletedTask; }
        PortableLaunch.SaveStartupCheck(Portable.Data,false);
        await ScheduleLocalOffer(Tick,Read,ShowOffer);
        Check(durations.Count==0 && calls==0 && shown==0,"F12-08 opt-out avoids both timer and inbox");
        PortableLaunch.SaveStartupCheck(Portable.Data,true);
        clock.Restart();
        await ScheduleLocalOffer(Task.Delay,Read,ShowOffer);
        Check(calls==1 && shown==1 && UpdateNotice.IsVisible && offeredVersion==version &&
            UpdateLabel.Text=="发现本地更新 "+version && clock.ElapsedMilliseconds>=4950,
            "F12-08 idle timer shows a single isolated local offer after "+clock.ElapsedMilliseconds+" ms");
        SaveSkip(version);
        await ScheduleLocalOffer(Tick,Read,ShowOffer);
        Check(durations.SequenceEqual([5d]) && shown==1 && !UpdateNotice.IsVisible &&
            PortableLaunch.ReadSkipped(Portable.Data,"")==version, "F12-08 reread persisted skip before presentation");
        durations.Clear();
        calls=shown=0;
        capturing=true;
        try
        {
            await ScheduleLocalOffer(t=>{
                if (durations.Count>=3) throw new IOException("Unexpected timer tick");
                capturing=durations.Count==0;
                return Tick(t);
            },_=>{
                if (++calls==1) capturing=true;
                return Task.FromResult(calls==1 ? "93.20.2":"93.20.3");
            },ShowOffer);
            Check(durations.SequenceEqual([5d,5d,15d]) && calls==2 && shown==1 && offeredVersion=="93.20.3",
                "F12-08 simulated ticks defer while capturing, recheck after 15s when busy during request, only latest offer shown");
        }
        finally { capturing=false; }
        var suspended=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending=ScheduleLocalOffer(Tick,_=>suspended.Task,ShowOffer);
        ++offerGeneration;
        reviewedUpdate=true;
        suspended.SetResult("93.20.4");
        await pending;
        Check(shown==1 && offeredVersion=="93.20.3" && !IsVisible && !updateCheck,
            "F12-08 manual review supersedes outstanding startup request, no host or network access");
    }
}
#endif
