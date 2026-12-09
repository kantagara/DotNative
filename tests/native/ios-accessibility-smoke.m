// UIKit accessibility mapping smoke, run inside a booted simulator:
// cargo build --manifest-path native/core/Cargo.toml --target aarch64-apple-ios-sim
// clang -fobjc-arc -target arm64-apple-ios17.0-simulator -isysroot "$(xcrun --sdk iphonesimulator --show-sdk-path)" \
//   -framework UIKit -framework CoreText -framework ImageIO tests/native/ios-accessibility-smoke.m \
//   native/core/target/aarch64-apple-ios-sim/debug/libcore.a -o /tmp/dotnative-ios-accessibility-smoke
// xcrun simctl spawn booted /tmp/dotnative-ios-accessibility-smoke
#import <UIKit/UIKit.h>
#include <assert.h>
#include <stdint.h>
#include <stdio.h>
extern int32_t dotnative_ios_initialize(void *host);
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
static UIView *find(UIView *view, NSString *title) {
    if([view isKindOfClass:UILabel.class] && [((UILabel *)view).text isEqualToString:title]) return view;
    if([view isKindOfClass:UIButton.class] && [[((UIButton *)view) titleForState:UIControlStateNormal] isEqualToString:title]) return view;
    for(UIView *child in view.subviews) { UIView *result=find(child,title); if(result) return result; }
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
        UIView *host=[[UIView alloc] initWithFrame:CGRectMake(0,0,400,600)];
        assert(dotnative_ios_initialize((__bridge void *)host)==0);
        begin();
        float viewport[]={400,600}; op(7,[NSData dataWithBytes:viewport length:sizeof(viewport)]);
        create(1,1); create(10,1); create(11,2); text(11,@"Hello"); create(12,3); text(12,@"Send");
        create(20,1); create(21,2); text(21,@"Secret");
        create(30,1); create(31,2); text(31,@"B"); create(32,2); text(32,@"A");
        children(10,@[@11,@12]); children(20,@[@21]); children(30,@[@31,@32]); children(1,@[@10,@20,@30]);
        NSMutableData *root=[NSMutableData data]; word(root,1); op(5,root);
        semantics(10,1,16,0,@"",@"Opens the message",@"");
        actions(10,3,@[@"Archive"]);
        semantics(12,0,0,0,@"Send now",@"",@"");
        semantics(20,0,8,0,@"",@"",@"");
        semantics(31,2,0,0,@"",@"",@"");
        semantics(32,0,32,-1,@"",@"",@"");
        commit();
        UIView *card=find(host,@"Hello").superview;
        assert(card.isAccessibilityElement && (card.accessibilityTraits & UIAccessibilityTraitButton));
        assert(card.accessibilityTraits & UIAccessibilityTraitAdjustable);
        assert([card.accessibilityLabel isEqualToString:@"Hello, Send now"]);
        assert([card.accessibilityHint isEqualToString:@"Opens the message"]);
        assert([card accessibilityActivate]); expect(10,30,0);
        [card accessibilityIncrement]; expect(10,31,0);
        [card accessibilityElementDidBecomeFocused]; expect(10,34,1);
        UIAccessibilityCustomAction *archive=card.accessibilityCustomActions[0];
        assert([archive.name isEqualToString:@"Archive"] && archive.actionHandler(archive)); expect(10,33,0);
        UIView *sendLabel=find(host,@"Send");
        UIButton *send=(UIButton *)([sendLabel isKindOfClass:UIButton.class] ? sendLabel : sendLabel.superview);
        assert([send isKindOfClass:UIButton.class]);
        assert([send.accessibilityLabel isEqualToString:@"Send now"] && send.isAccessibilityElement);
        UIView *secret=find(host,@"Secret").superview;
        assert(secret.accessibilityElementsHidden);
        assert(find(host,@"B").accessibilityTraits & UIAccessibilityTraitHeader);
        UIView *list=find(host,@"B").superview;
        assert(list.accessibilityElements.count==2 && list.accessibilityElements[0]==find(host,@"A"));
        begin();
        NSMutableData *announce=[NSMutableData data]; word(announce,0); byte(announce,0); string(announce,@"Saved"); op(52,announce);
        NSMutableData *focus=[NSMutableData data]; word(focus,12); op(53,focus);
        commit();
        begin();
        semantics(10,0,0,0,@"",@"",@""); actions(10,0,@[]); semantics(12,0,0,0,@"",@"",@"");
        semantics(20,0,0,0,@"",@"",@""); semantics(31,0,0,0,@"",@"",@""); semantics(32,0,0,0,@"",@"",@"");
        commit();
        assert(!card.isAccessibilityElement && card.accessibilityCustomActions.count==0 && ![card accessibilityActivate]);
        assert(!(card.accessibilityTraits & UIAccessibilityTraitButton) && !secret.accessibilityElementsHidden);
        assert(!(find(host,@"B").accessibilityTraits & UIAccessibilityTraitHeader) && list.accessibilityElements==nil);
        assert(send.accessibilityLabel==nil || [send.accessibilityLabel isEqualToString:@"Send"]);
        puts("PASS UIKit semantics, traits, merged labels, hidden subtrees, order, actions, focus events and reset");
    }
    return 0;
}
