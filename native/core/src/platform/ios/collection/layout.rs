//! Places cells at the row frames of the engine.
use super::*;
use objc2_ui_kit::{UICollectionViewLayout, UICollectionViewLayoutAttributes};

#[derive(Default)]
pub(super) struct Geometry {
    pub frames: Vec<CGRect>,
    pub size: CGSize,
}
impl Geometry {
    /// Top and height of each row.
    pub fn spans(&self) -> impl Iterator<Item = (f64, f64)> + '_ {
        self.frames.iter().map(|f| (f.origin.y, f.size.height))
    }
}
/// Shared by a collection and its layout.
pub(super) type SharedGeometry = Rc<RefCell<Geometry>>;
pub(super) struct LayoutIvars {
    geometry: SharedGeometry,
}
define_class!(
    #[unsafe(super(UICollectionViewLayout))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeCollectionLayout"]
    #[ivars=LayoutIvars]
    pub(super) struct CollectionLayout;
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
    let path = index_path(index);
    let value = UICollectionViewLayoutAttributes::layoutAttributesForCellWithIndexPath(&path, mtm);
    value.setFrame(frame);
    value
}
impl CollectionLayout {
    pub fn new(geometry: SharedGeometry, mtm: MainThreadMarker) -> Retained<Self> {
        let layout = Self::alloc(mtm).set_ivars(LayoutIvars { geometry });
        // SAFETY: `layout` comes from `alloc` with its ivars set on the main thread, so `init` is
        //         the valid next step and returns the initialised layout.
        unsafe { msg_send![super(layout), init] }
    }
}
