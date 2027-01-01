using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

internal partial class Workbench
{
    Preferences prefs = new Preferences();
    readonly Timer fullscreenTimer = new Timer { Interval = 750 };
    readonly Dictionary<int, Action> commands = new Dictionary<int, Action>();
    readonly Dictionary<string, List<Pin>> groups = new Dictionary<string, List<Pin>>();
    Pin isolatedPin;
    List<Pin> previouslyVisible;
    bool paused, closingAll, customCaptureOpen;
    int pinNumber;
    string keySummary = "";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    [DllImport("user32")]
    static extern IntPtr GetForegroundWindow();
    bool Fullscreen()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero || h == Handle)
            return false;
        var c = Desktop.ClassName(h);
        if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd")
            return false;
        int pid;
        Desktop.GetWindowThreadProcessId(h, out pid);
        if (pid == Process.GetCurrentProcess().Id)
            return false;
        return Desktop.Bounds(h).Contains(Screen.FromHandle(h).Bounds);
    }
    void LoadPrefs()
    {
        try
        {
            if (File.Exists(Preferences.FilePath))
                prefs = Preferences.Read(Preferences.FilePath);
        }
        catch (Exception ex)
        {
            prefs.CheckUpdatesOnStartup = false;
            JadeDialog.Show("配置读取失败，本次使用默认值。\n" + ex.Message, "FlyPin");
        }
        prefs.LoadUpdatePreferences(Portable.Data);
        ApplyAppearance();
    }
    void ApplyAppearance()
    {
        CapturePrivacy.Enabled = prefs.HideFromCapture;
        Aurora.ApplyTheme(prefs.Theme,this);
        SoftButton.Animate = prefs.Animations;
        canvas.EditorSky = prefs.EditorSky;
        canvas.Invalidate();
        foreach (var p in pins)
        {
            p.UpdateDefaultOpacity(prefs.PinOpacity / 100.0);
            p.DoubleClickCloses = prefs.DoubleClickPin;
            p.InkPreferences = prefs;
        }
    }
    void SystemAppearanceChanged(object sender,UserPreferenceChangedEventArgs e)
    {
        if(!IsHandleCreated || IsDisposed || Disposing) return;
        try { BeginInvoke((Action)(()=>{if(!IsDisposed && prefs.Theme==FlyPinTheme.System) Aurora.ApplyTheme(prefs.Theme,this);})); }
        catch(InvalidOperationException) { }
    }
    static bool StartsOnLogin()
    {
        using (var r = Registry.CurrentUser.OpenSubKey(RunKey)) return r != null && r.GetValue("FlyPin") != null;
    }
    static void SetLogin(bool on)
    {
        using (var r = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (on)
                r.SetValue("FlyPin", "\"" + Application.ExecutablePath + "\" --tray");
            else
                r.DeleteValue("FlyPin", false);
        }
    }
    void Settings() { OpenSettings(null); }
    void OpenSettings(Form owner, Rectangle? translationArea = null)
    {
        bool login = StartsOnLogin();
        using (var dialog = new SettingsWindow(prefs, login))
        {
            if (translationArea.HasValue) dialog.FocusTranslation(translationArea.Value);
            if (owner == null)
            {
                dialog.RequestUpdate = () => CheckForUpdates(dialog);
                dialog.RequestRollback = () => CheckForUpdates(dialog, rollback: true);
            }
            var result = owner != null ? dialog.ShowDialog(owner) : Visible ? dialog.ShowDialog(this) : dialog.ShowDialog();
            if (result != DialogResult.OK)
                return;
            if (login != dialog.AutoStart)
                SetLogin(dialog.AutoStart);
            try
            {
                dialog.Draft.WriteSettings(Preferences.FilePath, prefs);
            }
            catch
            {
                if (login != dialog.AutoStart)
                    SetLogin(login);
                throw;
            }
            var changedVision = prefs.VisionEndpoint != dialog.Draft.VisionEndpoint ||
                prefs.VisionModel != dialog.Draft.VisionModel || prefs.ProtectedVisionKey != dialog.Draft.ProtectedVisionKey;
            prefs = dialog.Draft;
            if(dialog.ExplorerMenuChanged) ExplorerIntegration.Apply(dialog.ExplorerMenu);
            if (changedVision && chat != null) chat.ApplyConnection(prefs);
            ApplyAppearance();
            Bind();
            status.Text = "设置已保存。";
            if (dialog.CheckPortableAfterSave)
                BeginInvoke((Action)(() => CheckPortableUpdate(dialog.RollbackAfterSave)));
            if (dialog.PendingUpdate != null)
            {
                var update = dialog.PendingUpdate;
                BeginInvoke((Action)(() => InstallUpdate(update)));
                dialog.PendingUpdate = null;
            }
        }
    }
    void ReleaseKeys()
    {
        foreach (var id in commands.Keys)
            Desktop.UnregisterHotKey(Handle, id);
        commands.Clear();
    }
    void Bind()
    {
        ReleaseKeys();
        keySummary = "";
        paused = prefs.PauseFullscreen && Fullscreen();
        if (!prefs.Hotkeys || paused)
        {
            keys.Text = paused ? "全屏应用在前台，快捷键已暂停" : "全局快捷键已停用，可使用托盘菜单";
            return;
        }
        string[] bindings = prefs.Bindings();
        Action[] ops = { CaptureNew, PinClipboard, RequestCustomCapture,
                         RestorePin, ClosePins,    () => CaptureCore(true, 0, null) };
        var failed = new List<string>();
        for (int i = 0; i < bindings.Length; i++)
        {
            Keys key = Preferences.KeyValue(bindings[i]);
            if (key == Keys.None)
                continue;
            uint mods = 0x4000;
            if ((key & Keys.Control) != 0)
                mods |= 2;
            if ((key & Keys.Alt) != 0)
                mods |= 1;
            if ((key & Keys.Shift) != 0)
                mods |= 4;
            if (Desktop.RegisterHotKey(Handle, i + 1, mods, (uint)(key & Keys.KeyCode)))
                commands.Add(i + 1, ops[i]);
            else
                failed.Add(bindings[i]);
        }
        keySummary = failed.Count == 0 ? "" : string.Join("、", failed) + " 已被占用，可从托盘操作";
        keys.Text = failed.Count == 0
                        ? "截图  " + (string.IsNullOrEmpty(prefs.CaptureKey) ? "未绑定" : prefs.CaptureKey) +
                              "     ·     贴图  " + (string.IsNullOrEmpty(prefs.PinKey) ? "未绑定" : prefs.PinKey)
                        : keySummary;
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x312)
        {
            Action op;
            int id=m.WParam.ToInt32();
            if(commands.TryGetValue(id,out op))
                BeginInvoke((Action)(()=>{
                    if(id==1 || id==3 || id==6) op();
                    else Run(op);
                }));
        }
        base.WndProc(ref m);
    }
    void ToggleKeys()
    {
        var next = prefs.Copy();
        next.Hotkeys = !next.Hotkeys;
        next.Write(Preferences.FilePath);
        prefs = next;
        Bind();
    }
    ToolStripMenuItem Item(ToolStripItemCollection collection, string label, Action act, string hint = null,
                           bool enabled = true, bool capture = false)
    {
        var item = new ToolStripMenuItem(label) { ShortcutKeyDisplayString = hint ?? "", Enabled = enabled };
        item.Click += (s, e) => { if(capture) act(); else Run(act); };
        collection.Add(item);
        return item;
    }
    internal ContextMenuStrip TrayMenu { get { return tray.ContextMenuStrip; } }
    void InstallTray()
    {
        var menu = new CapturePrivateMenu { ShowImageMargin = false, Font = Font, BackColor = Aurora.Panel,
                                          ForeColor = Aurora.Light, Renderer = new JadeMenuRenderer() };
        // NotifyIcon needs a nonempty strip before its first Opening event.
        menu.Items.Add("FlyPin");
        menu.Opening += (s, e) =>
        {
            menu.BackColor=Aurora.Panel;
            menu.ForeColor=Aurora.Light;
            FillMenu(menu);
            e.Cancel = false;
        };
        Icon = Canvas.BrandIcon;
        tray.Icon = Canvas.TrayIcon;
        tray.Text = "FlyPin · 截图与复拍";
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (s,e)=>{
            if(e.Button==MouseButtons.Left) BeginInvoke((Action)CaptureNew);
        };
        tray.BalloonTipClicked+=(s,e)=>{
            string file=quickSavedPath;
            if(file!=null && System.IO.File.Exists(file))
                Run(()=>System.Diagnostics.Process.Start("explorer.exe","/select,\""+file+"\""));
        };
        fullscreenTimer.Tick += (s, e) =>
        {
            if (prefs.PauseFullscreen && prefs.Hotkeys && !capturing && paused != Fullscreen())
                Bind();
        };
        fullscreenTimer.Start();
    }
    internal void FillMenu(ContextMenuStrip menu)
    {
        while (menu.Items.Count > 0)
            menu.Items[0].Dispose();
        var a = menu.Items;
        if (keySummary.Length != 0)
            Item(a, keySummary, () => { }, enabled: false);
        Item(a, "截图", CaptureNew, prefs.CaptureKey,capture:true);
        if (cancelLongCapture != null)
            Item(a, "结束长截图", cancelLongCapture, capture:true);
        Item(a, "自定义 / 延时截图", RequestCustomCapture, prefs.DelayKey,capture:true);
        Item(a, "截图并复制", () => CaptureCore(true, 0, null), prefs.CopyKey,capture:true);
        Item(a, "打开图片 / 多图拼接…", JoinFiles);
        Item(a, "网页录课…", OpenTabRecorder);
        Item(a, "截图历史…", History);
        Item(a, "贴出剪贴板内容", PinClipboard, prefs.PinKey);
        Item(a, "打开图片为贴图…", ChooseImagePins);
        Item(a, "恢复上次关闭的贴图", RestorePin, prefs.RestoreKey, closedPins.Count > 0);
        Item(a, "关闭全部贴图", ClosePins, prefs.ClosePinsKey, pins.Count > 0);
        Item(a, pins.Exists(p => p.Visible) ? "隐藏全部贴图" : "显示全部贴图", TogglePins, null, pins.Count > 0);
        a.Add(new ToolStripSeparator());
        Item(a, "禁用全局快捷键", ToggleKeys).Checked = !prefs.Hotkeys;
        Item(a, "全屏时暂停快捷键",
             () =>
             {
                 var n = prefs.Copy();
                 n.PauseFullscreen = !n.PauseFullscreen;
                 n.Write(Preferences.FilePath);
                 prefs = n;
                 Bind();
             })
            .Checked = prefs.PauseFullscreen;
        Item(a, "重新注册快捷键", Bind);
        if (pins.Exists(p => p.Through))
            Item(a, "退出全部贴图的鼠标穿透", () => { foreach (var pin in pins) pin.SetThrough(false); });
        a.Add(new ToolStripSeparator());
        var list = new ToolStripMenuItem("当前贴图（" + pins.Count + "）") { Enabled = pins.Count > 0 };
        a.Add(list);
        foreach (var pin in pins)
        {
            var entry = Item(list.DropDownItems, pin.Text,
                             () =>
                             {
                                 ForgetIsolation();
                                 if (pin.Visible)
                                     pin.Hide();
                                 else
                                 {
                                     pin.Show();
                                     pin.Activate();
                                 }
                             });
            entry.Checked = pin.Visible;
        }
        var gm = new ToolStripMenuItem("贴图组");
        a.Add(gm);
        list.DropDown.Renderer = gm.DropDown.Renderer = menu.Renderer;
        Item(gm.DropDownItems, "将可见贴图存为一组…", SaveGroup, null, pins.Exists(p => p.Visible));
        var rename = new ToolStripMenuItem("重命名贴图组") { Enabled = groups.Count > 0 };
        var remove = new ToolStripMenuItem("移除贴图组") { Enabled = groups.Count > 0 };
        foreach (var group in groups)
        {
            var name = group.Key;
            Item(rename.DropDownItems, name, () =>
            {
                string next = JadeDialog.Ask(this,"重命名贴图组","新组名").Trim();
                if (next.Length == 0 || next == name) return;
                if (groups.ContainsKey(next)) throw new InvalidOperationException("这个组名已经存在。");
                groups.Add(next,groups[name]);
                groups.Remove(name);
            });
            Item(remove.DropDownItems, name, () =>
            {
                if (JadeDialog.Show(this,"移除分组「"+name+"」？组内贴图将保留。","移除贴图组",MessageBoxButtons.OKCancel)==DialogResult.OK)
                    groups.Remove(name);
            });
            Item(gm.DropDownItems, name,
                 () =>
                 {
                     ForgetIsolation();
                     foreach (var p in pins)
                     {
                         if (groups[name].Contains(p))
                             p.Show();
                         else
                             p.Hide();
                     }
                 });
        }
        gm.DropDownItems.Add(new ToolStripSeparator());
        gm.DropDownItems.Add(rename);
        gm.DropDownItems.Add(remove);
        rename.DropDown.Renderer = remove.DropDown.Renderer = menu.Renderer;
        Item(a, "清除本地记录…", ClearHistory);
        Item(a, "打开工作台", Reveal);
        Item(a, "配置…", () =>
        {
            if (configureLongCapture != null) configureLongCapture();
            else Run(Settings);
        }, capture:true);
        a.Add(new ToolStripSeparator());
        Item(a, "检查与修复组件…", CheckComponents);
        Item(a, "检查更新…", () => CheckForUpdates(), capture: true);
        if (PortableLaunch.Managed) Item(a, "回退到旧版…", () => CheckPortableUpdate(true), capture: true);
        Item(a, "使用说明",
             () => Process.Start(
                 new ProcessStartInfo("https://github.com/RoamerFly/flypin#readme") { UseShellExecute = true }));
        Item(a, "退出 FlyPin",
             () =>
             {
                 exit = true;
                 Close();
             });
    }
    void ClearHistory()
    {
        using(var dialog=new AuroraWindow {Text="清除本地记录",Banner="选择要清除的记录",ClientSize=new Size(350,220),
            StartPosition=FormStartPosition.CenterScreen,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false})
        {
            var box=new FlowLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(14,6,14,10),FlowDirection=FlowDirection.TopDown,WrapContents=false};
            dialog.Controls.Add(box);
            var choices=new[]{"截图内容历史","截图范围历史","保存的复拍基准","已关闭的贴图记录"}.Select(label=>
                new JadeCheck {Text=label,Width=290,Height=29}).ToArray();
            box.Controls.AddRange(choices);
            var clear=new SoftButton {Text="清除所选记录",Name="clear",Width=147,Height=36,Enabled=false,DialogResult=DialogResult.OK};
            foreach(var check in choices) check.CheckedChanged+=(s,e)=>clear.Enabled=choices.Any(c=>c.Checked);
            box.Controls.Add(clear);
            if(dialog.ShowDialog(this)!=DialogResult.OK) return;
            if(choices[0].Checked) foreach(var file in CaptureLibrary.Files(CaptureLibrary.Folder)) File.Delete(file);
            if(choices[1].Checked) File.Delete(RegionHistory.FilePath);
            if(choices[2].Checked) {File.Delete(baseline);stored=false;}
            if(choices[3].Checked) {closedPins.Clear();SavePins();}
        }
    }
    void SaveGroup()
    {
        string name = JadeDialog.Ask(this, "保存本次会话的贴图组", "输入贴图组名称").Trim();
        if (name.Length == 0)
            return;
        if (groups.ContainsKey(name) && JadeDialog.Show(this,"使用当前可见贴图替换此分组？", "保存贴图组",
            MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        groups[name] = pins.FindAll(p => p.Visible);
    }
    void RestorePin()
    {
        if (closedPins.Count == 0) return;
        int index = closedPins.Count-1;
        Reopen(closedPins[index], true);
        closedPins.RemoveAt(index);
    }
    void ClosePins()
    {
        if (pins.Count == 0)
            return;
        if (prefs.ConfirmPinClose &&
            JadeDialog.Show("关闭全部贴图？", "FlyPin", MessageBoxButtons.YesNo) != DialogResult.Yes)
            return;
        closingAll = true;
        try
        {
            foreach (var p in pins.ToArray())
                p.Close();
        }
        finally
        {
            closingAll = false;
        }
    }
    void ForgetIsolation()
    {
        isolatedPin = null;
        previouslyVisible = null;
    }
    void Isolate(Pin selected)
    {
        if (isolatedPin == selected)
        {
            foreach (var pin in previouslyVisible)
                if (!pin.IsDisposed && pin != selected) pin.Show();
            ForgetIsolation();
            return;
        }
        if (previouslyVisible == null) previouslyVisible = pins.Where(p => p.Visible).ToList();
        isolatedPin = selected;
        foreach (var pin in pins)
            if (pin == selected) pin.Show();
            else pin.Hide();
    }
    void TogglePins()
    {
        ForgetIsolation();
        bool show = !pins.Exists(p => p.Visible);
        foreach (var p in pins)
        {
            if (show)
                p.Show();
            else
                p.Hide();
        }
    }
    void TrackPin(Pin p)
    {
        p.DoubleClickCloses = prefs.DoubleClickPin;
        p.InkPreferences = prefs;
        p.IsSolo = () => isolatedPin == p;
        p.FillGroups = item => PopulatePinGroups(p, item);
        p.Translation = (image, language) => {
            using (var source = new Review { Before = image })
                TranslateToPin(source, p.Bounds, language);
        };
        p.IsolateRequested += () => Isolate(p);
        p.SetDefaultOpacity(prefs.PinOpacity / 100.0);
        p.Text = "贴图 " + (++pinNumber) + " · " + p.ClientSize.Width + " × " + p.ClientSize.Height;
        p.FormClosing += (s, e) =>
        {
            if (!p.Discard && !closingAll && !exit && prefs.ConfirmPinClose &&
                JadeDialog.Show("关闭这张贴图？", "FlyPin", MessageBoxButtons.YesNo) != DialogResult.Yes)
                e.Cancel = true;
        };
        p.FormClosed += (s, e) =>
        {
            if (p == isolatedPin) Isolate(p);
            if (previouslyVisible != null) previouslyVisible.Remove(p);
            try { if (!p.Discard) Remember(p); else SavePins(); }
            catch (Exception ex) { status.Text = "贴图已关闭，恢复副本保存失败：" + ex.Message; }
            foreach (var name in groups.Keys.ToArray())
            {
                groups[name].Remove(p);
                if (groups[name].Count == 0)
                    groups.Remove(name);
            }
        };
    }
    static bool Countdown(decimal seconds)
    {
        var monitor = Screen.FromPoint(Cursor.Position).WorkingArea;
        using (var prompt = new AuroraWindow { Compact = true, Text = "延时截图", StartPosition = FormStartPosition.Manual,
                                       FormBorderStyle = FormBorderStyle.FixedToolWindow, TopMost = true,
                                       ShowInTaskbar = false, BackColor = Aurora.Panel, ForeColor = Aurora.Light,
                                       ClientSize = new Size(225, 54) }) using (var timer =
                                                                                    new Timer { Interval = 50 })
        {
            prompt.Location = new Point(monitor.Right - prompt.Width - 18, monitor.Bottom - prompt.Height - 18);
            var label = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
            var cancel = new SoftButton { Text = "取消", Dock = DockStyle.Right, Width = 66,
                                          DialogResult = DialogResult.Cancel };
            prompt.Controls.Add(label);
            prompt.Controls.Add(cancel);
            prompt.CancelButton = cancel;
            var watch = Stopwatch.StartNew();
            label.Text = seconds + " 秒后截图";
            timer.Tick += (s, e) =>
            {
                double left = (double)seconds-watch.Elapsed.TotalSeconds;
                if (left <= 0)
                {
                    timer.Stop();
                    prompt.DialogResult = DialogResult.OK;
                }
                else
                    label.Text = (Math.Ceiling(left*10)/10).ToString("0.#") + " 秒后截图";
            };
            timer.Start();
            var result = prompt.ShowDialog();
            timer.Stop();
            if (result == DialogResult.OK)
                System.Threading.Thread.Sleep(100);
            return result == DialogResult.OK;
        }
    }
    void RequestCustomCapture()
    {
        if(RevealLongCapture() || capturing || customCaptureOpen) return;
        customCaptureOpen=true;
        try { CustomCapture(); }
        catch(Exception ex) { JadeDialog.Show(ex.Message,"自定义截图"); }
        finally { customCaptureOpen=false; }
    }
    void CustomCapture()
    {
        using (var d = new CaptureSetupWindow(prefs))
        {
            if (d.ShowDialog() != DialogResult.OK)
                return;
            var setup=d.Setup;
            var updated=prefs.Copy();
            updated.CaptureSetup=setup;
            updated.Write(Preferences.FilePath);
            prefs=updated;
            CaptureCore(d.CopyImmediately,setup.DelaySeconds ?? prefs.Delay,setup);
        }
    }
}
internal class JadeMenuRenderer : ToolStripProfessionalRenderer
{
    public JadeMenuRenderer() : base(new JadeColors())
    {
    }
    class JadeColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground
        {
            get {
                return Aurora.Panel;
            }
        }
        public override Color MenuItemSelected
        {
            get {
                return Aurora.Mix(Aurora.Panel,Aurora.Mint,.22f);
            }
        }
        public override Color MenuItemBorder
        {
            get {
                return Aurora.Edge;
            }
        }
        public override Color MenuBorder
        {
            get {
                return Aurora.Edge;
            }
        }
    }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item.Enabled ? Aurora.Mint : Aurora.Muted;
        base.OnRenderArrow(e);
    }
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        e.Graphics.Clear(Aurora.Panel);
    }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Enabled || !e.Item.Selected || e.Item.Width < 9 || e.Item.Height < 6) return;
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var shape = Aurora.Rounded(new RectangleF(3,1,e.Item.Width-7,e.Item.Height-2),7))
        using (var fill = new SolidBrush(Aurora.Mix(Aurora.Panel,Aurora.Mint,.2f)))
            e.Graphics.FillPath(fill,shape);
    }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var box = e.ImageRectangle;
        int x = box.X + box.Width/2, y = box.Y + box.Height/2;
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var pen = new Pen(Aurora.Mint,2))
            e.Graphics.DrawLines(pen,new[] { new Point(x-5,y),new Point(x-1,y+4),new Point(x+6,y-4) });
    }
    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using (var pen = new Pen(Aurora.Edge)) e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }
    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        using (var brush = new SolidBrush(Aurora.Panel)) e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Aurora.Light : Aurora.Muted;
        base.OnRenderItemText(e);
    }
}
