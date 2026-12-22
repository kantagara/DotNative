// Build core first: cargo build --manifest-path native/core/Cargo.toml
// clang -fobjc-arc -framework AppKit -framework QuartzCore tests/native/macos-gestures-smoke.m -L native/core/target/debug -lcore -Wl,-rpath,"$PWD/native/core/target/debug" -o /tmp/dotnative-gestures-smoke
#import <AppKit/AppKit.h>
#include <assert.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>
extern int32_t dotnative_macos_initialize(void *host);
extern int32_t dotnative_flush(const uint8_t *buffer, size_t length);
extern size_t dotnative_poll_event(uint8_t *buffer, size_t capacity);
static void word(NSMutableData *data, uint32_t value) { [data appendBytes:&value length:4]; }
static void byte(NSMutableData *data, uint8_t value) { [data appendBytes:&value length:1]; }
static void op(NSMutableData *data, uint8_t code, NSData *payload) {
    byte(data, code); word(data, (uint32_t)payload.length); [data appendData:payload];
}
static NSMutableData *batch(void) {
    NSMutableData *commands=[NSMutableData dataWithBytes:"DNTV\x01\x00\x10\x00" length:8];
    word(commands,0); word(commands,0); return commands;
}
static int32_t submit(NSMutableData *commands, uint32_t count) {
    uint32_t size=(uint32_t)commands.length;
    [commands replaceBytesInRange:NSMakeRange(8,4) withBytes:&size];
    [commands replaceBytesInRange:NSMakeRange(12,4) withBytes:&count];
    return dotnative_flush(commands.bytes,commands.length);
}
static NSData *gestures(uint32_t id, uint8_t mask, uint8_t taps, uint8_t axis, uint8_t swipe) {
    NSMutableData *p=[NSMutableData data]; word(p,id); byte(p,mask); byte(p,taps);
    float press=0.4f; [p appendBytes:&press length:4]; byte(p,axis); byte(p,swipe); byte(p,0);
    return p;
}
@interface FakeClick : NSClickGestureRecognizer
@end
@implementation FakeClick
- (NSGestureRecognizerState)state { return NSGestureRecognizerStateEnded; }
- (NSPoint)locationInView:(NSView *)view { return NSMakePoint(20,30); }
@end
@interface FakePan : NSPanGestureRecognizer
@end
@implementation FakePan
- (NSGestureRecognizerState)state { return NSGestureRecognizerStateChanged; }
- (NSPoint)locationInView:(NSView *)view { return NSMakePoint(20,30); }
- (NSPoint)translationInView:(NSView *)view { return NSMakePoint(12,-4); }
// Vertical-dominant velocity: a horizontal pan must not begin.
- (NSPoint)velocityInView:(NSView *)view { return NSMakePoint(300,-900); }
@end
static NSView *gestureView(NSView *view) {
    for (NSGestureRecognizer *recognizer in view.gestureRecognizers)
        if ([recognizer isKindOfClass:NSClassFromString(@"NSMagnificationGestureRecognizer")]) return view;
    for (NSView *child in view.subviews) { NSView *found=gestureView(child); if (found) return found; }
    return nil;
}
static NSUInteger count(NSView *view, NSString *name) {
    NSUInteger total=0;
    for (NSGestureRecognizer *recognizer in view.gestureRecognizers)
        if ([NSStringFromClass(recognizer.class) isEqualToString:name]) total++;
    return total;
}
static BOOL received(uint32_t id, uint32_t eventKind, float value, const char *text) {
    uint8_t event[512]; BOOL found=NO; size_t length;
    while((length=dotnative_poll_event(event,sizeof(event)))) {
        uint32_t actualId,kind,textLength; float actualValue;
        memcpy(&actualId,event,4); memcpy(&kind,event+4,4); memcpy(&actualValue,event+8,4); memcpy(&textLength,event+12,4);
        if(actualId==id && kind==eventKind && actualValue==value
           && (!text || (textLength==strlen(text) && memcmp(event+16,text,textLength)==0))) found=YES;
    }
    return found;
}
int main(void) {
    @autoreleasepool {
        [NSApplication sharedApplication];
        NSWindow *window=[[NSWindow alloc] initWithContentRect:NSMakeRect(0,0,400,300)
            styleMask:NSWindowStyleMaskTitled backing:NSBackingStoreBuffered defer:NO];
        window.releasedWhenClosed=NO;
        assert(dotnative_macos_initialize((__bridge void *)window.contentView)==0);
        // Root VStack 1 holds VStack 2 (gesture target) and ScrollView 3 > VStack 4.
        NSMutableData *commands=batch(); uint32_t ops=0;
        uint8_t kinds[]={1,1,4,1};
        for(uint32_t id=1;id<=4;id++){NSMutableData *p=[NSMutableData data];word(p,id);byte(p,kinds[id-1]);op(commands,1,p);ops++;}
        NSMutableData *p=[NSMutableData data];word(p,3);word(p,1);word(p,4);op(commands,4,p);ops++;
        p=[NSMutableData data];word(p,1);word(p,2);word(p,2);word(p,3);op(commands,4,p);ops++;
        p=[NSMutableData data];word(p,2);float layout[]={200,100,0,0};[p appendBytes:layout length:16];
        uint8_t flags[]={0,0,0,0};[p appendBytes:flags length:4];op(commands,8,p);ops++;
        op(commands,60,gestures(2,127,2,1,3));ops++;
        // Pull-to-refresh on the scroll view; swipe actions on the scroll content
        // (node 4) so node 2 carries only the opcode 60 recognizers counted below.
        p=[NSMutableData data];word(p,3);byte(p,1);byte(p,1);word(p,0);op(commands,61,p);ops++;
        p=[NSMutableData data];word(p,4);byte(p,0);byte(p,1);byte(p,1);
        uint8_t colors[]={255,0,0,255,255,255,255,255};[p appendBytes:colors length:8];
        word(p,6);[p appendBytes:"Delete" length:6];op(commands,62,p);ops++;
        p=[NSMutableData data];word(p,1);op(commands,5,p);ops++;
        float viewport[]={400,300};op(commands,7,[NSData dataWithBytes:viewport length:sizeof(viewport)]);ops++;
        assert(submit(commands,ops)==0);

        NSView *target=gestureView(window.contentView); assert(target);
        assert(count(target,@"NSClickGestureRecognizer")==1);
        assert(count(target,@"NSPressGestureRecognizer")==1);
        assert(count(target,@"NSPanGestureRecognizer")==2);
        assert(count(target,@"NSRotationGestureRecognizer")==1);
        NSClickGestureRecognizer *click=nil; NSPanGestureRecognizer *pan=nil;
        for (NSGestureRecognizer *r in target.gestureRecognizers) {
            if ([r isKindOfClass:NSClickGestureRecognizer.class]) click=(NSClickGestureRecognizer *)r;
            if ([r isKindOfClass:NSPanGestureRecognizer.class] && !pan) pan=(NSPanGestureRecognizer *)r;
        }
        assert(click.numberOfClicksRequired==2);
        NSPressGestureRecognizer *press=nil;
        for (NSGestureRecognizer *r in target.gestureRecognizers)
            if ([r isKindOfClass:NSPressGestureRecognizer.class]) press=(NSPressGestureRecognizer *)r;
        assert(fabs(press.minimumPressDuration-0.4)<1e-6);
        // The delegate owns arena decisions and emits typed events.
        id<NSGestureRecognizerDelegate> delegate=click.delegate; assert(delegate);
        assert([delegate gestureRecognizerShouldBegin:click]);
        while(dotnative_poll_event((uint8_t[512]){0},512)) {}
        // Send requests through the application monitor and verify bubbling from
        // a focused child to the nearest subscribed wrapper.
        [window orderFront:nil];
        NSPoint point=[target convertPoint:NSMakePoint(10,10) toView:nil];
        [NSApp sendEvent:[NSEvent mouseEventWithType:NSEventTypeRightMouseDown location:point
            modifierFlags:0 timestamp:0 windowNumber:window.windowNumber context:nil
            eventNumber:1 clickCount:1 pressure:1]];
        assert(received(2,46,-2,""));
        NSButton *child=[[NSButton alloc] initWithFrame:NSMakeRect(0,0,80,22)];
        [target addSubview:child];
        assert([window makeFirstResponder:child]);
        NSString *f10=[NSString stringWithFormat:@"%C",(unichar)NSF10FunctionKey];
        [NSApp sendEvent:[NSEvent keyEventWithType:NSEventTypeKeyDown location:point
            modifierFlags:NSEventModifierFlagShift timestamp:0 windowNumber:window.windowNumber
            context:nil characters:f10 charactersIgnoringModifiers:f10 isARepeat:NO keyCode:109]];
        assert(received(2,46,-2,""));
        [child removeFromSuperview];
        puts("PASS AppKit secondary click and Shift+F10 context requests");
        // Drive the target's actions with recognizers in fixed states: synthetic
        // NSEvents do not reach recognizers without a running, active app.
        FakeClick *fakeClick=[[FakeClick alloc] initWithTarget:nil action:nil];
        [(NSObject *)delegate performSelector:@selector(click:) withObject:fakeClick];
        assert(received(2,40,2,"20,30"));
        FakePan *fakePan=[[FakePan alloc] initWithTarget:nil action:nil];
        [(NSObject *)delegate performSelector:@selector(pan:) withObject:fakePan];
        // Horizontal axis: vertical components are zeroed.
        assert(received(2,42,2,"12,0,300,0,20,30"));
        assert(![delegate gestureRecognizerShouldBegin:fakePan]);
        // A transactional rejection keeps the installed recognizers.
        commands=batch();
        op(commands,60,gestures(2,0,1,0,0));
        op(commands,60,gestures(2,1,9,0,0));
        assert(submit(commands,2)==1);
        assert(count(target,@"NSRotationGestureRecognizer")==1);
        // Unsubscribing removes only DotNative recognizers.
        NSGestureRecognizer *foreign=[[NSClickGestureRecognizer alloc] initWithTarget:nil action:nil];
        [target addGestureRecognizer:foreign];
        commands=batch(); op(commands,60,gestures(2,1,1,0,0));
        assert(submit(commands,1)==0);
        assert(count(target,@"NSClickGestureRecognizer")==2);
        assert(count(target,@"NSPanGestureRecognizer")==0 && count(target,@"NSRotationGestureRecognizer")==0);
        commands=batch(); op(commands,60,gestures(2,0,1,0,0));
        assert(submit(commands,1)==0);
        assert(target.gestureRecognizers.count==1 && target.gestureRecognizers[0]==foreign);
        [window close];
        puts("PASS AppKit gesture install, arena delegate, typed tap event, rejection and removal");
    }
    return 0;
}
