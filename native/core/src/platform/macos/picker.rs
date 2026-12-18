//! Option-click inspects a view instead of delivering the click to the application.
//! The outline lives on the picked wrapper, so AppKit clips and scrolls it normally.
use super::*;
use objc2::runtime::AnyObject;
use objc2_app_kit::{NSEvent, NSEventMask, NSEventModifierFlags, NSEventType};
use objc2_quartz_core::CALayer;
use std::ptr::NonNull;

pub(super) struct Picker {
    monitor: Retained<AnyObject>,
    selected: Option<(u32, Retained<CALayer>)>,
    consuming: bool,
}

impl Drop for Picker {
    fn drop(&mut self) {
        self.clear();
        // SAFETY: this is the opaque local monitor token, removed exactly once on the main thread.
        unsafe { NSEvent::removeMonitor(&self.monitor) };
    }
}

impl Picker {
    fn clear(&mut self) {
        if let Some((_, layer)) = self.selected.take() {
            layer.removeFromSuperlayer();
        }
    }

    pub(super) fn install() -> Option<Self> {
        if std::env::var("DOTNATIVE_INSPECT").map_or(true, |s| s.trim().is_empty())
            || std::env::var_os("DOTNATIVE_PREVIEW_TOKEN").is_none()
        {
            return None;
        }
        let handler = block2::RcBlock::new(|event: NonNull<NSEvent>| {
            // SAFETY: AppKit supplies a live event for this synchronous callback.
            if handle(unsafe { event.as_ref() }) {
                std::ptr::null_mut()
            } else {
                event.as_ptr()
            }
        });
        let mask = NSEventMask::LeftMouseDown
            | NSEventMask::LeftMouseDragged
            | NSEventMask::LeftMouseUp
            | NSEventMask::KeyDown;
        // SAFETY: the handler returns only the original event or nil.
        let monitor =
            unsafe { NSEvent::addLocalMonitorForEventsMatchingMask_handler(mask, &handler) }?;
        Some(Self {
            monitor,
            selected: None,
            consuming: false,
        })
    }
}

pub(super) fn present(reg: &mut Registry, delta: &crate::PresentDelta) {
    let Some(picker) = reg.picker.as_mut() else {
        return;
    };
    let Some((id, outline)) = &picker.selected else {
        return;
    };
    if !delta.full && !delta.removed.contains(id) {
        if let Some(layer) = reg.entries.get(id).and_then(|e| e.view.layer()) {
            outline.setFrame(layer.bounds());
            return;
        }
    }
    picker.clear();
}

pub(crate) fn selection() -> Option<u32> {
    REGISTRY.with(|slot| {
        let state = slot.try_borrow().ok()?;
        let reg = state.as_ref()?;
        let (id, _) = reg.picker.as_ref()?.selected.as_ref()?;
        Some(*id)
    })
}

fn handle(event: &NSEvent) -> bool {
    REGISTRY.with(|slot| {
        let Ok(mut state) = slot.try_borrow_mut() else {
            return false;
        };
        let Some(reg) = state.as_mut() else {
            return false;
        };
        let Some(picker) = reg.picker.as_mut() else {
            return false;
        };
        let kind = event.r#type();
        if picker.consuming
            && (kind == NSEventType::LeftMouseDragged || kind == NSEventType::LeftMouseUp)
        {
            picker.consuming = kind != NSEventType::LeftMouseUp;
            return true;
        }
        if reg.host.window().is_none() || event.window(reg.mtm) != reg.host.window() {
            return false;
        }
        if kind == NSEventType::KeyDown && event.keyCode() == 53 && picker.selected.is_some() {
            picker.clear();
            return true;
        }
        if kind != NSEventType::LeftMouseDown {
            return false;
        }
        picker.consuming = false;
        if !event.modifierFlags().contains(NSEventModifierFlags::Option) {
            return false;
        }
        // SAFETY: the registry retains the mounted host. AppKit reads its parent on the main thread.
        let parent = unsafe { reg.host.superview() };
        let mut hit = reg
            .host
            .hitTest(parent.map_or(event.locationInWindow(), |p| {
                p.convertPoint_fromView(event.locationInWindow(), None)
            }));
        if hit.is_none() {
            return false;
        }
        picker.clear();
        picker.consuming = true;
        while let Some(view) = hit {
            if let Some((&id, entry)) = reg
                .entries
                .iter()
                .find(|(_, e)| std::ptr::eq(&*e.view, &*view))
            {
                if let Some(layer) = entry.view.layer() {
                    let outline = CALayer::layer();
                    outline.setFrame(layer.bounds());
                    outline.setZPosition(10000.);
                    outline.setBorderColor(Some(&NSColor::systemBlueColor().CGColor()));
                    outline.setBorderWidth(3.);
                    layer.addSublayer(&outline);
                    picker.selected = Some((id, outline));
                }
                break;
            }
            if std::ptr::eq(&*reg.host, &*view) {
                break;
            }
            // SAFETY: retain each parent while walking the live AppKit hierarchy on the UI thread.
            hit = unsafe { view.superview() };
        }
        true
    })
}
