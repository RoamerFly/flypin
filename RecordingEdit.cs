using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class RecordingEdit : AuroraWindow
{
    readonly RecordingSession session;
    readonly Func<Form, string> chooseOutput;
    readonly PictureBox preview;
    readonly RecordingRange cursor;
    readonly Label position, range;
    readonly SoftButton export, cancel;
    readonly FlowLayoutPanel trim;
    readonly JadeSelect speed;
    readonly CheckBox clock, progress;
    int revision;
    readonly double[] rates = { 0.25, 0.5, 1, 1.5, 2, 4 };
    readonly System.Windows.Forms.Timer update = new System.Windows.Forms.Timer { Interval = 90 };
    readonly CancellationTokenSource life = new CancellationTokenSource();
    CancellationTokenSource encoding;
    Task<Bitmap> decoding;
    int displayed = -1;
    bool previewBusy, disposed;

    public RecordingEdit(RecordingSession source, Func<Form, string> destination)
    {
        session = source;
        chooseOutput = destination;
        Banner = Text = "剪辑录屏";
        Icon = Canvas.BrandIcon;
        ClientSize = new Size(680, 500);
        MinimumSize = new Size(565, 438);
        BackColor = Aurora.Night;
        ForeColor = Aurora.Light;
        StartPosition = FormStartPosition.CenterScreen;
        var grid =
            new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(12) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (int h in new[] { 28, 36, 46, 29, 30, 45 })
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
        Controls.Add(grid);
        preview = new PictureBox { Name = "framePreview", SizeMode = PictureBoxSizeMode.Zoom, BackColor = Aurora.Panel,
                                   Dock = DockStyle.Fill };
        grid.Controls.Add(preview, 0, 0);
        position = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        grid.Controls.Add(position, 0, 1);
        cursor = new RecordingRange(session.Frames) { Dock = DockStyle.Fill };
        grid.Controls.Add(cursor, 0, 2);
        cursor.Changed += (s, e) => Labels();
        trim = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        grid.Controls.Add(trim, 0, 3);
        var start = Button("设为起点", 100);
        var end = Button("设为终点", 100);
        var reset = Button("完整片段", 95);
        speed = new JadeSelect("0.25 倍速", "0.5 倍速", "原速", "1.5 倍速", "2 倍速",
                               "4 倍速") { Size = new Size(110, 36), SelectedIndex = 2, AccessibleName = "导出速度" };
        start.Name = "setStart";
        end.Name = "setEnd";
        speed.Name = "speed";
        cursor.Name = "playhead";
        trim.Controls.AddRange(new Control[] { start, end, reset, speed });
        start.Click += (s, e) => cursor.SelectRange(cursor.Value, Math.Max(cursor.Last, cursor.Value));
        end.Click += (s, e) => cursor.SelectRange(Math.Min(cursor.First, cursor.Value), cursor.Value);
        reset.Click += (s, e) => cursor.SelectRange(0, session.Frames - 1);
        speed.SelectedIndexChanged += (s, e) => Labels();
        var extras = new FlowLayoutPanel { Dock = DockStyle.Fill };
        clock = new JadeCheck { Text = "显示计时", Name = "clock", AutoSize = true };
        progress = new JadeCheck { Text = "显示进度条", Name = "progress", AutoSize = true };
        extras.Controls.AddRange(new Control[] { clock, progress });
        grid.Controls.Add(extras, 0, 4);
        clock.CheckedChanged += (s, e) => Labels();
        progress.CheckedChanged += (s, e) => Labels();
        range = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        grid.Controls.Add(range, 0, 5);
        var foot = new Panel { Dock = DockStyle.Fill };
        grid.Controls.Add(foot, 0, 6);
        export = Button("导出文件…", 130);
        export.Name = "export";
        export.Primary = true;
        export.Dock = DockStyle.Right;
        cancel = Button("放弃录制", 95);
        cancel.Dock = DockStyle.Left;
        foot.Controls.Add(export);
        foot.Controls.Add(cancel);
        cancel.Click += (s, e) =>
        {
            if (encoding != null)
            {
                encoding.Cancel();
                return;
            }
            DialogResult = DialogResult.Cancel;
        };
        export.Click += async (s, e) => await Export();
        FormClosing += (s, e) =>
        {
            if (encoding != null)
            {
                e.Cancel = true;
                encoding.Cancel();
                return;
            }
            if (DialogResult != DialogResult.OK)
                e.Cancel =
                    JadeDialog.Show(this, "放弃此次录制？", "剪辑录屏", MessageBoxButtons.YesNo) != DialogResult.Yes;
        };
        update.Tick += async (s, e) => await Preview();
        Labels();
        Shown += (s, e) => update.Start();
    }
    static SoftButton Button(string text, int width)
    {
        return new SoftButton { Text = text, Width = width, Height = 36 };
    }
    static string Seconds(double frame)
    {
        return (frame / RecordingSession.Fps).ToString("0.00") + " 秒";
    }
    void Labels()
    {
        revision++;
        displayed = -1;
        position.Text =
            "预览  " + Seconds(cursor.Value) + "    第 " + (cursor.Value + 1) + " / " + session.Frames + " 帧";
        range.Text = "保留 " + Seconds(cursor.First) + " 至 " + Seconds(cursor.Last + 1) + "     导出时长 " +
                     Seconds((cursor.Last - cursor.First + 1) / rates[speed.SelectedIndex]);
    }
    RecordingOverlay Overlays
    {
        get {
            return (clock.Checked ? RecordingOverlay.Clock : 0) | (progress.Checked ? RecordingOverlay.Progress : 0);
        }
    }
    async Task Preview()
    {
        int frame = cursor.Value;
        if (previewBusy || frame == displayed || encoding != null)
            return;
        previewBusy = true;
        displayed = frame;
        try
        {
            int snapshot = revision, start = cursor.First, end = cursor.Last + 1;
            var overlay = Overlays;
            double rate = rates[speed.SelectedIndex];
            decoding = Task.Run(() => session.Preview(frame, life.Token, overlay, start, end, rate));
            var image = await decoding;
            if (disposed || snapshot != revision)
            {
                image.Dispose();
                return;
            }
            var old = preview.Image;
            preview.Image = image;
            if (old != null)
                old.Dispose();
        }
        catch (Exception ex)
        {
            if (!disposed)
                position.Text = "预览失败：" + ex.Message;
        }
        finally
        {
            previewBusy = false;
        }
    }
    async Task Export()
    {
        string file = chooseOutput(this);
        if (string.IsNullOrEmpty(file))
            return;
        var stop = new CancellationTokenSource();
        encoding = stop;
        export.Enabled = trim.Enabled = cursor.Enabled = clock.Enabled = progress.Enabled = false;
        cancel.Text = "取消导出";
        range.Text = "正在生成文件…";
        bool saved = false;
        try
        {
            double rate = rates[speed.SelectedIndex];
            var overlay = Overlays;
            int first = cursor.First, end = cursor.Last + 1;
            await Task.Run(() => session.Export(file, first, end, rate, stop.Token, overlay));
            saved = true;
        }
        catch (OperationCanceledException)
        {
            range.Text = "导出已取消，可以重新调整片段。";
        }
        catch (Exception ex)
        {
            range.Text = "导出失败，可重试。";
            JadeDialog.Show(this, ex.Message, "导出录屏");
        }
        finally
        {
            encoding = null;
            stop.Dispose();
            export.Enabled = trim.Enabled = cursor.Enabled = clock.Enabled = progress.Enabled = true;
            cancel.Text = "放弃录制";
        }
        if (saved)
            DialogResult = DialogResult.OK;
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            update.Dispose();
            life.Cancel();
            if (decoding != null)
                try
                {
                    decoding.GetAwaiter().GetResult();
                }
                catch (Exception)
                {
                }
            life.Dispose();
            if (preview.Image != null)
                preview.Image.Dispose();
        }
        base.Dispose(disposing);
    }
}
