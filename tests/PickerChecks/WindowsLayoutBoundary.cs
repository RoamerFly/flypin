using Display = WindowsRecordingLayout.Monitor;

if (args is ["--repair"])
{
    await WindowsLayoutRepair.Run();
    return;
}

// No native display calls, application, media capture or encoder. All
// observations are supplied to the production boundary logic as values.
static void Check(bool passed,string name)
{
    if (!passed) throw new InvalidOperationException(name);
    Console.WriteLine("PASS F09-15 "+name);
}
var area = new Display("ONE",0,0,1024,768,0);
var second = area with { Device="TWO", X=1024 };
var scratch = Directory.CreateTempSubdirectory("FlyPin-layout-boundary-");
string pending = Path.Combine(scratch.FullName,"pending-000000-"+Guid.NewGuid().ToString("N")+".part.mkv");
byte[] marker = [0,11,63,17,255];
File.WriteAllBytes(pending,marker);
try
{
    Display[]? snapshot = null;
    WindowsRecordingLayout Open() => new(()=>snapshot);
    bool Unchanged()=>File.ReadAllBytes(pending).SequenceEqual(marker);
    var absent = Open();
    absent.Progress(2);
    Check(absent.Retained(18)==18 && Unchanged(),"all observations unavailable retains ordinary recording");
    var late = Open();
    snapshot=[area];
    late.Progress(2);
    snapshot=null;
    late.Progress(5);
    snapshot=[area];
    late.Progress(9);
    snapshot=[];
    Check(late.Retained(12)==12 && Unchanged(),"first, transient and final query failures never trim");
    snapshot=[area];
    var early = Open();
    early.Progress(1);
    snapshot=[area with { Width=1920, Height=1080 }];
    Check(early.Retained(3)==0 && Unchanged(),"no confirmed batch refuses unverified frames");
    foreach (var (name,other) in new (string,Display[])[] {
        ("same-size 180 degree rotation",[area with { Orientation=2 }]),
        ("resolution change",[area with { Width=1920, Height=1080 }]),
        ("monitor added",[area,second]) })
    {
        snapshot=[area];
        var take = Open();
        take.Progress(5);
        take.Progress(9);
        snapshot=other;
        take.Progress(11);
        snapshot=[area];
        Check(take.Retained(15)==5,name+" latches last confirmed batch across restoration");
    }
}
finally
{
    File.Delete(pending);
    scratch.Delete();
}
