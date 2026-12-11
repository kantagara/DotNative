// Build core first: cargo build --manifest-path native/core/Cargo.toml
// clang -fobjc-arc -framework AppKit -framework WebKit tests/native/macos-controls-smoke.m -L native/core/target/debug -lcore -Wl,-rpath,"$PWD/native/core/target/debug" -o /tmp/dotnative-controls-smoke
// Covers Picker (NSPopUpButton), DatePicker (NSDatePicker), WebView (WKWebView)
// script evaluation, and NSAlert sheet presentation/dismissal (opcodes 65–73).
#import <AppKit/AppKit.h>
#import <WebKit/WebKit.h>
#include <assert.h>
#include <stdint.h>
#include <stdio.h>
extern int32_t dotnative_macos_initialize(void *host);
extern int32_t dotnative_flush(const uint8_t *buffer, size_t length);
extern size_t dotnative_poll_event(uint8_t *buffer, size_t capacity);
static void word(NSMutableData *data, uint32_t value) { [data appendBytes:&value length:4]; }
static void byte(NSMutableData *data, uint8_t value) { [data appendBytes:&value length:1]; }
static void quad(NSMutableData *data, int64_t value) { [data appendBytes:&value length:8]; }
static void f32(NSMutableData *data, float value) { [data appendBytes:&value length:4]; }
static void str(NSMutableData *data, NSString *value) {
    NSData *utf8=[value dataUsingEncoding:NSUTF8StringEncoding]; word(data,(uint32_t)utf8.length); [data appendData:utf8];
}
static uint32_t operations;
static void op(NSMutableData *data, uint8_t code, NSData *payload) {
    operations++; [data appendBytes:&code length:1]; word(data, (uint32_t)payload.length); [data appendData:payload];
}
static NSMutableData *batch(void) {
    NSMutableData *commands=[NSMutableData dataWithBytes:"DNTV\x01\x00\x10\x00" length:8];
    word(commands,0); word(commands,0); operations=0; return commands;
}
static int32_t flush(NSMutableData *commands) {
    uint32_t size=(uint32_t)commands.length;[commands replaceBytesInRange:NSMakeRange(8,4) withBytes:&size];
    [commands replaceBytesInRange:NSMakeRange(12,4) withBytes:&operations];
    return dotnative_flush(commands.bytes,commands.length);
}
static void collect(NSView *view, NSString *name, NSMutableArray *into) {
    if ([NSStringFromClass(view.class) isEqualToString:name]) [into addObject:view];
    for (NSView *child in view.subviews) collect(child,name,into);
}
static id first(NSView *root, NSString *name) { NSMutableArray *r=[NSMutableArray array]; collect(root,name,r); return r.firstObject; }
static void drain(void) { uint8_t event[4096]; while(dotnative_poll_event(event,sizeof(event))) {} }
// Pumps the run loop until an event of `kind` for `id` arrives; returns its text.
static NSString *await(uint32_t id, uint32_t kind, float *value, double seconds) {
    NSDate *deadline=[NSDate dateWithTimeIntervalSinceNow:seconds];
    uint8_t event[4096];
    do {
        size_t length;
        while((length=dotnative_poll_event(event,sizeof(event)))) {
            uint32_t actualId,actualKind,textLength; float actualValue;
            memcpy(&actualId,event,4); memcpy(&actualKind,event+4,4); memcpy(&actualValue,event+8,4); memcpy(&textLength,event+12,4);
            if(actualId==id && actualKind==kind) {
                if(value) *value=actualValue;
                return [[NSString alloc] initWithBytes:event+16 length:textLength encoding:NSUTF8StringEncoding];
            }
        }
        [[NSRunLoop currentRunLoop] runMode:NSDefaultRunLoopMode beforeDate:[NSDate dateWithTimeIntervalSinceNow:0.05]];
    } while([deadline timeIntervalSinceNow]>0);
    return nil;
}
static void picker(NSMutableData *commands, int32_t selected) {
    NSMutableData *p=[NSMutableData data]; word(p,2); word(p,(uint32_t)selected); byte(p,0); word(p,3);
    str(p,@"Pick"); str(p,@"Red"); str(p,@"Green"); str(p,@"Red"); op(commands,65,p);
}
static const int64_t Jan2024=638396640000000000LL, Day=864000000000LL;
int main(void) {
    @autoreleasepool {
        [NSApplication sharedApplication];
        NSWindow *window=[[NSWindow alloc] initWithContentRect:NSMakeRect(0,0,480,480)
            styleMask:NSWindowStyleMaskTitled backing:NSBackingStoreBuffered defer:NO];
        window.releasedWhenClosed=NO;
        assert(dotnative_macos_initialize((__bridge void *)window.contentView)==0);
        NSMutableData *commands=batch();
        uint8_t kinds[]={1,18,19,20};
        for(uint32_t id=1;id<=4;id++) { NSMutableData *p=[NSMutableData data]; word(p,id); byte(p,kinds[id-1]); op(commands,1,p); }
        picker(commands,1);
        NSMutableData *p=[NSMutableData data]; word(p,3); byte(p,0); byte(p,0); byte(p,1);
        quad(p,Jan2024); quad(p,Jan2024-Day); quad(p,0); op(commands,66,p);
        p=[NSMutableData data]; word(p,4); f32(p,200); f32(p,120); f32(p,0); f32(p,0); byte(p,0); byte(p,0); byte(p,0); byte(p,0); op(commands,8,p);
        p=[NSMutableData data]; word(p,4); word(p,1); byte(p,2); str(p,@"<title>T</title><p>hi</p>"); str(p,@"https://example.com/"); op(commands,67,p);
        p=[NSMutableData data]; word(p,4); str(p,@"host"); op(commands,70,p);
        p=[NSMutableData data]; word(p,1); word(p,3); word(p,2); word(p,3); word(p,4); op(commands,4,p);
        p=[NSMutableData data]; word(p,1); op(commands,5,p);
        float viewport[]={480,480}; op(commands,7,[NSData dataWithBytes:viewport length:sizeof(viewport)]);
        assert(flush(commands)==0);

        NSPopUpButton *popup=first(window.contentView,@"DotNativeMacPicker");
        assert(popup && popup.numberOfItems==3 && popup.indexOfSelectedItem==1);
        assert([popup.titleOfSelectedItem isEqualToString:@"Green"] && popup.frame.size.width>0);
        drain(); [popup selectItemAtIndex:2]; [popup sendAction:popup.action to:popup.target];
        float value=0; assert(await(2,3,&value,1) && value==2);
        commands=batch(); picker(commands,-1); assert(flush(commands)==0);
        assert(popup.numberOfItems==4 && [popup.titleOfSelectedItem isEqualToString:@"Pick"]);

        NSDatePicker *date=first(window.contentView,@"DotNativeMacDatePicker");
        assert(date && date.dateValue.timeIntervalSince1970==1704067200);
        assert(date.timeZone.secondsFromGMT==0 && date.minDate.timeIntervalSince1970==1704067200-86400);
        drain(); date.dateValue=[NSDate dateWithTimeIntervalSince1970:1704067200+86400+5*3600];
        [date sendAction:date.action to:date.target];
        NSString *text=await(3,47,NULL,1);
        NSString *expected=[NSString stringWithFormat:@"%lld",Jan2024+Day]; assert([text isEqualToString:expected]);

        WKWebView *web=first(window.contentView,@"WKWebView");
        assert(web && web.frame.size.width==200 && web.frame.size.height==120);
        if(await(4,49,NULL,20)) {
            commands=batch(); p=[NSMutableData data]; word(p,4); word(p,7); str(p,@"({a: document.title, b: 1+2})"); op(commands,69,p);
            assert(flush(commands)==0);
            text=await(4,53,&value,10);
            assert(value==0 && [text isEqualToString:@"7:{\"a\":\"T\",\"b\":3}"]);
            commands=batch(); p=[NSMutableData data]; word(p,4); word(p,8); str(p,@"throw new Error('x')"); op(commands,69,p);
            assert(flush(commands)==0);
            text=await(4,53,&value,10); assert(value==1 && [text hasPrefix:@"8:"]);
            // JS -> C# bridge (allowed because the page has an https base URL; about:blank pages never get it), then an allow-list denial reported as WebNavigationBlocked.
            commands=batch(); p=[NSMutableData data]; word(p,4); word(p,9); str(p,@"window.host.postMessage('hello'); 0"); op(commands,69,p);
            assert(flush(commands)==0);
            text=await(4,54,NULL,10); assert([text isEqualToString:@"hello"]);
            commands=batch(); p=[NSMutableData data]; word(p,4); byte(p,1); word(p,1); str(p,@"example.com"); op(commands,68,p);
            p=[NSMutableData data]; word(p,4); word(p,10); str(p,@"location.href='https://blocked.test/x'; 0"); op(commands,69,p);
            assert(flush(commands)==0);
            text=await(4,52,NULL,10); assert([text isEqualToString:@"https://blocked.test/x"]);
        } else {
            puts("SKIP WKWebView load (no web content process available)");
        }

        // An alert with text input; dismissal from managed code ends the sheet.
        [window orderFront:nil];
        drain(); commands=batch(); p=[NSMutableData data]; word(p,5); byte(p,0); byte(p,1); word(p,0);
        str(p,@"Rename"); str(p,@"Choose a name"); str(p,@"Name"); str(p,@"Ada");
        word(p,2); byte(p,0); str(p,@"OK"); byte(p,1); str(p,@"Cancel"); op(commands,71,p);
        assert(flush(commands)==0);
        assert(await(5,55,&value,1) && value==-2);
        assert(window.attachedSheet!=nil);
        NSTextField *input=(NSTextField *)first(window.attachedSheet.contentView,@"NSTextField");
        (void)input;
        commands=batch(); p=[NSMutableData data]; word(p,5); op(commands,72,p); assert(flush(commands)==0);
        text=await(5,55,&value,2); assert(text && value==-1 && [text isEqualToString:@"Ada"]);
        assert(window.attachedSheet==nil);
        // Unknown requests are ignored.
        commands=batch(); p=[NSMutableData data]; word(p,99); op(commands,72,p); assert(flush(commands)==0);

        commands=batch(); p=[NSMutableData data]; word(p,1); word(p,0); op(commands,4,p);
        for(uint32_t id=2;id<=4;id++){ p=[NSMutableData data]; word(p,id); op(commands,6,p); }
        assert(flush(commands)==0);
        assert(!first(window.contentView,@"WKWebView"));
        [window close]; drain();
        puts("PASS AppKit picker, date picker, web view scripts, alert sheet");
    }
    return 0;
}
