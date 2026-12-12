//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;
use objc2::ClassType;
use objc2_foundation::{NSArray, NSIndexPath, NSObjectProtocol};
use objc2_ui_kit::{
    UICollectionView, UICollectionViewCell, UICollectionViewLayout,
    UICollectionViewLayoutAttributes,
};
use std::{cell::RefCell, collections::HashSet, rc::Rc};

#[derive(Default)]
struct Geometry {
    frames: Vec<CGRect>,
    size: CGSize,
}
pub(super) struct LayoutIvars {
    geometry: Rc<RefCell<Geometry>>,
}
define_class!(
    #[unsafe(super(UICollectionViewLayout))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeCollectionLayout"]
    #[ivars=LayoutIvars]
    struct CollectionLayout;
    impl CollectionLayout {
        #[unsafe(method(collectionViewContentSize))]
        fn content_size(&self) -> CGSize { self.ivars().geometry.borrow().size }
        #[unsafe(method_id(layoutAttributesForElementsInRect:))]
        fn attributes(&self, rect: CGRect) -> Retained<NSArray<UICollectionViewLayoutAttributes>> {
            let data = self.ivars().geometry.borrow();
            let attributes: Vec<_> = data.frames.iter().enumerate()
                .filter(|(_, f)| f.origin.y + f.size.height >= rect.origin.y && f.origin.y <= rect.origin.y + rect.size.height)
                .map(|(i, f)| attribute(i, *f, self.mtm())).collect();
            NSArray::from_retained_slice(&attributes)
        }
        #[unsafe(method_id(layoutAttributesForItemAtIndexPath:))]
        fn item(&self, path: &NSIndexPath) -> Option<Retained<UICollectionViewLayoutAttributes>> {
            // SAFETY: `path` is the live NSIndexPath UIKit passed to this layout callback; `item`
            //         takes no arguments and returns NSInteger.
            let index: NSInteger = unsafe { msg_send![path, item] };
            self.ivars().geometry.borrow().frames.get(index as usize).map(|f| attribute(index as usize, *f, self.mtm()))
        }
        #[unsafe(method(shouldInvalidateLayoutForBoundsChange:))]
        fn bounds_changed(&self, bounds: CGRect) -> bool { bounds.size.width != self.ivars().geometry.borrow().size.width }
    }
);
fn attribute(
    index: usize,
    frame: CGRect,
    mtm: MainThreadMarker,
) -> Retained<UICollectionViewLayoutAttributes> {
    // SAFETY: `NSIndexPath::class()` is the NSIndexPath class; `indexPathForItem:inSection:` takes
    //         two NSIntegers and returns a retained, non-null index path.
    let path: Retained<NSIndexPath> = unsafe {
        msg_send![NSIndexPath::class(), indexPathForItem: index as NSInteger, inSection: 0isize]
    };
    let value = UICollectionViewLayoutAttributes::layoutAttributesForCellWithIndexPath(&path, mtm);
    value.setFrame(frame);
    value
}
struct Row {
    id: u32,
    view: Retained<UIView>,
}
pub(super) struct CollectionIvars {
    id: u32,
    rows: RefCell<Vec<Row>>,
    geometry: Rc<RefCell<Geometry>>,
    updating: Cell<bool>,
    revision: Cell<u32>,
    observed: Cell<bool>,
    last: Cell<Option<(u32, f32, f32)>>,
    cell_count: Cell<u32>,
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
        fn scrolled(&self, _scroll: &UIScrollView) { self.report(); }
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

/// Deleted indices (in the old list) and inserted indices (in the new list), or `None` when the
/// change is not a pure removal/insertion (duplicates, reordered survivors) or too large to be
/// worth a batch update.
fn row_diff(old: &[u32], new: &[u32]) -> Option<(Vec<usize>, Vec<usize>)> {
    let new_set: HashSet<u32> = new.iter().copied().collect();
    let old_set: HashSet<u32> = old.iter().copied().collect();
    if new_set.len() != new.len() || old_set.len() != old.len() {
        return None;
    }
    let deleted: Vec<usize> = (0..old.len())
        .filter(|&i| !new_set.contains(&old[i]))
        .collect();
    let inserted: Vec<usize> = (0..new.len())
        .filter(|&i| !old_set.contains(&new[i]))
        .collect();
    if deleted.len() + inserted.len() > 64 {
        return None;
    }
    let kept_old = old.iter().filter(|id| new_set.contains(id));
    let kept_new = new.iter().filter(|id| old_set.contains(id));
    kept_old.eq(kept_new).then_some((deleted, inserted))
}
fn index_paths(items: &[usize]) -> Retained<NSArray<NSIndexPath>> {
    let paths: Vec<_> = items
        .iter()
        .map(|&i| {
            // SAFETY: `NSIndexPath::class()` is the NSIndexPath class; `indexPathForItem:inSection:`
            //         takes two NSIntegers and returns a retained, non-null index path.
            let path: Retained<NSIndexPath> = unsafe {
                msg_send![NSIndexPath::class(), indexPathForItem: i as NSInteger, inSection: 0isize]
            };
            path
        })
        .collect();
    NSArray::from_retained_slice(&paths)
}
impl NativeCollection {
    pub(super) fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let geometry = Rc::new(RefCell::new(Geometry::default()));
        let layout = CollectionLayout::alloc(mtm).set_ivars(LayoutIvars {
            geometry: geometry.clone(),
        });
        // SAFETY: `layout` comes from `alloc` with its ivars set on the main thread, so `init` is
        //         the valid next step and returns the initialised layout.
        let layout: Retained<CollectionLayout> = unsafe { msg_send![super(layout), init] };
        let allocated = Self::alloc(mtm).set_ivars(CollectionIvars {
            id,
            rows: RefCell::new(Vec::new()),
            geometry,
            updating: Cell::new(true),
            revision: Cell::new(0),
            observed: Cell::new(false),
            last: Cell::new(None),
            cell_count: Cell::new(0),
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
    pub(super) fn begin_update(&self) {
        self.ivars().updating.set(true);
    }
    pub(super) fn configure(
        &self,
        engine: &Engine,
        views: &HashMap<u32, Retained<UIView>>,
        node: &Node,
        new: bool,
    ) {
        let state = self.ivars();
        let document_id = node.children[0];
        let document = engine
            .node(document_id)
            .expect("validated virtual document");
        let old_offset = self.contentOffset();
        let old_ids: Vec<u32> = state.rows.borrow().iter().map(|r| r.id).collect();
        let changed = old_ids != document.children;
        let rows: Vec<Row> = document
            .children
            .iter()
            .map(|id| Row {
                id: *id,
                view: views[id].clone(),
            })
            .collect();
        let frame = engine.frame(document_id).expect("committed document");
        let frames: Vec<_> = document
            .children
            .iter()
            .map(|id| {
                let f = engine.frame(*id).expect("committed row");
                CGRect::new(
                    CGPoint::new(f.x as CGFloat, f.y as CGFloat),
                    CGSize::new(f.width as CGFloat, f.height as CGFloat),
                )
            })
            .collect();
        let size = CGSize::new(
            self.bounds().size.width,
            (frame.height as CGFloat).max(self.bounds().size.height),
        );
        let (geometry_changed, resized) = {
            let data = state.geometry.borrow();
            let by_id: HashMap<u32, CGSize> = old_ids
                .iter()
                .copied()
                .zip(data.frames.iter().map(|f| f.size))
                .collect();
            // A row that survives the update but changes size keeps its cell.
            let resized = document
                .children
                .iter()
                .zip(&frames)
                .any(|(id, f)| by_id.get(id).is_some_and(|s| *s != f.size));
            (data.frames != frames || data.size != size, resized)
        };
        let new_geometry = Geometry { frames, size };
        let diff = if changed && !old_ids.is_empty() && self.window().is_some() {
            row_diff(&old_ids, &document.children)
        } else {
            None
        };
        if let Some((deleted, inserted)) = diff {
            // Identity-preserving update: surviving rows keep their cell and row view; only the
            // rows that left or entered the realized window are removed or added. The model
            // changes inside the updates block so UIKit's before/after counts agree.
            let pending = Cell::new(Some((rows, new_geometry)));
            let updates = block2::RcBlock::new(|| {
                if let Some((rows, geometry)) = pending.take() {
                    *state.rows.borrow_mut() = rows;
                    *state.geometry.borrow_mut() = geometry;
                }
                if !deleted.is_empty() {
                    self.deleteItemsAtIndexPaths(&index_paths(&deleted));
                }
                if !inserted.is_empty() {
                    self.insertItemsAtIndexPaths(&index_paths(&inserted));
                }
            });
            let apply = block2::RcBlock::new(|| {
                self.performBatchUpdates_completion(Some(&updates), None);
            });
            UIView::performWithoutAnimation(&apply, self.mtm());
        } else {
            *state.rows.borrow_mut() = rows;
            *state.geometry.borrow_mut() = new_geometry;
            if changed {
                self.reloadData();
            } else if geometry_changed {
                self.collectionViewLayout().invalidateLayout();
            }
        }
        // Offsets alone move nothing here: layout is only needed when rows or geometry changed.
        let relayout = changed || geometry_changed;
        if relayout {
            self.layoutIfNeeded();
        }
        let offset = if new || state.revision.get() != node.scroll_position.0 {
            node.scroll_position.1 as CGFloat
        } else {
            old_offset.y
        };
        state.revision.set(node.scroll_position.0);
        state.observed.set(node.scroll_position.2);
        let target = CGPoint::new(
            0.,
            offset.clamp(0., (size.height - self.bounds().size.height).max(0.)),
        );
        if self.contentOffset() != target {
            self.setContentOffset(target);
            self.layoutIfNeeded();
        }
        // A row may change size without receiving a new cell or data-source callback.
        if resized {
            for path in self.indexPathsForVisibleItems() {
                // SAFETY: `path` is a live NSIndexPath returned by `indexPathsForVisibleItems`;
                //         `item` takes no arguments and returns NSInteger.
                let index: NSInteger = unsafe { msg_send![&*path, item] };
                if let (Some(cell), Some(row)) = (
                    self.cellForItemAtIndexPath(&path),
                    state.rows.borrow().get(index as usize),
                ) {
                    attach(&cell, &row.view);
                }
            }
        }
        state.updating.set(false);
        self.report();
    }
    fn report(&self) {
        let state = self.ivars();
        if state.updating.get() || !state.observed.get() {
            return;
        }
        let viewport = self.bounds().size.height.max(0.) as f32;
        let total = state.geometry.borrow().size.height as f32;
        let offset = (self.contentOffset().y as f32).clamp(0., (total - viewport).max(0.));
        let value = (state.revision.get(), offset, viewport);
        if state.last.replace(Some(value)) != Some(value) {
            crate::events::emit(state.id, 10, offset, format!("{}:{}", value.0, viewport));
        }
    }
}
