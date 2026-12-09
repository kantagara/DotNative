#import <AppKit/AppKit.h>
#import <CoreGraphics/CoreGraphics.h>

typedef struct { int kind; void *view; double x,y,z; const char *text; int start,length; } DNEvent;
typedef int (*DNCallback)(const DNEvent *);
static DNCallback callback;
static BOOL failed;
static void Stop(void) {
    [NSApp stop:nil];
    [NSApp postEvent:[NSEvent otherEventWithType:NSEventTypeApplicationDefined location:NSZeroPoint modifierFlags:0 timestamp:0 windowNumber:0 context:nil subtype:0 data1:0 data2:0] atStart:NO];
}
static void Send(int kind, NSView *view, double x, double y, double z, NSString *text, NSRange selection) {
    if (failed) return;
    DNEvent event = {kind, (__bridge void*)view, x,y,z, text.UTF8String, (int)selection.location, (int)selection.length};
    if (callback(&event)) { failed = YES; Stop(); }
}

@interface DNView : NSView <NSTextInputClient>
@property BOOL skia;
@property(strong) NSImage *frameImage;
@property(copy) NSString *editing;
@property NSRange selection;
@property NSRange marked;
@property NSRect editorRect;
@property BOOL editingActive;
@property BOOL password;
@property BOOL multiline;
@property NSPoint down;
@end
@implementation DNView
- (BOOL)isFlipped { return YES; }
- (BOOL)acceptsFirstResponder { return self.skia; }
- (void)drawRect:(NSRect)dirty {
    [NSColor.whiteColor setFill]; NSRectFill(self.bounds);
    [self.frameImage drawInRect:self.bounds fromRect:NSZeroRect operation:NSCompositingOperationSourceOver fraction:1 respectFlipped:YES hints:nil];
}
- (void)mouseDown:(NSEvent*)event { self.down = [self convertPoint:event.locationInWindow fromView:nil]; [self.window makeFirstResponder:self]; }
- (void)mouseUp:(NSEvent*)event {
    if (!self.skia) return;
    NSPoint p = [self convertPoint:event.locationInWindow fromView:nil];
    if (hypot(p.x-self.down.x,p.y-self.down.y) > 8) return;
    Send(4,self,p.x,p.y,0,nil,NSMakeRange(0,0));
}
- (void)scrollWheel:(NSEvent*)event {
    if (!self.skia) { [super scrollWheel:event]; return; }
    NSPoint p = [self convertPoint:event.locationInWindow fromView:nil];
    Send(5,self,p.x,p.y,-event.scrollingDeltaY * (event.hasPreciseScrollingDeltas ? 1 : 12),nil,NSMakeRange(0,0));
}
- (void)keyDown:(NSEvent*)event {
    if (self.editingActive) [self interpretKeyEvents:@[event]]; else [super keyDown:event];
}
- (BOOL)performKeyEquivalent:(NSEvent*)event {
    if (!self.editingActive || !(event.modifierFlags & NSEventModifierFlagCommand)) return [super performKeyEquivalent:event];
    NSString *key = event.charactersIgnoringModifiers.lowercaseString;
    if ([key isEqualToString:@"a"]) { [self selectAll:nil]; return YES; }
    if ([key isEqualToString:@"v"]) { [self paste:nil]; return YES; }
    if ([key isEqualToString:@"c"]) { [self copy:nil]; return YES; }
    if ([key isEqualToString:@"x"]) { [self cut:nil]; return YES; }
    return [super performKeyEquivalent:event];
}
- (void)notifyEditor:(int)kind {
    Send(kind,self,0,0,self.hasMarkedText ? 1 : 0,self.editing ?: @"",self.selection);
    [self.inputContext invalidateCharacterCoordinates];
}
- (NSRange)replacement:(NSRange)range {
    if (range.location == NSNotFound) range = self.hasMarkedText ? self.marked : self.selection;
    if (range.location > self.editing.length) range = NSMakeRange(self.editing.length,0);
    range.length = MIN(range.length, self.editing.length-range.location);
    return range;
}
- (void)insertText:(id)value replacementRange:(NSRange)range {
    NSString *text = [value isKindOfClass:NSAttributedString.class] ? [value string] : value;
    range = [self replacement:range];
    self.editing = [(self.editing ?: @"") stringByReplacingCharactersInRange:range withString:text];
    self.selection = NSMakeRange(range.location+text.length,0);
    self.marked = NSMakeRange(NSNotFound,0);
    [self notifyEditor:6];
}
- (void)setMarkedText:(id)value selectedRange:(NSRange)selected replacementRange:(NSRange)range {
    NSString *text = [value isKindOfClass:NSAttributedString.class] ? [value string] : value;
    range = [self replacement:range];
    self.editing = [(self.editing ?: @"") stringByReplacingCharactersInRange:range withString:text];
    self.marked = NSMakeRange(range.location,text.length);
    NSUInteger start = MIN(selected.location,text.length);
    self.selection = NSMakeRange(range.location+start,MIN(selected.length,text.length-start));
    [self notifyEditor:7];
}
- (void)unmarkText { self.marked = NSMakeRange(NSNotFound,0); [self notifyEditor:6]; }
- (BOOL)hasMarkedText { return self.marked.location != NSNotFound && self.marked.length > 0; }
- (NSRange)markedRange { return self.marked; }
- (NSRange)selectedRange { return self.editingActive ? self.selection : NSMakeRange(NSNotFound,0); }
- (NSArray<NSAttributedStringKey>*)validAttributesForMarkedText { return @[]; }
- (NSAttributedString*)attributedSubstringForProposedRange:(NSRange)range actualRange:(NSRangePointer)actual {
    if (!self.editingActive || range.location > self.editing.length) return nil;
    range.length = MIN(range.length,self.editing.length-range.location);
    if (actual) *actual = range;
    return [[NSAttributedString alloc] initWithString:[self.editing substringWithRange:range]];
}
- (NSRect)firstRectForCharacterRange:(NSRange)range actualRange:(NSRangePointer)actual {
    if (actual) *actual = range;
    return [self.window convertRectToScreen:[self convertRect:self.editorRect toView:nil]];
}
- (NSUInteger)characterIndexForPoint:(NSPoint)point { return self.selection.location; }
- (void)doCommandBySelector:(SEL)selector {
    if ([self respondsToSelector:selector]) ((void (*)(id, SEL, id))[self methodForSelector:selector])(self, selector, nil);
}
- (void)deleteBackward:(id)sender {
    NSRange range = self.selection;
    if (!range.length && range.location > 0) range = [self.editing rangeOfComposedCharacterSequenceAtIndex:range.location-1];
    [self insertText:@"" replacementRange:range];
}
- (void)deleteForward:(id)sender {
    NSRange range = self.selection;
    if (!range.length && range.location < self.editing.length) range = [self.editing rangeOfComposedCharacterSequenceAtIndex:range.location];
    [self insertText:@"" replacementRange:range];
}
- (void)moveLeft:(id)sender {
    NSUInteger start = self.selection.location;
    if (!self.selection.length && start > 0) start = [self.editing rangeOfComposedCharacterSequenceAtIndex:start-1].location;
    self.selection = NSMakeRange(start,0); [self notifyEditor:7];
}
- (void)moveRight:(id)sender {
    NSUInteger end = NSMaxRange(self.selection);
    if (!self.selection.length && end < self.editing.length) end = NSMaxRange([self.editing rangeOfComposedCharacterSequenceAtIndex:end]);
    self.selection = NSMakeRange(end,0); [self notifyEditor:7];
}
- (void)moveToBeginningOfLine:(id)sender { self.selection=NSMakeRange(0,0); [self notifyEditor:7]; }
- (void)moveToEndOfLine:(id)sender { self.selection=NSMakeRange(self.editing.length,0); [self notifyEditor:7]; }
- (void)selectAll:(id)sender { self.selection=NSMakeRange(0,self.editing.length); [self notifyEditor:7]; }
- (void)copy:(id)sender {
    if (!self.password && self.selection.length) {
        [NSPasteboard.generalPasteboard clearContents];
        [NSPasteboard.generalPasteboard setString:[self.editing substringWithRange:self.selection] forType:NSPasteboardTypeString];
    }
}
- (void)cut:(id)sender { [self copy:sender]; [self insertText:@"" replacementRange:self.selection]; }
- (void)paste:(id)sender { NSString *text=[NSPasteboard.generalPasteboard stringForType:NSPasteboardTypeString]; if(text) [self insertText:text replacementRange:NSMakeRange(NSNotFound,0)]; }
- (void)insertNewline:(id)sender { if (self.multiline) [self insertText:@"\n" replacementRange:NSMakeRange(NSNotFound,0)]; else Send(8,self,0,0,0,nil,NSMakeRange(0,0)); }
- (void)insertTab:(id)sender { Send(9,self,0,0,0,nil,NSMakeRange(0,0)); }
@end

@interface DNDelegate : NSObject <NSApplicationDelegate, NSWindowDelegate>
@property(strong) NSWindow *window;
@property(strong) DNView *nativeView;
@property(strong) DNView *skiaView;
@property(strong) NSTimer *timer;
@property int seconds;
@property NSDate *started;
@end
@implementation DNDelegate
- (void)applicationDidFinishLaunching:(NSNotification*)note {
    self.window = [[NSWindow alloc] initWithContentRect:NSMakeRect(0,0,770,740) styleMask:NSWindowStyleMaskTitled|NSWindowStyleMaskClosable|NSWindowStyleMaskResizable|NSWindowStyleMaskMiniaturizable backing:NSBackingStoreBuffered defer:NO];
    self.window.title=@"FaliNamIgrac • native (left) / Skia (right) • local fixture";
    self.window.releasedWhenClosed=NO; self.window.delegate=self;
    self.window.contentMinSize=NSMakeSize(660,480);
    self.nativeView=[[DNView alloc] initWithFrame:NSZeroRect];
    self.skiaView=[[DNView alloc] initWithFrame:NSZeroRect]; self.skiaView.skia=YES;
    self.skiaView.marked=NSMakeRange(NSNotFound,0);
    [self.window.contentView addSubview:self.nativeView]; [self.window.contentView addSubview:self.skiaView];
    [self layout];
    Send(1,self.nativeView,0,0,0,nil,NSMakeRange(0,0));
    self.started=[NSDate date];
    __weak DNDelegate *weakSelf=self;
    self.timer=[NSTimer timerWithTimeInterval:1.0/60 repeats:YES block:^(NSTimer *timer){
        DNDelegate *strong=weakSelf;
        if (strong.seconds>0 && -strong.started.timeIntervalSinceNow>strong.seconds) { Stop(); return; }
        [strong layout];
        Send(2,strong.nativeView,strong.nativeView.bounds.size.width,strong.nativeView.bounds.size.height,strong.window.backingScaleFactor,nil,NSMakeRange(0,0));
        Send(3,strong.skiaView,strong.skiaView.bounds.size.width,strong.skiaView.bounds.size.height,strong.window.backingScaleFactor,nil,NSMakeRange(0,0));
    }];
    [[NSRunLoop mainRunLoop] addTimer:self.timer forMode:NSRunLoopCommonModes];
    [self.window center]; [self.window makeKeyAndOrderFront:nil]; [NSApp activateIgnoringOtherApps:YES];
}
- (void)layout {
    NSSize size=self.window.contentView.bounds.size; CGFloat width=(size.width-20)/2;
    self.nativeView.frame=NSMakeRect(0,0,width,size.height); self.skiaView.frame=NSMakeRect(width+20,0,width,size.height);
}
- (BOOL)windowShouldClose:(NSWindow*)window { Stop(); return NO; }
- (NSApplicationTerminateReply)applicationShouldTerminate:(NSApplication*)app { Stop(); return NSTerminateCancel; }
@end

void dn_compare_present(void *view, const void *pixels, int width, int height, int stride) {
    DNView *target=(__bridge DNView*)view;
    NSData *data=[NSData dataWithBytes:pixels length:(NSUInteger)height*stride];
    CGDataProviderRef provider=CGDataProviderCreateWithCFData((__bridge CFDataRef)data);
    CGColorSpaceRef color=CGColorSpaceCreateDeviceRGB();
    CGImageRef image=CGImageCreate(width,height,8,32,stride,color,kCGImageAlphaPremultipliedLast|kCGBitmapByteOrder32Big,provider,NULL,false,kCGRenderingIntentDefault);
    target.frameImage=[[NSImage alloc] initWithCGImage:image size:target.bounds.size];
    CGImageRelease(image); CGColorSpaceRelease(color); CGDataProviderRelease(provider);
    target.needsDisplay=YES;
}
void dn_compare_editor(void *view, const char *value, int reset, int password, int multiline, double x,double y,double width,double height) {
    DNView *target=(__bridge DNView*)view;
    target.editingActive=value!=NULL;
    target.password=password!=0;
    target.multiline=multiline!=0;
    target.editorRect=NSMakeRect(x,y,width,height);
    if (reset) {
        target.editing=value ? [NSString stringWithUTF8String:value] : @"";
        target.selection=NSMakeRange(target.editing.length,0);
        target.marked=NSMakeRange(NSNotFound,0);
        [target notifyEditor:7];
    }
}
int dn_compare_run(DNCallback cb, int seconds) {
    @autoreleasepool {
        callback=cb; failed=NO;
        NSApplication *app=[NSApplication sharedApplication];
        [app setActivationPolicy:NSApplicationActivationPolicyRegular];
        __attribute__((objc_precise_lifetime)) DNDelegate *delegate=[DNDelegate new];
        delegate.seconds=seconds; app.delegate=delegate;
        NSMenu *bar=[NSMenu new]; NSMenuItem *item=[NSMenuItem new]; [bar addItem:item];
        NSMenu *menu=[NSMenu new]; [menu addItemWithTitle:@"Quit comparison" action:@selector(terminate:) keyEquivalent:@"q"]; item.submenu=menu;
        NSMenuItem *editItem=[[NSMenuItem alloc] initWithTitle:@"Edit" action:nil keyEquivalent:@""];
        NSMenu *edit=[[NSMenu alloc] initWithTitle:@"Edit"];
        [edit addItemWithTitle:@"Cut" action:@selector(cut:) keyEquivalent:@"x"];
        [edit addItemWithTitle:@"Copy" action:@selector(copy:) keyEquivalent:@"c"];
        [edit addItemWithTitle:@"Paste" action:@selector(paste:) keyEquivalent:@"v"];
        [edit addItemWithTitle:@"Select All" action:@selector(selectAll:) keyEquivalent:@"a"];
        editItem.submenu=edit; [bar addItem:editItem]; app.mainMenu=bar;
        [app run];
        [delegate.timer invalidate]; [delegate.window orderOut:nil]; app.delegate=nil;
        callback=NULL;
        return failed ? -1 : 0;
    }
}

int dn_compare_capture(void *view, const char *path) {
    NSView *target=(__bridge NSView*)view;
    [target displayIfNeeded];
    NSBitmapImageRep *bitmap=[target bitmapImageRepForCachingDisplayInRect:target.bounds];
    [target cacheDisplayInRect:target.bounds toBitmapImageRep:bitmap];
    NSData *data=[bitmap representationUsingType:NSBitmapImageFileTypePNG properties:@{}];
    return [data writeToFile:[NSString stringWithUTF8String:path] atomically:YES] ? 0 : -1;
}

void dn_compare_selection(void *view, int start, int length) {
    DNView *target=(__bridge DNView*)view;
    if (start<0 || length<0 || (NSUInteger)(start+length)>target.editing.length) return;
    target.selection=NSMakeRange(start,length);
    [target notifyEditor:7];
}
