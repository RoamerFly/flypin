#import <Cocoa/Cocoa.h>

static void check(BOOL ready, const char *label) {
    if (!ready) {
        fprintf(stderr, "P06 FAIL %s\n", label);
        exit(1);
    }
}

@interface DialogProbe : NSPanel
@property(strong) NSWindow *question;
@property(strong) NSTextView *field;
@property(strong) NSAlert *error;
@property NSInteger activations;
@end

@implementation DialogProbe
// AppKit filters action targets outside the active modal window.
- (BOOL)worksWhenModal { return YES; }

- (void)capture:(id)sender {
    check(NSApp.modalWindow == self.error.window, "missing error dialog");
    self.activations++;
    NSPanel *selection = [[NSPanel alloc] initWithContentRect:NSMakeRect(10,10,320,160)
        styleMask:NSWindowStyleMaskTitled backing:NSBackingStoreBuffered defer:NO];
    selection.title = @"选择截图区域";
    [selection center];
    [NSRunLoop.currentRunLoop addTimer:[NSTimer timerWithTimeInterval:0.35 repeats:NO block:^(NSTimer *timer) {
        check(NSApp.modalWindow == selection, "nested selection");
        check(selection.visible && self.question.visible && self.error.window.visible, "modal stack");
        [NSApp stopModalWithCode:NSModalResponseOK];
    }] forMode:NSModalPanelRunLoopMode];
    [selection makeKeyAndOrderFront:nil];
    check([NSApp runModalForWindow:selection] == NSModalResponseOK, "selection dismissal");
    [selection orderOut:nil];
    check(NSApp.modalWindow == self.error.window, "return to error");
}

- (void)run {
    self.question = [[NSWindow alloc] initWithContentRect:NSMakeRect(40,40,420,100)
        styleMask:NSWindowStyleMaskTitled backing:NSBackingStoreBuffered defer:NO];
    self.question.title = @"截图问答";
    self.field = [[NSTextView alloc] initWithFrame:self.question.contentView.bounds];
    [self.question.contentView addSubview:self.field];
    [self.question makeKeyAndOrderFront:nil];
    check([self.question makeFirstResponder:self.field], "initial focus");
    self.field.string = @"对比 ";
    [self.field setSelectedRange:NSMakeRange(self.field.string.length, 0)];
    [self.field setMarkedText:@"liang" selectedRange:NSMakeRange(5,0) replacementRange:NSMakeRange(NSNotFound,0)];
    check(self.field.hasMarkedText, "composition");
    [self.field insertText:@"两张截图" replacementRange:NSMakeRange(NSNotFound,0)];
    check(!self.field.hasMarkedText && [self.field.string isEqual:@"对比 两张截图"], "composition commit");
    self.error = [NSAlert new];
    self.error.messageText = @"保存目录不可写";
    [self.error addButtonWithTitle:@"确定"];
    NSMenu *menu = [NSMenu new];
    menu.autoenablesItems = NO;
    NSMenuItem *item = [menu addItemWithTitle:@"再次截图" action:@selector(capture:) keyEquivalent:@""];
    item.target = self;
    item.enabled = YES;
    [NSRunLoop.currentRunLoop addTimer:[NSTimer timerWithTimeInterval:0.3 repeats:NO block:^(NSTimer *timer) {
        [menu performActionForItemAtIndex:0];
        check(self.activations == 1, "one menu action");
        [NSApp stopModalWithCode:NSAlertFirstButtonReturn];
    }] forMode:NSModalPanelRunLoopMode];
    check([self.error runModal] == NSAlertFirstButtonReturn, "dismiss error");
    check(NSApp.modalWindow == nil && self.question.visible, "modal state released");
    [self.question makeKeyAndOrderFront:nil];
    check([self.question makeFirstResponder:self.field], "restore focus");
    [self.field insertText:@"的差异" replacementRange:NSMakeRange(NSNotFound,0)];
    check([self.field.string isEqual:@"对比 两张截图的差异"], "retained draft");
    puts("P06 PASS AppKit nested dialogs, menu action, composition and retained draft");
}
@end

int main(void) {
    @autoreleasepool {
        [NSApplication sharedApplication];
        [NSApp finishLaunching];
        DialogProbe *probe = [[DialogProbe alloc] initWithContentRect:NSMakeRect(0,0,40,40)
            styleMask:NSWindowStyleMaskBorderless backing:NSBackingStoreBuffered defer:NO];
        [probe run];
    }
    return 0;
}
