using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static partial class PinSmoke
{
    static readonly Rectangle[] reportMerges = {
        new Rectangle(0,0,1,3), new Rectangle(1,0,4,1), new Rectangle(1,1,2,1),
        new Rectangle(3,1,2,1), new Rectangle(0,3,2,2), new Rectangle(3,3,2,1)
    };
    static readonly string[][] report = {
        new[]{"REGION","SALES REPORT","","",""},
        new[]{"","LOCAL","","EXPORT",""},
        new[]{"","PLAN","ACTUAL","PLAN","ACTUAL"},
        new[]{"NORTH","","FIRST\nSECOND\nTHIRD","TOTAL",""},
        new[]{"","","125","250","375"}
    };

    static int ReportCell(int x, int y)
    {
        int span = Array.FindIndex(reportMerges, cell => cell.Contains(x,y));
        return span < 0 ? reportMerges.Length + y * 5 + x : span;
    }

    static Bitmap ReportImage(bool broken = false)
    {
        var image = new Bitmap(868, 433);
        var xs = new[] {14,166,330,494,660,851};
        var ys = new[] {12,72,145,205,328,415};
        using (var g = Graphics.FromImage(image))
        using (var rule = new Pen(Color.FromArgb(28, 61, 56), 2))
        using (var font = new Font("Arial", 16, FontStyle.Bold))
        using (var header = new SolidBrush(Color.FromArgb(216, 243, 232)))
        {
            g.Clear(Color.White);
            g.FillRectangle(header, xs[0], ys[0], xs[5]-xs[0], ys[3]-ys[0]);
            g.DrawRectangle(rule, xs[0], ys[0], xs[5]-xs[0], ys[5]-ys[0]);
            for (int y = 0; y < 5; y++)
                for (int x = 0; x < 5; x++)
                {
                    if (x > 0 && ReportCell(x-1,y) != ReportCell(x,y))
                        g.DrawLine(rule,xs[x],ys[y],xs[x],ys[y+1]);
                    if (y > 0 && ReportCell(x,y-1) != ReportCell(x,y) && !(broken && y == 4 && x == 3))
                        g.DrawLine(rule,xs[x],ys[y],xs[x+1],ys[y]);
                    string[] lines = report[y][x].Split('\n');
                    for (int i = 0; i < lines.Length; i++)
                        g.DrawString(lines[i], font, Brushes.Black, xs[x] + 13, ys[y] + 11 + i * 31);
                }
        }
        return image;
    }

    static void MergedTableChecks()
    {
        using (var source = ReportImage())
        {
            source.Save(Path.Combine(output,"merged-input.png"),ImageFormat.Png);
            var review = Activator.CreateInstance(app.GetType().Assembly.GetType("Review"));
            review.GetType().GetField("Before").SetValue(review,new Bitmap(source));
            Call(app,"Replace",review,true);
        }
        OnLayoutWindow(f => f.Controls.Find("recognizedCells",true).Any() &&
                       f.Controls.Find("ocrLeft",true).Single().Enabled, f =>
        {
            var grid = (DataGridView)f.Controls.Find("recognizedCells",true).Single();
            Check(grid.RowCount == 5 && grid.ColumnCount == 5, "report dimensions "+grid.RowCount+"x"+grid.ColumnCount+" "+f.Text);
            var merges = (Rectangle[])grid.GetType().GetProperty("Merges",Members).GetValue(grid,null);
            Check(merges.SequenceEqual(reportMerges),"detected ranges: "+string.Join(", ", merges.Select(r=>r.ToString())));
            for (int y = 0; y < 5; y++)
                for (int x = 0; x < 5; x++)
                    Check(Convert.ToString(grid[x,y].Value) == report[y][x],
                        string.Format("cell {0},{1}: {2}",x,y,grid[x,y].Value));

            OnLayoutWindow(w => w.Text == "编辑单元格", w =>
            {
                var text = Children(w).OfType<TextBox>().Single();
                Check(text.Text == "NORTH", "covered cell opened wrong anchor");
                text.Text = "北区\r\nNORTH";
                HitButton(w,"applyCell");
            });
            Call(grid,"OnCellDoubleClick",new DataGridViewCellEventArgs(1,4));
            Check(Convert.ToString(grid[0,3].Value) == "北区\nNORTH", "edit merged anchor");
            grid.CurrentCell = grid[1,4];
            var actions = grid.ContextMenuStrip;
            actions.Show(grid,new Point(90,127));
            Find(actions.Items,"拆分合并单元格").PerformClick();
            actions.Close();
            Check(!grid[1,4].ReadOnly && (string)grid[0,3].Value == "北区\nNORTH", "split used the wrong anchor");
            grid.ClearSelection();
            grid[2,4].Selected = true;
            grid[3,4].Selected = true;
            actions.Show(grid,new Point(90,127));
            Check(!Find(actions.Items,"合并所选单元格").Enabled,"merge would discard existing values");
            actions.Close();
            grid.ClearSelection();
            for (int row = 3; row <= 4; row++)
                for (int col = 0; col <= 1; col++) grid[col,row].Selected = true;
            actions.Show(grid,new Point(90,127));
            Check(Find(actions.Items,"合并所选单元格").Enabled,"rectangular selection cannot merge");
            Find(actions.Items,"合并所选单元格").PerformClick();
            actions.Close();
            var corrected = (Rectangle[])grid.GetType().GetProperty("Merges",Members).GetValue(grid,null);
            Check(corrected.SequenceEqual(reportMerges), "manual merge changed metadata");
            grid.ClearSelection();
            grid[1,4].Selected = true;
            Check((string)Call(grid,"ClipboardText") == "\"北区\nNORTH\"\t\r\n\t", "copy covered range");
            grid.ClearSelection();
            WindowImage(f,"merged-editor.png");
            SaveWithPicker(() => Children(f).OfType<Button>().Single(b => b.Text == "导出文档…").PerformClick(),
                "merged.xlsx",100,false,"识别表格");
            SaveWithPicker(() => Children(f).OfType<Button>().Single(b => b.Text == "导出文档…").PerformClick(),
                "merged.csv",100,false,"识别表格");
            f.Close();
        });
        Call(app,"Recognize",true);
        using (var broken = ReportImage(true))
        {
            OnLayoutWindow(f => f.Text.Contains("无法组成矩形单元格"), f =>
            {
                var grid = (DataGridView)f.Controls.Find("recognizedCells", true).Single();
                Check(grid.RowCount == 0 && !Children(f).OfType<Button>().Single(b => b.Text == "导出文档…").Enabled,
                    "invalid structure should not be exportable");
                f.Close();
            });
            Call(app,"RecognizeImage",broken,true,false);
        }
        File.WriteAllText(Path.Combine(output,"merged-ui.txt"),
            "PASS: workbench recognized 25 positions in a 5x5 three-level table; six spans matched; " +
            "three original text lines stayed in C4; edited the anchor through a covered cell, split and merged the range again, " +
            "blocked a destructive merge, copied the merged range, and exported via Save As. An L-shaped missing-rule pattern was rejected.");
    }
}
