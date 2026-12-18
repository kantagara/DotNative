//! Kind 17 modal hosts presented as AppKit document sheets attached to the host
//! window (or to the sheet above it). AppKit sheets have no interactive drag:
//! "dismiss on drag" maps to Escape (cancelOperation:), detents choose the sheet
//! height, and event 39 is never reported.
use super::FlippedView;
use crate::PresentDelta;
use crate::{protocol::ModalOptions, Engine, Kind};
use block2::RcBlock;
use objc2::{define_class, msg_send, rc::Retained, DefinedClass, MainThreadMarker, MainThreadOnly};
use objc2_app_kit::{NSView, NSWindow};
use objc2_core_foundation::{CGPoint, CGRect, CGSize};
use std::{
    cell::Cell,
    collections::{HashMap, HashSet},
};

pub(super) struct SheetIvars {
    id: u32,
    flags: Cell<u8>,
    /// Report event 37 when AppKit ends this sheet.
    report: Cell<bool>,
    presented: Cell<bool>,
    /// The current presentation request was acted on. A user dismissal must not
    /// re-present before managed code observes event 37 and clears the request.
    requested: Cell<bool>,
}

impl SheetWindow {
    pub(super) fn is_presented(&self) -> bool {
        self.ivars().presented.get()
    }
}

define_class!(
    #[unsafe(super(NSWindow))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeSheetWindow"]
    #[ivars = SheetIvars]
    pub(super) struct SheetWindow;
    impl SheetWindow {
        // Escape. Mirrors UIKit: intercepted dismissal reports the attempt.
        #[unsafe(method(cancelOperation:))]
        fn cancel(&self, _sender: Option<&objc2::runtime::AnyObject>) {
            let flags = self.ivars().flags.get();
            if flags & ModalOptions::DISMISS_ON_DRAG == 0 || !self.ivars().presented.get() {
                return;
            }
            if flags & ModalOptions::CONFIRM_DISMISS != 0 {
                crate::events::emit(self.ivars().id, 36, 0., String::new());
            } else {
                self.end(true);
            }
        }
        #[unsafe(method(canBecomeKeyWindow))]
        fn can_become_key(&self) -> bool { true }
    }
);

impl SheetWindow {
    fn new(id: u32, root: &NSView, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(SheetIvars {
            id,
            flags: Cell::new(0),
            report: Cell::new(false),
            presented: Cell::new(false),
            requested: Cell::new(false),
        });
        let rect = CGRect::new(CGPoint::ZERO, CGSize::new(400., 300.));
        // NSWindowStyleMaskTitled, NSBackingStoreBuffered.
        // SAFETY: `allocated` comes from `alloc` with ivars initialised;
        //         `initWithContentRect:styleMask:backing:defer:` is NSWindow's designated
        //         initialiser, taking a CGRect, NSUInteger style (1, titled) and backing store (2,
        //         buffered), and a BOOL.
        let window: Retained<Self> = unsafe {
            msg_send![super(allocated), initWithContentRect: rect, styleMask: 1usize, backing: 2usize, defer: false]
        };
        // SAFETY: `window` is the live NSWindow just initialised. Disabling release-on-close is
        //         required because this `Retained` owns the reference; otherwise closing would
        //         over-release it.
        unsafe { window.setReleasedWhenClosed(false) };
        let content = FlippedView::make(mtm);
        content.addSubview(root);
        window.setContentView(Some(&content));
        window
    }

    pub(super) fn end(&self, report: bool) {
        self.ivars().report.set(report);
        self.ivars().presented.set(false);
        if let Some(parent) = self.sheetParent() {
            parent.endSheet(self);
        } else {
            self.orderOut(None);
            if report {
                crate::events::emit(self.ivars().id, 37, 0., String::new());
            }
        }
    }

    fn resize(&self, options: &ModalOptions, width: f64, height: f64) {
        let visible = if options.style == 0 {
            height
        } else {
            match options.detents.get(options.selected as usize) {
                Some((0, _)) => (height / 2.).round(),
                Some((2, value)) => (*value as f64).min(height),
                _ => height,
            }
        };
        let size = CGSize::new(width.max(1.), visible.max(1.));
        if self.contentLayoutRect().size != size {
            self.setContentSize(size);
        }
    }
}

/// Window the next sheet attaches to: the host window or its topmost sheet.
fn parent(host: &NSView) -> Option<Retained<NSWindow>> {
    let mut window = host.window()?;
    while let Some(sheet) = window.attachedSheet() {
        window = sheet;
    }
    Some(window)
}

/// Presents, resizes and dismisses the sheets of modal hosts. A host's sheet
/// depends on its node and frame, so only created, changed and moved hosts are
/// visited (every host on a full present), plus `retry`: presented hosts that
/// found no window to attach to.
#[allow(clippy::too_many_arguments)]
pub(super) fn sync(
    sheets: &mut HashMap<u32, Retained<SheetWindow>>,
    retry: &mut HashSet<u32>,
    engine: &Engine,
    delta: &PresentDelta,
    touched: &[u32],
    entries: &HashMap<u32, super::Entry>,
    host: &NSView,
    mtm: MainThreadMarker,
) {
    let stale: Vec<u32> = if delta.full {
        sheets.keys().copied().collect()
    } else {
        delta
            .removed
            .iter()
            .chain(delta.changed.iter())
            .copied()
            .filter(|id| sheets.contains_key(id))
            .collect()
    };
    for id in stale
        .into_iter()
        .filter(|id| engine.node(*id).is_none_or(|n| n.kind != Kind::ModalHost))
    {
        retry.remove(&id);
        if let Some(sheet) = sheets.remove(&id) {
            if sheet.ivars().presented.get() {
                sheet.end(false);
            }
        }
    }
    let hosts: HashSet<u32> = if delta.full {
        touched.iter().copied().collect()
    } else {
        touched
            .iter()
            .chain(delta.moved.iter())
            .chain(retry.iter())
            .copied()
            .collect()
    };
    for (id, node) in hosts
        .into_iter()
        .filter_map(|id| Some((id, engine.node(id)?)))
        .filter(|(_, n)| n.kind == Kind::ModalHost)
    {
        let Some(root) = entries.get(&id).map(|entry| &entry.view) else {
            continue;
        };
        let sheet = sheets
            .entry(id)
            .or_insert_with(|| SheetWindow::new(id, root, mtm));
        sheet.ivars().flags.set(node.modal.flags);
        if let Ok(frame) = engine.frame(id) {
            sheet.resize(&node.modal, frame.width as f64, frame.height as f64);
        }
        if !node.modal.presented() {
            sheet.ivars().requested.set(false);
            retry.remove(&id);
        }
        if node.modal.presented() && !sheet.ivars().requested.get() {
            let Some(parent) = parent(host) else {
                retry.insert(id);
                continue;
            };
            retry.remove(&id);
            sheet.ivars().presented.set(true);
            sheet.ivars().requested.set(true);
            sheet.ivars().report.set(false);
            let ended = sheet.clone();
            let completion = RcBlock::new(move |_response: isize| {
                ended.ivars().presented.set(false);
                if ended.ivars().report.replace(false) {
                    crate::events::emit(id, 37, 0., String::new());
                }
                ended.orderOut(None);
            });
            // SAFETY: `parent` is the live NSWindow hosting the sheet and `sheet` and `completion`
            //         live for the call; `beginSheet:completionHandler:` takes a window and a
            //         block, and AppKit retains the block until dismissal.
            unsafe {
                let _: () =
                    msg_send![&parent, beginSheet: &**sheet, completionHandler: &*completion];
            }
            // AppKit has no presentation completion; the sheet is attached now.
            crate::events::emit(id, 38, 0., String::new());
        } else if !node.modal.presented() && sheet.ivars().presented.get() {
            sheet.end(true);
        }
    }
}
