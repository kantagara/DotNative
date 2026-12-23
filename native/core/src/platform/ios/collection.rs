//! The native view of a virtual list. `layout` places the cells, `diff` compares
//! two sets of rows and `update` applies a commit and keeps the reading position.
//! All calls below require the main thread, proven by `MainThreadMarker`.
mod diff;
mod layout;
mod update;

use super::*;
use crate::list_anchor::Follow;
use diff::{index_path, index_paths, row_diff};
use layout::{CollectionLayout, Geometry, SharedGeometry};
use objc2::ClassType;
use objc2_foundation::{NSArray, NSIndexPath, NSObjectProtocol};
use objc2_ui_kit::{UICollectionView, UICollectionViewCell};
use std::{cell::RefCell, rc::Rc};

struct Row {
    id: u32,
    view: Retained<UIView>,
}
pub(super) struct CollectionIvars {
    id: u32,
    rows: RefCell<Vec<Row>>,
    geometry: SharedGeometry,
    updating: Cell<bool>,
    revision: Cell<u32>,
    observed: Cell<bool>,
    last: Cell<Option<(u32, f32, f32, bool)>>,
    cell_count: Cell<u32>,
    anchor: Cell<Option<crate::protocol::ScrollAnchor>>,
    follow: Cell<Follow>,
    viewport: Cell<CGFloat>,
    /// Something other than a requested jump has moved the list since that jump.
    moved: Cell<bool>,
}
define_class!(
    #[unsafe(super(UICollectionView))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeCollectionView"]
    #[ivars=CollectionIvars]
    pub(super) struct NativeCollection;
    impl NativeCollection {
        // Row buttons receive taps immediately, but must surrender the touch
        // when the collection's pan recognizer starts scrolling.
        #[unsafe(method(touchesShouldCancelInContentView:))]
        fn cancel_row_touch(&self, view: &UIView) -> bool {
            if view.isKindOfClass(UIButton::class()) {
                true
            } else {
                // SAFETY: `self` is the live receiver of this overridden method and
                //         `touchesShouldCancelInContentView:` is declared by the superclass with
                //         exactly these argument and return types.
                unsafe { msg_send![super(self), touchesShouldCancelInContentView: view] }
            }
        }
        #[unsafe(method(collectionView:numberOfItemsInSection:))]
        fn count(&self, _collection: &UICollectionView, _section: NSInteger) -> NSInteger {
            self.ivars().rows.borrow().len() as NSInteger
        }
        #[unsafe(method_id(collectionView:cellForItemAtIndexPath:))]
        fn cell(&self, collection: &UICollectionView, path: &NSIndexPath) -> Retained<UICollectionViewCell> {
            let cell = collection.dequeueReusableCellWithReuseIdentifier_forIndexPath(NSString::from_str("DotNativeRow").as_ref(), path);
            // SAFETY: `path` is the live NSIndexPath UIKit passed to this data-source callback;
            //         `item` takes no arguments and returns NSInteger.
            let index: NSInteger = unsafe { msg_send![path, item] };
            // SAFETY: `cell` is the live cell just dequeued; `accessibilityIdentifier` is a plain
            //         getter returning an optional NSString.
            let identifier: Option<Retained<NSString>> = unsafe { msg_send![&cell, accessibilityIdentifier] };
            if identifier.is_none() {
                let count = self.ivars().cell_count.get() + 1;
                self.ivars().cell_count.set(count);
                let identifier = NSString::from_str(&format!("dotnative-virtual-cell-{}-{count}", self.ivars().id));
                // SAFETY: `cell` is the live cell just dequeued and `identifier` a live NSString;
                //         `setAccessibilityIdentifier:` takes one NSString and copies it.
                unsafe { let _: () = msg_send![&cell, setAccessibilityIdentifier: &*identifier]; }
            }
            if let Some(row) = self.ivars().rows.borrow().get(index as usize) { attach(&cell, &row.view); }
            cell
        }
        #[unsafe(method(collectionView:didEndDisplayingCell:forItemAtIndexPath:))]
        fn ended(&self, _collection: &UICollectionView, cell: &UICollectionViewCell, _path: &NSIndexPath) {
            for view in cell.contentView().subviews() { view.removeFromSuperview(); }
        }
        #[unsafe(method(scrollViewDidScroll:))]
        fn scrolled(&self, _scroll: &UIScrollView) {
            if !self.ivars().updating.get() {
                self.ivars().moved.set(true);
                self.track(Follow::scrolled);
            }
            self.report();
        }
    }
);
fn attach(cell: &UICollectionViewCell, view: &UIView) {
    let content = cell.contentView();
    for old in content.subviews() {
        if &*old != view {
            old.removeFromSuperview();
        }
    }
    if view.superview().as_deref() != Some(&*content) {
        content.addSubview(view);
        view.setAutoresizingMask(
            UIViewAutoresizing::FlexibleWidth | UIViewAutoresizing::FlexibleHeight,
        );
    }
    if view.frame() != content.bounds() {
        view.setFrame(content.bounds());
    }
}

impl NativeCollection {
    pub(super) fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let geometry = SharedGeometry::default();
        let layout = CollectionLayout::new(geometry.clone(), mtm);
        let allocated = Self::alloc(mtm).set_ivars(CollectionIvars {
            id,
            rows: RefCell::new(Vec::new()),
            geometry,
            updating: Cell::new(true),
            revision: Cell::new(0),
            observed: Cell::new(false),
            last: Cell::new(None),
            cell_count: Cell::new(0),
            anchor: Cell::new(None),
            follow: Cell::new(Follow::default()),
            viewport: Cell::new(0.),
            moved: Cell::new(false),
        });
        // SAFETY: `allocated` comes from `alloc` with ivars initialised;
        //         `initWithFrame:collectionViewLayout:` is UICollectionView's designated
        //         initialiser and takes a CGRect and the live layout.
        let view: Retained<Self> = unsafe {
            msg_send![super(allocated), initWithFrame: CGRect::ZERO, collectionViewLayout: &*layout]
        };
        // SAFETY: `view` is the live UICollectionView just initialised. Its data source and
        //         delegate are the view itself (unretained, so they cannot outlive it);
        //         `registerClass:forCellWithReuseIdentifier:` takes a Class and a live NSString,
        //         and `setPrefetchingEnabled:` a BOOL.
        unsafe {
            let _: () = msg_send![&view, registerClass: UICollectionViewCell::class(), forCellWithReuseIdentifier: &*NSString::from_str("DotNativeRow")];
            let _: () = msg_send![&view, setDataSource: &*view];
            let _: () = msg_send![&view, setDelegate: &*view];
            let _: () = msg_send![&view, setPrefetchingEnabled: false];
        }
        view.setBackgroundColor(Some(&UIColor::clearColor()));
        view.setDelaysContentTouches(false);
        view.setScrollsToTop(false);
        view
    }
    fn track(&self, moved: fn(&mut Follow, f64, f64, f32, bool)) {
        let state = self.ivars();
        let total = state.geometry.borrow().size.height;
        let mut follow = state.follow.get();
        moved(
            &mut follow,
            self.contentOffset().y,
            (total - self.bounds().size.height).max(0.),
            state.anchor.get().map_or(1., |a| a.tolerance),
            self.isDragging() || self.isDecelerating(),
        );
        state.follow.set(follow);
    }
    fn report(&self) {
        let state = self.ivars();
        if state.updating.get() || !state.observed.get() {
            return;
        }
        let viewport = self.bounds().size.height.max(0.) as f32;
        let total = state.geometry.borrow().size.height as f32;
        let offset = (self.contentOffset().y as f32).clamp(0., (total - viewport).max(0.));
        let following = state.follow.get().following;
        let value = (state.revision.get(), offset, viewport, following);
        if state.last.replace(Some(value)) != Some(value) {
            let text = match state.anchor.get() {
                Some(a) => format!(
                    "{}:{viewport}:{}:{}:{}",
                    value.0, a.jump, a.shift, following as u8
                ),
                None => format!("{}:{viewport}", value.0),
            };
            crate::events::emit(state.id, 10, offset, text);
        }
    }
}
