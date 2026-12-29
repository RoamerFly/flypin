#if CLASSIC_NATIVE
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.VisualTree;
using FlyPin.Core;
using SkiaSharp;
using static FlyPin.Desktop.ClassicDesktopCheck;
using static FlyPin.Desktop.TextFixtures;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    internal bool PendingPinDecision => askingClose || confirmingDiscard;
    internal string? StoredCardText => original;
    internal bool RotatedCard => original!=null && adjusted!=null && effects.Rotation==1;
    internal bool LegacyGroup => automatic && GroupHidden && !IsVisible && Groups.SequenceEqual(["旧稿"]) &&
        marks is [{ Tool: PinTool.Box }] && !inkHidden;
    internal bool LegacyFrame => automatic && IsVisible && animation!=null && paused && frame==1;

    internal async Task CheckLayoutCheckpoint()
    {
        const string label="连续调整中的贴图";
        customTitle=label;
        // Keep resetting the 350 ms idle timer. Only the periodic session
        // checkpoint should publish this layout before the writer is killed.
        var elapsed=Stopwatch.StartNew();
        while (elapsed.Elapsed<TimeSpan.FromSeconds(5))
        {
            ScheduleSave();
            await Task.Delay(85);
            if (debounce.IsEnabled) continue;
            var layout=JsonSerializer.Deserialize<Layout>(File.ReadAllBytes(FileName(".json")));
            if (layout?.Title==label && layout.PausedFrame==1) return;
        }
        throw new TimeoutException("No 3 s pin checkpoint during continuous layout changes");
    }
}

public partial class SaveWindow
{
    internal async Task CheckPinSessionRoute(IClassicDesktopStyleApplicationLifetime app)
    {
        if (Portable.Data!=Path.Combine(Path.GetFullPath(Root),"env","data") || canReactivate || tray!=null ||
            pins.Count!=0 || Directory.EnumerateFileSystemEntries(Portable.Data).Any())
            throw new IOException("Requires fresh isolated pin profile");
        var initial=Portable.Data;
        string[] all=["close","discard","text","count","bytes","global","legacy"];
        var request=Environment.GetEnvironmentVariable("FLYPIN_PIN_SESSION_ROUTE");
        if (request=="legacy-writer")
        {
            await WriteLegacySession();
            throw new TimeoutException("Legacy writer was never stopped");
        }
        var selected=request?.Split(',') ?? all;
        if (selected.Except(all).Any() || selected.Distinct().Count()!=selected.Length)
            throw new ArgumentException("Unknown or repeated session route");
        foreach (string id in selected)
        {
            var path=Directory.CreateDirectory(Path.Combine(Root,"route-"+id)).FullName;
            try
            {
                if (id=="legacy") await RelocateLegacySession(path);
                Portable.Data=Directory.CreateDirectory(Path.Combine(path,"env","data")).FullName;
                var editor=new SaveWindow();
                try
                {
                    // The pressure test exercises the real queue in memory,
                    // without writing hundreds of MB of identical fixtures.
                    if (id!="bytes") editor.EnablePinSession();
                    switch (id)
                    {
                        case "close": editor.CheckCloseOrder(); break;
                        case "discard": await editor.CheckDiscardRoute(app,path); break;
                        case "text": editor.CheckClosedText(); break;
                        case "count": editor.CheckClosedCount(); break;
                        case "bytes": editor.CheckClosedBytes(); break;
                        case "global": editor.CheckSessionPolicy(); break;
                        case "legacy": editor.CheckLegacyRestart(); break;
                    }
                }
                finally { editor.EndRoute(); }
            }
            finally { Portable.Data=initial; }
        }
    }

    private void EndRoute()
    {
        foreach (var pin in pins.ToArray()) pin.ExitSession(false);
        Close();
    }

    private PinWindow SessionCard(string text)
    {
        var pin=new PinWindow(text,Report);
        AddPin(pin);
        return pin;
    }

    private void ReopenByKey()
    {
        PauseFullscreen.IsChecked=false;
        var key=new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Key=Key.D3, KeyModifiers=KeyModifiers.Control };
        if (!TryLocalShortcut(key)) throw new IOException("Ctrl+3 missing");
    }

    private void CheckCloseOrder()
    {
        var first=SessionCard("先关闭");
        var last=SessionCard("后关闭");
        first.TransformPress(Key.Escape);
        last.TransformPress(Key.Escape);
        Check(!AskOnClose && pins.Count==0 && closedPins.Select(x=>x.Text).SequenceEqual(["先关闭","后关闭"]),
            "F04-35 Esc closes immediately by default");
        ReopenByKey();
        Check(pins.Single().StoredCardText=="后关闭" && closedPins.Single().Text=="先关闭",
            "F04-35 Ctrl+3 restores newest first");
        ReopenByKey();
        Check(pins.Last().StoredCardText=="先关闭" && closedPins.Count==0 && ClosedPinStore.Load(Portable.Data).Count==0,
            "F04-35 Ctrl+3 consumes remaining record exactly once");
    }

    private async Task CheckDiscardRoute(IClassicDesktopStyleApplicationLifetime app,string path)
    {
        using var raw=new SKBitmap(112,78,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.Teal);
        var source=Path.Combine(path,"来源.png");
        var original=EditorInkRenderer.Png(raw);
        File.WriteAllBytes(source,original);
        await LegacyReview.Archive(Portable.Data,raw,null,CancellationToken.None);
        var history=Directory.GetFiles(Path.Combine(Portable.Data,"history"),"*.flypin").Single();
        var archived=File.ReadAllBytes(history);
        SessionCard("先前的队列").TransformPress(Key.Escape);
        var pin=new PinWindow(PinWindow.ReadSnapshot(source),Report);
        AddPin(pin);
        foreach (string decision in new[]{"取消","销毁"})
        {
            pin.TransformPress(Key.Escape,KeyModifiers.Shift);
            Button? Action() => app.Windows.SingleOrDefault(w=>w.Owner==pin && w.IsVisible && w.Title=="销毁贴图")
                ?.GetVisualDescendants().OfType<Button>().SingleOrDefault(b=>b.Content as string==decision);
            await UntilText(()=>Action()!=null,"Shift+Esc "+decision);
            Press(Action()!);
            await UntilText(()=>!pin.PendingPinDecision,"discard continuation");
            Check(decision=="取消" ? pins.Contains(pin) && pin.IsVisible && pin.HasStoredCopy : !pins.Contains(pin),
                "F04-35 Shift+Esc "+decision);
        }
        Check(File.ReadAllBytes(source).SequenceEqual(original) && File.ReadAllBytes(history).SequenceEqual(archived) &&
            closedPins.Single().Text=="先前的队列" && ClosedPinStore.Load(Portable.Data).Single().Text=="先前的队列" &&
            !Directory.EnumerateFiles(Path.Combine(Portable.Data,"auto-pins")).Any(),
            "F04-35 destruction keeps the source, editable history and earlier queue intact");
    }

    private void CheckClosedText()
    {
        foreach (string label in new[]{"这是会旋转的文字卡","#4688ED"})
        {
            var pin=SessionCard(label);
            pin.TransformPress(Key.D1);
            var size=pin.SnapshotSize;
            pin.TransformPress(Key.Escape);
            Check(!pins.Contains(pin) && ClosedPinStore.Load(Portable.Data).Single() is { Pixels:null } saved &&
                saved.Text==label,"F04-35 single source for rotated "+label);
            ReopenByKey();
            var reopened=pins.Single();
            Check(reopened.StoredCardText==label && reopened.RotatedCard && reopened.SnapshotSize==size,
                "F04-35 rotated card remains editable "+label);
            reopened.ExitSession(false);
        }
    }

    private void CheckClosedCount()
    {
        for (int n=1;n<=21;n++) SessionCard("贴图"+n);
        CloseAllPins();
        string[] expected=Enumerable.Range(2,20).Select(n=>"贴图"+n).ToArray();
        Check(pins.Count==0 && closedPins.Select(c=>c.Text).SequenceEqual(expected) &&
            ClosedPinStore.Load(Portable.Data).Select(c=>c.Text).SequenceEqual(expected),
            "F04-36 closing 21 pins retains numbers 2..21");
        ReopenByKey();
        Check(pins.Single().StoredCardText=="贴图21" && closedPins[0].Text=="贴图2",
            "F04-36 newest of twenty remains usable");
    }

    // Use valid encoded PNGs with private ancillary chunks. This exercises
    // byte limits and actual image decoding without a huge pixel allocation.
    private static byte[] SessionPng(byte[] png,int length)
    {
        var output=new byte[length];
        int index=png.Length-12;
        png.AsSpan(0,index).CopyTo(output);
        const int block=1<<20;
        int remaining=length-png.Length;
        bool repeat=false;
        while (remaining>0)
        {
            int size=Math.Min(block,remaining);
            var chunk=output.AsSpan(index,size);
            if (repeat && size==block) output.AsSpan(index-block,block).CopyTo(chunk);
            else
            {
                BinaryPrimitives.WriteInt32BigEndian(chunk,size-12);
                "prVp"u8.CopyTo(chunk[4..]);
                uint crc=uint.MaxValue;
                foreach (byte b in chunk[4..^4])
                {
                    crc^=b;
                    for (int i=0;i<8;i++) crc=(crc&1)!=0 ? (crc>>1)^0xedb88320u : crc>>1;
                }
                BinaryPrimitives.WriteUInt32BigEndian(chunk[^4..],~crc);
                repeat=true;
            }
            remaining-=size;
            index+=size;
        }
        png.AsSpan(^12).CopyTo(output.AsSpan(index));
        return output;
    }

    private void CheckClosedBytes()
    {
        using var raw=new SKBitmap(96,54,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.CornflowerBlue);
        var pin=new PinWindow(CopyPreview(raw),Report);
        AddPin(pin);
        var small=pin.CloseRecord()!;
        pin.ExitSession(false);
        var half=small with { Pixels=SessionPng(small.Pixels!,32<<20) };
        var second=half with { };
        RememberClosedRecords([(half,false),(second,false)]);
        Check(closedPins.Count==2 && ReferenceEquals(closedPins[0],half),
            "F04-36 exactly 64 MiB is accepted independently of layout/checksum bytes");
        RememberClosedRecords([(small,false)]);
        Check(closedPins.Count==2 && ReferenceEquals(closedPins[0],second) && ReferenceEquals(closedPins[1],small),
            "F04-36 cumulative overflow evicts only the oldest bitmap");
        var newest=small with { Pixels=SessionPng(small.Pixels!,65<<20) };
        RememberClosedRecords([(newest,false)]);
        Check(ReferenceEquals(closedPins.Single(),newest) && Message.Text?.Contains("超过最近关闭")!=true,
            "F04-36 one 65 MiB bitmap survives without a rejection notice");
        ReopenByKey();
        using var decoded=SKBitmap.Decode(pins.Single().Png(source:true));
        Check(decoded.Width==96 && decoded.Height==54 && decoded.GetPixel(22,37)==SKColors.CornflowerBlue &&
            closedPins.Count==0,"F04-36 newest over-budget PNG decodes after Ctrl+3");
    }

    private void CheckSessionPolicy()
    {
        var kept=SessionCard("单独保留");
        kept.TogglePersistence();
        SessionCard("仅本次").MakeTemporary();
        SessionCard("自动恢复");
        SessionCard("最近关闭").TransformPress(Key.Escape);
        var off=new PinSessionSettings(false,false);
        off.Store(Portable.Data);
        ApplyPinSessionSettings(off);
        foreach (var pin in pins.ToArray()) pin.ExitSession();
        var restart=new SaveWindow();
        try
        {
            restart.EnablePinSession();
            Check(!restart.pinSession.RestoreSession && restart.pins.Single().StoredCardText=="单独保留" &&
                restart.closedPins.Count==0,"F04-38 disabled recovery reopens only explicitly retained pins");
        }
        finally { restart.EndRoute(); }
    }

    private static void WriteSessionFixture(string archive)
    {
        using var zip=new ZipArchive(File.Create(archive),ZipArchiveMode.Create);
        void Put(string name,byte[] bytes)
        {
            using var target=zip.CreateEntry(name).Open();
            target.Write(bytes);
        }
        using var raw=new SKBitmap(160,100,SKColorType.Bgra8888,SKAlphaType.Premul);
        raw.Erase(SKColors.Navy);
        using var frame=new SKBitmap(2,1,SKColorType.Bgra8888,SKAlphaType.Premul);
        frame.Erase(SKColors.Red);
        Put("0.png",EditorInkRenderer.Png(raw));
        Put("1.png",EditorInkRenderer.Png(frame));
        Put("1.gif",Convert.FromHexString("47494638396102000100800000FF000000FF00"+
            "21F904000A0000002C0000000002000100000202040A00"+
            "21F904000A0000002C00000000020001000002024C0A003B"));
        Put("2.png",EditorInkRenderer.Png(raw));
        var box=new PinMark(PinTool.Box,0xff00aa00,3,[new(16,16),new(48,57)]);
        var document=new XElement("ArrayOfPinRecord",
            new XElement("PinRecord",new XElement("Visible",false),new XElement("Groups",new XElement("string","旧稿")),
                new XElement("Marks",LegacyReview.WriteMark(box))),
            new XElement("PinRecord",new XElement("Visible",true),new XElement("AnimationPaused",true),
                new XElement("AnimationFrame",1)),
            new XElement("PinRecord",new XElement("Closed",true),new XElement("Rotation",1),
                new XElement("TextUtf8",Convert.ToBase64String(Encoding.UTF8.GetBytes("旧版关闭队列")))));
        using var xml=zip.CreateEntry("pins.xml").Open();
        document.Save(xml);
    }

    private async Task WriteLegacySession()
    {
        string source=Directory.CreateDirectory(Path.Combine(Root,"来源","env","data")).FullName;
        string archive=Path.Combine(source,"pins.flypins");
        WriteSessionFixture(archive);
        string digest=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)));
        var disabled=Directory.CreateDirectory(Path.Combine(Root,"disabled","env","data")).FullName;
        new PinSessionSettings(false,false).Store(disabled);
        using (var skip=new ProfileTransfer(disabled).Begin())
        {
            await StageProfile(skip,source,disabled,false,false,true,CancellationToken.None);
            Check(skip.Count==0,"F04-38 disabled legacy import skips open and closed session pins");
        }
        var transfer=new ProfileTransfer(Portable.Data);
        using (var draft=transfer.Begin())
        {
            await StageProfile(draft,source,Portable.Data,false,false,true,CancellationToken.None);
            draft.Queue();
        }
        transfer.Activate();
        EnablePinSession();
        Check(pinSession.RestoreSession && pins.Count==2 && pins.Any(p=>p.LegacyGroup) &&
            pins.Any(p=>p.LegacyFrame) && closedPins.Single().Text=="旧版关闭队列",
            "F04-37 default recovery imports the legacy group, ink, GIF and recent queue");
        await pins.Single(p=>p.LegacyFrame).CheckLayoutCheckpoint();
        Check(true,"F04-37 continuous adjustments reached the periodic layout checkpoint");
        string marker=Path.Combine(Root,"ready.tmp");
        File.WriteAllText(marker,digest);
        File.Move(marker,Path.Combine(Root,"ready.txt"));
        // The parent terminates only this child. No graceful ExitSession,
        // application shutdown or final layout flush can supply the proof.
        await Task.Delay(TimeSpan.FromSeconds(10));
    }

    private static async Task RelocateLegacySession(string destination)
    {
        var entry=Assembly.GetEntryAssembly()!;
        if (entry.EntryPoint?.DeclaringType!=typeof(ClassicDesktopCheck))
            throw new IOException("Not the isolated test assembly");
        var start=new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute=false, CreateNoWindow=true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(entry.Location);
        string child=Path.Combine(Root,"legacy-writer");
        string ready=Path.Combine(child,"ready.txt");
        start.ArgumentList.Add(child);
        start.Environment["FLYPIN_CHECK_INCREMENT"]="pin-session-route";
        start.Environment["FLYPIN_PIN_SESSION_ROUTE"]="legacy-writer";
        using var writer=Process.Start(start) ?? throw new IOException("Cannot start the session writer");
        try
        {
            var elapsed=Stopwatch.StartNew();
            while (!File.Exists(ready) && !writer.HasExited && elapsed.Elapsed<TimeSpan.FromSeconds(10))
                await Task.Delay(45);
            if (!File.Exists(ready) || writer.HasExited)
            {
                string detail=Path.Combine(child,"error.txt");
                throw new IOException(File.Exists(detail)?File.ReadAllText(detail):"Session writer did not reach checkpoint");
            }
        }
        finally
        {
            if (!writer.HasExited)
            {
                writer.Kill();
                await writer.WaitForExitAsync();
            }
        }
        Check(writer.Id!=Environment.ProcessId && writer.ExitCode!=0 &&
            File.ReadAllLines(Path.Combine(child,"checks.txt")).Length==3,
            "F04-37 stopped an independent writer after its 3 s checkpoint without normal shutdown");
        Directory.Move(Path.Combine(child,"env"),Path.Combine(destination,"env"));
    }

    private void CheckLegacyRestart()
    {
        Check(pins.Count==2 && pins.Any(p=>p.LegacyGroup) &&
            pins.Any(p=>p.LegacyFrame && p.DisplayTitle=="连续调整中的贴图") && closedPins.Single().Text=="旧版关闭队列",
            "F04-37 relocated session preserves hidden grouped annotations, paused frame, title and queue");
        ReopenByKey();
        var card=pins.Single(p=>p.StoredCardText=="旧版关闭队列");
        Check(card.RotatedCard && closedPins.Count==0,"F04-37 imported rotated card reopens via Ctrl+3");
        card.MakeTemporary();
        foreach (var pin in pins.ToArray()) pin.ExitSession(false);
        new ProfileTransfer(Portable.Data).UndoOnRestart();
        new ProfileTransfer(Portable.Data).Activate();
        var after=new SaveWindow();
        try
        {
            after.EnablePinSession();
            Check(after.pins.Single() is { LegacyFrame:true, DisplayTitle:"连续调整中的贴图" } && after.closedPins.Count==0,
                "F04-37 undo preserves the edited GIF, removes unchanged group and keeps consumed queue empty");
        }
        finally { after.EndRoute(); }
        var child=Path.Combine(Root,"legacy-writer");
        var archive=Path.Combine(child,"来源","env","data","pins.flypins");
        using var zip=ZipFile.OpenRead(archive);
        using var xml=zip.GetEntry("pins.xml")!.Open();
        Check(XElement.Load(xml).Elements("PinRecord").Count()==3 &&
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive)))==File.ReadAllText(Path.Combine(child,"ready.txt")),
            "F04-37 original 1.0.1-format archive still readable and byte-identical");
    }
}
#endif
