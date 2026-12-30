using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace FlyPin.Desktop;

internal sealed partial class PinWindow
{
    private Popup? portalExit, portalExitAction;

    // Keep the pin's input region empty. A separate non-modal popup sits
    // against its upper edge, or below it if the compositor flips the popup.
    // Only the popup receives pointer events. No global position is required.
    private void StartPortalExit()
    {
        var handle = new Border { Background = Brush.Parse("#388264"), CornerRadius = new(3),
            Width = 42, Height = 4, HorizontalAlignment = HorizontalAlignment.Center };
        var done = new Button { Width = 156, MinHeight = 0, Height = 10, Focusable = false,
            Padding = new(0), HorizontalContentAlignment = HorizontalAlignment.Center, Content = handle };
        Avalonia.Automation.AutomationProperties.SetName(done,"退出鼠标穿透");
        var popup = new Popup {
            PlacementTarget = Content as Control ?? this,
            Placement = PlacementMode.TopEdgeAlignedLeft,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipY |
                PopupPositionerConstraintAdjustment.SlideX,
            IsLightDismissEnabled = false, Focusable = false, Child = done
        };
        // Keep the strip mapped while the pointer is stationary over it.
        // Replacing it on enter can lose the matching leave on Mutter. A
        // second surface covers only the additional 24 pixels, so it cannot
        // intercept input above the strip while folded.
        var action = new Button { Width = 156, MinHeight = 0, Height = 24, Focusable = false,
            Padding = new(0), HorizontalContentAlignment = HorizontalAlignment.Center, Content = "退出鼠标穿透" };
        var extension = new Popup {
            PlacementTarget = done, Placement = PlacementMode.TopEdgeAlignedLeft,
            PlacementConstraintAdjustment = popup.PlacementConstraintAdjustment,
            IsLightDismissEnabled = false, Focusable = false, Child = action
        };
        portalExit = popup;
        portalExitAction = extension;

        done.PointerEntered += (_,_) =>
        {
            Dispatcher.UIThread.Post(() => {
                if (popup != portalExit || !popup.IsOpen || !done.IsPointerOver || extension.IsOpen) return;
                try { extension.IsOpen = true; }
                catch (Exception error) { System.Diagnostics.Debug.WriteLine(error.Message); }
            },DispatcherPriority.Background);
        };
        void FoldOnLeave()
        {
            // As in 1.0.1, allow a pointer transition between the two parts
            // of the bar before deciding whether the user has left it.
            DispatcherTimer.RunOnce(() => {
                if (popup == portalExit && !done.IsPointerOver && !action.IsPointerOver)
                    extension.IsOpen = false;
            },TimeSpan.FromMilliseconds(130));
        }
        done.PointerExited += (_,_) => FoldOnLeave();
        action.PointerExited += (_,_) => FoldOnLeave();
        void Restore()
        {
            if (popup == portalExit && !IsHitTestVisible) ExitPassThrough();
        }
        done.Click += (_,_) => Restore();
        action.Click += (_,_) => Restore();
        PropertyChanged += PortalExitState;
        RefreshPortalExit();
    }

    private void PortalExitState(object? sender,AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == WindowStateProperty ||
            e.Property == IsHitTestVisibleProperty) RefreshPortalExit();
    }

    private void RefreshPortalExit()
    {
        if (portalExit is not { } popup) return;
        bool Visible() => !exiting && IsVisible && WindowState != WindowState.Minimized && !IsHitTestVisible;
        if (!Visible())
        {
            if (portalExitAction != null) portalExitAction.IsOpen = false;
            popup.IsOpen = false;
            return;
        }
        // A menu that requested pass-through must finish closing before the
        // compositor receives a request for another popup on this surface.
        Dispatcher.UIThread.Post(() => {
            if (portalExit != popup || !Visible() || popup.IsOpen) return;
            try
            {
                popup.IsOpen = true;
                // An in-window overlay would be unreachable on a click-through
                // surface. Never restore the parent's input to make it work.
                if (popup.IsOpen && !popup.IsUsingOverlayLayer) return;
            }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine(error.Message); }
            StopPortalExit();
            report("当前桌面无法显示边缘按钮。可从托盘菜单或贴图组（Ctrl+G）退出鼠标穿透。");
        },DispatcherPriority.Background);
    }

    private void StopPortalExit()
    {
        PropertyChanged -= PortalExitState;
        var popup = portalExit;
        portalExit = null;
        // Unmap the nested action before its parent xdg_popup.
        if (portalExitAction is { } extension)
        {
            portalExitAction = null;
            extension.IsOpen = false;
            extension.Child = null;
            extension.PlacementTarget = null;
        }
        if (popup == null) return;
        popup.IsOpen = false;
        popup.Child = null;
        popup.PlacementTarget = null;
    }
}
