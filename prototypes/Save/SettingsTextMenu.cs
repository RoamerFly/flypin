using Avalonia.Controls;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    // Keep permission checks at both opening and invocation. A result may
    // become read-only, or a password may be masked again, with the menu up.
    private static void ConfigureTextMenu(TextBox field)
    {
        var menu = new ContextMenu();
        var actions = new List<(MenuItem Item, Func<bool> Can)>();
        bool Writable() => field.IsEnabled && !field.IsReadOnly;
        bool Selected() => field.SelectionStart != field.SelectionEnd;
        bool Copyable() => field.PasswordChar == '\0' && Selected();
        void Add(string label, Action execute, Func<bool> can)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => { if (can()) execute(); };
            actions.Add((item, can));
            menu.Items.Add(item);
        }
        Add("撤销", field.Undo, () => Writable() && field.CanUndo);
        if (field.AcceptsReturn)
            Add("重做", field.Redo, () => Writable() && field.CanRedo);
        menu.Items.Add(new Separator());
        Add("剪切", field.Cut, () => Writable() && Copyable());
        Add("复制", field.Copy, Copyable);
        Add("粘贴", field.Paste, () => Writable() && field.CanPaste);
        Add("删除", () => field.SelectedText = "", () => Writable() && Selected());
        menu.Items.Add(new Separator());
        Add("全选", field.SelectAll, () => !string.IsNullOrEmpty(field.Text));
        void Refresh()
        {
            foreach (var (item, can) in actions) item.IsEnabled = can();
        }
        menu.Opening += (_, _) => Refresh();
        menu.Opened += (_, _) => Refresh(); // Keyboard and programmatic opens can bypass Opening.
        field.ContextMenu = menu;
    }
}
