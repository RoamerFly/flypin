namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    internal void PrepareExchange()
    {
        static PinMark Label(PinTool tool,int x,string text,int style = 0) =>
            new(tool,0xff003366,3,[new(x,72),new(x,72)]) {
                Label = new(text,28,0,style,1,tool == PinTool.Watermark ? 45 : 100) };
        CommitInk([
            Label(PinTool.Text,65,"飞针校对"),
            Label(PinTool.Number,260,"1",1),
            Label(PinTool.Number,340,"2",1),
            Label(PinTool.Watermark,460,"内部预览"),
            new(PinTool.Mosaic,0xff224488,14,[new(50,190),new(190,330)]),
            new(PinTool.Magnify,0xff224488,3,[new(265,190),new(390,330)]) { Factor=3 },
            new(PinTool.Cover,0xff003366,4,[new(460,205),new(610,260)]),
            new(PinTool.Polyline,0xff117755,5,[new(445.5f,400),new(540,365.25f),new(630,400)]),
            new(PinTool.Arrow,0xffc13f24,5,[new(470,315),new(590,295)]) { ArrowStyle=2 }
        ]);
        SetEffects(new PinTransform(0,false,false,false,0,new(20,10,760,450)));
        ResizeTo(.5);
    }

    internal void ToggleExchange() => HideInk();

    internal void EditExchange()
    {
        if (inkHidden) HideInk();
        for (int i=0;i<marks.Length;i++)
        {
            var before = Png();
            var next = marks.ToArray();
            var mark = next[i].Move(4,3,bitmap!.PixelSize);
            if (mark.Tool == PinTool.Text && mark.Label is { } label)
                mark = mark with { Label = label with { Text = label.Text == "飞针校对" ? "批注已改" : "飞针校对" } };
            next[i] = mark;
            CommitInk(next);
            var after = Png();
            if (before.SequenceEqual(after)) throw new IOException($"No pixel change for {i} {mark.Tool}");
            History(false);
            if (!before.SequenceEqual(Png())) throw new IOException($"Undo failed for {i} {mark.Tool}");
            History(true);
            if (!after.SequenceEqual(Png())) throw new IOException($"Redo failed for {i} {mark.Tool}");
        }
    }
}

public partial class SaveWindow
{
    internal async Task VerifyExchange(string output)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        if (source != null)
        {
            var seed = new PinWindow(CopyPreview(source),Report);
            AddPin(seed);
            seed.PrepareExchange();
        }
        var pin = pins.Single();
        Task Save(string name) => CheckExport(pin,output,"保存可编辑副本…",name+".flypin",timeout.Token);
        await Save("received");
        pin.EditExchange();
        await Save("edited");
        pin.ToggleExchange();
        await Save("hidden");
        pin.Close();
    }
}
