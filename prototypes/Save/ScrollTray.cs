using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private ScrollController? scrollController;

    internal IDisposable AttachScrollController(Window bar, Action finish, Action? cancel = null,
        Action? configure = null, PixelRect? selection = null)
    {
        if (scrollController != null) throw new InvalidOperationException("长截图控制窗已打开。");
        var controller = new ScrollController(this, bar, finish, cancel,configure,selection);
        scrollController = controller;
        if (tray?.Menu is { } menu) controller.AttachMenu(menu);
        return controller;
    }

    private sealed class ScrollController : IDisposable
    {
        private readonly SaveWindow owner;
        private readonly Window bar;
        private readonly Action finish;
        private readonly Action? configure;
        private readonly PixelRect? selection;
        private readonly NativeMenuItem recallItem = new("找回长截图控制窗");
        private readonly NativeMenuItem finishItem = new("完成长截图");
        private readonly NativeMenuItem stopItem = new("结束长截图");
        private NativeMenu? menu;
        private bool pending, finishing;

        internal ScrollController(SaveWindow owner, Window bar, Action finish, Action? cancel,
            Action? configure,PixelRect? selection)
        {
            this.owner = owner;
            this.bar = bar;
            this.finish = finish;
            this.configure = configure;
            this.selection = selection;
            recallItem.Click += (_, _) => Dispatcher.UIThread.Post(Recall);
            finishItem.Click += (_, _) => Dispatcher.UIThread.Post(Finish);
            stopItem.Click += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (Blocked) return;
                finishing = true;
                pending = false;
                if (cancel == null) bar.Close(); else cancel();
            });
            bar.PropertyChanged += VisibilityChanged;
            bar.Closed += Closed;
            owner.Closed += Closed;
        }

        internal void AttachMenu(NativeMenu target)
        {
            if (menu == target) return;
            DetachMenu();
            menu = target;
            // The optional shortcut-conflict row precedes Capture even when hidden.
            var capture = menu.Items.OfType<NativeMenuItem>().FirstOrDefault(i =>
                i.Header == "截图" || i.Header?.StartsWith("截图    ",StringComparison.Ordinal) == true);
            int index = capture == null ? Math.Min(1,menu.Items.Count) : menu.Items.IndexOf(capture)+1;
            menu.Items.Insert(index, stopItem);
            menu.Items.Insert(index+1, recallItem);
            menu.Items.Insert(index+2, finishItem);
        }

        internal void DetachMenu()
        {
            if (menu == null) return;
            menu.Items.Remove(finishItem);
            menu.Items.Remove(stopItem);
            menu.Items.Remove(recallItem);
            menu = null;
        }

        // Capture is normally busy for this entire session. Only the active
        // controller may bypass that guard, never a modal preview or dialog.
        private bool Blocked => owner.scrollController != this || owner.closed || owner.trayExitPending ||
            finishing || owner.CaptureDialog != null || !owner.IsEnabled || !bar.IsEnabled ||
            bar.OwnedWindows.Any(w => w.IsVisible) ||
            owner.OwnedWindows.Any(w => w != bar && w.IsVisible) ||
            owner.questions?.OwnedWindows.Any(w => w.IsVisible) == true;

        private void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (!pending || change.Property != Window.IsVisibleProperty || !bar.IsVisible) return;
            pending = false;
            Dispatcher.UIThread.Post(Recall);
        }

        internal void Recall()
        {
            if (owner.scrollController != this || owner.closed || owner.trayExitPending || finishing) return;
            var dialog = bar.OwnedWindows.LastOrDefault(w=>w.IsVisible);
            if (dialog != null) { dialog.Activate(); return; }
            if (Blocked) return;
            // The manual next-frame path hides the bar until acquisition ends.
            // Only the capture loop knows when it is safe to show it again.
            if (!bar.IsVisible) { pending = true; return; }
            if (bar.WindowState == WindowState.Minimized) bar.WindowState = WindowState.Normal;
            if (!DesktopCapture.UsesPortal)
            {
                var bounds = new PixelRect(bar.Position,PixelSize.FromSize(bar.ClientSize,MacPointer.DesktopScale(bar.RenderScaling)));
                if (!bar.Screens.All.Any(s=>s.WorkingArea.Contains(bounds)))
                {
                    var screen = (selection is { } target ? bar.Screens.ScreenFromPoint(target.Position) : null) ??
                        bar.Screens.Primary ?? bar.Screens.All.FirstOrDefault();
                    if (screen != null)
                    {
                        var work = screen.WorkingArea;
                        bar.Position = selection is { } box
                            ? ScrollToolbar.CapturePlacement(work,box,MacPointer.DesktopScale(screen.Scaling),(int)Math.Ceiling(bar.Width),
                                (int)Math.Ceiling(bar.Height)).Position : work.Position;
                    }
                }
            }
            bar.Activate();
        }

        internal void Configure()
        {
            if (Blocked || configure == null) { Recall(); return; }
            configure();
        }

        private void Finish()
        {
            if (Blocked) return;
            finishing = true;
            pending = false;
            finish();
        }

        private void Closed(object? sender, EventArgs args) => Dispose();

        public void Dispose()
        {
            if (owner.scrollController != this) return;
            owner.scrollController = null;
            bar.PropertyChanged -= VisibilityChanged;
            bar.Closed -= Closed;
            owner.Closed -= Closed;
            DetachMenu();
        }
    }
}
