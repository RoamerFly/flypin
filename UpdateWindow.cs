using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class UpdateWindow : AuroraWindow
{
    readonly UpdateClient client;
    readonly Label state = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    readonly TextBox notes = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                                           AccessibleName = "更新内容" };
    readonly ProgressBar progress = new ProgressBar { Dock = DockStyle.Fill, AccessibleName = "下载进度", Visible = false };
    readonly SoftButton primary = new SoftButton { Primary = true, Width = 132, Height = 34 };
    readonly SoftButton close = new SoftButton { Text = "关闭", Width = 100, Height = 34, CausesValidation = false };
    readonly SoftButton ignore = new SoftButton { Text = "跳过此版本", Width = 120, Height = 34 };
    readonly Action<string> skip;
    readonly bool applySettings;
    CancellationTokenSource operation;
    UpdateInfo update;
    StagedUpdate downloaded;

    internal UpdateWindow(UpdateClient client, UpdateInfo available, Action<string> skip, bool applySettings = false)
    {
        this.client = client;
        this.skip = skip;
        this.applySettings = applySettings;
        Text = "FlyPin 更新";
        Banner = "版本更新";
        ClientSize = new Size(540, 330);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(16, 5, 16, 12) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.Controls.Add(state, 0, 0);
        layout.Controls.Add(new JadeField(notes), 0, 1);
        layout.Controls.Add(progress, 0, 2);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        buttons.Controls.Add(primary);
        buttons.Controls.Add(close);
        buttons.Controls.Add(ignore);
        layout.Controls.Add(buttons, 0, 3);
        Controls.Add(layout);
        ignore.Visible = false;
        primary.Text = "重新检查";
        AcceptButton = primary;
        primary.Click += async (s, e) =>
        {
            if (downloaded != null)
                DialogResult = DialogResult.OK;
            else if (update == null)
                await Check();
            else if (update.MinimumVersion > FlyPinInfo.Version)
            {
                try { Process.Start(new ProcessStartInfo(FlyPinInfo.Repository + "/releases/tag/v" + update.Version) { UseShellExecute = true }); }
                catch (Exception ex) { state.Text = "无法打开下载页。" + ex.Message; }
            }
            else
                await Download();
        };
        close.Click += (s, e) => CancelOrClose();
        ignore.Click += (s, e) =>
        {
            try { skip(update.Version.ToString()); Close(); }
            catch (Exception ex) { state.Text = "无法保存跳过设置。" + ex.Message; }
        };
        if (available != null)
            ShowVersion(available);
        else
            Shown += async (s, e) => await Check();
    }

    protected override bool ProcessDialogKey(Keys key)
    {
        if (key != Keys.Escape)
            return base.ProcessDialogKey(key);
        CancelOrClose();
        return true;
    }

    void CancelOrClose()
    {
        if (operation == null)
            Close();
        else
            operation.Cancel();
    }

    internal StagedUpdate TakeDownload()
    {
        var stage = downloaded;
        downloaded = null;
        return stage;
    }

    void ShowVersion(UpdateInfo available)
    {
        update = available;
        bool portablePackage = update.MinimumVersion > FlyPinInfo.Version;
        state.Text = portablePackage ? "新版 " + update.Version + " 需要更新运行组件，请下载便携 ZIP。"
                                     : "当前版本 " + FlyPinInfo.Version + "    ·    可更新至 " + update.Version;
        notes.Text = update.Notes.Replace("\r\n", "\n").Replace("\n", "\r\n");
        notes.Select(0, 0);
        ignore.Visible = true;
        primary.Text = portablePackage ? "打开下载页" : "下载更新";
    }

    async Task Check()
    {
        state.Text = "正在检查更新…";
        notes.Text = "";
        await Run(async cancel =>
        {
            var result = await client.Check(cancel);
            if (IsDisposed || Disposing)
                return;
            if (result != null && result.Version > FlyPinInfo.Version)
                ShowVersion(result);
            else
                state.Text = result == null ? "当前 GitHub 发布没有可安装的应用内更新。"
                                            : "已是最新版（" + FlyPinInfo.Version + "）。";
        }, "检查");
    }

    async Task Download()
    {
        state.Text = "正在下载 " + update.Version + "…";
        progress.Value = 0;
        progress.Visible = true;
        await Run(async cancel =>
        {
            var stage = await client.Download(update, new Progress<int>(p =>
            {
                if (!IsDisposed && !Disposing && operation != null) progress.Value = p;
            }), cancel);
            if (IsDisposed || Disposing)
            {
                stage.Cleanup();
                return;
            }
            downloaded = stage;
            progress.Value = 100;
            state.Text = "更新校验通过。安装后 FlyPin 将重新启动。";
            primary.Text = applySettings ? "应用设置并安装" : "安装并重启";
            ignore.Visible = false;
        }, "下载");
        if (!IsDisposed && downloaded == null)
            progress.Visible = false;
    }

    async Task Run(Func<CancellationToken, Task> action, string name)
    {
        using (var cancel = new CancellationTokenSource())
        {
            operation = cancel;
            primary.Enabled = ignore.Enabled = false;
            close.Text = "取消" + name;
            try { await action(cancel.Token); }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    state.Text = cancel.IsCancellationRequested ? "已取消" + name + "。"
                        : ex is OperationCanceledException ? name + "超时，请重试。"
                        : name + "失败。" + (ex is InvalidDataException ? ex.Message : "请检查网络或在 GitHub 下载便携包。");
            }
            finally
            {
                operation = null;
                if (!IsDisposed && !Disposing)
                {
                    primary.Enabled = ignore.Enabled = true;
                    close.Text = "关闭";
                }
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (operation != null)
                operation.Cancel();
            if (downloaded != null)
                downloaded.Cleanup();
        }
        base.Dispose(disposing);
    }
}
