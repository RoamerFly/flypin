using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    // On Wayland, unmapping on key down delivers the unmatched release to
    // the restored application. Keep this window alive for the physical
    // key pair. Menu, annotation and text commands have already run first.
    private static Func<KeyEventArgs,bool> WaylandExitKeys(Window host, Func<RegionPicker> current,
        Action cancel, CancellationToken revoked)
    {
        PhysicalKey? held = null;
        RegionPicker? owner = null;
        PixelRect? selection = null;
        RegionAction primary = default;
        object? controlGrace = null;
        bool Ready(RegionPicker p) => (host.IsActive || p.passive) && host.IsVisible && !revoked.IsCancellationRequested &&
            p.depth == 0 && !p.Browsing && !p.confirmPortal && !p.custom && p.textEntry == null &&
            !p.reviewingText && p.OpenMenu == null && p.browser?.Busy != true && p.frameControls?.Busy != true &&
            p.anchor == null && p.moving == null && p.ink?.Active != true;

        host.Deactivated += (_,_) => { held = null; owner = null; controlGrace = null; };
        host.AddHandler(PointerPressedEvent, (_,_) => owner = null, RoutingStrategies.Tunnel, true);
        host.AddHandler(KeyDownEvent, (_,e) => {
            if (held == null) return;
            if (held == e.PhysicalKey) e.Handled = true; // auto-repeat
            else owner = null;
        }, RoutingStrategies.Tunnel, true);
        void Complete()
        {
            var key = held;
            var saved = owner;
            held = null;
            owner = null;
            controlGrace = null;
            if (saved == null || saved != current() || !Ready(saved) ||
                saved.recalled != selection) return;
            if (key == PhysicalKey.Escape) cancel();
            else if (saved.CanChooseAction && saved.primary == primary)
                saved.ChooseAction(key == PhysicalKey.C ? RegionAction.Copy : primary);
        }

        host.AddHandler(KeyUpEvent, (_,e) => {
            if (held == PhysicalKey.C && controlGrace != null &&
                e.PhysicalKey is PhysicalKey.ControlLeft or PhysicalKey.ControlRight)
            {
                if ((e.KeyModifiers & ~KeyModifiers.Control) != 0) owner = null;
                Complete();
                return;
            }
            if (e.PhysicalKey != held) return;
            e.Handled = true;
            if (held == PhysicalKey.C && e.KeyModifiers == KeyModifiers.Control && owner != null)
            {
                // Either key can be released first. Consume a near-simultaneous
                // Ctrl release here, but never require the user to let go of Ctrl.
                var ticket = controlGrace = new object();
                Avalonia.Threading.DispatcherTimer.RunOnce(() =>
                {
                    if (controlGrace == ticket) Complete();
                }, TimeSpan.FromMilliseconds(140));
                return;
            }
            if (e.KeyModifiers != KeyModifiers.None) owner = null;
            Complete();
        }, RoutingStrategies.Tunnel, true);

        return e => {
            var p = current();
            if (!Ready(p)) return false;
            bool copy = e.Key == Key.C && e.PhysicalKey == PhysicalKey.C &&
                e.KeyModifiers == KeyModifiers.Control && p.CanChooseAction;
            if (!copy && e.KeyModifiers != KeyModifiers.None) return false;
            bool escape = e.Key == Key.Escape && e.PhysicalKey == PhysicalKey.Escape;
            // Enter in a visible conversation dispatches Ask, not Copy.
            // Both commands close the picker and restore the source window.
            bool accept = e.Key == Key.Enter && e.PhysicalKey is PhysicalKey.Enter or PhysicalKey.NumPadEnter &&
                p.CanChooseAction && p.primary is RegionAction.Copy or RegionAction.Ask;
            if (!escape && !accept && !copy) return false;
            controlGrace = null;
            held = e.PhysicalKey;
            owner = p;
            selection = p.recalled;
            primary = p.primary;
            return true;
        };
    }
}
