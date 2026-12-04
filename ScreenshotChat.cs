using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal partial class Workbench
{
    ScreenshotChat chat;
    void AskScreenshot(Bitmap image)
    {
        if (chat == null || chat.IsDisposed)
        {
            chat = new ScreenshotChat(prefs, () => Run(() => CaptureCore(false, 0, null, CaptureAction.Ask)),
                                      SaveChatSettings);
            chat.Icon = Icon;
            chat.FormClosed += (s, e) => chat = null;
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            chat.StartPosition = FormStartPosition.Manual;
            chat.Bounds = new Rectangle(area.Right - Math.Min(chat.Width, area.Width), area.Top,
                                        Math.Min(chat.Width, area.Width), Math.Min(chat.Height, area.Height));
        }
        chat.Show();
        chat.Activate();
        chat.Attach(image);
    }
    void SaveChatSettings(string endpoint, string model, string instructions)
    {
        endpoint = endpoint ?? prefs.VisionEndpoint;
        model = model ?? prefs.VisionModel;
        if (prefs.VisionEndpoint == endpoint && prefs.VisionModel == model && prefs.ChatInstructions == instructions)
            return;
        var next = prefs.Copy();
        next.VisionEndpoint = endpoint;
        next.VisionModel = model;
        next.ChatInstructions = instructions;
        next.Write(Preferences.FilePath);
        prefs = next;
    }
}

internal sealed class ScreenshotChat : AuroraWindow
{
    sealed class Turn
    {
        public string Image, Text, DisplayedQuestion;
        public int Number;
    }
    readonly Queue<Turn> waiting = new Queue<Turn>();
    sealed class Exchange
    {
        public object User, Answer;
        public int Size;
    }
    const int ContextCharacters = 16000000, ContextTurns = 12;
    readonly List<Exchange> history = new List<Exchange>();
    readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    readonly TextBox rules, input;
    readonly RichTextBox transcript;
    readonly Label state, caption;
    readonly PictureBox preview;
    readonly SoftButton send, connect;
    readonly System.Action<string, string, string> save;
    string endpoint, model, secret = "";
    int sequence;
    string failed;
    bool running, automatic, closed;

    public ScreenshotChat(Preferences settings, Action capture, System.Action<string, string, string> persist)
    {
        endpoint = settings.VisionEndpoint;
        model = settings.VisionModel;
        save = persist;
        Text = "FlyPin · 截图问答";
        TopMost = true;
        ClientSize = new Size(470, 480);
        MinimumSize = new Size(385, 390);
        BackColor = Aurora.Night;
        ForeColor = Aurora.Light;
        Banner = "截图问答";
        var root =
            new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(12) };
        foreach (int height in new[] { 34, 52, 28, -1, 47, 46, 40 })
            root.RowStyles.Add(height < 0 ? new RowStyle(SizeType.Percent, 100)
                                          : new RowStyle(SizeType.Absolute, height));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(root);
        var header = new Panel { Dock = DockStyle.Fill };
        header.Controls.Add(
            new Label { Text = "统一要求", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft });
        connect = new SoftButton { Name = "connection", Text = "模型连接", Width = 94, Dock = DockStyle.Right };
        header.Controls.Add(connect);
        root.Controls.Add(header, 0, 0);
        rules = Field("rules", true);
        rules.MaxLength = 4000;
        rules.Text = settings.ChatInstructions;
        root.Controls.Add(new JadeField(rules), 0, 1);
        state = new Label { ForeColor = Aurora.Mint, Name = "state", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                            AutoEllipsis = true };
        root.Controls.Add(state, 0, 2);
        transcript = new RichTextBox { Name = "conversation",
                                       Dock = DockStyle.Fill,
                                       ReadOnly = true,
                                       DetectUrls = false,
                                       BackColor = Aurora.Panel,
                                       ForeColor = Aurora.Light,
                                       BorderStyle = BorderStyle.None,
                                       HideSelection = false };
        root.Controls.Add(new JadeField(transcript), 0, 3);
        var attachment = new Panel { Dock = DockStyle.Fill };
        preview = new PictureBox { Name = "lastImage", Dock = DockStyle.Left, Width = 64,
                                   SizeMode = PictureBoxSizeMode.Zoom };
        caption = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                              Padding = new Padding(8, 0, 0, 0) };
        attachment.Controls.Add(caption);
        attachment.Controls.Add(preview);
        var captureButton =
            new SoftButton { Name = "nextCapture", Text = "继续截图", Width = 108, Dock = DockStyle.Right };
        captureButton.Click += (s, e) => capture();
        attachment.Controls.Add(captureButton);
        root.Controls.Add(attachment, 0, 4);
        input = Field("question", true);
        input.AccessibleName = "补充问题";
        input.MaxLength = 8000;
        root.Controls.Add(new JadeField(input), 0, 5);
        var foot = new Panel { Dock = DockStyle.Fill };
        send = new SoftButton { Name = "send", Text = "发送", Primary = true, Dock = DockStyle.Right, Width = 88 };
        var reset = new SoftButton { Name = "clear", Text = "新对话", Dock = DockStyle.Left, Width = 78 };
        var hint = new Label { Text = "Enter 发送  ·  Shift+Enter 换行", Dock = DockStyle.Fill,
                               TextAlign = ContentAlignment.MiddleCenter };
        foot.Controls.Add(hint);
        foot.Controls.Add(send);
        foot.Controls.Add(reset);
        root.Controls.Add(foot, 0, 6);
        send.Click += (s, e) => Submit();
        input.KeyDown += (s, e) =>
        {
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                Submit();
            }
        };
        connect.Click += (s, e) => Configure();
        reset.Click += (s, e) =>
        {
            if (running)
            {
                state.Text = "请在当前回答完成后新建对话。";
                return;
            }
            if ((waiting.Count > 0 || history.Count > 0) &&
                JadeDialog.Show(this, "清空本次问答和待发截图？", "新对话", MessageBoxButtons.OKCancel) !=
                    DialogResult.OK)
                return;
            Reset();
        };
        FormClosing += (s, e) =>
        {
            try
            {
                save(null, null, rules.Text);
            }
            catch (Exception ex)
            {
                JadeDialog.Show(this, ex.Message, "统一要求保存失败");
            }
        };
        RefreshState();
    }

    static TextBox Field(string name, bool multi)
    {
        return new TextBox { Name = name,
                             AccessibleName = name,
                             Dock = DockStyle.Fill,
                             Multiline = multi,
                             ScrollBars = ScrollBars.None,
                             BackColor = Aurora.Panel,
                             ForeColor = Aurora.Light,
                             BorderStyle = BorderStyle.FixedSingle };
    }

    internal void Attach(Bitmap bitmap)
    {
        var data = Vision.Encode(bitmap);
        int w = Math.Max(1, (int)(bitmap.Width * Math.Min(1, 110.0 / Math.Max(bitmap.Width, bitmap.Height))));
        int h = Math.Max(1, (int)(bitmap.Height * Math.Min(1, 110.0 / Math.Max(bitmap.Width, bitmap.Height))));
        var old = preview.Image;
        preview.Image = new Bitmap(bitmap, w, h);
        if (old != null)
            old.Dispose();
        waiting.Enqueue(new Turn { Image = data, Number = ++sequence, Text = input.Text.Trim() });
        caption.Text = "截图 " + sequence + " · " + bitmap.Width + " × " + bitmap.Height;
        input.Clear();
        RefreshState();
        if (automatic)
            Drain();
        else
            input.Focus();
    }

    void RefreshState()
    {
        state.Text = running ? "正在回答" + (waiting.Count > 1 ? " · 另有 " + (waiting.Count - 1) + " 条排队" : "…")
                     : failed != null ? failed
                     : waiting.Count > 0
                         ? "待发送 " + waiting.Count + " 条 · " +
                               (string.IsNullOrWhiteSpace(model) ? "请先设置模型连接" : "可补充问题后发送")
                     : history.Count > 0 ? "可继续截图，也可输入文字追问"
                                         : "从选区工具条点「问答」添加截图";
        send.Text = failed != null && !running ? "重试" : "发送";
        send.Enabled = !running;
        connect.Enabled = !running;
    }
    void Reset()
    {
        waiting.Clear();
        history.Clear();
        sequence = 0;
        caption.Text = "";
        failed = null;
        automatic = false;
        transcript.Clear();
        input.Clear();
        var old = preview.Image;
        preview.Image = null;
        if (old != null)
            old.Dispose();
        RefreshState();
    }

    void Configure()
    {
        using (var form = new AuroraWindow { Banner = "模型连接", Text = "问答模型连接", ClientSize = new Size(500, 228),
                                     FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false,
                                     MaximizeBox = false, StartPosition = FormStartPosition.CenterParent,
                                     BackColor = Aurora.Night, ForeColor = Aurora.Light, Font = Font, Icon = Icon })
        {
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5,
                                              Padding = new Padding(12) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 136));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var address = Field("endpoint", false);
            address.Text = endpoint;
            var engine = Field("model", false);
            engine.Text = model;
            var pass = Field("key", false);
            pass.UseSystemPasswordChar = true;
            pass.Text = secret;
            address.TextChanged += (s, e) => pass.Clear();
            var fields = new[] { address, engine, pass };
            string[] labels = { "完整接口地址", "视觉模型 ID", "本次 API 密钥" };
            for (int i = 0; i < 3; i++)
            {
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
                grid.Controls.Add(
                    new Label { Text = labels[i], Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0,
                    i);
                grid.Controls.Add(new JadeField(fields[i]), 1, i);
            }
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            var help = new Label { Text = "使用支持图片输入的 Chat Completions 接口。密钥仅保留在本次浮窗。",
                                   Dock = DockStyle.Fill };
            grid.Controls.Add(help, 0, 3);
            grid.SetColumnSpan(help, 2);
            var apply = new SoftButton { Text = "使用此连接", Dock = DockStyle.Right, Width = 132, Primary = true };
            apply.Click += (s, e) =>
            {
                try
                {
                    var next = Vision.Address(address.Text.Trim()).AbsoluteUri;
                    if (string.IsNullOrWhiteSpace(engine.Text))
                        throw new ArgumentException("请填写模型 ID。");
                    bool changed =
                        !string.Equals(next, endpoint, StringComparison.Ordinal) || engine.Text.Trim() != model;
                    if (changed && history.Count > 0 &&
                        JadeDialog.Show(form, "切换连接将开启新的对话上下文，保留待发截图。", "切换模型",
                                        MessageBoxButtons.OKCancel) != DialogResult.OK)
                        return;
                    save(next, engine.Text.Trim(), rules.Text);
                    if (changed && history.Count > 0)
                    {
                        history.Clear();
                        transcript.Clear();
                        foreach (var turn in waiting)
                            turn.DisplayedQuestion = null;
                        automatic = false;
                    }
                    endpoint = next;
                    model = engine.Text.Trim();
                    secret = pass.Text.Trim();
                    form.DialogResult = DialogResult.OK;
                }
                catch (Exception ex)
                {
                    help.Text = ex.Message;
                }
            };
            grid.Controls.Add(apply, 1, 4);
            form.Controls.Add(grid);
            form.AcceptButton = apply;
            form.ShowDialog(this);
        }
        RefreshState();
    }

    void Submit()
    {
        if (running)
            return;
        if (string.IsNullOrWhiteSpace(model))
        {
            Configure();
            if (string.IsNullOrWhiteSpace(model))
                return;
        }
        string text = input.Text.Trim();
        if (waiting.Count == 0 && text.Length == 0)
            return;
        if (waiting.Count == 0)
            waiting.Enqueue(new Turn { Text = text });
        else if (text.Length > 0)
            waiting.Peek().Text = text;
        input.Clear();
        automatic = true;
        Drain();
    }

    async void Drain()
    {
        if (running || closed)
            return;
        running = true;
        failed = null;
        try
        {
            while (waiting.Count > 0 && !closed)
            {
                RefreshState();
                var turn = waiting.Peek();
                string question = string.IsNullOrWhiteSpace(turn.Text) ? "请回答这张截图中的问题。" : turn.Text;
                save(null, null, rules.Text);
                object user = Vision.UserMessage(question, turn.Image);
                var messages = new List<object>();
                if (!string.IsNullOrWhiteSpace(rules.Text))
                    messages.Add(new { role = "system", content = rules.Text.Trim() });
                int cost = (turn.Image == null ? 0 : turn.Image.Length) + question.Length;
                int first = history.Count, total = cost;
                while (first > 0 && history.Count - first < ContextTurns &&
                       total + history[first - 1].Size <= ContextCharacters)
                {
                    first--;
                    total += history[first].Size;
                }
                for (int i = first; i < history.Count; i++)
                {
                    messages.Add(history[i].User);
                    messages.Add(history[i].Answer);
                }
                messages.Add(user);
                if (turn.DisplayedQuestion != question)
                {
                    AddLine(turn.Image == null ? "追问" : "截图 " + turn.Number, question);
                    turn.DisplayedQuestion = question;
                }
                string answer = await Vision.Complete(endpoint, model, secret, messages, lifetime.Token);
                if (closed)
                    return;
                waiting.Dequeue();
                if (first > 0)
                    history.RemoveRange(0, first);
                history.Add(new Exchange { User = user, Answer = new { role = "assistant", content = answer },
                                           Size = cost + answer.Length });
                AddLine(turn.Image == null ? "回答" : "截图 " + turn.Number + " 的回答", answer);
            }
        }
        catch (Exception ex)
        {
            if (!closed)
            {
                automatic = false;
                failed = ex is OperationCanceledException ? "请求超时，可以重试。" : ex.Message;
                AddLine("发送失败 · 可重试", failed);
            }
        }
        finally
        {
            running = false;
            if (!closed)
                RefreshState();
        }
    }

    void AddLine(string label, string text)
    {
        transcript.SelectionStart = transcript.TextLength;
        transcript.SelectionColor = Aurora.Mint;
        transcript.AppendText(label + "\n");
        transcript.SelectionColor = Aurora.Light;
        transcript.AppendText(text + "\n\n");
        transcript.ScrollToCaret();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !closed)
        {
            closed = true;
            lifetime.Cancel();
            lifetime.Dispose();
            secret = "";
            history.Clear();
            waiting.Clear();
            var old = preview.Image;
            preview.Image = null;
            if (old != null)
                old.Dispose();
        }
        base.Dispose(disposing);
    }
}
