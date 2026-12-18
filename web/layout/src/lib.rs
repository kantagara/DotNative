use std::cell::Cell;
use taffy::prelude::*;

thread_local! {
    static FRAMES: Cell<[[f32; 3]; 3]> = const { Cell::new([[0.; 3]; 3]) };
}

#[no_mangle]
pub extern "C" fn layout(width: f32) -> f32 {
    let mut tree = TaffyTree::<()>::new();
    let item = Style {
        size: Size {
            width: length(120.),
            height: length(64.),
        },
        flex_grow: 1.,
        ..Default::default()
    };
    let items = [(); 3].map(|_| tree.new_leaf(item.clone()).unwrap());
    let row = Style {
        flex_wrap: FlexWrap::Wrap,
        gap: Size {
            width: length(12.),
            height: length(12.),
        },
        size: Size {
            width: length(width),
            height: auto(),
        },
        ..Default::default()
    };
    let root = tree.new_with_children(row, &items).unwrap();
    tree.compute_layout(root, Size::MAX_CONTENT).unwrap();
    FRAMES.set(items.map(|id| {
        let frame = tree.layout(id).unwrap();
        [frame.location.x, frame.location.y, frame.size.width]
    }));
    tree.layout(root).unwrap().size.height
}

#[no_mangle]
pub extern "C" fn frame(index: usize, field: usize) -> f32 {
    FRAMES.get()[index][field]
}

#[test]
fn wrapping_and_growth() {
    assert_eq!(layout(384.), 64.);
    assert_eq!(frame(2, 0), 264.);
    assert_eq!(layout(383.), 140.);
    assert_eq!(frame(2, 2), 383.);
    assert_eq!(layout(251.), 216.);
}
