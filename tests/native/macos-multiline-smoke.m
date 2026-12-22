// Build core first: cargo build --manifest-path native/core/Cargo.toml
// clang -fobjc-arc -framework AppKit tests/native/macos-multiline-smoke.m -L native/core/target/debug -lcore -Wl,-rpath,"$PWD/native/core/target/debug" -o /tmp/dotnative-multiline-smoke
// Covers graceful AppKit degradation: multiline TextField (NSTextView) events and
// IME guard, unknown icon names, BottomNavigationBar fallback, balanced press events.
#import <AppKit/AppKit.h>
#include <assert.h>
#include <stdint.h>
#include <stdio.h>
extern int32_t dotnative_macos_initialize(void *host);
extern int32_t dotnative_flush(const uint8_t *buffer, size_t length);
extern size_t dotnative_poll_event(uint8_t *buffer, size_t capacity);
static void word(NSMutableData *data, uint32_t value) { [data appendBytes:&value length:4]; }
static void byte(NSMutableData *data, uint8_t value) { [data appendBytes:&value length:1]; }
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
static void requestSelection(NSMutableData *commands, uint32_t id, float start, float end, uint32_t revision) {
    NSMutableData *p=[NSMutableData data]; word(p,id);
    float offsets[] = {start, -1, end};
    [p appendBytes:offsets length:sizeof(offsets)];
    word(p,revision); word(p,1); word(p,0);
    op(commands,9,p);
}
static void text(NSMutableData *commands, uint32_t id, NSString *value) {
    NSData *utf8=[value dataUsingEncoding:NSUTF8StringEncoding];
    NSMutableData *p=[NSMutableData data]; word(p,id); word(p,(uint32_t)utf8.length); [p appendData:utf8]; op(commands,2,p);
}
static void collect(NSView *view, NSString *name, NSMutableArray *into) {
    if ([NSStringFromClass(view.class) isEqualToString:name]) [into addObject:view];
    for (NSView *child in view.subviews) collect(child,name,into);
}
static NSArray *all(NSView *root, NSString *name) { NSMutableArray *r=[NSMutableArray array]; collect(root,name,r); return r; }
static void drain(void) { uint8_t event[512]; while(dotnative_poll_event(event,sizeof(event))) {} }
static int count(uint32_t id, uint32_t eventKind, float value) {
    uint8_t event[512]; int found=0;
    while(dotnative_poll_event(event,sizeof(event))) {
        uint32_t actualId,kind; float actualValue;
        memcpy(&actualId,event,4); memcpy(&kind,event+4,4); memcpy(&actualValue,event+8,4);
        if(actualId==id && kind==eventKind && actualValue==value) found++;
    }
    return found;
}
int main(void) {
    @autoreleasepool {
        [NSApplication sharedApplication];
        NSWindow *window=[[NSWindow alloc] initWithContentRect:NSMakeRect(0,0,480,480)
            styleMask:NSWindowStyleMaskTitled backing:NSBackingStoreBuffered defer:NO];
        window.releasedWhenClosed=NO;
        assert(dotnative_macos_initialize((__bridge void *)window.contentView)==0);
        NSMutableData *commands=batch();
        // 1 VStack; 2,3 multiline TextFields; 4 unknown icon; 5 aliased icon; 6 bottom nav; 7 button.
        uint8_t kinds[]={1,5,5,9,9,14,3};
        for(uint32_t id=1;id<=7;id++) {
            NSMutableData *p=[NSMutableData data]; word(p,id); byte(p,kinds[id-1]); op(commands,1,p);
        }
        for(uint32_t id=2;id<=3;id++) {
            NSMutableData *p=[NSMutableData data]; word(p,id);
            byte(p,0); byte(p,id==3?1:0); byte(p,0); byte(p,0); byte(p,2|4); op(commands,34,p);
        }
        text(commands,4,@"definitely-not-an-sf-symbol");
        text(commands,5,@"arrow_left");
        text(commands,7,@"Press");
        NSMutableData *p=[NSMutableData data]; word(p,6); word(p,0); word(p,2);
        word(p,0); word(p,4); [p appendBytes:"Home" length:4];
        word(p,4); word(p,6); [p appendBytes:"Search" length:6]; op(commands,32,p);
        p=[NSMutableData data]; word(p,1); word(p,6); for(uint32_t id=2;id<=7;id++) word(p,id); op(commands,4,p);
        p=[NSMutableData data]; word(p,1); op(commands,5,p);
        float viewport[]={480,480}; op(commands,7,[NSData dataWithBytes:viewport length:sizeof(viewport)]);
        assert(flush(commands)==0);

        NSArray *editors=all(window.contentView,@"DotNativeMacTextView");
        assert(editors.count==2);
        NSTextView *plain=editors[0], *submit=editors[1];
        assert(plain.enclosingScrollView && plain.enclosingScrollView.frame.size.height>=64);
        drain(); assert([window makeFirstResponder:plain]); assert(count(2,4,1)==1);
        [plain insertText:@"hi" replacementRange:NSMakeRange(NSNotFound,0)]; assert(count(2,2,0)==1);
        [plain insertNewline:nil]; assert([plain.string isEqualToString:@"hi\n"]);
        drain(); assert([window makeFirstResponder:submit]); assert(count(2,4,0)==1);
        [submit insertText:@"go" replacementRange:NSMakeRange(NSNotFound,0)]; drain();
        [submit insertNewline:nil]; assert(count(3,9,0)==1); assert([submit.string isEqualToString:@"go"]);
        // IME composition: Return confirms marked text instead of submitting, and a
        // managed echo must not clobber the composition.
        [submit setMarkedText:@"ka" selectedRange:NSMakeRange(2,0) replacementRange:NSMakeRange(NSNotFound,0)];
        assert(submit.hasMarkedText);
        commands=batch(); text(commands,3,@"replaced"); assert(flush(commands)==0);
        assert(submit.hasMarkedText && [submit.string hasPrefix:@"go"]);
        drain(); [submit insertNewline:nil]; assert(count(3,9,0)==0);
        assert(!submit.hasMarkedText);
        commands=batch(); text(commands,3,@"after composition"); assert(flush(commands)==0);
        assert([submit.string isEqualToString:@"after composition"]);

        // A private pasteboard keeps the user's clipboard intact. Exercise
        // AppKit editing with UTF-16 ranges and an unrelated framework update.
        NSPasteboard *board = [NSPasteboard pasteboardWithUniqueName];
        [board declareTypes:@[NSPasteboardTypeString] owner:nil];
        commands=batch(); requestSelection(commands,3,6,17,1); assert(flush(commands)==0);
        assert(NSEqualRanges(submit.selectedRange, NSMakeRange(6, 11)));
        assert([submit writeSelectionToPasteboard:board types:submit.writablePasteboardTypes]);
        assert([[board stringForType:NSPasteboardTypeString] isEqualToString:@"composition"]);
        commands=batch(); text(commands,7,@"Other"); assert(flush(commands)==0);
        assert(window.firstResponder == submit);
        assert(NSEqualRanges(submit.selectedRange, NSMakeRange(6, 11)));
        [board clearContents];
        assert([board setString:@"語😄" forType:NSPasteboardTypeString]);
        drain();
        assert([submit readSelectionFromPasteboard:board]);
        assert([submit.string isEqualToString:@"after 語😄"]);
        assert(NSEqualRanges(submit.selectedRange, NSMakeRange(9, 0)));
        assert(count(3,2,0)==1);
        commands=batch(); text(commands,3,submit.string);
        requestSelection(commands,3,8,8,2); assert(flush(commands)==0);
        // A caret inside a UTF-16 surrogate pair snaps to the previous boundary.
        assert(NSEqualRanges(submit.selectedRange, NSMakeRange(7, 0)));
        [board releaseGlobally];
        NSLog(@"PASS AppKit selection, focus, private pasteboard and Unicode edit event");

        int images=0;
        for(NSImageView *view in all(window.contentView,@"NSImageView")) if(view.image) images++;
        assert(images==2);

        NSArray *segments=all(window.contentView,@"DotNativeMacSegmentedNavigation");
        assert(segments.count==1);
        NSSegmentedControl *tabs=segments[0]; assert(tabs.segmentCount==2 && tabs.selectedSegment==0);
        drain(); tabs.selectedSegment=1; [tabs sendAction:tabs.action to:tabs.target]; assert(count(6,3,1)==1);

        NSButton *button=all(window.contentView,@"DotNativeMacButton").firstObject; assert(button);
        drain(); button.cell.highlighted=YES; button.cell.highlighted=YES; assert(count(7,7,1)==1);
        button.cell.highlighted=NO; button.cell.highlighted=NO; assert(count(7,7,0)==1);
        [window close]; drain();
        puts("PASS AppKit multiline editing, IME guard, icon fallback, segmented bottom navigation, balanced press");
    }
    return 0;
}
