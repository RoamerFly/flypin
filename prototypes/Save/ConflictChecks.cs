using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    internal async Task VerifyConflicts(string output)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            throw new IOException("Missing desktop");
        Folder.Text = output;
        Stem.Text = "副本 测试";
        Format.SelectedIndex = 0;
        string path = Path.Combine(output, "副本 测试.png");
        string profile = Path.Combine(Portable.Data, "image-save.xml");
        byte[] original = "original"u8.ToArray();
        File.WriteAllBytes(path, original);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));

        async Task Choose(string action, Action? before = null)
        {
            var saving = SaveImageAsync();
            Window? dialog;
            while ((dialog = desktop.Windows.SingleOrDefault(w => w.Title == "保存图片 · 同名文件")) == null)
            {
                if (saving.IsCompleted) throw new IOException("No prompt: " + Message.Text);
                await Task.Delay(25, timeout.Token);
            }
            if (CaptureDialog == null || !savingImage) throw new IOException("Inactive prompt");
            await SaveImageAsync();
            before?.Invoke();
            if (action == "close") dialog.Close();
            else if (action != "native")
            {
                var button = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == action);
                if (!button.IsEnabled) throw new IOException("Disabled action: " + action);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            await saving.WaitAsync(timeout.Token);
            if (CaptureDialog != null || savingImage || Directory.GetFiles(output, ".flypin-*.tmp").Length != 0)
                throw new IOException("Save state not released");
        }
        void Unchanged(byte[] expected)
        {
            if (!File.ReadAllBytes(path).SequenceEqual(expected) || File.Exists(profile))
                throw new IOException("Original or history changed before successful save");
        }
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("FLYPIN_TEST_CONFLICT_KEYS") == "1")
        {
            await Choose("native");
            Unchanged(original);
            return;
        }
        var tempProfile = Path.Combine(Portable.Data,"quick-save.json");
        string blocked = Path.Combine(output,"阻塞文件");
        File.WriteAllBytes(blocked,original);
        var editorBytes = encoded;
        var initialName = Stem.Text;
        var initialFolder = Folder.Text;
        new QuickOptions(blocked,"retry.png",false,true).Store();
        async Task QuickChoice(bool retry)
        {
            using var copy = source!.Copy();
            var saving = QuickWrite(this,copy,new(copy.Width,copy.Height,0,"",92,false,true));
            Window? error;
            while ((error = desktop.Windows.SingleOrDefault(w => w.Title == "快速保存失败")) == null)
            {
                if (saving.IsCompleted) throw new IOException("Missing quick prompt");
                await Task.Delay(25,timeout.Token);
            }
            if (CaptureDialog == null || !quickBusy || !savingImage || !error.IsVisible || !OwnedWindows.Contains(error) ||
                !File.ReadAllBytes(blocked).SequenceEqual(original)) throw new IOException("Quick error state");
            await SaveImageAsync();
            if (!error.IsVisible || !savingImage || !quickBusy || !File.ReadAllBytes(path).SequenceEqual(original))
                throw new IOException("Duplicate save bypassed quick prompt");
            if (retry)
            {
                File.Delete(blocked);
                Directory.CreateDirectory(blocked);
            }
            var button = error.GetVisualDescendants().OfType<Button>().Single(b =>
                b.Content as string == (retry ? "重试" : "取消"));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (await saving.WaitAsync(timeout.Token) != retry || CaptureDialog != null || quickBusy || savingImage ||
                !IsEnabled || Stem.Text != initialName || Folder.Text != initialFolder || encoded != editorBytes)
                throw new IOException("Quick save lost editor state");
            Unchanged(original);
        }
        await QuickChoice(false);
        await QuickChoice(true);
        if (!File.ReadAllBytes(Path.Combine(blocked,"retry.png")).SequenceEqual(editorBytes!))
            throw new IOException("Quick retry image changed");
        File.Delete(tempProfile);
        await Choose("取消");
        Unchanged(original);
        await Choose("close");
        Unchanged(original);
        var changed = "modified"u8.ToArray();
        var time = File.GetLastWriteTimeUtc(path);
        await Choose("覆盖", () => {
            File.WriteAllBytes(path, changed);
            File.SetLastWriteTimeUtc(path, time);
        });
        Unchanged(changed);
        if (Message.Text?.Contains("已变更") != true) throw new IOException("Missed stale prompt");
        await Choose("覆盖", () => File.SetAttributes(path, FileAttributes.ReadOnly));
        try { Unchanged(changed); }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
        FileStream? locked = null;
        try
        {
            await Choose("覆盖", () => locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None));
        }
        finally { locked?.Dispose(); }
        Unchanged(changed);
        await Choose("覆盖", () => File.Delete(path));
        if (File.Exists(path) || File.Exists(profile)) throw new IOException("Deleted target was recreated");
        File.WriteAllBytes(path, original);
        File.WriteAllBytes(Path.Combine(output, "副本 测试 (2).png"), changed);
        await Choose("保留两份");
        if (!File.ReadAllBytes(path).SequenceEqual(original) || !File.Exists(profile) ||
            !File.ReadAllBytes(Path.Combine(output, "副本 测试 (3).png")).SequenceEqual(encoded!))
            throw new IOException("Failed to reserve a new name");
        await Choose("覆盖");
        if (!File.ReadAllBytes(path).SequenceEqual(encoded!) || Message.Text?.StartsWith("已保存") != true)
            throw new IOException("Overwrite failed: " + Message.Text);
    }
}
