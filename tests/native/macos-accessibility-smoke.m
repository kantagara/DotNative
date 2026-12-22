// Build core first: cargo build --manifest-path native/core/Cargo.toml
// clang -fobjc-arc -framework AppKit tests/native/macos-accessibility-smoke.m -L native/core/target/debug -lcore -Wl,-rpath,"$PWD/native/core/target/debug" -o /tmp/dotnative-accessibility-smoke
#import <AppKit/AppKit.h>
#include <assert.h>
#include <stdint.h>
#include <stdio.h>
extern int32_t dotnative_macos_initialize(void *host);
extern void flush_commands(const uint8_t *buffer, size_t length);
extern size_t dotnative_poll_event(uint8_t *buffer, size_t capacity);
static void word(NSMutableData *data, uint32_t value) { [data appendBytes:&value length:4]; }
static void byte(NSMutableData *data, uint8_t value) { [data appendBytes:&value length:1]; }
static void string(NSMutableData *data, NSString *value) {
    NSData *bytes=[value dataUsingEncoding:NSUTF8StringEncoding]; word(data,(uint32_t)bytes.length); [data appendData:bytes];
}
static NSMutableData *batch;
static uint32_t count;
static void begin(void) { batch=[NSMutableData dataWithBytes:"DNTV\x01\x00\x10\x00" length:8]; word(batch,0); word(batch,0); count=0; }
static void op(uint8_t code, NSData *payload) { byte(batch,code); word(batch,(uint32_t)payload.length); [batch appendData:payload]; count++; }
static void commit(void) {
    uint32_t size=(uint32_t)batch.length; [batch replaceBytesInRange:NSMakeRange(8,4) withBytes:&size];
    [batch replaceBytesInRange:NSMakeRange(12,4) withBytes:&count];
    flush_commands(batch.bytes,batch.length);
}
static void create(uint32_t id, uint8_t kind) { NSMutableData *p=[NSMutableData data]; word(p,id); byte(p,kind); op(1,p); }
static void removeNode(uint32_t id) { op(6,[NSData dataWithBytes:&id length:sizeof(id)]); }
static void text(uint32_t id, NSString *value) { NSMutableData *p=[NSMutableData data]; word(p,id); string(p,value); op(2,p); }
static void children(uint32_t id, NSArray<NSNumber *> *ids) {
    NSMutableData *p=[NSMutableData data]; word(p,id); word(p,(uint32_t)ids.count); for(NSNumber *child in ids) word(p,child.unsignedIntValue); op(4,p);
}
static void semantics(uint32_t id, uint8_t role, uint8_t flags, float sort, NSString *label, NSString *hint, NSString *value) {
    NSMutableData *p=[NSMutableData data]; word(p,id); byte(p,role); byte(p,0); byte(p,0); byte(p,0); byte(p,flags); byte(p,0);
    [p appendBytes:&sort length:4]; string(p,label); string(p,hint); string(p,value); op(50,p);
}
static void actions(uint32_t id, uint8_t standard, NSArray<NSString *> *names) {
    NSMutableData *p=[NSMutableData data]; word(p,id); byte(p,standard); byte(p,(uint8_t)names.count); for(NSString *name in names) string(p,name); op(51,p);
}
static NSView *find(NSView *view, NSString *title) {
    if([view isKindOfClass:NSButton.class] && [((NSButton *)view).title isEqualToString:title]) return view;
    if([view isKindOfClass:NSTextField.class] && [((NSTextField *)view).stringValue isEqualToString:title]) return view;
    for(NSView *child in view.subviews) { NSView *result=find(child,title); if(result) return result; }
    return nil;
}
static void expect(uint32_t id, uint32_t eventKind, float value) {
    uint8_t event[256]; BOOL found=NO;
    while(dotnative_poll_event(event,sizeof(event))) {
        uint32_t actualId,kind; float actualValue;
        memcpy(&actualId,event,4); memcpy(&kind,event+4,4); memcpy(&actualValue,event+8,4);
        if(actualId==id && kind==eventKind && actualValue==value) found=YES;
    }
    assert(found);
}
int main(void) {
    @autoreleasepool {
        [NSApplication sharedApplication];
        NSWindow *window=[[NSWindow alloc] initWithContentRect:NSMakeRect(0,0,400,300)
            styleMask:NSWindowStyleMaskTitled backing:NSBackingStoreBuffered defer:NO];
        window.releasedWhenClosed=NO;
        assert(dotnative_macos_initialize((__bridge void *)window.contentView)==0);
        begin();
        float viewport[]={400,300}; op(7,[NSData dataWithBytes:viewport length:sizeof(viewport)]);
        create(1,1); create(10,1); create(11,2); text(11,@"Hello"); create(12,3); text(12,@"Send");
        create(20,1); create(21,2); text(21,@"Secret");
        create(30,1); create(31,2); text(31,@"B"); create(32,2); text(32,@"A");
        children(10,@[@11,@12]); children(20,@[@21]); children(30,@[@31,@32]); children(1,@[@10,@20,@30]);
        NSMutableData *root=[NSMutableData data]; word(root,1); op(5,root);
        semantics(10,1,16,0,@"",@"Opens the message",@"");
        actions(10,1,@[@"Archive"]);
        semantics(12,0,0,0,@"Send now",@"",@"");
        semantics(20,0,8,0,@"",@"",@"");
        semantics(32,0,32,-1,@"",@"",@"");
        semantics(31,2,0,0,@"",@"",@"");
        commit();
        assert([find(window.contentView,@"B").accessibilityRole isEqualToString:@"AXHeading"]);
        NSView *hello=find(window.contentView,@"Hello"); assert(hello);
        NSString *nativeRole=find(window.contentView,@"Send").accessibilityRole;
        NSView *card=hello.superview.superview;
        assert(card.isAccessibilityElement);
        assert([card.accessibilityRole isEqualToString:NSAccessibilityButtonRole]);
        assert([card.accessibilityLabel isEqualToString:@"Hello, Send now"]);
        assert([card.accessibilityHelp isEqualToString:@"Opens the message"]);
        assert(card.accessibilityChildren.count==0);
        assert([card accessibilityPerformPress]); expect(10,30,0);
        assert(card.accessibilityCustomActions.count==1);
        NSAccessibilityCustomAction *archive=card.accessibilityCustomActions[0];
        assert([archive.name isEqualToString:@"Archive"] && archive.handler());
        expect(10,33,0);
        NSButton *send=(NSButton *)find(window.contentView,@"Send");
        assert([send.accessibilityLabel isEqualToString:@"Send now"]);
        NSView *secret=find(window.contentView,@"Secret").superview.superview;
        assert(!secret.isAccessibilityElement && secret.accessibilityChildren.count==0);
        NSView *list=find(window.contentView,@"B").superview.superview;
        NSArray *ordered=list.accessibilityChildren;
        assert(ordered.count==2);
        assert([[ordered[0] accessibilityValue] isEqual:@"A"] || [[ordered[0] stringValue] isEqualToString:@"A"]);
        // One-shot requests are delivered after commit without failing the batch.
        begin();
        NSMutableData *announce=[NSMutableData data]; word(announce,0); byte(announce,1); string(announce,@"Saved"); op(52,announce);
        NSMutableData *focus=[NSMutableData data]; word(focus,12); op(53,focus);
        commit();
        // Reset to platform defaults.
        begin();
        semantics(10,0,0,0,@"",@"",@""); actions(10,0,@[]); semantics(12,0,0,0,@"",@"",@"");
        semantics(20,0,0,0,@"",@"",@""); semantics(32,0,0,0,@"",@"",@"");
        semantics(31,0,0,0,@"",@"",@"");
        commit();
        assert([find(window.contentView,@"B").accessibilityRole isEqualToString:NSAccessibilityStaticTextRole]);
        assert(!card.isAccessibilityElement && card.accessibilityCustomActions.count==0);
        assert(![card accessibilityPerformPress]);
        assert(card.accessibilityChildren.count>0 && secret.accessibilityChildren.count>0);
        assert(send.accessibilityLabel==nil || [send.accessibilityLabel isEqualToString:@"Send"]);
        assert(send.isAccessibilityElement && [send.accessibilityRole isEqualToString:nativeRole]);
        // Replace one complete passive subtree in a sliding stack. Its label
        // must stay mounted with the new value, after the surviving sibling.
        NSView *oldLabel=find(window.contentView,@"Secret");
        NSView *oldRow=oldLabel.superview.superview;
        NSView *stack=oldRow.superview;
        NSView *survivor=find(window.contentView,@"B").superview.superview;
        NSRect prior=survivor.frame;
        NSPoint destination=oldRow.frame.origin;
        begin();
        create(40,1); create(41,2); text(41,@"Replacement");
        children(40,@[@41]); children(1,@[@10,@30,@40]);
        children(20,@[]); removeNode(21); removeNode(20);
        commit();
        assert(find(window.contentView,@"B").superview.superview==survivor);
        assert(!NSEqualPoints(prior.origin,destination));
        assert(NSEqualPoints(survivor.frame.origin,destination));
        assert(NSEqualSizes(survivor.frame.size,prior.size));
        assert(find(window.contentView,@"Replacement")==oldLabel);
        NSFont *font=[((NSTextField *)oldLabel).attributedStringValue attribute:NSFontAttributeName atIndex:0 effectiveRange:NULL];
        NSFont *base=[NSFont systemFontOfSize:font.pointSize weight:NSFontWeightRegular];
        assert([font isEqual:[NSFont fontWithDescriptor:base.fontDescriptor size:font.pointSize]]);
        assert(find(window.contentView,@"Secret")==nil);
        assert(oldLabel.superview.superview==oldRow && stack.subviews.lastObject==oldRow);
        assert(find(window.contentView,@"Send")==send);
        // A replacement with explicit accessibility semantics requires a fresh view.
        begin();
        create(50,1); create(51,2); text(51,@"Heading");
        semantics(51,2,0,0,@"",@"",@"");
        children(50,@[@51]); children(1,@[@10,@30,@50]);
        children(40,@[]); removeNode(41); removeNode(40);
        commit();
        NSView *heading=find(window.contentView,@"Heading");
        assert(heading && heading!=oldLabel && [heading.accessibilityRole isEqualToString:@"AXHeading"]);
        assert(oldRow.superview==nil);
        [window close];
        puts("PASS AppKit semantics, merged labels, hidden subtrees, traversal order, actions, announcements and reset");
    }
    return 0;
}
