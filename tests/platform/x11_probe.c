// Run only through the isolated Xvfb harness.
#include <X11/Xlib.h>
#include <X11/Xutil.h>
#include <X11/extensions/XTest.h>
#include <X11/extensions/shape.h>
#include <X11/keysym.h>
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>

static int grab_error;

static int on_error(Display *d, XErrorEvent *e) {
    (void)d;
    if (e->error_code != BadAccess) abort();
    grab_error = e->error_code;
    return 0;
}

static int grab(Display *d, KeyCode key) {
    XSync(d, False);
    grab_error = 0;
    XErrorHandler previous = XSetErrorHandler(on_error);
    XGrabKey(d, key, 0, DefaultRootWindow(d), False, GrabModeAsync, GrabModeAsync);
    XSync(d, False);
    XSetErrorHandler(previous);
    return grab_error;
}

static void click(Display *driver, Display *client, Window expected, int x, int y) {
    XTestFakeMotionEvent(driver, 0, x, y, 0);
    XTestFakeButtonEvent(driver, 1, True, 0);
    XTestFakeButtonEvent(driver, 1, False, 0);
    XSync(driver, False);
    XSync(client, False);
    XEvent event;
    assert(XCheckTypedEvent(client, ButtonPress, &event));
    assert(event.xbutton.window == expected);
}

static void check_pixels(Display *d, Window target, int x, int y) {
    Window child;
    int left, top;
    assert(XTranslateCoordinates(d, target, DefaultRootWindow(d), 0, 0, &left, &top, &child));
    assert(left == x && top == y);
    XImage *image = XGetImage(d, DefaultRootWindow(d), left, top, 320, 160, AllPlanes, ZPixmap);
    assert(image);
    for (int i = 0; i < 320; ++i)
        for (int j = 0; j < 160; ++j)
            assert(XGetPixel(image, i, j) == (i < 160 ? 0x2356abUL : 0xffc040UL));
    XDestroyImage(image);
}

int main(void) {
    if (!getenv("FLYPIN_XVFB_TEST")) return 2;
    Display *d = XOpenDisplay(NULL), *driver = XOpenDisplay(NULL);
    assert(d && driver);
    Window root = DefaultRootWindow(d);
    Window target = XCreateSimpleWindow(d, root, 80, 60, 320, 160, 0, 0, 0x2356ab);
    Window right = XCreateSimpleWindow(d, target, 160, 0, 160, 160, 0, 0, 0xffc040);
    XSelectInput(d, target, ButtonPressMask);
    XMapWindow(d, right);
    XMapRaised(d, target);
    XSync(d, False);
    XSetInputFocus(driver, target, RevertToParent, CurrentTime);
    KeyCode key = XKeysymToKeycode(d, XK_F1);
    assert(key && !grab(d, key) && grab(driver, key) == BadAccess);
    XTestFakeKeyEvent(driver, key, True, 0);
    XTestFakeKeyEvent(driver, key, False, 0);
    XSync(driver, False);
    XSync(d, False);
    XEvent event;
    assert(XCheckTypedEvent(d, KeyPress, &event) && event.xkey.keycode == key);
    assert(!XCheckTypedEvent(d, KeyPress, &event));
    XUngrabKey(d, key, 0, root);
    XSync(d, False);
    assert(!grab(driver, key));
    puts("P01 PASS F1 fired once, competing grab rejected, reacquired after release");
    check_pixels(d, target, 80, 60);
    XMoveWindow(d, target, 212, 180);
    check_pixels(d, target, 212, 180);
    puts("P02 PASS 51200 pixels before and after move");
    Window pin = XCreateSimpleWindow(d, root, 220, 190, 90, 90, 0, 0, 0xee1166);
    XSelectInput(d, pin, ButtonPressMask);
    XMapRaised(d, pin);
    XSync(d, False);
    click(driver, d, pin, 245, 215);
    XShapeCombineRectangles(d, pin, ShapeInput, 0, 0, NULL, 0, ShapeSet, Unsorted);
    XSync(d, False);
    click(driver, d, target, 245, 215);
    XShapeCombineMask(d, pin, ShapeInput, 0, 0, None, ShapeSet);
    XSync(d, False);
    click(driver, d, pin, 245, 215);
    puts("P03 PASS mouse delivery pin -> underlying window -> pin");
    XCloseDisplay(driver);
    XCloseDisplay(d);
    return 0;
}
