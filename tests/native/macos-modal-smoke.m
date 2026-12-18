// Build core, then clang -fobjc-arc -framework AppKit -framework QuartzCore
// tests/native/macos-modal-smoke.m -L native/core/target/debug -lcore
// -Wl,-rpath,"$PWD/native/core/target/debug" -o /tmp/modal-smoke
// Kind 17 modal hosts as AppKit sheets: presentation (38), Escape dismissal (37),
// guarded dismissal (36), managed dismissal, no re-presentation before managed
// code clears the request, and host deletion while presented.
#import <AppKit/AppKit.h>
#import <QuartzCore/QuartzCore.h>
#include <assert.h>
extern int32_t dotnative_macos_initialize(void *);
extern int32_t dotnative_flush(const uint8_t *, size_t);
extern size_t dotnative_poll_event(uint8_t *, size_t);
static NSMutableData *batch; static uint32_t count;
static void word(NSMutableData *data, uint32_t value) { [data appendBytes:&value length:4]; }
static void scalar(NSMutableData *data, float value) { [data appendBytes:&value length:4]; }
static void byte(NSMutableData *data, uint8_t value) { [data appendBytes:&value length:1]; }
static void op(uint8_t code, NSData *payload) { [batch appendBytes:&code length:1]; word(batch,(uint32_t)payload.length); [batch appendData:payload]; count++; }
static NSMutableData *payload(uint32_t id) { NSMutableData *p=[NSMutableData data]; word(p,id); return p; }
static void begin(void) { batch=[NSMutableData dataWithBytes:"DNTV\x01\x00\x10\x00" length:8]; word(batch,0);word(batch,0);count=0; }
static int32_t commit(void) { uint32_t size=(uint32_t)batch.length;[batch replaceBytesInRange:NSMakeRange(8,4) withBytes:&size];[batch replaceBytesInRange:NSMakeRange(12,4) withBytes:&count];return dotnative_flush(batch.bytes,batch.length); }
static void children(uint32_t id, uint32_t n, const uint32_t *ids) { NSMutableData *p=payload(id);word(p,n);for(uint32_t i=0;i<n;i++)word(p,ids[i]);op(4,p); }
static void spin(double seconds) { NSDate *end=[NSDate dateWithTimeIntervalSinceNow:seconds];while(end.timeIntervalSinceNow>0)[NSRunLoop.currentRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:.005]]; }
// Sheet with one fixed 150pt detent. Flags: 2 dismiss on drag/Escape, 4 confirm, 16 presented.
static void modal(uint8_t flags) { NSMutableData *p=payload(4);byte(p,1);byte(p,flags);byte(p,0);byte(p,1);byte(p,2);scalar(p,150);op(55,p); }
static int events(uint32_t id, uint32_t kind) {
    uint8_t data[256];int found=0;
    while(dotnative_poll_event(data,sizeof(data))){uint32_t source,k;memcpy(&source,data,4);memcpy(&k,data+4,4);if(source==id&&k==kind)found++;}
    return found;
}
int main(void) { @autoreleasepool {
    [NSApplication sharedApplication];
    [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
    [NSApp finishLaunching];
    NSWindow *window=[[NSWindow alloc] initWithContentRect:NSMakeRect(0,0,400,300) styleMask:NSWindowStyleMaskTitled backing:NSBackingStoreBuffered defer:NO];window.releasedWhenClosed=NO;
    assert(dotnative_macos_initialize((__bridge void *)window.contentView)==0);
    // 1 Navigation, 2 root page, 3 screen, 4 modal host, 5 modal content.
    begin();
    const uint8_t kinds[]={10,11,1,17,1};
    for(uint32_t id=1;id<=5;id++){NSMutableData *p=payload(id);byte(p,kinds[id-1]);op(1,p);}
    uint32_t page[]={3,4},nav[]={2},content[]={5};
    children(1,1,nav);children(2,2,page);children(4,1,content);
    NSMutableData *depth=payload(1);scalar(depth,1);scalar(depth,0);scalar(depth,2);word(depth,0);word(depth,0);word(depth,0);op(9,depth);
    modal(2);op(5,payload(1));NSMutableData *viewport=[NSMutableData data];scalar(viewport,400);scalar(viewport,300);op(7,viewport);
    assert(commit()==0);
    [window center];[window makeKeyAndOrderFront:nil];[NSApp activateIgnoringOtherApps:YES];spin(.2);
    assert(window.attachedSheet==nil);
    // A malformed request is rejected transactionally.
    begin();NSMutableData *bad=payload(4);byte(bad,1);byte(bad,18);byte(bad,1);byte(bad,1);byte(bad,0);scalar(bad,0);op(55,bad);
    assert(commit()!=0);spin(.05);assert(window.attachedSheet==nil);

    begin();modal(2|16);assert(commit()==0);spin(.5);
    NSWindow *sheet=window.attachedSheet;assert(sheet);
    assert(fabs(sheet.contentView.frame.size.height-150)<.5 && fabs(sheet.contentView.frame.size.width-400)<.5);
    assert(events(4,38)==1);
    puts("PASS AppKit: modal host presents as a sheet sized by its detent and reports presentation");

    [sheet cancelOperation:nil];spin(.5);
    assert(window.attachedSheet==nil);assert(events(4,37)==1);
    // An unrelated flush before managed code clears the request must not re-present.
    begin();NSMutableData *style=payload(3);scalar(style,0);uint8_t bg[]={40,120,200,255};[style appendBytes:bg length:4];scalar(style,0);word(style,0xff000000);scalar(style,17);op(3,style);assert(commit()==0);spin(.3);
    assert(window.attachedSheet==nil);
    puts("PASS AppKit: Escape dismisses, reports dismissal once, and stays dismissed");

    begin();modal(2|4);assert(commit()==0);begin();modal(2|4|16);assert(commit()==0);spin(.5);
    sheet=window.attachedSheet;assert(sheet);events(4,38);
    [sheet cancelOperation:nil];spin(.3);
    assert(window.attachedSheet==sheet);assert(events(4,36)==1);
    begin();modal(2|4);assert(commit()==0);spin(.5);
    assert(window.attachedSheet==nil);assert(events(4,37)==1);
    puts("PASS AppKit: guarded dismissal asks managed code; managed dismissal ends the sheet");

    begin();modal(2|16);assert(commit()==0);spin(.5);assert(window.attachedSheet);events(4,38);
    begin();uint32_t screen[]={3};children(2,1,screen);op(6,payload(5));op(6,payload(4));assert(commit()==0);spin(.5);
    assert(window.attachedSheet==nil);assert(events(4,37)==0);
    puts("PASS AppKit: deleting a presented host ends its sheet silently");
    [window close];
}return 0;}
