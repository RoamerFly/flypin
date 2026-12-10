using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class RecordingCues
{
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    static readonly Keys[] displayKeys = {
        Keys.Return, Keys.Escape, Keys.Tab, Keys.Space, Keys.Left, Keys.Right, Keys.Up, Keys.Down,
        Keys.Home, Keys.End, Keys.PageUp, Keys.PageDown, Keys.Delete, Keys.Back,
        Keys.F1, Keys.F2, Keys.F3, Keys.F4, Keys.F5, Keys.F6, Keys.F7, Keys.F8, Keys.F9, Keys.F10, Keys.F11, Keys.F12,
        Keys.A, Keys.C, Keys.V, Keys.X, Keys.Z, Keys.Y, Keys.S, Keys.F
    };
    readonly HashSet<Keys> held = new HashSet<Keys>();
    readonly Stopwatch clock = Stopwatch.StartNew();
    Point? click;
    long clickEnd, shortcutEnd;
    string shortcut;
    bool rightButton;

    static bool Down(Keys key) { return (GetAsyncKeyState((int)key) & 0x8000) != 0; }
    internal bool Active { get { return click.HasValue || shortcut != null; } }

    internal void Prime()
    {
        held.Clear();
        foreach (var key in displayKeys)
            if (Down(key)) held.Add(key);
        if (Down(Keys.LButton)) held.Add(Keys.LButton);
        if (Down(Keys.RButton)) held.Add(Keys.RButton);
    }

    bool Press(Keys key)
    {
        if (Down(key)) return held.Add(key);
        held.Remove(key);
        return false;
    }

    internal bool Sample(Rectangle area)
    {
        bool changed = Expire();
        var cursor = Cursor.Position;
        bool left = Press(Keys.LButton), right = Press(Keys.RButton);
        if (area.Contains(cursor) && (left || right))
        {
            Click(new Point(cursor.X - area.X, cursor.Y - area.Y), right);
            changed = true;
        }
        bool foreground = Desktop.Bounds(GetForegroundWindow()).IntersectsWith(area);
        bool control = Down(Keys.ControlKey), shift = Down(Keys.ShiftKey), alt = Down(Keys.Menu);
        foreach (var key in displayKeys)
        {
            if (!Press(key) || !foreground) continue;
            var label = KeyLabel(key, control, shift, alt);
            if (label == null) continue;
            Shortcut(label);
            changed = true;
        }
        return changed;
    }

    internal static string KeyLabel(Keys key, bool control, bool shift, bool alt)
    {
        if (key >= Keys.A && key <= Keys.Z && (!control || alt || Array.IndexOf(displayKeys,key) < 0)) return null;
        if (key == Keys.Space && !control && !alt) return null;
        string name;
        switch (key)
        {
        case Keys.Return: name = "Enter"; break;
        case Keys.Escape: name = "Esc"; break;
        case Keys.Back: name = "Backspace"; break;
        case Keys.PageUp: name = "Page Up"; break;
        case Keys.PageDown: name = "Page Down"; break;
        default: name = key.ToString(); break;
        }
        return (control ? "Ctrl + " : "") + (shift ? "Shift + " : "") + (alt ? "Alt + " : "") + name;
    }

    internal void Click(Point point, bool right)
    {
        click = point;
        clickEnd = clock.ElapsedMilliseconds + 520;
        rightButton = right;
    }

    internal void Shortcut(string label)
    {
        shortcut = label;
        shortcutEnd = clock.ElapsedMilliseconds + 1250;
    }

    bool Expire()
    {
        bool dirty = false;
        if (click.HasValue && clock.ElapsedMilliseconds >= clickEnd) { click = null; dirty = true; }
        if (shortcut != null && clock.ElapsedMilliseconds >= shortcutEnd) { shortcut = null; dirty = true; }
        return dirty;
    }
    internal void Clear() { click = null; shortcut = null; }

    internal void Paint(Graphics g, Size size, Font font)
    {
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if (click.HasValue)
        {
            var p = click.Value;
            using (var pen = new Pen(rightButton ? Color.Gold : Aurora.OverlayMint, 3))
                g.DrawEllipse(pen, p.X-15,p.Y-15,30,30);
        }
        if (shortcut == null || size.Width < 54 || size.Height < 42) return;
        var text = g.MeasureString(shortcut,font);
        int width = Math.Min(size.Width-16, (int)Math.Ceiling(text.Width)+24);
        var box = new Rectangle((size.Width-width)/2, size.Height-39, width, 29);
        using(var shape = Aurora.Rounded(box,10))
        using(var background = new SolidBrush(Color.FromArgb(232,9,42,41)))
        using(var outline = new Pen(Aurora.OverlayMint))
        using(var format = new StringFormat { Alignment=StringAlignment.Center, LineAlignment=StringAlignment.Center,
            FormatFlags=StringFormatFlags.NoWrap, Trimming=StringTrimming.EllipsisCharacter })
        {
            g.FillPath(background,shape);
            g.DrawPath(outline,shape);
            g.DrawString(shortcut,font,Brushes.White,box,format);
        }
    }
}
