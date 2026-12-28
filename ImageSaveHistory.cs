using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Serialization;

public partial class ImageSaveHistory
{
    public string LastFolder = "", LastFormat = ".png";
    // Omit this element on untouched 1.0.1 profiles. An explicit empty value
    // clears an older SaveFolder setting without rewriting settings.xml.
    public string DefaultFolder = "";
    [XmlIgnore] public bool DefaultFolderSpecified;
    public List<string> Recent = new List<string>(), Favorites = new List<string>();
    static string FilePath { get { return Path.Combine(Portable.Data,"image-save.xml"); } }
    static readonly XmlSerializer Serializer = new XmlSerializer(typeof(ImageSaveHistory));
    static readonly StringComparer Paths = Path.DirectorySeparatorChar == '\\'
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    string[] loadedFavorites = new string[0];

    static ImageSaveHistory Read(string path)
    {
        var options = new System.Xml.XmlReaderSettings {
            DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536
        };
        using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        using (var reader = System.Xml.XmlReader.Create(file, options))
        {
            var result = Serializer.Deserialize(reader) as ImageSaveHistory;
            if (result == null) throw new InvalidDataException("无法读取保存记录。");
            result.loadedFavorites = result.Favorites.ToArray();
            return result;
        }
    }

    internal static ImageSaveHistory Load()
    {
        var path = FilePath;
        try { return Read(path); }
        catch (IOException)
        {
            // A concurrent replacement can briefly make the destination unavailable.
            // Wait for a writer already using this profile, then reopen the final name.
            if (File.Exists(path + ".lock"))
            {
                try { using (Acquire(path, 20)) return Read(path); }
                catch { }
            }
            return new ImageSaveHistory();
        }
        catch { return new ImageSaveHistory(); }
    }

    static FileStream Acquire(string path, int retries)
    {
        // Keep the lock file in place so all writers lock the same inode across XML replacement.
        for (int attempt = 0; ; attempt++)
        {
            try { return File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException)
            {
                if (attempt >= retries) throw;
                Thread.Sleep(15);
            }
        }
    }

    internal void Update(Action<ImageSaveHistory> change, bool backup = false)
    {
        byte[] before, after;
        Update(change, backup, out before, out after);
    }

    void Adopt(ImageSaveHistory verified)
    {
        DefaultFolder = verified.DefaultFolder;
        DefaultFolderSpecified = verified.DefaultFolderSpecified;
        LastFolder = verified.LastFolder;
        LastFormat = verified.LastFormat;
        Recent = verified.Recent;
        Favorites = verified.Favorites;
        loadedFavorites = verified.loadedFavorites;
    }

    void Update(Action<ImageSaveHistory> change, bool backup, out byte[] before, out byte[] after, bool allowCreate = false)
    {
        var path = FilePath;
        Directory.CreateDirectory(Portable.Data);
        // A burst of editors can queue behind several cold serializer starts.
        using (Acquire(path, 60))
        {
            bool create = false;
            ImageSaveHistory next;
            try { next = Read(path); }
            catch (FileNotFoundException)
            {
                if (backup && !allowCreate) throw;
                create = backup;
                next = new ImageSaveHistory();
            }
            catch (InvalidOperationException error)
            {
                throw new IOException("保存记录损坏，已保留原文件。", error);
            }
            change(next);
            string prefix = path + "." + Guid.NewGuid().ToString("N");
            string temp = prefix + ".tmp";
            try
            {
                using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    Serializer.Serialize(stream, next);
                // Do not replace a readable profile with one exceeding the reader's size limit.
                var verified = Read(temp);
                before = backup && !create ? File.ReadAllBytes(path) : new byte[0];
                after = backup ? File.ReadAllBytes(temp) : new byte[0];
                if (create) File.Move(temp, path);
                else if (File.Exists(path)) File.Replace(temp, path, backup ? prefix + ".bak" : null);
                else if (!backup) File.Move(temp, path);
                else throw new IOException("原保存记录已移动，请重新打开保存窗口。");
                Adopt(verified);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal void Remember(string folder, string format)
    {
        Remember(folder, format, p => Paths.Equals(p, folder));
    }

    internal void Remember(string folder, string format, Predicate<string> sameFolder)
    {
        // WinForms stages new favorites until export. Never revive an older, removed favorite.
        var additions = Favorites.Except(loadedFavorites, Paths).ToArray();
        Update(next => {
            foreach (var addition in additions)
                if (!next.Favorites.Contains(addition, Paths)) next.Favorites.Add(addition);
            next.LastFolder = folder;
            next.LastFormat = format;
            next.Recent.RemoveAll(sameFolder);
            next.Recent.Insert(0, folder);
            next.Recent = next.Recent.Take(6).ToList();
        });
    }
}
