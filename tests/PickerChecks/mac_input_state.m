// Read the login session from a fresh process before and after the UI case.
#import <Carbon/Carbon.h>
#import <Foundation/Foundation.h>

static NSString *identifier(TISInputSourceRef source) {
    return (__bridge NSString *)TISGetInputSourceProperty(source,kTISPropertyInputSourceID);
}

int main(void) {
    @autoreleasepool {
        TISInputSourceRef current=TISCopyCurrentKeyboardInputSource();
        if (!current || !identifier(current).length) return 2;
        puts(identifier(current).UTF8String);
        CFRelease(current);
        NSArray *sources=CFBridgingRelease(TISCreateInputSourceList(NULL,false));
        NSMutableArray<NSString *> *names=[NSMutableArray array];
        for (id item in sources) {
            TISInputSourceRef s=(__bridge TISInputSourceRef)item;
            if (TISGetInputSourceProperty(s,kTISPropertyInputSourceIsEnabled)==kCFBooleanTrue) {
                NSString *name=identifier(s);
                if (!name.length) return 3;
                [names addObject:name];
            }
        }
        if (!names.count) return 4;
        for (NSString *name in [names sortedArrayUsingSelector:@selector(compare:)]) puts(name.UTF8String);
    }
    return 0;
}
