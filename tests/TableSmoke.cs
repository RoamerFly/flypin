using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    static void RecognizedTableChecks()
    {
        string[][] expected={new[]{"NAME","CITY","TOTAL"},new[]{"ALPHA","NEW YORK","125"},new[]{"BETA","","240"}};
        foreach(bool ruled in new[]{false,true})
        using(var source=new Bitmap(660,175))
        using(var font=new Font("Arial",21,FontStyle.Bold))
        {
            using(var g=Graphics.FromImage(source))
            {
                g.Clear(Color.White);
                for(int r=0;r<3;r++) for(int c=0;c<3;c++)
                    g.DrawString(expected[r][c],font,Brushes.Black,18+c*225,10+r*54);
                if(ruled) using(var line=new Pen(Color.Black,2))
                {
                    foreach(int x in new[]{2,225,450,657}) g.DrawLine(line,x,2,x,170);
                    foreach(int y in new[]{2,56,110,170}) g.DrawLine(line,2,y,657,y);
                }
            }
            string prefix=ruled?"ruled":"unruled";
            source.Save(Path.Combine(output,prefix+".png"),ImageFormat.Png);
            var review=Activator.CreateInstance(app.GetType().Assembly.GetType("Review"));
            review.GetType().GetField("Before").SetValue(review,new Bitmap(source));
            Call(app,"Replace",review,true);
            OnLayoutWindow(f=>f.Controls.Find("recognizedCells",true).Any() &&
                           f.Controls.Find("ocrLeft",true).Single().Enabled,f=>{
                var grid=(DataGridView)f.Controls.Find("recognizedCells",true).Single();
                Check(grid.RowCount==3 && grid.ColumnCount==3,"grid shape "+grid.RowCount+"x"+grid.ColumnCount+" "+f.Text);
                for(int r=0;r<3;r++) for(int c=0;c<3;c++)
                    Check(Convert.ToString(grid[c,r].Value)==expected[r][c],prefix+" "+r+","+c+": "+grid[c,r].Value);
                grid.CurrentCell=grid[1,2];
                Check(grid.BeginEdit(false),"begin cell edit");
                ((TextBox)grid.EditingControl).Text="上海,南站";
                grid.EndEdit();
                grid.ClearSelection();
                foreach(int r in new[]{1,2}) foreach(int c in new[]{1,2})grid[c,r].Selected=true;
                string selection="NEW YORK\t125\r\n上海,南站\t240";
                Check((string)Call(grid,"ClipboardText")==selection,"rectangle for spreadsheet paste");
                HitButton(f,"copyOcr");
                OnLayoutWindow(w=>w==f && w.Controls.Find("copyOcr",true).Single().Enabled,w=>{
                    if(w.Text=="已复制识别文字")
                    {
                        Check(Clipboard.GetText()==selection,"table clipboard readback");
                        using(var receiver=Peer("clip-paste-table"))
                            Check(receiver.WaitForExit(3500) && receiver.ExitCode==0,"independent table paste");
                    }
                    else Check(w.Text.Contains("剪贴板正忙"),"unexpected table copy state: "+w.Text);
                    File.WriteAllText(Path.Combine(output,prefix+"-copy.txt"),w.Text);
                    WindowImage(w,prefix+"-editor.png");
                    SaveWithPicker(()=>Children(w).OfType<Button>().Single(b=>b.Text=="导出文档…").PerformClick(),prefix+".xlsx",100,false,"识别表格");
                    w.Close();
                });
            });
            Call(app,"Recognize",true);
        }
        File.WriteAllText(Path.Combine(output,"table-edit.txt"),"PASS: normal workbench entry. Ruled and unruled 3-by-3 images recognized cell-by-cell, blank kept in place, cell edited, 2-by-2 selection serialized for paste; saved both complete XLSX workbooks from the real export dialog.");
    }
}
