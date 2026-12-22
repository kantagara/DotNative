//! Resolve the nearest subscribed ancestor from the actual hit or keyboard focus.
//! A local monitor intercepts the request before built-in control menus open.
use super::*;
use objc2::runtime::AnyObject;
use objc2_app_kit::{NSEvent, NSEventMask, NSEventModifierFlags, NSEventType};
use std::ptr::NonNull;

pub(super) struct ContextMonitor(Retained<AnyObject>);

impl Drop for ContextMonitor {
    fn drop(&mut self) {
        // SAFETY: remove our local monitor exactly once on the AppKit thread.
        unsafe { NSEvent::removeMonitor(&self.0) };
    }
}

impl ContextMonitor {
    pub(super) fn install() -> Option<Self> {
        let handler = block2::RcBlock::new(|event: NonNull<NSEvent>| {
            // SAFETY: the event is borrowed only for this synchronous callback.
            if let Some(id) = target(unsafe { event.as_ref() }) {
                crate::events::emit(id, crate::events::kinds::EVENT_ACTION, -2., String::new());
                std::ptr::null_mut()
            } else {
                event.as_ptr()
            }
        });
        let mask = NSEventMask::RightMouseDown | NSEventMask::LeftMouseDown | NSEventMask::KeyDown;
        // SAFETY: the handler returns only the original event or nil.
        unsafe { NSEvent::addLocalMonitorForEventsMatchingMask_handler(mask, &handler) }.map(Self)
    }
}

fn target(event: &NSEvent) -> Option<u32> {
    let flags = event.modifierFlags();
    let keyboard = match event.r#type() {
        NSEventType::RightMouseDown => false,
        NSEventType::LeftMouseDown if flags.contains(NSEventModifierFlags::Control) => false,
        NSEventType::KeyDown
            if event.keyCode() == 109 && flags.contains(NSEventModifierFlags::Shift) =>
        {
            true
        }
        _ => return None,
    };
    REGISTRY.with(|slot| {
        let state = slot.try_borrow().ok()?;
        let reg = state.as_ref()?;
        let window = event.window(reg.mtm)?;
        let mut hit = if keyboard {
            window.firstResponder()?.downcast::<NSView>().ok()
        } else {
            let content = window.contentView()?;
            // SAFETY: retain the live content view's parent during conversion.
            let parent = unsafe { content.superview() };
            content.hitTest(parent.map_or(event.locationInWindow(), |p| {
                p.convertPoint_fromView(event.locationInWindow(), None)
            }))
        };
        while let Some(view) = hit {
            if let Some((&id, _)) = reg
                .entries
                .iter()
                .find(|(_, e)| std::ptr::eq(&*e.view, &*view))
            {
                let node = reg.applied.get(&id)?;
                if node.enabled && node.gestures.mask & 64 != 0 {
                    return Some(id);
                }
            }
            // SAFETY: each parent is retained while walking the hierarchy.
            hit = unsafe { view.superview() };
        }
        None
    })
}
