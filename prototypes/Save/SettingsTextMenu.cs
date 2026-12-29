using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using System.Runtime.InteropServices;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
#if CLASSIC_NATIVE
    internal static bool? EditorClipboardText;
#endif

    [DllImport("user32")]
    private static extern bool IsClipboardFormatAvailable(uint format);

    private static bool HasClipboardText(bool desktopText)
    {
#if CLASSIC_NATIVE
        if (EditorClipboardText is bool supplied) return supplied;
#endif
        // Avalonia's CanPaste only describes the editor. On Windows, check
        // the advertised Unicode text format without reading clipboard data.
        return OperatingSystem.IsWindows() ? IsClipboardFormatAvailable(13) : desktopText;
    }

    private static void ConfigureTextMenu(TextBox field) =>
        ConfigureTextMenu(field,field,()=>field.Text,()=>field.SelectionStart!=field.SelectionEnd,
            field.Copy,field.SelectAll);

    internal static void ConfigureResultMenu(SelectableTextBlock field) =>
        ConfigureTextMenu(field,null,()=>field.Text,()=>field.SelectionStart!=field.SelectionEnd,
            field.Copy,field.SelectAll);

    // Keep permission checks at both opening and invocation. A result may
    // become read-only, or a password may be masked again, with the menu up.
    private static void ConfigureTextMenu(Control field,TextBox? editor,Func<string?> text,Func<bool> selected,
        Action copy,Action selectAll)
    {
        var menu = new ContextMenu();
        int generation = 0;
        bool desktopText = false;
        var actions = new List<(MenuItem Item, Func<bool> Can)>();
        bool Writable() => field.IsEffectivelyEnabled && editor is { IsReadOnly:false };
        bool Copyable() => field.IsEffectivelyEnabled && (editor==null || editor.PasswordChar=='\0') && selected();
        void Add(string label, Action execute, Func<bool> can)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => { if (can()) execute(); };
            actions.Add((item, can));
            menu.Items.Add(item);
        }
        // 1.0.1 JadeField only adds Redo to RichTextBox. The multiline
        // workbench note and PasteBox question draft are plain TextBoxes.
        Add("撤销", () => editor?.Undo(), () => Writable() && editor!.CanUndo);
        menu.Items.Add(new Separator());
        Add("剪切", () => editor?.Cut(), () => Writable() && Copyable());
        Add("复制", copy, Copyable);
        Add("粘贴", () => editor?.Paste(), () => Writable() && editor!.CanPaste && HasClipboardText(desktopText));
        Add("删除", () => editor!.SelectedText = "", () => Writable() && selected());
        menu.Items.Add(new Separator());
        Add("全选", selectAll, () => field.IsEffectivelyEnabled && !string.IsNullOrEmpty(text()));
        void Refresh()
        {
            foreach (var (item, can) in actions) item.IsEnabled = can();
        }
        menu.Opening += (_, _) => { desktopText = false; Refresh(); };
        menu.Opened += async (_, _) =>
        {
            int current = ++generation;
            desktopText = false;
            Refresh(); // Keyboard and programmatic opens can bypass Opening.
            if (OperatingSystem.IsWindows() || !Writable() || TopLevel.GetTopLevel(field)?.Clipboard is not { } clipboard) return;
            // Ask only for advertised formats. A delayed X11/Wayland reply
            // belongs to this invocation, never the next context menu.
            try
            {
                var formats = await clipboard.GetDataFormatsAsync();
                if (generation != current) return;
                desktopText = formats.Contains(DataFormat.Text);
                Refresh();
            }
            catch (Exception) { /* The clipboard owner may have exited. */ }
        };
        menu.Closed += (_, _) => { ++generation; desktopText = false; };
        field.ContextMenu = menu;
    }
}
