#import <AppKit/AppKit.h>
#import <ApplicationServices/ApplicationServices.h>
#include <unistd.h>
#include <string.h>
#import <CoreGraphics/CoreGraphics.h>
#include <math.h>

static pid_t target;
static int visited;
static NSMutableArray *trace;
static id readAX(id node, NSString *key) {
    if (!node) return nil;
    CFTypeRef value=NULL;
    AXError rc=AXUIElementCopyAttributeValue((__bridge AXUIElementRef)node,(__bridge CFStringRef)key,&value);
    return rc==kAXErrorSuccess ? CFBridgingRelease(value) : nil;
}
static BOOL own(id node) {
    pid_t pid=0;
    return node && AXUIElementGetPid((__bridge AXUIElementRef)node,&pid)==kAXErrorSuccess && pid==target;
}
static NSString *text(id node, NSString *key) {
    id value=readAX(node,key);
    return [value isKindOfClass:NSString.class]?value:@"";
}
static BOOL label(id node, NSString *name) {
    return [text(node,@"AXTitle") isEqual:name] || [text(node,@"AXValue") isEqual:name];
}
static void collect(id node,NSMutableArray *items,int level) {
    if (level>22 || ++visited>800 || !own(node)) return;
    NSString *role=text(node,@"AXRole");
    if ([@[@"AXButton",@"AXMenuItem",@"AXPopUpButton",@"AXMenuButton",@"AXComboBox",@"AXRadioButton",@"AXRadioGroup",@"AXCheckBox",@"AXSegmentedControl",@"AXWindow",@"AXSheet"] containsObject:role]) {
        [items addObject:node];
        if (trace.count<90) [trace addObject:[NSString stringWithFormat:@"%@ %@ / %@ / %@",role,
            text(node,@"AXTitle"),text(node,@"AXValue"),text(node,@"AXDescription")]];
    }
    for (id child in readAX(node,@"AXChildren")) collect(child,items,level+1);
}
static id find(NSArray *items,NSString *role,NSString *name) {
    id hit=nil;
    for (id node in items) {
        if (![text(node,@"AXRole") isEqual:role] || !label(node,name)) continue;
        if (hit && ![hit isEqual:node]) return nil;
        hit=node;
    }
    return hit;
}
// No keystrokes or default-button actions. Only the known elements of
// the tested process may receive a direct AXPress.
static BOOL media(id node,NSString *name) {
    for (NSString *key in @[@"AXTitle",@"AXValue"]) {
        NSString *s=text(node,key);
        if ([s isEqual:name] || [s hasPrefix:[name stringByAppendingString:@" "]] ||
            [s hasPrefix:[name stringByAppendingString:@"\n"]]) return YES;
    }
    return NO;
}
static id paper(NSArray *items,NSString *role,NSString *name) {
    id result=nil;
    for (id node in items) {
        if (![text(node,@"AXRole") isEqual:role] || !media(node,name)) continue;
        if (result && ![result isEqual:node]) return nil;
        result=node;
    }
    return result;
}
static BOOL named(id node,NSString *name) {
    return label(node,name) || [text(node,@"AXDescription") isEqual:name] || [text(node,@"AXHelp") isEqual:name];
}
static BOOL directionRole(NSString *role) {
    return [@[@"AXRadioButton",@"AXCheckBox",@"AXButton"] containsObject:role];
}
static void directionReport(NSArray *items,int stage) {
    NSMutableArray *summary=[NSMutableArray array];
    for (id node in items) {
        NSString *role=text(node,@"AXRole");
        BOOL landscape=named(node,@"Landscape"),portrait=named(node,@"Portrait");
        if (!portrait && !landscape && ![role isEqual:@"AXRadioButton"]) continue;
        NSString *which=landscape?@"Landscape":portrait?@"Portrait":text(node,@"AXTitle");
        [summary addObject:[NSString stringWithFormat:@"%@/%@ val=%@ sel=%@ id=%@",role,which,
            readAX(node,@"AXValue")?:@"-",readAX(node,@"AXSelected")?:@"-",text(node,@"AXIdentifier")]];
    }
    fprintf(stderr,"orientation stage%d %s\n",stage,
        summary.count?[summary componentsJoinedByString:@", "].UTF8String:"not exposed");
}
static BOOL press(id node,NSString *role,NSString *name,BOOL confirmed) {
    BOOL queue=([role isEqual:@"AXPopUpButton"] && [name isEqual:@"FlyPinLetter"]) ||
               ([role isEqual:@"AXMenuItem"] && [name isEqual:@"FlyPinA4"]);
    BOOL size=([role isEqual:@"AXPopUpButton"] && [@[@"US Letter",@"Letter"] containsObject:name]) ||
              ([role isEqual:@"AXMenuItem"] && [name isEqual:@"A4"]);
    BOOL button=[role isEqual:@"AXButton"] && ([name isEqual:@"Cancel"] ||
        (confirmed && [name isEqual:@"Print"] && [text(node,@"AXTitle") isEqual:@"Print"]));
    BOOL direction=([name isEqual:@"Landscape"] && (directionRole(role) || [role isEqual:@"AXMenuItem"])) ||
                   ([name isEqual:@"Portrait"] && [role isEqual:@"AXPopUpButton"]);
    if (!(queue || size || button || direction) || !own(node) || ![text(node,@"AXRole") isEqual:role] ||
        !(size ? media(node,name) : direction ? named(node,name) : label(node,name)) || ![readAX(node,@"AXEnabled") boolValue]) return NO;
    AXError rc=AXUIElementPerformAction((__bridge AXUIElementRef)node,kAXPressAction);
    fprintf(stderr,"AXPress %s %s result=%d\n",role.UTF8String,name.UTF8String,rc);
    return rc==kAXErrorSuccess;
}
static BOOL localApproval(void) {
    fprintf(stdout,"READY %d FlyPinA4\n",target);
    fflush(stdout);
    char line[64]={0};
    if (!fgets(line,sizeof line,stdin)) return NO;
    return [[NSString stringWithUTF8String:line] isEqual:[NSString stringWithFormat:@"LOCAL %d FlyPinA4\n",target]];
}
// Offline decoder only. It never creates an AX target or a print operation.
static int verifyPDF(const char *path,const char *entry) {
    BOOL pin=!strcmp(entry,"pin"), board=!strcmp(entry,"board");
    if (!pin && !board && strcmp(entry,"selection")) return 2;
    NSURL *url=[NSURL fileURLWithPath:[NSString stringWithUTF8String:path]];
    CGPDFDocumentRef doc=CGPDFDocumentCreateWithURL((__bridge CFURLRef)url);
    if (!doc) { puts("Cannot read local PDF"); return 4; }
    size_t count=CGPDFDocumentGetNumberOfPages(doc);
    CGPDFPageRef page=count==1 ? CGPDFDocumentGetPage(doc,1) : NULL;
    if (!page) {
        printf("Expected a single readable page, got %zu\n",count);
        CGPDFDocumentRelease(doc);
        return 4;
    }
    CGRect box=CGPDFPageGetBoxRect(page,kCGPDFMediaBox);
    int angle=CGPDFPageGetRotationAngle(page);
    BOOL swap=(angle%180)!=0;
    double w=swap?box.size.height:box.size.width;
    double h=swap?box.size.width:box.size.height;
    printf("CoreGraphics pages=1 page=%.2fx%.2f rot=%d ",w,h,angle);
    if (!isfinite(w) || !isfinite(h) || angle%90!=0 ||
        fabs(fmin(w,h)-595)>=2 || fabs(fmax(w,h)-842)>=2) {
        puts("Expected A4");
        CGPDFDocumentRelease(doc);
        return 4;
    }
    size_t width=(size_t)ceil(w),height=(size_t)ceil(h);
    CGColorSpaceRef space=CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
    CGContextRef ctx=CGBitmapContextCreate(NULL,width,height,8,width*4,space,
        kCGImageAlphaPremultipliedLast|kCGBitmapByteOrder32Big);
    CGColorSpaceRelease(space);
    if (!ctx) {
        puts("No sRGB bitmap");
        CGPDFDocumentRelease(doc);
        return 4;
    }
    CGRect dest=CGRectMake(0,0,width,height);
    CGContextSetRGBFillColor(ctx,1,1,1,1);
    CGContextFillRect(ctx,dest);
    CGContextConcatCTM(ctx,CGPDFPageGetDrawingTransform(page,kCGPDFMediaBox,dest,0,true));
    CGContextDrawPDFPage(ctx,page);
    CGContextFlush(ctx);
    const unsigned char *rgb=(const unsigned char *)CGBitmapContextGetData(ctx)+
        (height/2)*CGBitmapContextGetBytesPerRow(ctx)+(width/2)*4;
    printf("center=(%u,%u,%u)\n",rgb[0],rgb[1],rgb[2]);
    BOOL match=abs(rgb[0]-(board?255:0))<=30 && abs(rgb[1]-(pin?255:0))<=30 &&
               abs(rgb[2]-(board?0:255))<=30;
    // Coordinates in the oriented device bitmap. A portrait sheet can contain
    // a rotated illustration, so report its actual extent even on failure.
    size_t left=width,top=height,right=0,bottom=0,countRGB=0;
    const unsigned char *base=CGBitmapContextGetData(ctx);
    for (size_t y=0;y<height;y++) {
        const unsigned char *pixel=base+y*CGBitmapContextGetBytesPerRow(ctx);
        for (size_t x=0;x<width;x++,pixel+=4) {
            if (abs(pixel[0]-(board?255:0))>30 || abs(pixel[1]-(pin?255:0))>30 ||
                abs(pixel[2]-(board?0:255))>30) continue;
            left=MIN(left,x); top=MIN(top,y); right=MAX(right,x+1); bottom=MAX(bottom,y+1);
            countRGB++;
        }
    }
    double bw=countRGB?right-left:0, bh=countRGB?bottom-top:0;
    CGRect crop=CGPDFPageGetBoxRect(page,kCGPDFCropBox);
    double dx=((double)left+right-width)*0.5,dy=((double)top+bottom-height)*0.5;
    printf("bbox=%zu,%zu %.0fx%.0f centeredDelta=%.1f,%.1f pixels=%zu crop=%.1fx%.1f\n",
        left,top,bw,bh,dx,dy,countRGB,crop.size.width,crop.size.height);
    BOOL layout=countRGB && fabs(dx)<=6 && fabs(dy)<=6 && countRGB>=bw*bh*.97 &&
        fabs(bw/bh-(w<h?2.0/3:1.5))<.035 && fabs(MAX(bw,bh)-(MAX(w,h)-72))<=3;
    CGContextRelease(ctx);
    CGPDFDocumentRelease(doc);
    // The socket backend can rotate landscape artwork onto portrait media.
    // Verify the native orientation separately, and the full artwork here.
    if (pin && w>h) { puts("Wrong page direction"); return 4; }
    if (!match) { puts("Wrong source image"); return 4; }
    if (!layout) { puts("Wrong image layout"); return 4; }
    return 0;
}

int main(int argc,const char **argv) {
    @autoreleasepool {
        if (argc==4 && !strcmp(argv[1],"--verify-pdf")) return verifyPDF(argv[2],argv[3]);
        NSDictionary *env=NSProcessInfo.processInfo.environment;
        if (argc!=3 || ![env[@"RUNNER_ENVIRONMENT"] isEqual:@"github-hosted"] ||
            ![env[@"GITHUB_ACTIONS"] isEqual:@"true"] || ![env[@"FLYPIN_MAC_PRINT_LOOPBACK"] isEqual:@"1"] ||
            ![env[@"CUPS_SERVER"] isEqual:@"/private/var/run/cupsd"] ||
            ![env[@"FLYPIN_PRINT_LOCAL"] isEqual:@"1"] || ![env[@"FLYPIN_CHECK_INCREMENT"] isEqual:@"hosted-print"] ||
            ![@[@"selection",@"board",@"pin"] containsObject:env[@"FLYPIN_PRINT_ENTRY"]] ||
            !AXIsProcessTrusted() || isatty(STDIN_FILENO)) {
            fprintf(stderr,"Hosted local print probe requires existing AX access and controller\n"); return 2;
        }
        BOOL submit=!strcmp(argv[2],"submit");
        if (!submit && strcmp(argv[2],"cancel")) return 2;
        target=atoi(argv[1]);
        if (target<2) return 2;
        id app=CFBridgingRelease(AXUIElementCreateApplication(target));
        AXUIElementSetMessagingTimeout((__bridge AXUIElementRef)app,1.5);
        NSDate *limit=[NSDate dateWithTimeIntervalSinceNow:31];
        int stage=0,reported=-1;
        id selector=nil;
        while (limit.timeIntervalSinceNow>0) @autoreleasepool {
            usleep(220000);
            trace=[NSMutableArray array];
            visited=0;
            NSMutableArray *items=[NSMutableArray array];
            id window=readAX(app,@"AXFocusedWindow");
            if (!window) window=[readAX(app,@"AXWindows") firstObject];
            collect(window,items,0);
            if (stage==1 || stage==3 || stage==5) {
                NSString *choiceName=stage==1?@"FlyPinA4":stage==3?@"A4":@"Landscape";
                id choice=stage!=3 ? find(items,@"AXMenuItem",choiceName) : paper(items,@"AXMenuItem",choiceName);
                if (!choice) {
                    NSMutableArray *menu=[NSMutableArray array];
                    visited=0;
                    collect(selector,menu,0);
                    choice=stage!=3 ? find(menu,@"AXMenuItem",choiceName) : paper(menu,@"AXMenuItem",choiceName);
                }
                if (!choice) continue;
                if (!press(choice,@"AXMenuItem",choiceName,NO)) break;
                stage++;
                usleep(750000);
                continue;
            }
            id cancel=find(items,@"AXButton",@"Cancel");
            id print=find(items,@"AXButton",@"Print");
            if (!cancel || !print) continue;
            if (stage!=reported) { directionReport(items,stage); reported=stage; }
            if (stage==0) {
                selector=find(items,@"AXPopUpButton",@"FlyPinLetter");
                if (!selector) continue;
                if (!press(selector,@"AXPopUpButton",@"FlyPinLetter",NO)) break;
                stage=1;
                continue;
            }
            id printer=find(items,@"AXPopUpButton",@"FlyPinA4");
            if (!printer || find(items,@"AXPopUpButton",@"FlyPinLetter")) continue;
            if (!submit) {
                if (!press(cancel,@"AXButton",@"Cancel",NO)) break;
                fprintf(stderr,"CANCELLED FlyPinA4\n");
                return 0;
            }
            if (stage==2 && !paper(items,@"AXPopUpButton",@"A4")) {
                NSString *name=@"US Letter";
                selector=paper(items,@"AXPopUpButton",name);
                if (!selector) {
                    name=@"Letter";
                    selector=paper(items,@"AXPopUpButton",name);
                }
                if (selector) {
                    if (!press(selector,@"AXPopUpButton",name,NO)) break;
                    stage=3;
                    continue;
                }
            }
            if (stage<5 && ![env[@"FLYPIN_PRINT_ENTRY"] isEqual:@"pin"]) {
                id option=nil;
                for (id candidate in items) {
                    if (!directionRole(text(candidate,@"AXRole")) || !named(candidate,@"Landscape") ||
                        ![readAX(candidate,@"AXEnabled") boolValue]) continue;
                    if (option && ![option isEqual:candidate]) { option=nil; break; }
                    option=candidate;
                }
                if (option && ![readAX(option,@"AXSelected") boolValue] && ![readAX(option,@"AXValue") boolValue]) {
                    if (!press(option,text(option,@"AXRole"),@"Landscape",NO)) break;
                    stage=6;
                    usleep(750000);
                    continue;
                }
                if (!option && (selector=find(items,@"AXPopUpButton",@"Portrait"))) {
                    if (!press(selector,@"AXPopUpButton",@"Portrait",NO)) break;
                    stage=5;
                    continue;
                }
            }
            fprintf(stderr,"Panel before submission:\n%s\n",[trace componentsJoinedByString:@"\n"].UTF8String);
            if (![readAX(print,@"AXEnabled") boolValue]) continue;
            if (!localApproval() || !own(printer) || !label(printer,@"FlyPinA4") ||
                ![readAX(app,@"AXFocusedWindow") isEqual:window] ||
                !press(print,@"AXButton",@"Print",YES)) break;
            fprintf(stderr,"SUBMITTED FlyPinA4\n");
            return 0;
        }
        fprintf(stderr,"Stopped stage=%d visited=%d\n%s\n",stage,visited,
            [trace componentsJoinedByString:@"\n"].UTF8String);
        return 3;
    }
}
