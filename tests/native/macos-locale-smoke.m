// Build core first: cargo build --manifest-path native/core/Cargo.toml
// clang -fobjc-arc -framework AppKit -framework QuartzCore tests/native/macos-locale-smoke.m -L native/core/target/debug -lcore -Wl,-rpath,"$PWD/native/core/target/debug" -o /tmp/dotnative-locale-smoke
#import <AppKit/AppKit.h>
#import <QuartzCore/QuartzCore.h>
#include <assert.h>
#include <stdint.h>
#include <stdio.h>
extern int32_t dotnative_macos_initialize(void *host);
extern void flush_commands(const uint8_t *buffer, size_t length);
extern size_t dotnative_poll_event(uint8_t *buffer, size_t capacity);
extern size_t dotnative_current_locale(uint8_t *buffer, size_t capacity);
static void word(NSMutableData *data, uint32_t value) { [data appendBytes:&value length:4]; }
static void op(NSMutableData *data, uint8_t code, NSData *payload) {
    [data appendBytes:&code length:1]; word(data, (uint32_t)payload.length); [data appendData:payload];
}
static NSMutableData *frame(void) {
    NSMutableData *commands=[NSMutableData dataWithBytes:"DNTV\x01\x00\x10\x00" length:8];
    word(commands,0); word(commands,0); return commands;
}
static void flush(NSMutableData *commands, uint32_t count) {
    uint32_t size=(uint32_t)commands.length;
    [commands replaceBytesInRange:NSMakeRange(8,4) withBytes:&size];
    [commands replaceBytesInRange:NSMakeRange(12,4) withBytes:&count];
    flush_commands(commands.bytes,commands.length);
}
static void direction(uint32_t target, uint8_t value) {
    NSMutableData *commands=frame(), *p=[NSMutableData data];
    word(p,target); [p appendBytes:&value length:1]; op(commands,75,p); flush(commands,1);
}
static NSView *find(NSView *view, NSString *name) {
    if ([NSStringFromClass(view.class) isEqualToString:name]) return view;
    for (NSView *child in view.subviews) { NSView *result=find(child,name); if(result) return result; }
    return nil;
}
static BOOL anyMirrored(NSView *view) {
    if (view.layer && view.layer.transform.m11 < 0) return YES;
    for (NSView *child in view.subviews) if (anyMirrored(child)) return YES;
    return NO;
}
int main(void) {
    @autoreleasepool {
        [NSApplication sharedApplication];
        NSWindow *window=[[NSWindow alloc] initWithContentRect:NSMakeRect(0,0,400,300)
            styleMask:NSWindowStyleMaskTitled backing:NSBackingStoreBuffered defer:NO];
        window.releasedWhenClosed=NO;
        assert(dotnative_macos_initialize((__bridge void *)window.contentView)==0);

        // Initialization reports the system locale once: node 0, kind 56, value 1/2.
        uint8_t event[2048]; BOOL reported=NO; size_t length;
        while((length=dotnative_poll_event(event,sizeof(event)))) {
            uint32_t id,kind,textLength; float value;
            memcpy(&id,event,4); memcpy(&kind,event+4,4); memcpy(&value,event+8,4); memcpy(&textLength,event+12,4);
            if(kind==56) { assert(id==0 && (value==1 || value==2) && textLength>0); reported=YES; }
        }
        assert(reported);
        uint8_t locale[2048]; size_t needed=dotnative_current_locale(locale,sizeof(locale));
        assert(needed>1 && needed<=sizeof(locale) && (locale[0]==1 || locale[0]==2));

        NSMutableData *commands=frame();
        uint8_t kinds[]={1,3,9};
        for(uint32_t id=1;id<=3;id++) {
            NSMutableData *p=[NSMutableData data]; word(p,id); [p appendBytes:&kinds[id-1] length:1]; op(commands,1,p);
        }
        NSMutableData *p=[NSMutableData data]; word(p,1); word(p,2); word(p,2); word(p,3); op(commands,4,p);
        p=[NSMutableData data]; word(p,1); op(commands,5,p);
        float viewport[]={400,300}; op(commands,7,[NSData dataWithBytes:viewport length:sizeof(viewport)]);
        p=[NSMutableData data]; word(p,3); uint8_t on=1; [p appendBytes:&on length:1]; op(commands,76,p);
        flush(commands,7);

        NSView *button=find(window.contentView,@"DotNativeMacButton"); assert(button);
        assert(button.userInterfaceLayoutDirection==NSUserInterfaceLayoutDirectionLeftToRight);
        assert(!anyMirrored(window.contentView));

        direction(0,2);
        assert(button.userInterfaceLayoutDirection==NSUserInterfaceLayoutDirectionRightToLeft);
        assert(anyMirrored(window.contentView));

        direction(0,1);
        assert(button.userInterfaceLayoutDirection==NSUserInterfaceLayoutDirectionLeftToRight);
        assert(!anyMirrored(window.contentView));

        // A per-node direction overrides the inherited base direction.
        direction(2,2);
        assert(button.userInterfaceLayoutDirection==NSUserInterfaceLayoutDirectionRightToLeft);
        [window close];
        puts("PASS AppKit locale report, base/per-node layout direction and RTL icon mirroring");
    }
    return 0;
}
