#import <Cocoa/Cocoa.h>

@interface Rows : NSObject<NSTableViewDataSource,NSTableViewDelegate>
@end
@implementation Rows
- (NSInteger)numberOfRowsInTableView:(NSTableView *)tableView { return 4; }
- (NSView *)tableView:(NSTableView *)tableView viewForTableColumn:(NSTableColumn *)column row:(NSInteger)row {
    return [NSTextField labelWithString:[NSString stringWithFormat:@"Row %ld",(long)row]];
}
@end

static void rect(NSRect r) {
    double height=NSScreen.screens.firstObject.frame.size.height;
    double x=floor(NSMinX(r)), y=floor(height-NSMaxY(r));
    printf(" %.0f %.0f %.0f %.0f",x,y,ceil(NSMaxX(r))-x,ceil(height-NSMinY(r))-y);
}

int main(int argc,char **argv) {
    @autoreleasepool {
        if (argc!=2) return 2;
        NSApplication *app=NSApplication.sharedApplication;
        [app setActivationPolicy:NSApplicationActivationPolicyAccessory];
        NSRect frame=NSMakeRect(atoi(argv[1]),250,340,270);
        NSWindow *window=[[NSWindow alloc] initWithContentRect:frame styleMask:NSWindowStyleMaskTitled
            backing:NSBackingStoreBuffered defer:NO];
        window.title=@"FlyPin list";
        Rows *rows=[Rows new];
        NSTableView *table=[[NSTableView alloc] initWithFrame:NSMakeRect(30,32,280,200)];
        table.style=NSTableViewStylePlain;
        table.headerView=nil;
        table.intercellSpacing=NSZeroSize;
        table.rowHeight=44;
        NSTableColumn *column=[[NSTableColumn alloc] initWithIdentifier:@"row"];
        column.width=280;
        [table addTableColumn:column];
        table.dataSource=rows;
        table.delegate=rows;
        [window.contentView addSubview:table];
        [table reloadData];
        [window orderFrontRegardless];
        [window display];
        dispatch_async(dispatch_get_main_queue(), ^{
            [table layoutSubtreeIfNeeded];
            if ([rows numberOfRowsInTableView:table]!=table.numberOfRows) exit(3);
            printf("%ld",(long)window.windowNumber);
            rect(window.frame);
            rect([window convertRectToScreen:[table convertRect:[table rectOfRow:1] toView:nil]]);
            puts(""); fflush(stdout);
        });
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED,0), ^{
            if (getchar()=='b') {
                dispatch_semaphore_t gate=dispatch_semaphore_create(0);
                dispatch_async(dispatch_get_main_queue(), ^{
                    puts("blocked"); fflush(stdout);
                    dispatch_semaphore_wait(gate,dispatch_time(DISPATCH_TIME_NOW,8*NSEC_PER_SEC));
                    puts("ready"); fflush(stdout);
                });
                if (getchar()=='r') dispatch_semaphore_signal(gate);
                getchar();
            }
            dispatch_async(dispatch_get_main_queue(), ^{
                table.dataSource=nil; table.delegate=nil;
                (void)rows;
                [app terminate:nil];
            });
        });
        [app run];
    }
    return 0;
}
