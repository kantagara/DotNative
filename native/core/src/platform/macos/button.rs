use super::*;

define_class!(
    #[unsafe(super(objc2_app_kit::NSButtonCell))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeMacButtonCell"]
    #[ivars=ButtonCellState]
    pub(super) struct NativeButtonCell;
    impl NativeButtonCell {
        #[unsafe(method(drawImage:withFrame:inView:))]
        fn draw_image(&self, image: &NSImage, frame: CGRect, view: &NSView) {
            // SAFETY: `self` is the live NSButtonCell this override runs on;
            //         `drawImage:withFrame:inView:` is the superclass method with the live `image`,
            //         `frame` and `view` AppKit passed in.
            unsafe { let _: () = msg_send![super(self), drawImage: image, withFrame: frame, inView: view]; }
            // AppKit's unselected radio fill can be almost indistinguishable
            // from a plain surface. Keep its native glyph and add a clear rim.
            if self.state() == 0 && view.downcast_ref::<NativeRadio>().is_some() {
                let diameter = frame.size.width.min(frame.size.height) - 2.;
                if diameter > 0. {
                    let ring = objc2_app_kit::NSBezierPath::bezierPathWithOvalInRect(CGRect::new(
                        CGPoint::new(
                            frame.origin.x + (frame.size.width - diameter) / 2.,
                            frame.origin.y + (frame.size.height - diameter) / 2.,
                        ),
                        CGSize::new(diameter, diameter),
                    ));
                    NSColor::labelColor()
                        .colorWithAlphaComponent(if self.isEnabled() { 0.6 } else { 0.25 })
                        .setStroke();
                    ring.setLineWidth(1.);
                    ring.stroke();
                }
            }
        }
        #[unsafe(method(setHighlighted:))]
        fn set_highlighted(&self,value:bool) {
            // SAFETY: `self` is the live receiver of this overridden method and `setHighlighted:`
            //         is declared by the superclass with exactly these argument and return types.
            unsafe{let _:()=msg_send![super(self),setHighlighted:value];}
            self.set_pressed(value);
        }
    }
);
pub(super) struct ButtonCellState {
    pub(super) id: u32,
    /// Last reported press state; keeps press/release events balanced even when
    /// AppKit clears highlighting without calling setHighlighted:.
    pub(super) pressed: Cell<bool>,
}
impl NativeButtonCell {
    pub(super) fn make(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(ButtonCellState {
            id,
            pressed: Cell::new(false),
        });
        // SAFETY: `allocated` comes from `alloc` with ivars initialised; `initTextCell:` is
        //         NSButtonCell's designated initialiser and takes a live NSString.
        unsafe { msg_send![super(allocated), initTextCell: &*NSString::from_str("")] }
    }
    pub(super) fn set_pressed(&self, value: bool) {
        if self.ivars().pressed.replace(value) != value {
            crate::events::emit(
                self.ivars().id,
                7,
                if value { 1. } else { 0. },
                String::new(),
            );
        }
    }
}
define_class!(
    #[unsafe(super(NSButton))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeMacButton"]
    #[ivars = MacInteractionState]
    pub(super) struct NativeButton;
    impl NativeButton {
        #[unsafe(method(becomeFirstResponder))]
        // SAFETY: `self` is the live receiver of this overridden method and `becomeFirstResponder`
        //         is declared by the superclass with exactly these argument and return types.
        fn become_first_responder(&self) -> bool { let ok:bool=unsafe{msg_send![super(self),becomeFirstResponder]}; if ok {crate::events::emit(self.ivars().id,4,1.,String::new());} ok }
        #[unsafe(method(resignFirstResponder))]
        // SAFETY: `self` is the live receiver of this overridden method and `resignFirstResponder`
        //         is declared by the superclass with exactly these argument and return types.
        fn resign_first_responder(&self) -> bool { let ok:bool=unsafe{msg_send![super(self),resignFirstResponder]}; if ok {crate::events::emit(self.ivars().id,4,0.,String::new());} ok }
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),false);}
        #[unsafe(method(mouseDown:))]
        fn mouse_down(&self, event: &objc2_app_kit::NSEvent) {
            // AppKit does not always route the final un-highlight through
            // setHighlighted:, so release the pressed state here explicitly.
            // SAFETY: `self` is the live receiver of this overridden method and `mouseDown:` is
            //         declared by the superclass with exactly these argument and return types.
            unsafe { let _: () = msg_send![super(self), mouseDown: event]; }
            finish_button_tracking(self, self.ivars());
        }
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `updateTrackingAreas` is declared by the superclass with exactly these
            //         argument and return types.
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, self.ivars());
        }

        #[unsafe(method(dotnativeClick:))]
        fn click(&self, _sender: &NSButton) {
            crate::events::enqueue(self.ivars().id);
            // The button's modal mouse-tracking loop swallows mouseExited.
            reconcile_hover(self, self.ivars());
        }
    }
);
impl NativeButton {
    pub(super) fn make(id: u32, mtm: MainThreadMarker) -> Retained<NSButton> {
        let allocated = Self::alloc(mtm).set_ivars(MacInteractionState {
            id,
            tracking: RefCell::new(None),
            hovered: std::cell::Cell::new(false),
        });
        // The unretained target is the control itself; no external target lifetime.
        let button: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        button.setCell(Some(&NativeButtonCell::make(id, mtm)));
        // SAFETY: `button` is the live NSButton just initialised; the target is the button itself,
        //         so it cannot outlive its target, and `dotnativeClick:` is implemented by this
        //         class.
        unsafe {
            button.setTarget(Some(&button));
            button.setAction(Some(sel!(dotnativeClick:)));
        }
        Retained::into_super(button)
    }
}
