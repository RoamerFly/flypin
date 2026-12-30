// Loaded only into the isolated FlyPin test. Count the F6 delivery to this
// picker before Avalonia translates it. Never listen outside the application.
#import <AppKit/AppKit.h>
#import <Carbon/Carbon.h>

static id localObserver;
static int downs, ups, wrong;

int beginPickerF6(void *handle) {
    NSWindow *picker = (__bridge NSWindow *)handle;
    if (!NSThread.isMainThread || !picker || !picker.isVisible || localObserver) return 0;
    downs = ups = wrong = 0;
    localObserver = [NSEvent addLocalMonitorForEventsMatchingMask:(NSEventMaskKeyDown | NSEventMaskKeyUp)
        handler:^NSEvent *(NSEvent *event) {
            if (event.keyCode == kVK_F6) {
                if (event.window != picker || NSApp.keyWindow != picker || !NSApp.isActive || !picker.isKeyWindow)
                    wrong++;
                else if (event.type == NSEventTypeKeyDown) downs++;
                else ups++;
            }
            return event;
        }];
    return localObserver != nil;
}

void endPickerF6(int *down, int *up, int *unexpected) {
    [NSEvent removeMonitor:localObserver];
    localObserver = nil;
    *down = downs;
    *up = ups;
    *unexpected = wrong;
}
