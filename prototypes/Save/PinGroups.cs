using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    internal string[] Groups { get; private set; }=[];
    internal bool GroupHidden { get; private set; }
    internal Action? ManageGroups;
    private readonly MenuItem solo = new() { Header = "隐藏其他贴图", InputGesture = new KeyGesture(Key.V),
        ToggleType = MenuItemToggleType.CheckBox };
    private readonly MenuItem groupsItem = new() { Header = "移动到贴图组" };
    // Persistent tray hiding cannot suspend an editor. V may temporarily
    // hide it between gestures, but never strand a dialog or a live stream.
    private bool resumeSoloPalette;
    internal bool CanHideForSolo => !Editing && !resumeSoloPalette && exitBar?.IsVisible != true && CanSuspendForSolo;
    internal bool CanSuspendForSolo => !exiting && IsEnabled && !editingForSave &&
        !IsLive && !waitingForLive && !confirmingDiscard && !askingClose && pen == null && cropping == null &&
        resizing == null && paletteGripOrigin == null && dragOffset == null &&
        Content is not Border { ContextMenu.IsOpen: true } && !OwnedWindows.Any(w => w.IsVisible && w != exitBar) &&
        !(palette is { IsOpen: true, Child: { } bar } && bar.GetVisualDescendants().OfType<Control>()
            .Any(c => c.ContextMenu?.IsOpen == true || c is ComboBox { IsDropDownOpen: true }));
    internal void SetSoloAction(bool active) => solo.IsChecked = active;

    internal void SuspendForSolo()
    {
        resumeSoloPalette = palette?.IsOpen == true;
        try
        {
            // EditInk(false) would clear the selected mark, polyline and offsets.
            if (resumeSoloPalette) palette!.IsOpen = false;
            exitBar?.Hide();
            Hide();
        }
        catch
        {
            if (IsVisible) ResumeSoloTools();
            throw;
        }
    }

    private void ResumeSoloTools()
    {
        if (!resumeSoloPalette || exiting || !IsVisible) return;
        palette!.IsOpen = true;
        resumeSoloPalette = false;
    }

    private void PopulateGroups()
    {
        if (SessionOwner is not { } owner) return;
        solo.IsChecked = owner.IsSoloPin(this);
        groupsItem.Items.Clear();
        var create = new MenuItem { Header = "新建贴图组…" };
        create.Click += async (_,_) =>
        {
            try
            {
                var name = new TextBox { MaxLength = 40, PlaceholderText = "组名" };
                var cancel = new Button { Content = "取消", IsCancel = true };
                var ok = new Button { Content = "确定", IsDefault = true, Classes = { "accent" } };
                var dialog = new Window { Title = "新建贴图组", Width = 340, SizeToContent = SizeToContent.Height,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner, Topmost = Topmost, CanResize = false,
                    Content = new StackPanel { Margin = new(16), Spacing = 10, Children = {
                        name, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                            Spacing = 8, Children = { cancel, ok } }
                    } } };
                dialog.Opened += (_,_) => name.Focus();
                cancel.Click += (_,_) => dialog.Close(false);
                ok.Click += (_,_) => dialog.Close(true);
                if (!await owner.ShowSettingsDialog(dialog,this) || exiting) return;
                string value = name.Text?.Trim() ?? "";
                if (!GroupName(value)) { report("请输入 1–40 个字符的组名。"); return; }
                if (owner.PinGroupNames().Contains(value)) { report("这个组名已经存在。"); return; }
                owner.MoveToGroup(this,value);
            }
            catch (Exception error) { report(error.Message); }
        };
        var clear = new MenuItem { Header = "移出所有组", IsEnabled = Groups.Length > 0 };
        clear.Click += (_,_) => owner.MoveToGroup(this,null);
        groupsItem.Items.Add(create);
        groupsItem.Items.Add(clear);
        foreach (var name in owner.PinGroupNames())
        {
            var target = new MenuItem { Header = name, ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = Groups.Contains(name) };
            target.Click += (_,_) => owner.MoveToGroup(this,name);
            groupsItem.Items.Add(target);
        }
        groupsItem.Items.Add(new Separator());
        var manage = new MenuItem { Header = "管理贴图组…", InputGesture = new KeyGesture(Key.G,KeyModifiers.Control) };
        manage.Click += (_,_) => ManageGroups?.Invoke();
        groupsItem.Items.Add(manage);
    }

    internal void ShowAtSavedPosition(int index)
    {
        Show();
        CheckWorkArea(index);
        if (!IsHitTestVisible) PinInput.SetPassThrough(this, true);
        ResumeSoloTools();
    }
    internal string GroupTitle => (paths!=null ? "文件" : original!=null ? "文字" :
        animation!=null ? "动图" : "图片") + $"  {SnapshotSize.Width} × {SnapshotSize.Height}" +
        (persisted ? "" : " · 临时");
    internal static bool GroupName(string? name) => name is { Length: >0 and <=40 } &&
        name.Trim()==name && !name.Any(char.IsControl);

    internal void ChangeGroups(string[] names)
    {
        Groups=names;
        SessionOwner?.QueuePinList();
        SaveLayout();
    }

    internal void GroupVisible(bool show,int index)
    {
        if (show==IsVisible && GroupHidden!=show) return;
        if (show)
        {
            ShowAtSavedPosition(index);
        }
        else
        {
            StopLive();
            if (Editing || resumeSoloPalette) EditInk(false);
            resumeSoloPalette = false;
            CancelCrop();
            Hide();
        }
        GroupHidden=!show;
        SaveLayout();
    }

    internal void GroupZoom(double ratio)
    {
        if (bitmap!=null && pen==null && cropping==null) ResizeTo(zoom*ratio);
    }
}

public partial class SaveWindow
{
    private Window? groupWindow;
    private Action? refreshGroups;
    private PinWindow? soloPin;
    private readonly HashSet<PinWindow> soloHidden = [];

    internal bool IsSoloPin(PinWindow pin) => soloPin == pin;
    internal IEnumerable<string> PinGroupNames() => pins.SelectMany(p => p.Groups).Distinct().Order();
    internal void MoveToGroup(PinWindow pin, string? name)
    {
        if (!pins.Contains(pin)) return;
        pin.ChangeGroups(name == null ? [] : [name]);
        refreshGroups?.Invoke();
    }

    // Temporary isolation must not become the saved group visibility. Restore
    // only windows actually hidden by V, never ones already hidden by a group.
    private void EndPinSolo(bool restore = true)
    {
        if (soloPin == null) return;
        soloPin.SetSoloAction(false);
        soloPin = null;
        var previous = soloHidden.ToArray();
        soloHidden.Clear();
        if (!restore) return;
        foreach (var other in previous)
        {
            int index = pins.IndexOf(other);
            if (index < 0 || other.IsVisible || other.GroupHidden) continue;
            try { other.ShowAtSavedPosition(index); }
            catch (Exception error) { Report("部分贴图未能恢复显示，请使用“找回贴图”。" + error.Message); }
        }
        refreshGroups?.Invoke();
    }

    internal void TogglePinSolo(PinWindow selected)
    {
        // A checkable menu item toggles before Click. Keep the check in sync
        // even when a busy peer prevents this request from taking effect.
        selected.SetSoloAction(soloPin == selected);
        if (closed || !pins.Contains(selected) || !selected.IsVisible || !selected.IsEnabled) return;
        if (soloPin == selected)
        {
            EndPinSolo();
            selected.Activate();
            return;
        }
        EndPinSolo();
        var others = pins.Where(p => p != selected && p.IsVisible).ToArray();
        if (others.Any(pin => !pin.CanSuspendForSolo))
        {
            Report("请先结束其他贴图的拖动、对话或实时共享，再单独显示。");
            return;
        }
        try
        {
            soloPin = selected;
            selected.SetSoloAction(true);
            foreach (var other in others)
            {
                soloHidden.Add(other);
                other.SuspendForSolo();
            }
            refreshGroups?.Invoke();
            Report("已单独显示。再按 V 恢复此前可见的贴图。");
        }
        catch (Exception error)
        {
            EndPinSolo();
            Report("无法单独显示贴图。" + error.Message);
        }
    }

    private void ShowGroups()
    {
        EndPinSolo();
        if (groupWindow!=null) { groupWindow.Activate(); return; }
        var dialog=new Window { Title="贴图组",Width=540,Height=490,MinWidth=520,MinHeight=410,
            Topmost=true,WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var name=new TextBox { PlaceholderText="输入组名",MaxLength=40,Width=186 };
        var list=new StackPanel { Spacing=4 };
        var sets=new StackPanel { Spacing=4 };
        var status=new TextBlock { TextWrapping=TextWrapping.Wrap,Foreground=Brush.Parse("#146650") };
        var root=new Grid { RowDefinitions=new RowDefinitions("Auto,*,Auto,Auto,*,Auto"),
            RowSpacing=8, Margin=new Thickness(16) };
        void Row(int i,Control c) { Grid.SetRow(c,i); root.Children.Add(c); }
        StackPanel Bar()=>new() { Orientation=Orientation.Horizontal,Spacing=6 };
        Button ActionButton(string title,Action click)
        {
            var button=new Button { Content=title,Padding=new Thickness(10,6) };
            button.Click+=(_,_)=>{
                try { click(); }
                catch (Exception ex) { status.Text="操作失败。" + ex.Message; }
            };
            return button;
        }
        string? pending=null;
        bool Confirm(string action,string group)
        {
            string id=action+group;
            if (pending==id) { pending=null; return true; }
            pending=id;
            status.Text=$"再次点击确认{action}「{group}」。贴图本身会保留。";
            return false;
        }
        void Change(Func<PinWindow,string[]> membership)
        {
            var updates=pins.Select(p=>(Pin:p,Names:membership(p))).ToArray();
            if (updates.Any(u=>u.Names.Length>12)) { status.Text="每张贴图最多加入 12 个组。"; return; }
            foreach (var u in updates)
                if (!u.Names.SequenceEqual(u.Pin.Groups)) u.Pin.ChangeGroups(u.Names);
            name.Text="";
            Refresh();
        }
        void Apply(string? group)
        {
            EndPinSolo(false);
            for (int i=0;i<pins.Count;i++)
                pins[i].GroupVisible(group==null || pins[i].Groups.Contains(group),i);
            Refresh();
            dialog.Activate();
        }
        IEnumerable<string> Names()=>pins.SelectMany(p=>p.Groups).Distinct().Order();
        string Input()
        {
            string text=name.Text?.Trim() ?? "";
            if (!PinWindow.GroupName(text)) throw new IOException("请输入 1–40 个字符的组名。");
            return text;
        }
        void Save()
        {
            string target=Input();
            if (!pins.Any(p=>p.IsVisible)) { status.Text="请先显示要保存的贴图。"; return; }
            if (Names().Contains(target) && !Confirm("替换",target)) return;
            Change(p=>p.IsVisible ? p.Groups.Append(target).Distinct().ToArray() : p.Groups.Where(g=>g!=target).ToArray());
        }
        void Refresh()
        {
            pending=null;
            list.Children.Clear();
            sets.Children.Clear();
            status.Text="仅已保留的贴图会随组恢复。移除组不会关闭贴图。";
            foreach (var pin in pins)
            {
                var row=Bar();
                var visible=new CheckBox { Content=$"{pins.IndexOf(pin)+1} · {pin.DisplayTitle}",IsChecked=pin.IsVisible,Width=238 };
                visible.IsCheckedChanged+=(_,_)=>{
                    try
                    {
                        EndPinSolo();
                        pin.GroupVisible(visible.IsChecked==true,pins.IndexOf(pin));
                        Refresh();
                        dialog.Activate();
                    }
                    catch (Exception ex) { status.Text=ex.Message; }
                };
                if (DesktopCapture.UsesPortal && !pin.IsHitTestVisible)
                {
                    var restore = ActionButton("退出鼠标穿透", () => RestoreSinglePin(pin));
                    row.Children.Add(new StackPanel { Children = { visible,restore } });
                }
                else row.Children.Add(visible);
                row.Children.Add(ActionButton("移入指定组",()=>{
                    var group=Input();
                    if (pin.Groups.Length!=0 && !Confirm($"将第 {pins.IndexOf(pin)+1} 张贴图移入",group)) return;
                    Change(p=>p==pin ? [group] : p.Groups);
                }));
                row.Children.Add(ActionButton("移出所有组",()=>{
                    if (Confirm("移出所有组",$"{pins.IndexOf(pin)+1} · {pin.GroupTitle}")) Change(p=>p==pin ? [] : p.Groups);
                }));
                ToolTip.SetTip(visible,string.Join(" · ",pin.Groups));
                list.Children.Add(row);
            }
            foreach (string group in Names())
            {
                var row=Bar();
                var show=ActionButton($"{group}  ({pins.Count(p=>p.Groups.Contains(group))})",()=>Apply(group));
                show.Width=238;
                ToolTip.SetTip(show,"仅显示「"+group+"」");
                row.Children.Add(show);
                row.Children.Add(ActionButton("重命名",()=>{
                    var target=Input();
                    if (Names().Contains(target)) { status.Text="组名已存在。"; return; }
                    Change(p=>p.Groups.Select(g=>g==group ? target : g).ToArray());
                }));
                row.Children.Add(ActionButton("移除",()=>{
                    if (Confirm("移除",group)) Change(p=>p.Groups.Where(g=>g!=group).ToArray());
                }));
                sets.Children.Add(row);
            }
            if (pins.Count==0) status.Text="先贴出一张图片、文字或文件，再创建贴图组。";
        }
        var tools=Bar();
        tools.Children.Add(ActionButton("全部显示",()=>Apply(null)));
        tools.Children.Add(ActionButton("缩小可见图片",()=>pins.Where(p=>p.IsVisible).ToList().ForEach(p=>p.GroupZoom(1/1.12))));
        tools.Children.Add(ActionButton("放大可见图片",()=>pins.Where(p=>p.IsVisible).ToList().ForEach(p=>p.GroupZoom(1.12))));
        Row(0,tools);
        Row(1,new ScrollViewer { Content=list });
        var edit=Bar();
        edit.Children.Add(name);
        edit.Children.Add(ActionButton("保存可见贴图为一组",Save));
        Row(2,edit);
        Row(3,new TextBlock { Text="点击组名切换显示。重命名或移入前，先在上方输入组名。",FontSize=13 });
        Row(4,new ScrollViewer { Content=sets });
        Row(5,status);
        name.TextChanged+=(_,_)=>pending=null;
        dialog.Content=root;
        dialog.KeyDown+=(_,e)=>{
            if (e.Key==Key.Escape) dialog.Close();
            else if (e.Key==Key.Enter && name.IsFocused)
            {
                e.Handled=true;
                try { Save(); } catch (Exception error) { status.Text=error.Message; }
            }
        };
        dialog.Closed+=(_,_)=>{ groupWindow=null; refreshGroups=null; };
        Refresh();
        if (IsVisible) dialog.Show(this); else dialog.Show();
        groupWindow=dialog;
        refreshGroups=Refresh;
        name.Focus();
    }
}
