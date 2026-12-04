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
        bool follow = bubbles.Count == 0 || bubbles[bubbles.Count-1].Bottom <= ClientSize.Height + 36;
        var bubble = new Bubble(side, label, text, thumbnail, Font);
        bubbles.Add(bubble);
        Controls.Add(bubble);
        Arrange();
        if (follow) ScrollControlIntoView(bubble);
    }

    internal void Clear()
    {
        arranging = true;
        try
        {
            foreach (var item in bubbles) item.Dispose();
            bubbles.Clear();
            AutoScrollMinSize = Size.Empty;
            AutoScrollPosition = Point.Empty;
        }
        finally { arranging = false; }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Arrange();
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
        readonly Color fill;
        internal readonly Side Kind;
        internal string Caption { get { return label.Text; } }
        internal string Body { get { return content.Text.Replace("\r\n", "\n"); } }

        internal Bubble(Side kind, string title, string text, byte[] thumbnail, Font font)
        {
            Kind = kind;
            Name = kind == Side.Question ? "questionBubble" : kind == Side.Answer ? "answerBubble" : "errorBubble";
            AccessibleName = title;
            fill = kind == Side.Question ? Color.FromArgb(19, 80, 69) :
                   kind == Side.Answer ? Color.FromArgb(20, 57, 61) : Color.FromArgb(72, 44, 43);
            Font = font;
            DoubleBuffered = true;
            label = new Label { Text = title, ForeColor = kind == Side.Error ? Color.PeachPuff : Aurora.Mint,
                BackColor = fill, TextAlign = ContentAlignment.MiddleLeft };
            content = new TextBox { ReadOnly = true, Multiline = true, WordWrap = true,
                Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n"), BackColor = fill, ForeColor = Aurora.Light,
                BorderStyle = BorderStyle.None, AccessibleName = title };
            Controls.Add(label);
            Controls.Add(content);
            if (thumbnail != null)
            {
                using (var bytes = new System.IO.MemoryStream(thumbnail))
                using (var decoded = Image.FromStream(bytes))
                    image = new PictureBox { Name = "screenshotThumbnail", Image = new Bitmap(decoded),
                        BackColor = fill, SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "已发送截图预览" };
                Controls.Add(image);
            }
        }

        internal int Fit(int available)
        {
            const int pad = 12;
            const TextFormatFlags measure = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl;
            int cap = Math.Max(125, (int)(available * (Kind == Side.Question ? .83 : .91)));
            int natural = TextRenderer.MeasureText(content.Text, Font).Width + pad*2 + 6;
            if (image != null) natural = Math.Max(natural, image.Image.Width + pad*2);
            Width = Math.Min(cap, Math.Max(142, natural));
            label.SetBounds(pad, 6, Width - pad*2, Font.Height + 6);
            int y = label.Bottom + 5;
            if (image != null)
            {
                double zoom = Math.Min(1, (Width - pad*2) / (double)image.Image.Width);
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
            using (var brush = new SolidBrush(fill))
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
