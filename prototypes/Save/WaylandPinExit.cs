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
    private Popup? portalExit;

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
        portalExit = popup;
        done.PointerEntered += (_,_) => { done.Content = "退出鼠标穿透"; done.Height = 34; };
        done.PointerExited += (_,_) => {
            // Repositioning the native popup can briefly lose pointer focus.
            Dispatcher.UIThread.Post(() => {
                if (popup != portalExit || done.IsPointerOver) return;
                done.Content = handle;
                done.Height = 10;
            },DispatcherPriority.Background);
        };
        done.Click += (_,_) => {
            if (popup == portalExit && !IsHitTestVisible) ExitPassThrough();
        };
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
        if (!Visible()) { popup.IsOpen = false; return; }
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
        if (popup == null) return;
        popup.IsOpen = false;
        popup.Child = null;
        popup.PlacementTarget = null;
    }
}
