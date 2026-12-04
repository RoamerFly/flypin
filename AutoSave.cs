using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

[Flags]
public enum ArchiveEvent
{
    None=0, Copy=1, Pin=2, Ocr=4, Translate=8, Save=16, Long=32, Edit=64,
    All=Copy|Pin|Ocr|Translate|Save|Long|Edit
}

internal partial class Workbench
{
    bool WantsArchive(ArchiveEvent action)
    {
        return prefs.AutoSave && (prefs.AutoEvents & action)!=0;
    }
    void Archive(Review source,ArchiveEvent action,Bitmap rendered=null)
    {
        if(!source.PendingArchive || !WantsArchive(action)) return;
        if(rendered==null && source.After==null && source.Info.Marks.Count==0) rendered=source.Before;
        if(rendered!=null) source.PendingArchive=!SaveArchive(rendered);
        else
        {
            try {using(var image=source.Image(true)) source.PendingArchive=!SaveArchive(image);}
            catch(Exception ex) {ArchiveWarning("生成留档图像失败",ex);}
        }
    }
    bool SaveArchive(Bitmap image)
    {
        string file;
        try {file=ImageOutput.SaveFile(image,prefs.ArchiveDirectory,prefs.AutoName,prefs.AutoOverwrite);}
        catch(Exception ex)
        {
            ArchiveWarning("自动保存失败",ex);
            return false;
        }
        if(prefs.AutoClean)
        {
            try
            {
                string ext=Path.GetExtension(file);
                var cutoff=DateTime.UtcNow.AddDays(-prefs.AutoCleanDays);
                foreach(var other in new DirectoryInfo(Path.GetDirectoryName(file)).EnumerateFiles("*"+ext))
                {
                    if(string.Equals(other.Extension,ext,StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(other.FullName,file,StringComparison.OrdinalIgnoreCase) &&
                        (other.Attributes & FileAttributes.ReparsePoint)==0 && other.LastWriteTimeUtc<cutoff)
                        other.Delete();
                }
            }
            catch(Exception ex) {ArchiveWarning("图像已留档，清理旧文件失败",ex);}
        }
        return true;
    }
    void ArchiveWarning(string title,Exception ex)
    {
        string message=ex.Message;
        BeginInvoke((Action)(()=>{
            status.Text=title+"："+message;
            quickSavedPath=null;
            if(tray.Visible) tray.ShowBalloonTip(3500,title,message,ToolTipIcon.Warning);
        }));
    }
}

internal partial class SettingsWindow
{
    void AddAutoSaveSettings()
    {
        Group("自动保存");
        Switch("自动留存截图",Draft.AutoSave,b=>Draft.AutoSave=b);
        var preview=new Label {Height=54,ForeColor=Aurora.Muted,TextAlign=ContentAlignment.MiddleLeft};
        Action showPath=()=>{
            try {preview.Text=Path.Combine(Draft.ArchiveDirectory,ImageOutput.Name(Draft.AutoName,new Size(320,180),DateTime.Now));}
            catch(Exception ex){preview.Text=ex.Message;}
        };
        TextRow("自动保存目录",Draft.AutoFolder,v=>{Draft.AutoFolder=v;showPath();});
        TextRow("留档文件名",Draft.AutoName,v=>{Draft.AutoName=v;showPath();});
        var browse=new SoftButton {Text="浏览文件夹…"};
        browse.Click+=(s,e)=>{
            using(var picker=new FolderBrowserDialog())
                if(picker.ShowDialog(this)==DialogResult.OK){Draft.AutoFolder=picker.SelectedPath;Display("保存");}
        };
        Row("选择留档目录",browse);
        rows.Controls.Add(preview);
        showPath();
        var duplicate=new JadeSelect("添加数字后缀","覆盖同名文件"){AccessibleName="自动保存重名处理",SelectedIndex=Draft.AutoOverwrite?1:0};
        duplicate.SelectedIndexChanged+=(s,e)=>Draft.AutoOverwrite=duplicate.SelectedIndex==1;
        Row("遇到同名留档",duplicate);
        Switch("清理当前目录的同扩展名旧文件",Draft.AutoClean,b=>Draft.AutoClean=b);
        Number("保留天数",Draft.AutoCleanDays,1,365,n=>Draft.AutoCleanDays=(int)n);
        Info("清理在成功留档后执行，包含目录内其他程序保存的同扩展名文件。建议使用专用文件夹。");
        Group("触发自动保存的操作");
        AddArchiveSwitch("复制截图",ArchiveEvent.Copy);
        AddArchiveSwitch("创建贴图",ArchiveEvent.Pin);
        AddArchiveSwitch("文字、表格、公式与版面识别",ArchiveEvent.Ocr);
        AddArchiveSwitch("翻译截图",ArchiveEvent.Translate);
        AddArchiveSwitch("手动保存与快速保存",ArchiveEvent.Save);
        AddArchiveSwitch("长截图结果",ArchiveEvent.Long);
        AddArchiveSwitch("进入截图编辑器",ArchiveEvent.Edit);
    }
    void AddArchiveSwitch(string label,ArchiveEvent action)
    {
        Switch(label,(Draft.AutoEvents & action)!=0,b=>{
            if(b) Draft.AutoEvents |= action;
            else Draft.AutoEvents &= ~action;
        });
    }
}
