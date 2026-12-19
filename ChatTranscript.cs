using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed class ChatTranscript : Panel
{
    internal enum Side { Question, Answer, Error }
    readonly List<Bubble> bubbles = new List<Bubble>();
    bool arranging;
    bool follow=true;
    Bubble activeReply;

    internal void BeginReply(string title)
    {
        Add(Side.Answer,title,"正在等待模型回复…",null);
        activeReply=bubbles[bubbles.Count-1];
    }
    internal void UpdateReply(string text,bool complete)
    {
        if(activeReply==null) return;
        activeReply.SetBody(text);
        if(complete) activeReply=null;
        Arrange();
        if(follow) ShowLatest();
    }
    internal void InterruptReply()
    {
        if(activeReply==null) return;
        var item=activeReply;
        activeReply=null;
        if(item.Body=="正在等待模型回复…")
        {
            bubbles.Remove(item);
            item.Dispose();
        }
        else item.MarkIncomplete();
    }
    internal void ShowLatest()
    {
        follow=true;
        if(bubbles.Count==0 || !IsHandleCreated) return;
        // AutoScrollMinSize may change during OnLayout after WinForms measured the scroll range.
        if(DisplayRectangle.Height!=Math.Max(ClientSize.Height,AutoScrollMinSize.Height)) PerformLayout();
        var latest=bubbles[bubbles.Count-1];
        int start=latest.Top-AutoScrollPosition.Y-6;
        int target=Math.Max(0,Math.Min(start,AutoScrollMinSize.Height-ClientSize.Height));
        if(-AutoScrollPosition.Y!=target) AutoScrollPosition=new Point(0,target);
    }
    protected override void OnScroll(ScrollEventArgs e)
    {
        base.OnScroll(e);
        if(!arranging) follow=e.NewValue+ClientSize.Height>=AutoScrollMinSize.Height-6;
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        follow=ClientSize.Height-AutoScrollPosition.Y>=AutoScrollMinSize.Height-6;
    }

    internal ChatTranscript()
    {
        Name = "conversation";
        AccessibleName = "问答消息";
        AutoScroll = true;
        BackColor = Aurora.Night;
        DoubleBuffered = true;
        AuroraWindow.DarkScrollbars(this);
    }

    public override string Text
    {
        get { return string.Concat(bubbles.Select(b => b.Caption + "\n" + b.Body + "\n\n")); }
        set { base.Text = value; }
    }

    internal void Add(Side side, string label, string text, byte[] thumbnail)
    {
        var bubble = new Bubble(side, label, text, thumbnail, Font);
        bubbles.Add(bubble);
        Controls.Add(bubble);
        Arrange();
        ShowLatest();
    }

    internal void Clear()
    {
        arranging = true;
        try
        {
            foreach (var item in bubbles) item.Dispose();
            bubbles.Clear();
            activeReply=null;
            follow=true;
            AutoScrollMinSize = Size.Empty;
            AutoScrollPosition = Point.Empty;
        }
        finally { arranging = false; }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Arrange();
        if (!arranging && bubbles!=null && follow) ShowLatest();
    }
    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        Arrange();
    }
    void Arrange()
    {
        if (arranging || bubbles == null) return;
        arranging = true;
        try
        {
            int width = Math.Max(135, ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 26);
            int top = 12;
            foreach (var bubble in bubbles)
            {
                int cardWidth = bubble.Fit(width);
                bubble.Left = 12 + (bubble.Kind == Side.Question ? width - cardWidth : 0);
                bubble.Top = top + AutoScrollPosition.Y;
                top += bubble.Height + 10;
            }
            AutoScrollMinSize = new Size(0, top);
        }
        finally { arranging = false; }
    }

    sealed class Bubble : Panel
    {
        readonly Label label;
        readonly TextBox content;
        readonly PictureBox image;
        Color Fill { get { return Kind==Side.Question ? Aurora.ChatQuestion : Kind==Side.Answer ? Aurora.Field : Aurora.ErrorSurface; } }
        internal readonly Side Kind;
        internal string Caption { get { return label.Text; } }
        internal string Body { get { return content.Text.Replace("\r\n", "\n"); } }

        internal Bubble(Side kind, string title, string text, byte[] thumbnail, Font font)
        {
            Kind = kind;
            Name = kind == Side.Question ? "questionBubble" : kind == Side.Answer ? "answerBubble" : "errorBubble";
            AccessibleName = title;
            Font = font;
            DoubleBuffered = true;
            label = new Label { Text = title, ForeColor = kind == Side.Error ? Aurora.ErrorInk : Aurora.Mint,
                BackColor = Fill, TextAlign = ContentAlignment.MiddleLeft };
            content = new TextBox { ReadOnly = true, Multiline = true, WordWrap = true,
                Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n"), BackColor = Fill, ForeColor = Aurora.Light,
                BorderStyle = BorderStyle.None, AccessibleName = title };
            Controls.Add(label);
            Controls.Add(content);
            if (thumbnail != null)
            {
                using (var bytes = new System.IO.MemoryStream(thumbnail))
                using (var decoded = Image.FromStream(bytes))
                    image = new PictureBox { Name = "screenshotThumbnail", Image = new Bitmap(decoded),
                        BackColor = Fill, SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "已发送截图预览" };
                Controls.Add(image);
            }
        }

        int fittedWidth;
        internal void SetBody(string text)
        {
            var next=text.Replace("\r\n","\n").Replace("\n","\r\n");
            if(content.Text==next) return;
            fittedWidth=0;
            content.Text=next;
        }
        internal void MarkIncomplete() { label.Text+="（未完成）"; }
        internal int Fit(int available)
        {
            if(fittedWidth==available) return Width;
            fittedWidth=available;
            const int pad = 12;
            const TextFormatFlags measure = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl;
            int cap = Math.Max(125, (int)(available * (Kind == Side.Question ? .83 : .91)));
            int natural = TextRenderer.MeasureText(content.Text, Font).Width + pad*2 + 6;
            if (image != null) natural = Math.Max(natural, image.Image.Width + pad*2);
            Width = Kind==Side.Answer ? cap : Math.Min(cap, Math.Max(142, natural));
            label.SetBounds(pad, 6, Width - pad*2, Font.Height + 6);
            int y = label.Bottom + 5;
            if (image != null)
            {
                double zoom = Math.Min(1, Math.Min(128d/image.Image.Height,(Width - pad*2) / (double)image.Image.Width));
                image.SetBounds(pad, y, (int)(image.Image.Width*zoom), Math.Max(16, (int)(image.Image.Height*zoom)));
                y = image.Bottom + 8;
            }
            int textWidth = Width - pad*2;
            int needed = TextRenderer.MeasureText(content.Text, Font, new Size(textWidth - 5, int.MaxValue), measure).Height
                + Font.Height;
            content.ScrollBars = needed > 540 ? ScrollBars.Vertical : ScrollBars.None;
            content.SetBounds(pad, y, textWidth, Math.Min(540, Math.Max(Font.Height + 3, needed)));
            Height = content.Bottom + 5;
            return Width;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var shape = Aurora.Rounded(new Rectangle(1, 1, Width - 2, Height - 2), 14))
            using (var brush = new SolidBrush(Fill))
            using (var edge = new Pen(Aurora.Edge))
            {
                e.Graphics.FillPath(brush, shape);
                e.Graphics.DrawPath(edge, shape);
            }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && image != null && image.Image != null) image.Image.Dispose();
            base.Dispose(disposing);
        }
    }
}
