using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class Pin
{
    bool shadowEnabled = true;
    string customTitle;
    internal bool Discard { get; private set; }
    internal Func<bool> IsSolo;
    internal Action<ToolStripMenuItem> FillGroups;
    internal Action<Bitmap, string> Translation;

    PinGlow glow;
    void ToggleShadow()
    {
        shadowEnabled = !shadowEnabled;
        SyncGlow();
    }

    void SyncGlow()
    {
        if (!shadowEnabled || !Visible || !IsHandleCreated || Disposing || IsDisposed || WindowState == FormWindowState.Minimized)
        {
            ReleaseGlow();
            return;
        }
        if (glow == null) glow = new PinGlow();
        glow.Update(this);
    }

    void ReleaseGlow()
    {
        if (glow != null) { glow.Dispose(); glow = null; }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        ReleaseGlow();
        base.OnHandleDestroyed(e);
    }

    ToolStripMenuItem Submenu(string label)
    {
        var item = new ToolStripMenuItem(label);
        menu.Items.Add(item);
        item.DropDown.Renderer = menu.Renderer;
        return item;
    }

    void RenamePin()
    {
        var title = JadeDialog.Ask(this, "设置标题", "贴图标题", Text).Trim();
        if (title.Length > 0) Text = customTitle = title;
    }

    void DestroyPin()
    {
        if (JadeDialog.Show(this, "销毁后无法恢复这张贴图。继续吗？", "销毁贴图",
                            MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        Discard = true;
        try { Close(); }
        finally { if (!IsDisposed) Discard = false; }
    }

    Bitmap PinInput()
    {
        return live != null ? live.CaptureFrame() : Source.Clone(View, PixelFormat.Format32bppArgb);
    }

    void TranslatePin(string language)
    {
        if (CanRecognize && Translation != null) Translation(PinInput(), language);
    }

    void ReadPinCode()
    {
        using (var image = PinInput())
        {
            var value = Workbench.DecodeCode(image);
            if (string.IsNullOrEmpty(value)) JadeDialog.Show(this, "未识别到二维码或条码。", "识别");
            else if (JadeDialog.Show(this, value + "\n\n复制识别结果？", "识别", MessageBoxButtons.YesNo)
                     == DialogResult.Yes) Clipboard.SetText(value);
        }
    }
}

internal partial class Workbench
{
    void PopulatePinGroups(Pin pin, ToolStripMenuItem parent)
    {
        var items = parent.DropDownItems;
        while (items.Count > 0) items[0].Dispose();
        Item(items, "新建贴图组…", () => {
            string name = JadeDialog.Ask(pin, "新建贴图组", "组名").Trim();
            if (name.Length == 0) return;
            if (groups.ContainsKey(name)) throw new InvalidOperationException("这个组名已经存在。");
            MovePinToGroup(pin, name);
        });
        var clear = Item(items, "移出所有组", () => MovePinToGroup(pin, null));
        clear.Enabled = groups.Values.Any(list => list.Contains(pin));
        if (groups.Count > 0) items.Add(new ToolStripSeparator());
        foreach (var pair in groups)
        {
            string name = pair.Key;
            Item(items, name.Replace("&", "&&"), () => MovePinToGroup(pin, name)).Checked = pair.Value.Contains(pin);
        }
    }

    void MovePinToGroup(Pin pin, string target)
    {
        foreach (var name in groups.Keys.ToArray())
        {
            if (name == target) continue;
            if (groups[name].Remove(pin) && groups[name].Count == 0) groups.Remove(name);
        }
        if (target == null) return;
        if (!groups.ContainsKey(target)) groups.Add(target, new List<Pin>());
        if (!groups[target].Contains(pin)) groups[target].Add(pin);
    }
}
