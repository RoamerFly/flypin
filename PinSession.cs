using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows.Forms;
using System.Xml.Serialization;

public class PinRecord
{
    public Rectangle Bounds, Crop;
    public int Rotation, Brightness;
    public bool Mirror, Gray, Inverse, Locked, Through, TopMost, Visible, Closed;
    public double Opacity;
    public string[] Groups, Files;
    public bool Shadow = true;
    public string Title;
    public string ColorText;
    public byte[] TextUtf8;
    public int SelectedFile;
    public Mark[] Marks;
    public bool MarksHidden;
    public bool AnimationPaused;
    public int AnimationFrame;
    [XmlIgnore] public byte[] Animation;
    [XmlIgnore]
    public byte[] Photo;
}

internal partial class Workbench
{
    readonly List<PinRecord> closedPins = new List<PinRecord>();
    static readonly XmlSerializer pinSerializer = new XmlSerializer(typeof(List<PinRecord>));
    byte[] savedPinMetadata;
    byte[][] savedPinPhotos, savedPinAnimations;
    static string PinSessionPath
    {
        get {
            return Path.Combine(Portable.Data, "pins.flypins");
        }
    }
    PinRecord RecordPin(Pin pin)
    {
        var record = pin.Record();
        if (previouslyVisible != null)
            record.Visible = previouslyVisible.Contains(pin);
        record.Groups = groups.Where(pair => pair.Value.Contains(pin)).Select(pair => pair.Key).ToArray();
        return record;
    }
    void Remember(Pin pin)
    {
        if (pin.IsLive || exit)
            return;
        var record = RecordPin(pin);
        record.Closed = true;
        closedPins.Add(record);
        long bytes = 0;
        for (int i = closedPins.Count - 1; i >= 0; i--)
        {
            bytes += closedPins[i].Photo.LongLength + (closedPins[i].Animation==null ? 0 : closedPins[i].Animation.LongLength);
            if (i < closedPins.Count - 1 && (bytes > 64L * 1024 * 1024 || closedPins.Count - i > 20))
            {
                closedPins.RemoveRange(0, i + 1);
                return;
            }
        }
    }
    void Reopen(PinRecord state, bool show)
    {
        using (var stream = new MemoryStream(state.Photo, false)) using (var decoded = new Bitmap(stream))
        {
            var pin = AddPin(new Bitmap(decoded));
            try
            {
                if (state.Animation!=null)
                {
                    PinAnimation gif=null;
                    try
                    {
                        gif=new PinAnimation(state.Animation);
                        pin.ConfigureAnimation(gif,state.AnimationPaused,state.AnimationFrame);
                        gif=null;
                    }
                    catch (ArgumentException) { }
                    catch (System.Runtime.InteropServices.ExternalException) { }
                    finally { if(gif!=null) gif.Dispose(); }
                }
                pin.Restore(state);
                foreach (string name in state.Groups ?? new string[0])
                {
                    List<Pin> members;
                    if (!groups.TryGetValue(name, out members))
                        groups.Add(name, members = new List<Pin>());
                    members.Add(pin);
                }
                if (show)
                    pin.Show();
            }
            catch
            {
                pins.Remove(pin);
                pin.Dispose();
                throw;
            }
        }
    }
    internal void SavePins()
    {
        string path = PinSessionPath;
        if (!prefs.RestoreSession || (!pins.Exists(p => !p.IsLive) && closedPins.Count == 0))
        {
            if (File.Exists(path))
                File.Delete(path);
            savedPinMetadata = null;
            savedPinPhotos = null;
            savedPinAnimations = null;
            return;
        }
        var records = pins.Where(pin=>!pin.IsLive && !pin.Discard).Select(RecordPin).Concat(closedPins).ToList();
        byte[] metadata;
        using (var xml = new MemoryStream())
        {
            pinSerializer.Serialize(xml,records);
            metadata=xml.ToArray();
        }
        var photos = records.Select(record=>record.Photo).ToArray();
        var animations=records.Select(record=>record.Animation).ToArray();
        if (savedPinMetadata!=null && savedPinMetadata.SequenceEqual(metadata) && savedPinPhotos.SequenceEqual(photos) &&
            savedPinAnimations.SequenceEqual(animations) && File.Exists(path)) return;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temp)) using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                for (int i=0;i<photos.Length;i++)
                {
                    using (var s = zip.CreateEntry(i + ".png", CompressionLevel.NoCompression).Open())
                        s.Write(photos[i],0,photos[i].Length);
                    if (animations[i]!=null)
                        using (var s=zip.CreateEntry(i+".gif",CompressionLevel.NoCompression).Open())
                            s.Write(animations[i],0,animations[i].Length);
                }
                using (var s = zip.CreateEntry("pins.xml").Open()) s.Write(metadata,0,metadata.Length);
            }
            if (File.Exists(path))
                File.Replace(temp, path, null);
            else
                File.Move(temp, path);
            savedPinMetadata=metadata;
            savedPinPhotos=photos;
            savedPinAnimations=animations;
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
    internal void LoadPins()
    {
        if (!prefs.RestoreSession || !File.Exists(PinSessionPath))
            return;
        var previous = pins.ToArray();
        try
        {
            using (var file = File.OpenRead(PinSessionPath)) using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
            {
                List<PinRecord> records;
                using (var s = zip.GetEntry("pins.xml").Open()) records =
                    (List<PinRecord>)pinSerializer.Deserialize(s);
                for (int i = 0; i < records.Count; i++)
                {
                    var record = records[i];
                    using (var s = zip.GetEntry(i + ".png").Open()) using (var buffer = new MemoryStream())
                    {
                        s.CopyTo(buffer);
                        record.Photo = buffer.ToArray();
                    }
                    var animation=zip.GetEntry(i+".gif");
                    if(animation!=null && animation.Length>0 && animation.Length<=PinAnimation.MaximumBytes)
                        using(var s=animation.Open()) using(var buffer=new MemoryStream())
                        {
                            s.CopyTo(buffer);
                            record.Animation=buffer.ToArray();
                        }
                    if (record.Closed)
                        closedPins.Add(record);
                    else
                    {
                        Reopen(record, record.Visible);
                        record.Photo = null;
                    }
                }
            }
        }
        catch
        {
            foreach (var pin in pins.Except(previous).ToArray())
            {
                foreach (var group in groups.Values)
                    group.Remove(pin);
                pins.Remove(pin);
                pin.Dispose();
            }
            foreach (var name in groups.Keys.Where(k => groups[k].Count == 0).ToArray())
                groups.Remove(name);
            closedPins.Clear();
            throw;
        }
    }
    internal void EnablePinSession()
    {
        bool loaded = true;
        var checkpoint = new Timer { Interval=3000 };
        checkpoint.Tick += (s,e) => {
            if (!loaded || busy || exit || pins.Any(pin=>pin.Capture || pin.Controls.Cast<Control>().Any(c=>c.Capture))) return;
            try { SavePins(); }
            catch (Exception error) { status.Text="贴图恢复点保存失败："+error.Message; }
        };
        Disposed += (s,e) => checkpoint.Dispose();
        DesktopStarted += () =>
        {
            try
            {
                LoadPins();
                checkpoint.Start();
            }
            catch (Exception ex)
            {
                loaded = false;
                JadeDialog.Show(this, "无法恢复贴图，此次退出时保留原会话文件。\n" + ex.Message, "恢复贴图");
            }
        };
        FormClosing += (s, e) =>
        {
            if (e.Cancel || !loaded)
                return;
            try
            {
                SavePins();
            }
            catch (Exception ex)
            {
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    exit = false;
                    JadeDialog.Show(this, ex.Message, "贴图会话保存失败");
                }
            }
        };
    }
}
