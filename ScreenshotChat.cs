using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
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
            chat = new ScreenshotChat(prefs, () => Run(CaptureNew),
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
        if (next.VisionEndpoint != endpoint) next.ProtectedVisionKey = "";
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
        public string[] Images;
        public byte[] Thumbnail;
        public string Text, DisplayedQuestion;
        public bool Vertical;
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
    readonly ChatTranscript transcript;
    readonly Label state, caption;
    readonly PictureBox preview;
    readonly SoftButton send, connect, removePasted;
    readonly System.Action<string, string, string> save;
    string endpoint, model, secret = "";
    int sequence;
    string failed;
    Turn pasted;
    Preferences pendingSettings;
    bool running, automatic, closed;

    public ScreenshotChat(Preferences settings, Action capture, System.Action<string, string, string> persist)
    {
        endpoint = settings.VisionEndpoint;
        model = settings.VisionModel;
        secret = settings.VisionKey();
        save = persist;
        Text = "FlyPin · 截图问答";
        TopMost = true;
        ClientSize = new Size(520, 630);
        MinimumSize = new Size(385, 450);
        BackColor = Aurora.Night;
        ForeColor = Aurora.Light;

        var root =
            new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new Padding(12) };
        foreach (int height in new[] { 46, 28, 58, -1, 28, 47, 54, 42 })
            root.RowStyles.Add(height < 0 ? new RowStyle(SizeType.Percent, 100)
                                          : new RowStyle(SizeType.Absolute, height));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(root);
        var header = new Panel { Dock = DockStyle.Fill, Padding = new Padding(9, 4, 8, 4) };
        AuroraWindow.SkyHeader(header);
        header.Controls.Add(
            new Label { Text = "截图问答", BackColor = Color.Transparent, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                        Padding = new Padding(4, 0, 0, 0) });
        connect = new SoftButton { Name = "connection", Text = "模型连接", Width = 94, Dock = DockStyle.Right };
        header.Controls.Add(connect);
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(new Label { Text = "统一要求", Dock = DockStyle.Fill, ForeColor = Aurora.Mint,
            TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(4, 0, 0, 0) }, 0, 1);
        rules = Field("rules", true);
        rules.MaxLength = 4000;
        rules.Text = settings.ChatInstructions;
        root.Controls.Add(new JadeField(rules), 0, 2);
        state = new Label { ForeColor = Aurora.Mint, Name = "state", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                            AutoEllipsis = true };
        root.Controls.Add(state, 0, 4);
        transcript = new ChatTranscript { Dock = DockStyle.Fill, Font = Font };
        root.Controls.Add(transcript, 0, 3);
        var attachment = new Panel { Dock = DockStyle.Fill };
        preview = new PictureBox { Name = "lastImage", Dock = DockStyle.Left, Width = 64,
                                   SizeMode = PictureBoxSizeMode.Zoom };
        caption = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                              Padding = new Padding(8, 0, 0, 0) };
        attachment.Controls.Add(caption);
        attachment.Controls.Add(preview);
        var captureButton =
            new SoftButton { Name = "nextCapture", Text = "继续截图", Dock = DockStyle.Fill };
        captureButton.AccessibleDescription = string.IsNullOrEmpty(settings.CaptureKey)
            ? "开始截图" : "开始截图，快捷键 " + settings.CaptureKey;
        captureButton.Click += (s, e) => capture();
        root.Controls.Add(attachment, 0, 5);
        input = new PasteBox(PastePicture) { Name = "question", Dock = DockStyle.Fill, Multiline = true };
        input.AccessibleName = "补充问题";
        input.MaxLength = 8000;
        root.Controls.Add(new JadeField(input), 0, 6);
        removePasted = new SoftButton { Name = "removePasted", Text = "移除", Width = 64, Dock = DockStyle.Right };
        removePasted.Click += (s, e) => { pasted = null; ClearPreview(); RefreshState(); input.Focus(); };
        attachment.Controls.Add(removePasted);
        var foot = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1 };
        foreach (int width in new[] { 80, -1, 108, 92 })
            foot.ColumnStyles.Add(width < 0 ? new ColumnStyle(SizeType.Percent,100) : new ColumnStyle(SizeType.Absolute,width));
        send = new SoftButton { Name = "send", Text = "发送", Primary = true, Dock = DockStyle.Fill };
        var reset = new SoftButton { Name = "clear", Text = "新对话", Dock = DockStyle.Fill };
        foot.Controls.Add(reset, 0, 0);
        foot.Controls.Add(captureButton, 2, 0);
        foot.Controls.Add(send, 3, 0);
        root.Controls.Add(foot, 0, 7);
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

    internal void ApplyConnection(Preferences settings)
    {
        string newKey = settings.VisionKey();
        if (endpoint == settings.VisionEndpoint && model == settings.VisionModel && secret == newKey) return;
        if (running)
        {
            pendingSettings = settings;
            automatic = false;
            return;
        }
        endpoint = settings.VisionEndpoint;
        model = settings.VisionModel;
        secret = newKey;
        history.Clear();
        transcript.Clear();
        foreach (var turn in waiting) turn.DisplayedQuestion = null;
        automatic = false;
        failed = null;
        RefreshState();
    }

    sealed class PasteBox : TextBox
    {
        readonly Func<bool> pastePicture;
        internal PasteBox(Func<bool> pastePicture)
        {
            this.pastePicture = pastePicture;
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0302 && pastePicture()) return;
            base.WndProc(ref m);
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (IsPasteKey(keyData) && pastePicture()) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    static bool IsPasteKey(Keys keyData)
    {
        return keyData == (Keys.Control | Keys.V) || keyData == (Keys.Shift | Keys.Insert);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (IsPasteKey(keyData) && !rules.ContainsFocus && !input.ContainsFocus && PastePicture())
            return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    bool PastePicture()
    {
        try
        {
            using (var bitmap = Workbench.ClipboardPicture(Clipboard.GetDataObject()))
            {
                if (bitmap == null) return false;
                pasted = ImageTurn(bitmap);
                ShowPreview(bitmap, "待发图片", pasted.Images.Length);
                RefreshState();
                input.Focus();
                return true;
            }
        }
        catch (Exception ex)
        {
            state.Text = "粘贴图片失败。 " + ex.Message;
            return true;
        }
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
        var turn = ImageTurn(bitmap);
        turn.Number = ++sequence;
        if (pasted == null)
        {
            turn.Text = input.Text.Trim();
            input.Clear();
            ShowPreview(bitmap, "截图 " + turn.Number, turn.Images.Length);
        }
        waiting.Enqueue(turn);
        RefreshState();
        if (automatic) Drain();
        else input.Focus();
    }

    static Turn ImageTurn(Bitmap bitmap)
    {
        using (var thumbnail = Thumbnail(bitmap, 256))
        using (var memory = new System.IO.MemoryStream())
        {
            thumbnail.Save(memory, System.Drawing.Imaging.ImageFormat.Png);
            return new Turn { Images = Vision.EncodeAttachment(bitmap), Thumbnail = memory.ToArray(),
                              Vertical = bitmap.Height > bitmap.Width };
        }
    }

    void ShowPreview(Bitmap bitmap, string label, int tiles)
    {
        caption.Text = label + " · " + bitmap.Width + " × " + bitmap.Height + (tiles > 1 ? " · " + tiles + " 段" : "");
        var old = preview.Image;
        preview.Image = Thumbnail(bitmap, 110);
        if (old != null) old.Dispose();
    }

    static Bitmap Thumbnail(Bitmap bitmap, int limit)
    {
        var bounds = new Rectangle(Point.Empty, bitmap.Size);
        if (Math.Max(bounds.Width, bounds.Height) >= Math.Min(bounds.Width, bounds.Height) * 2.5)
        {
            bounds.Width = Math.Min(bounds.Width, bounds.Height * 4 / 3);
            bounds.Height = Math.Min(bounds.Height, bounds.Width);
        }
        double scale = Math.Min(1, limit / (double)Math.Max(bounds.Width, bounds.Height));
        int w = Math.Max(1, (int)(bounds.Width * scale)), h = Math.Max(1, (int)(bounds.Height * scale));
        var thumbnail = new Bitmap(w, h);
        using (var g = Graphics.FromImage(thumbnail))
            g.DrawImage(bitmap, new Rectangle(0, 0, w, h), bounds, GraphicsUnit.Pixel);
        return thumbnail;
    }

    void RefreshState()
    {
        state.Text = running ? "正在回答" + (waiting.Count > 1 ? " · 另有 " + (waiting.Count - 1) + " 条排队" : "…")
                     : failed != null ? failed
                     : pasted != null ? "已粘贴图片，可补充问题后发送"
                     : waiting.Count > 0
                         ? "待发送 " + waiting.Count + " 条 · " +
                               (string.IsNullOrWhiteSpace(model) ? "请先设置模型连接" : "可补充问题后发送")
                     : history.Count > 0 ? "可继续截图，也可输入文字追问"
                                         : "可继续截图，或按 Ctrl+V 粘贴图片";
        removePasted.Visible = pasted != null;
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
        pasted = null;
        transcript.Clear();
        input.Clear();
        ClearPreview();
        RefreshState();
    }

    void ClearPreview()
    {
        caption.Text = "";
        var old = preview.Image;
        preview.Image = null;
        if (old != null)
            old.Dispose();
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
        if (waiting.Count == 0 && pasted == null && text.Length == 0)
            return;
        if (pasted != null)
        {
            pasted.Text = text;
            pasted.Number = ++sequence;
            waiting.Enqueue(pasted);
            pasted = null;
            ClearPreview();
        }
        else if (waiting.Count == 0)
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
            while (waiting.Count > 0 && !closed && pendingSettings == null)
            {
                RefreshState();
                var turn = waiting.Peek();
                string question = string.IsNullOrWhiteSpace(turn.Text) ? "请回答这张截图中的问题。" : turn.Text;
                save(null, null, rules.Text);
                object user = Vision.UserMessage(question, turn.Images, turn.Vertical);
                var messages = new List<object>();
                if (!string.IsNullOrWhiteSpace(rules.Text))
                    messages.Add(new { role = "system", content = rules.Text.Trim() });
                int cost = (turn.Images == null ? 0 : turn.Images.Sum(image => image.Length)) + question.Length;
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
                    transcript.Add(ChatTranscript.Side.Question, turn.Images == null ? "追问" : "截图 " + turn.Number,
                                   question, turn.Thumbnail);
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
                transcript.Add(ChatTranscript.Side.Answer, turn.Images == null ? "回答" : "截图 " + turn.Number + " 的回答",
                               answer, null);
            }
        }
        catch (Exception ex)
        {
            if (!closed)
            {
                automatic = false;
                failed = ex is OperationCanceledException ? "请求超时，可以重试。" : ex.Message;
                transcript.Add(ChatTranscript.Side.Error, "发送失败 · 可重试", failed, null);
            }
        }
        finally
        {
            running = false;
            if (!closed && pendingSettings != null)
            {
                var settings = pendingSettings;
                pendingSettings = null;
                ApplyConnection(settings);
            }
            if (!closed)
                RefreshState();
        }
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
            pasted = null;
            var old = preview.Image;
            preview.Image = null;
            if (old != null)
                old.Dispose();
        }
        base.Dispose(disposing);
    }
}
