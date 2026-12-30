#import "mac_status_input.m"

// Read only the button already bound by statusPoint. Do not rebind, move
// the status item or alter the menu bar to satisfy the geometry checks.
int residentBounds(int *values) {
    NSStatusBarButton *button=bound;
    NSWindow *window=button.window;
    NSScreen *screen=NSScreen.screens.firstObject;
    if (!NSThread.isMainThread || !button || !screen || !window || !values) return 0;
    NSRect rect=[window convertRectToScreen:[button convertRect:button.bounds toView:nil]];
    values[0]=window.screen==screen;
    values[1]=lrint(NSMinX(rect));
    values[2]=lrint(NSMinY(rect));
    values[3]=lrint(NSWidth(rect));
    values[4]=lrint(NSHeight(rect));
    values[5]=lrint(NSMaxY(screen.visibleFrame));
    values[6]=lrint(NSMaxX(screen.frame));
    values[7]=lrint(NSMaxY(screen.frame));
    return 1;
}
