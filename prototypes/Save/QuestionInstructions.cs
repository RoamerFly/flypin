using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using System.Text;

namespace FlyPin.Desktop;

public partial class QuestionWindow
{
    private const int InstructionLimit = 4000;
    private static string InstructionsFile => Path.Combine(Portable.Data, "question-instructions.txt");
    private static readonly UTF8Encoding InstructionEncoding = new(false, true);
    private string instructions = "";
    private bool instructionsRemembered, rulesEdited, rulesSessionOnly;

    // An edit made directly in the upper field follows the classic behavior.
    // Respect an explicit session-only choice made in the detailed editor.
    private bool TrySaveEditedRules()
    {
        if (!rulesEdited) return true;
        try { ApplyInstructions(SharedRules.Text, !rulesSessionOnly); return true; }
        catch (Exception)
        {
            Status.Text = "未能保存统一要求。请检查目录权限，或点击统一要求并取消记住后重试。";
            return false;
        }
    }

    private static string ValidInstructions(string? value)
    {
        if (value == null) return "";
        if (value.Length > InstructionLimit || value.Contains('\0'))
            throw new InvalidDataException("请填写 4000 字以内的统一要求。");
        return value.Trim();
    }

    private void LoadInstructions()
    {
        // Never send instructions from a migrated XML profile without showing them first.
        try
        {
            var file = new FileInfo(InstructionsFile);
            if (file.Exists)
            {
                if (file.LinkTarget != null || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    file.Length > InstructionLimit * 4) throw new InvalidDataException();
                using var input = file.OpenRead();
                var bytes = new byte[checked((int)file.Length)];
                input.ReadExactly(bytes);
                instructions = ValidInstructions(InstructionEncoding.GetString(bytes));
                instructionsRemembered = true;
            }
        }
        catch (Exception) { Status.Text = "无法读取本机的统一要求。本次问答暂不使用，请重新设置。"; }
        RefreshInstructions();
    }

    private void RefreshInstructions()
    {
        Rules.Content = instructions.Length == 0 ? "统一要求" : "统一要求 ✓";
        ToolTip.SetTip(Rules, instructions.Length == 0 ? "设置每次提问都要遵循的要求" :
            "新问题会附带统一要求。点击查看或修改。");
    }

    private void ApplyInstructions(string? value, bool remember)
    {
        string next = ValidInstructions(value);
        bool store = remember && next.Length > 0;
        if (store)
        {
            Directory.CreateDirectory(Portable.Data);
            string path = InstructionsFile, temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, next, InstructionEncoding);
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
        }
        else if (instructionsRemembered)
        {
            File.Delete(InstructionsFile);
        }
        instructions = next;
        instructionsRemembered = store;
        rulesSessionOnly = !remember;
        SharedRules.Text = next;
        rulesEdited = false;
        RefreshInstructions();
    }

    private async void EditInstructions(object? sender, RoutedEventArgs e)
    {
        if (configuring || selecting || closed || editor == null) return;
        if (FullscreenFront()) { Status.Text = "请退出全屏后再编辑统一要求。"; return; }
        configuring = true;
        try
        {
            var field = new TextBox { Text = instructions, Height = 126, AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap, MaxLength = InstructionLimit,
                PlaceholderText = "例如，先给出结论，再用一句话解释原因。" };
            SaveWindow.ConfigureEditor(field);
            var remember = new CheckBox { Content = "在本机记住并用于下次问答（明文保存）",
                IsChecked = instructionsRemembered };
            var legacy = new Button { Content = "载入旧版要求" };
            var clear = new Button { Content = "清空" };
            var cancel = new Button { Content = "取消", IsCancel = true };
            var apply = new Button { Content = "应用" };
            apply.Classes.Add("accent");
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = "取消记住或清空后应用，会移除本机副本。旧版设置保留。" };
            var dialog = new Window { Title = "截图问答 · 统一要求", Width = 500,
                SizeToContent = SizeToContent.Height, CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new StackPanel { Margin = new(20), Spacing = 12, Children = {
                    new TextBlock { TextWrapping = TextWrapping.Wrap,
                        Text = "发送新问题时一并提交给所选模型，最多 4000 字。新对话会保留这项要求，已排队的问题沿用入队时的要求。" },
                    field, remember, status,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8, Children = { legacy, clear, cancel, apply } }
                }} };
            dialog.Opened += (_, _) => field.Focus();
            legacy.Click += (_, _) =>
            {
                try
                {
                    string old = ValidInstructions(HistorySettings.LegacyValue(Portable.Data, "ChatInstructions"));
                    if (old.Length == 0) { status.Text = "没有找到旧版统一要求。"; return; }
                    field.Text = old;
                    status.Text = "已载入旧版要求，请核对后再应用。";
                }
                catch (Exception) { status.Text = "无法读取旧版要求，请手动填写。"; }
            };
            clear.Click += (_, _) => { field.Clear(); remember.IsChecked = false; field.Focus(); };
            cancel.Click += (_, _) => dialog.Close(false);
            apply.Click += (_, _) =>
            {
                try { ApplyInstructions(field.Text, remember.IsChecked == true); }
                catch (InvalidDataException error) { status.Text = error.Message; return; }
                catch (Exception) { status.Text = "无法更新本机副本，请检查数据目录的写入权限。"; return; }
                dialog.Close(true);
            };
            await editor.ShowSettingsDialog(dialog, this);
        }
        catch (Exception) { if (!closed) Status.Text = "无法打开统一要求，请稍后重试。"; }
        finally { configuring = false; if (!closed) FocusDraft(); }
    }
}
