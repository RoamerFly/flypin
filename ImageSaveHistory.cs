using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;

public class ImageSaveHistory
{
    public string LastFolder = "", LastFormat = ".png";
    public List<string> Recent = new List<string>(), Favorites = new List<string>();
    static string FilePath { get { return Path.Combine(Portable.Data,"image-save.xml"); } }
    internal static ImageSaveHistory Load()
    {
        try {
            var options=new System.Xml.XmlReaderSettings { DtdProcessing=System.Xml.DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=65536 };
            using(var reader=System.Xml.XmlReader.Create(FilePath,options))
                return new XmlSerializer(typeof(ImageSaveHistory)).Deserialize(reader) as ImageSaveHistory ?? new ImageSaveHistory();
        } catch { return new ImageSaveHistory(); }
    }
    internal void Remember(string folder,string format)
    {
        LastFolder=folder;LastFormat=format;
        Recent.RemoveAll(p=>string.Equals(p,folder,Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        Recent.Insert(0,folder);Recent=Recent.Take(6).ToList();
        Persist();
    }
    internal void Persist()
    {
        Directory.CreateDirectory(Portable.Data);
        string temp=FilePath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var stream=File.Create(temp))new XmlSerializer(typeof(ImageSaveHistory)).Serialize(stream,this);
            if(File.Exists(FilePath))File.Replace(temp,FilePath,null);else File.Move(temp,FilePath);
        } finally {if(File.Exists(temp))File.Delete(temp);}
    }
}
