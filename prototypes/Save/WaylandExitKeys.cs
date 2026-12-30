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
        bool Ready(RegionPicker p) => host.IsActive && host.IsVisible && !revoked.IsCancellationRequested &&
            p.depth == 0 && !p.Browsing && !p.confirmPortal && !p.custom && p.textEntry == null &&
            !p.reviewingText && p.OpenMenu == null && p.browser?.Busy != true && p.frameControls?.Busy != true &&
            p.anchor == null && p.moving == null && p.ink?.Active != true;

        host.Deactivated += (_,_) => { held = null; owner = null; };
        host.AddHandler(PointerPressedEvent, (_,_) => owner = null, RoutingStrategies.Tunnel, true);
        host.AddHandler(KeyDownEvent, (_,e) => {
            if (held == null) return;
            if (held == e.PhysicalKey) e.Handled = true; // auto-repeat
            else owner = null;
        }, RoutingStrategies.Tunnel, true);
        host.AddHandler(KeyUpEvent, (_,e) => {
            if (e.PhysicalKey != held) return;
            var saved = owner;
            held = null;
            owner = null;
            e.Handled = true;
            if (saved == null || saved != current() || !Ready(saved) ||
                saved.recalled != selection || e.KeyModifiers != KeyModifiers.None) return;
            if (e.PhysicalKey == PhysicalKey.Escape) cancel();
            else if (saved.CanChooseAction && saved.primary == primary)
                saved.ChooseAction(primary);
        }, RoutingStrategies.Tunnel, true);

        return e => {
            var p = current();
            if (e.KeyModifiers != KeyModifiers.None || !Ready(p)) return false;
            bool escape = e.Key == Key.Escape && e.PhysicalKey == PhysicalKey.Escape;
            // Enter in a visible conversation dispatches Ask, not Copy.
            // Both commands close the picker and restore the source window.
            bool accept = e.Key == Key.Enter && e.PhysicalKey is PhysicalKey.Enter or PhysicalKey.NumPadEnter &&
                p.CanChooseAction && p.primary is RegionAction.Copy or RegionAction.Ask;
            if (!escape && !accept) return false;
            held = e.PhysicalKey;
            owner = p;
            selection = p.recalled;
            primary = p.primary;
            return true;
        };
    }
}
