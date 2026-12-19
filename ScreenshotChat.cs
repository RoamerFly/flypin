using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal partial class Workbench
{
    ScreenshotChat chat, preparedChat;
    bool preparedDark;

    ScreenshotChat CreateChatWindow()
    {
        return new ScreenshotChat(() => Run(CaptureNew), WriteChatSettings) { Icon = Icon, FullscreenActive=KeepFullscreenFocus };
    }

    void PrepareChatWindow()
    {
        // Build only the hidden shell after tray setup. Read the current settings/key on first use.
        if (IsDisposed || Disposing || chat != null || preparedChat != null) return;
        try
        {
            preparedDark = Aurora.IsDark;
            preparedChat = CreateChatWindow();
            PrepareHandles(preparedChat);
        }
        catch (Exception ex)
        {
            if (preparedChat != null) preparedChat.Dispose();
            preparedChat = null;
            System.Diagnostics.Trace.WriteLine(ex.GetType().Name);
        }
    }

    static void PrepareHandles(Control control)
    {
        if (!control.IsHandleCreated) { var handle = control.Handle; }
        foreach (Control child in control.Controls) PrepareHandles(child);
    }

    void AskScreenshot(Bitmap image)
    {
        ShowChatWindow().Attach(image);
    }

    void AskCapture(Review fresh, Rectangle bounds, bool saveHistory, bool remember)
    {
        try
        {
            var window = ShowChatWindow();
            using (var rendered = fresh.After != null || fresh.Info.Marks.Count != 0 ? fresh.Image(true) : null)
                window.Attach(rendered ?? fresh.Before);
        }
        catch
        {
            fresh.Dispose();
            throw;
        }
        // Attach owns a separate pixel buffer. Only the history writer touches fresh from here.
        SaveQuestionHistory(fresh, bounds, saveHistory, remember);
    }

    async void SaveQuestionHistory(Review fresh, Rectangle bounds, bool saveHistory, bool remember)
    {
        int limit = prefs.HistoryLimit;
        try
        {
            if (remember) RegionHistory.Remember(bounds, prefs.RegionHistoryLimit);
        }
        catch (Exception ex) { status.Text = "选区位置保存失败：" + ex.Message; }
        try
        {
            using (fresh)
                if (saveHistory && limit > 0)
                    await Task.Run(() => CaptureLibrary.Add(fresh, limit, CaptureLibrary.Folder));
        }
        catch (Exception ex)
        {
            if (!IsDisposed) status.Text = "截图已送入问答，历史保存失败：" + ex.Message;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr window, int command);

    ScreenshotChat ShowChatWindow()
    {
        if (chat == null || chat.IsDisposed || chat.Disposing)
        {
            if (preparedChat != null && preparedDark != Aurora.IsDark) preparedChat.Dispose();
            var window = preparedChat != null && !preparedChat.IsDisposed ? preparedChat : CreateChatWindow();
            preparedChat = null;
            try { window.InitializeSession(prefs); }
            catch { window.Dispose(); throw; }
            chat = window;
            chat.FormClosed += (s, e) => { if (chat == s) chat = null; };
            chat.StartPosition = FormStartPosition.Manual;
        }
        chat.Passive = KeepFullscreenFocus();
        if (chat.WindowState == FormWindowState.Minimized)
        {
            if (chat.Passive) ShowWindow(chat.Handle, 4); // SW_SHOWNOACTIVATE
            else chat.WindowState = FormWindowState.Normal;
        }
        var title = new Rectangle(chat.Location, new Size(chat.Width, SystemInformation.CaptionHeight));
        if (!chat.Visible || !Screen.AllScreens.Any(screen => screen.WorkingArea.IntersectsWith(title)))
        {
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            chat.Bounds = new Rectangle(area.Right - Math.Min(chat.Width, area.Width), area.Top,
                                        Math.Min(chat.Width, area.Width), Math.Min(chat.Height, area.Height));
        }
        if (!chat.Visible) chat.Show();
        // A launcher can supply SW_HIDE for the first native ShowWindow call.
        // In that case WinForms Visible is true while the HWND is still hidden.
        if (chat.Passive) RaiseWithoutFocus(chat);
        else
        {
            if (!Desktop.IsWindowVisible(chat.Handle)) ShowWindow(chat.Handle, 5); // SW_SHOW
            chat.BringToFront();
            chat.Activate();
        }
        chat.Update();
        return chat;
    }
    void SaveChatSettings(string endpoint, string model, string instructions)
    {
        WriteChatSettings(endpoint,model,instructions,null);
    }
    void WriteChatSettings(string endpoint,string model,string instructions,string key)
    {
        endpoint = endpoint ?? prefs.VisionEndpoint;
        model = model ?? prefs.VisionModel;
        if (prefs.VisionEndpoint == endpoint && prefs.VisionModel == model && prefs.ChatInstructions == instructions &&
            (key==null || key==prefs.VisionKey()))
            return;
        var next = prefs.Copy();
        if (next.VisionEndpoint != endpoint) next.ProtectedVisionKey = "";
        next.VisionEndpoint = endpoint;
        next.VisionModel = model;
        if (key!=null) next.SaveVisionKey(key);
        next.ChatInstructions = instructions;
        next.Write(Preferences.FilePath);
        prefs = next;
    }
}

internal sealed class ScreenshotChat : AuroraWindow
{
    internal Func<bool> FullscreenActive;
    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="GetWindowLongW")]
    static extern int WindowStyle(IntPtr h,int index);
    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="SetWindowLongW")]
    static extern int WindowStyle(IntPtr h,int index,int style);
    bool passive;
    internal bool Passive
    {
        get { return passive; }
        set
        {
            if (passive==value) return;
            passive=value;
            const int noActivate=0x08000000;
            int style=WindowStyle(Handle,-20);
            WindowStyle(Handle,-20,value ? style|noActivate : style & ~noActivate);
            foreach(var b in new[]{latest,connect,send,captureButton,reset,removePasted,pasteButton})
                b.KeepMouseFocus(value);
            pasteButton.Visible=value;
        }
    }
    protected override bool ShowWithoutActivation { get { return Passive; } }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg==0x21 && FullscreenActive!=null)
        {
            Passive=FullscreenActive();
            if (Passive)
            {
                var hit=Control.FromHandle(Desktop.WindowFromPoint(Cursor.Position));
                // Native edit controls focus themselves on mouse down, even with MA_NOACTIVATE.
                if (hit is TextBoxBase || hit is JadeField)
                {
                    state.Text="全屏中可粘贴追问，退出全屏后可直接输入";
                    m.Result=(IntPtr)4;
                }
                else m.Result=(IntPtr)3;
                return;
            }
        }
        base.WndProc(ref m);
    }

    sealed class Turn
    {
        public Task Preparation;
        public string PreparationError;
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
    readonly SoftButton send, connect, removePasted, latest, captureButton, reset, pasteButton;
    DateTime confirmClear;
    readonly System.Action<string, string, string, string> save;
    string endpoint, model, secret = "";
    int sequence;
    string failed;
    Turn pasted;
    Preferences pendingSettings;
    bool running, closed;

    public ScreenshotChat(Action capture, System.Action<string, string, string, string> persist)
    {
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
        root.Controls.Add(new JadeField(rules), 0, 2);
        state = new Label { ForeColor = Aurora.Mint, Name = "state", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                            AutoEllipsis = true };
        var statusRow=new Panel { Dock=DockStyle.Fill, Margin=new Padding(3,0,3,0) };
        latest=new SoftButton { Name="latestAnswer", Text="最新回答", Dock=DockStyle.Right, Width=95, Visible=false };
        statusRow.Controls.Add(state);
        statusRow.Controls.Add(latest);
        root.Controls.Add(statusRow, 0, 4);
        transcript = new ChatTranscript { Dock = DockStyle.Fill, Font = Font };
        latest.Click+=(s,e)=>transcript.ShowLatest();
        root.Controls.Add(transcript, 0, 3);
        var attachment = new Panel { Dock = DockStyle.Fill };
        preview = new PictureBox { Name = "lastImage", Dock = DockStyle.Left, Width = 64,
                                   SizeMode = PictureBoxSizeMode.Zoom };
        caption = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                              Padding = new Padding(8, 0, 0, 0) };
        attachment.Controls.Add(caption);
        attachment.Controls.Add(preview);
        captureButton =
            new SoftButton { Name = "nextCapture", Text = "继续截图", Dock = DockStyle.Fill };
        captureButton.Click += (s, e) => capture();
        root.Controls.Add(attachment, 0, 5);
        input = new PasteBox(PastePicture) { Name = "question", Dock = DockStyle.Fill, Multiline = true };
        input.AccessibleName = "补充问题";
        input.MaxLength = 8000;
        root.Controls.Add(new JadeField(input), 0, 6);
        removePasted = new SoftButton { Name = "removePasted", Text = "移除", Width = 64, Dock = DockStyle.Right };
        removePasted.Click += (s, e) => { pasted = null; ClearPreview(); RefreshState(); if(!Passive) input.Focus(); };
        attachment.Controls.Add(removePasted);
        var foot = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1 };
        foreach (int width in new[] { 80, -1, 108, 92 })
            foot.ColumnStyles.Add(width < 0 ? new ColumnStyle(SizeType.Percent,100) : new ColumnStyle(SizeType.Absolute,width));
        send = new SoftButton { Name = "send", Text = "发送", Primary = true, Dock = DockStyle.Fill };
        reset = new SoftButton { Name = "clear", Text = "新对话", Dock = DockStyle.Fill };
        pasteButton = new SoftButton { Name="pasteDraft", Text="粘贴", Visible=false, Dock=DockStyle.Fill };
        pasteButton.Click += (s,e) =>
        {
            try
            {
                if (Clipboard.ContainsText()) input.AppendText(Clipboard.GetText());
                else if (!PastePicture()) state.Text="剪贴板没有文字或图片";
            }
            catch (Exception ex) { state.Text=ex.Message; }
        };
        foot.Controls.Add(pasteButton,1,0);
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
        connect.Click += (s, e) =>
        {
            bool pendingCapture = waiting.Count > 0 && failed == null && NeedsConnection;
            Configure();
            if (pendingCapture && !NeedsConnection) Drain();
        };
        reset.Click += (s, e) =>
        {
            if (running)
            {
                state.Text = "请在当前回答完成后新建对话。";
                return;
            }
            if (waiting.Count > 0 || history.Count > 0)
            {
                if (Passive)
                {
                    if (DateTime.UtcNow>confirmClear)
                    {
                        confirmClear=DateTime.UtcNow.AddSeconds(3);
                        state.Text="3 秒内再点一次新对话，确认清空";
                        return;
                    }
                    confirmClear=DateTime.MinValue;
                }
                else if (JadeDialog.Show(this, "清空本次问答和待发截图？", "新对话", MessageBoxButtons.OKCancel) != DialogResult.OK)
                    return;
            }
            Reset();
        };
        FormClosing += (s, e) =>
        {
            try
            {
                save(null, null, rules.Text, null);
            }
            catch (Exception ex)
            {
                JadeDialog.Show(this, ex.Message, "统一要求保存失败");
            }
        };
    }

    internal void InitializeSession(Preferences settings)
    {
        endpoint = settings.VisionEndpoint;
        model = settings.VisionModel;
        secret = settings.VisionKey();
        rules.Text = settings.ChatInstructions;
        captureButton.AccessibleDescription = string.IsNullOrEmpty(settings.CaptureKey)
            ? "开始截图" : "开始截图，快捷键 " + settings.CaptureKey;
        RefreshState();
    }

    internal void ApplyConnection(Preferences settings)
    {
        string newKey = settings.VisionKey();
        if (endpoint == settings.VisionEndpoint && model == settings.VisionModel && secret == newKey) return;
        if (running)
        {
            pendingSettings = settings;
            return;
        }
        endpoint = settings.VisionEndpoint;
        model = settings.VisionModel;
        secret = newKey;
        history.Clear();
        transcript.Clear();
        foreach (var turn in waiting) turn.DisplayedQuestion = null;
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
                pasted = ImageTurn(bitmap, "待发图片");
                RefreshState();
                if(!Passive) input.Focus();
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
        var turn = ImageTurn(bitmap, pasted == null ? "截图 " + (sequence + 1) : null);
        turn.Number = ++sequence;
        // Only the selected capture and shared instructions belong to this turn.
        // Typed text and clipboard attachments stay local until the user submits them.
        waiting.Enqueue(turn);
        if (!running && failed == null && !NeedsConnection) Drain();
        else RefreshState();
        if (!Passive) input.Focus();
    }

    Turn ImageTurn(Bitmap bitmap, string label)
    {
        var turn = new Turn { Vertical = bitmap.Height > bitmap.Width };
        if (label != null)
        {
            var old = preview.Image;
            preview.Image = Thumbnail(bitmap, 110);
            if (old != null) old.Dispose();
            caption.Text = label + " · " + bitmap.Width + " × " + bitmap.Height;
        }
        // The caller may dispose or archive the source as soon as Attach returns.
        var copy = bitmap.Clone(new Rectangle(Point.Empty, bitmap.Size), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        turn.Preparation = PrepareImage(turn, copy, label == null ? null : preview.Image);
        return turn;
    }

    async Task PrepareImage(Turn turn, Bitmap copy, Image displayed)
    {
        try
        {
            await Task.Run(() =>
            {
                using (copy)
                using (var thumbnail = Thumbnail(copy, 256))
                using (var memory = new System.IO.MemoryStream())
                {
                    thumbnail.Save(memory, System.Drawing.Imaging.ImageFormat.Png);
                    turn.Thumbnail = memory.ToArray();
                    turn.Images = Vision.EncodeAttachment(copy);
                }
            });
            if (!closed && displayed != null && preview.Image == displayed && turn.Images.Length > 1)
                caption.Text += " · " + turn.Images.Length + " 段";
        }
        catch (Exception ex)
        {
            turn.PreparationError = "图片处理失败，请重新截图或粘贴。" + ex.Message;
            if (!closed && displayed != null && preview.Image == displayed) state.Text = turn.PreparationError;
        }
    }

    static Bitmap Thumbnail(Bitmap bitmap, int limit)
    {
        var bounds = new Rectangle(Point.Empty, bitmap.Size);
        if (Math.Max(bounds.Width, bounds.Height) >= Math.Min(bounds.Width, bounds.Height) * 5.0)
        {
            bounds.Width = Math.Min(bounds.Width, bounds.Height * 4 / 3);
            bounds.Height = Math.Min(bounds.Height, bounds.Width);
        }
        double scale = Math.Min(1, limit / (double)Math.Max(bounds.Width, bounds.Height));
        int w = Math.Max(1, (int)Math.Round(bounds.Width * scale)), h = Math.Max(1, (int)Math.Round(bounds.Height * scale));
        var thumbnail = new Bitmap(w, h);
        using (var g = Graphics.FromImage(thumbnail))
            g.DrawImage(bitmap, new Rectangle(0, 0, w, h), bounds, GraphicsUnit.Pixel);
        return thumbnail;
    }

    bool NeedsConnection { get { return VisionConnection.NeedsConnection(endpoint, model, secret); } }

    void RefreshState()
    {
        state.Text = running ? "正在回答" + (waiting.Count > 1 ? " · 另有 " + (waiting.Count - 1) + " 条排队" : "…")
                     : failed != null ? failed
                     : pasted != null ? "已粘贴图片，可补充问题后发送"
                     : waiting.Count > 0
                         ? "待发送 " + waiting.Count + " 条 · " +
                               (NeedsConnection ? "请设置模型连接，连接后自动发送" : "点发送继续")
                     : history.Count > 0 ? "可继续截图，也可输入文字追问"
                                         : "可继续截图，或按 Ctrl+V 粘贴图片";
        latest.Visible=history.Count>0 || running || failed!=null;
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
        if (Passive) { state.Text="请退出全屏后设置模型连接"; return; }
        using (var form = new AuroraWindow { Banner = "模型连接", Text = "问答模型连接", ClientSize = new Size(500, 365),
                                     FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false,
                                     MaximizeBox = false, StartPosition = FormStartPosition.CenterParent,
                                     BackColor = Aurora.Night, ForeColor = Aurora.Light, Font = Font, Icon = Icon })
        {
            var connection=new VisionConnection(endpoint,model,secret) { Left=12, Top=10, Width=476 };
            var remember=new CheckBox { Name="rememberVision",Text="保存到本机设置",AutoSize=true,Left=16,
                ForeColor=Aurora.Light };
            var help=new Label { ForeColor=Aurora.Muted,Left=16,Width=464,Height=35 };
            var apply=new SoftButton { Text="使用此连接",Width=132,Height=36,Left=352,Primary=true };
            Action layout=()=>{
                remember.Top=connection.Bottom+15;
                apply.Top=connection.Bottom+7;
                help.Top=apply.Bottom+6;
                help.Text=remember.Checked ? "保存后将替换当前问答配置，密钥由 Windows 账户加密。" :
                    "仅用于本次问答，关闭浮窗后仍使用原设置。";
                form.ClientSize=new Size(500,help.Bottom+4);
            };
            remember.CheckedChanged+=(s,e)=>layout();
            connection.Changed+=layout;
            layout();
            form.Controls.AddRange(new Control[]{connection,remember,help,apply});
            apply.Click += (s, e) =>
            {
                try
                {
                    connection.ValidateInput();
                    var next = connection.Endpoint;
                    bool changed = next!=endpoint || connection.Model!=model || connection.Key!=secret;
                    if (changed && history.Count > 0 &&
                        JadeDialog.Show(form, "切换连接将开启新的对话上下文，保留待发截图。", "切换模型",
                                        MessageBoxButtons.OKCancel) != DialogResult.OK)
                        return;
                    if (remember.Checked) save(next,connection.Model,rules.Text,connection.Key);
                    else save(null,null,rules.Text,null);
                    if (changed && history.Count > 0)
                    {
                        history.Clear();
                        transcript.Clear();
                        foreach (var turn in waiting)
                            turn.DisplayedQuestion = null;
                    }
                    endpoint = next;
                    model = connection.Model;
                    secret = connection.Key;
                    failed = null;
                    form.DialogResult = DialogResult.OK;
                }
                catch (Exception ex)
                {
                    help.Text = ex.Message;
                }
            };

            form.AcceptButton = apply;
            form.ShowDialog(this);
        }
        RefreshState();
    }

    void Submit()
    {
        if (running)
            return;
        if (NeedsConnection)
        {
            Configure();
            if (NeedsConnection)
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
        Drain();
    }

    async Task<string> ReadReply(List<object> messages)
    {
        var cancel=lifetime.Token;
        var buffered=new StringBuilder();
        var request=Task.Run(()=>Vision.Complete(endpoint,model,secret,messages,cancel,
            part=>{ lock(buffered) buffered.Append(part); }),cancel);
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        int shown=0, lastSecond=-1;
        while(!request.IsCompleted)
        {
            await Task.WhenAny(request,Task.Delay(35,cancel));
            if(closed || request.IsCompleted) break;
            bool wasWaiting=shown==0;
            string frame=null;
            lock(buffered)
            {
                if(buffered.Length>shown)
                {
                    int count=Math.Min(buffered.Length-shown,Math.Max(2,(buffered.Length-shown+3)/4));
                    shown+=count;
                    if(char.IsHighSurrogate(buffered[shown-1])) shown--;
                    frame=buffered.ToString(0,shown);
                }
            }
            if(frame!=null) transcript.UpdateReply(frame,false);
            int seconds=(int)elapsed.Elapsed.TotalSeconds;
            if(seconds!=lastSecond || (frame!=null && wasWaiting))
            {
                lastSecond=seconds;
                state.Text=(shown==0 ? "等待模型回复" : "正在生成回答")+" · "+seconds+" 秒"+
                    (waiting.Count>1 ? " · 另有 "+(waiting.Count-1)+" 条排队" : "");
            }
        }
        string answer=await request;
        // Bound the animation tail even if the provider buffered its entire reply.
        int step=Math.Max(2,(answer.Length-shown+11)/12);
        while(!closed && shown+step<answer.Length)
        {
            shown+=step;
            if(char.IsHighSurrogate(answer[shown-1])) shown++;
            transcript.UpdateReply(answer.Substring(0,shown),false);
            await Task.Delay(28,cancel);
        }
        if(!closed) transcript.UpdateReply(answer,true);
        return answer;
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
                if (turn.Preparation != null)
                {
                    if (!turn.Preparation.IsCompleted) state.Text = "正在准备截图…";
                    await turn.Preparation;
                    if (closed) return;
                    turn.Preparation = null;
                    if (turn.PreparationError != null)
                    {
                        waiting.Dequeue();
                        transcript.Add(ChatTranscript.Side.Error, "截图 " + turn.Number, turn.PreparationError, null);
                        continue;
                    }
                }
                string question = string.IsNullOrWhiteSpace(turn.Text) ? "请回答这张截图中的问题。" : turn.Text;
                save(null, null, rules.Text, null);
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
                transcript.BeginReply(turn.Images == null ? "回答" : "截图 " + turn.Number + " 的回答");
                string answer = await ReadReply(messages);
                if (closed)
                    return;
                waiting.Dequeue();
                if (first > 0)
                    history.RemoveRange(0, first);
                history.Add(new Exchange { User = user, Answer = new { role = "assistant", content = answer },
                                           Size = cost + answer.Length });
            }
        }
        catch (Exception ex)
        {
            if (!closed)
            {
                failed = ex is OperationCanceledException ? "请求超时，可以重试。" : ex.Message;
                transcript.InterruptReply();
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
