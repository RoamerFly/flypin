using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace FlyPin.Desktop;

public partial class SaveWindow
{
    private ScrollController? scrollController;

    internal IDisposable AttachScrollController(Window bar, Action finish, Action? cancel = null)
    {
        if (scrollController != null) throw new InvalidOperationException("长截图控制窗已打开。");
        var controller = new ScrollController(this, bar, finish, cancel);
        scrollController = controller;
        if (tray?.Menu is { } menu) controller.AttachMenu(menu);
        return controller;
    }

    private sealed class ScrollController : IDisposable
    {
        private readonly SaveWindow owner;
        private readonly Window bar;
        private readonly Action finish;
        private readonly NativeMenuItem recallItem = new("找回长截图控制窗");
        private readonly NativeMenuItem finishItem = new("完成长截图");
        private readonly NativeMenuItem stopItem = new("结束长截图");
        private NativeMenu? menu;
        private bool pending, finishing;

        internal ScrollController(SaveWindow owner, Window bar, Action finish, Action? cancel)
        {
            this.owner = owner;
            this.bar = bar;
            this.finish = finish;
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
            menu.Items.Insert(1, recallItem);
            menu.Items.Insert(2, finishItem);
            menu.Items.Insert(3, stopItem);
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
            if (Blocked) return;
            // The manual next-frame path hides the bar until acquisition ends.
            // Only the capture loop knows when it is safe to show it again.
            if (!bar.IsVisible) { pending = true; return; }
            if (bar.WindowState == WindowState.Minimized) bar.WindowState = WindowState.Normal;
            bar.Activate();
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
