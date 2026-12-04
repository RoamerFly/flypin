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
    public string ColorText;
    public byte[] TextUtf8;
    public int SelectedFile;
    public Mark[] Marks;
    public bool MarksHidden;
    [XmlIgnore]
    public byte[] Photo;
}

internal partial class Workbench
{
    readonly List<PinRecord> closedPins = new List<PinRecord>();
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
            bytes += closedPins[i].Photo.Length;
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
            return;
        }
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var records = new List<PinRecord>();
            using (var file = File.Create(temp)) using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                Action<PinRecord> write = record =>
                {
                    using (var s = zip.CreateEntry(records.Count + ".png", CompressionLevel.NoCompression).Open())
                        s.Write(record.Photo, 0, record.Photo.Length);
                    records.Add(record);
                };
                foreach (var pin in pins)
                    if (!pin.IsLive)
                    {
                        var r = RecordPin(pin);
                        write(r);
                        r.Photo = null;
                    }
                foreach (var record in closedPins)
                    write(record);
                using (var s = zip.CreateEntry("pins.xml").Open()) new XmlSerializer(typeof(List<PinRecord>))
                    .Serialize(s, records);
            }
            if (File.Exists(path))
                File.Replace(temp, path, null);
            else
                File.Move(temp, path);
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
                    (List<PinRecord>)new XmlSerializer(typeof(List<PinRecord>)).Deserialize(s);
                for (int i = 0; i < records.Count; i++)
                {
                    var record = records[i];
                    using (var s = zip.GetEntry(i + ".png").Open()) using (var buffer = new MemoryStream())
                    {
                        s.CopyTo(buffer);
                        record.Photo = buffer.ToArray();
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
        Shown += (s, e) =>
        {
            try
            {
                LoadPins();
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
