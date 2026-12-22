//! Layout results that DotNative keeps in line with CSS through its own mapping,
//! where Taffy needs help or where an earlier version differed.

use super::layout::shrink_payload;
use super::layout_extended::{
    advanced_payload, behavior_payload, extended_layout_payload, WrappingMeasure,
};
use super::*;

const NONE: [f32; 4] = [-1.; 4];

fn text_engine() -> Engine {
    Engine::new(Box::new(WrappingMeasure { width_only: false }))
}
fn size(e: &Engine, id: u32) -> (f32, f32) {
    let frame = e.frame(id).unwrap();
    (frame.width, frame.height)
}
fn frames(e: &Engine, ids: std::ops::RangeInclusive<u32>) -> Vec<[f32; 4]> {
    ids.map(|id| {
        let frame = e.frame(id).unwrap();
        [frame.x, frame.y, frame.width, frame.height]
    })
    .collect()
}

#[test]
fn stretched_text_wraps_inside_its_padding() {
    for width_only in [false, true] {
        let mut e = Engine::new(Box::new(WrappingMeasure { width_only }));
        let mut b = BatchBuilder::default();
        b.viewport(100., 300.)
            .create(1, 1)
            .create(2, 2)
            .text(2, "0123456789")
            .children(1, &[2])
            .root(1)
            .op(
                16,
                &extended_layout_payload(2, [0.; 4], [-1.; 5], 0, 0, [10., 5., 10., 5.]),
            );
        e.flush(&b.finish()).unwrap();
        // 100 of text in 80: two lines of 20 between 5 and 5.
        assert_eq!(size(&e, 2), (100., 50.));
    }
}

#[test]
fn an_absolute_leaf_with_an_aspect_ratio_gets_its_height_from_its_width() {
    let mut e = text_engine();
    let mut b = BatchBuilder::default();
    b.viewport(300., 300.)
        .create(1, 1)
        .create(2, 2)
        .text(2, "0123456789")
        .children(1, &[2])
        .root(1)
        .op(19, &behavior_payload(2, -1., 2., 1, 0, 3, [0.; 4]));
    e.flush(&b.finish()).unwrap();
    assert_eq!(size(&e, 2), (100., 50.));
    e.flush(
        &BatchBuilder::default()
            .op(
                16,
                &extended_layout_payload(2, [0.; 4], [160., -1., -1., -1., -1.], 0, 0, NONE),
            )
            .finish(),
    )
    .unwrap();
    assert_eq!(size(&e, 2), (160., 80.));
}

#[test]
fn padding_wins_over_a_smaller_maximum_in_a_content_sized_container() {
    let mut e = text_engine();
    let mut b = BatchBuilder::default();
    b.viewport(300., 300.)
        .create(1, 1)
        .create(2, 1)
        .create(3, 1)
        .children(1, &[2])
        .children(2, &[3])
        .root(1)
        .op(
            16,
            &extended_layout_payload(2, [0.; 4], [-1.; 5], 0, 2, NONE),
        )
        .op(
            16,
            &extended_layout_payload(3, [0.; 4], [-1., -1., 10., 10., -1.], 0, 0, [20.; 4]),
        );
    e.flush(&b.finish()).unwrap();
    assert_eq!((size(&e, 3), size(&e, 2)), ((40., 40.), (40., 40.)));
}

/// What `wrapping_column` varies.
#[derive(Clone, Copy)]
struct Column {
    /// Direction of node 8: 0 column, 1 row.
    parent: u8,
    max_height: f32,
    grow: f32,
    shrink: f32,
    /// Alignment of the column in node 8: 0 stretch, 2 start.
    align: u8,
}
const COLUMN: Column = Column {
    parent: 1,
    max_height: 100.,
    grow: 0.,
    shrink: 0.,
    align: 0,
};

/// root > parent 8 > wrapping column 2 > four boxes 3-6 of 40 x 40; box 7 follows the
/// column. The parent has no height of its own, so neither has the column.
fn wrapping_column(e: &mut Engine, column: Column) {
    let mut b = BatchBuilder::default();
    if e.node(1).is_none() {
        b.viewport(300., 200.).create(1, 1).create(2, 1);
        for id in 3..=7 {
            b.create(id, 1).op(8, &layout_payload(id, 40., 40., 0));
        }
        b.create(8, 1)
            .children(2, &[3, 4, 5, 6])
            .children(8, &[2, 7])
            .children(1, &[8])
            .root(1);
    }
    let mut layout = layout_payload(2, -1., -1., 0);
    layout[16..20].copy_from_slice(&column.grow.to_le_bytes());
    let limits = [-1., -1., -1., column.max_height, -1.];
    b.op(8, &layout_payload(8, -1., -1., column.parent))
        .op(8, &layout)
        .op(14, &shrink_payload(2, column.shrink))
        .op(
            16,
            &extended_layout_payload(2, [0.; 4], limits, 1, column.align, NONE),
        );
    e.flush(&b.finish()).unwrap();
}

/// The expected frames are those of Chromium.
#[test]
fn a_column_wraps_at_its_maximum_height() {
    let mut e = text_engine();
    wrapping_column(
        &mut e,
        Column {
            parent: 0,
            ..COLUMN
        },
    );
    let expected = [
        [0., 0., 300., 80.],
        [0., 0., 40., 40.],
        [0., 40., 40., 40.],
        [150., 0., 40., 40.],
        [150., 40., 40., 40.],
        [0., 80., 40., 40.],
    ];
    assert_eq!(frames(&e, 2..=7), expected);
    for align in [0, 2] {
        let mut e = text_engine();
        wrapping_column(&mut e, Column { align, ..COLUMN });
        let expected = [
            [0., 0., 80., 80.],
            [0., 0., 40., 40.],
            [0., 40., 40., 40.],
            [40., 0., 40., 40.],
            [40., 40., 40., 40.],
            [80., 0., 40., 40.],
        ];
        assert_eq!(frames(&e, 2..=7), expected);
        // A higher item leaves the column as it is but needs another line.
        e.flush(
            &BatchBuilder::default()
                .op(8, &layout_payload(3, 40., 70., 0))
                .finish(),
        )
        .unwrap();
        let y: Vec<_> = (3..=6).map(|id| e.frame(id).unwrap().y).collect();
        assert_eq!(y, [0., 0., 40., 0.]);
        // Lower items fit one line again, in a column that hugs them.
        let mut b = BatchBuilder::default();
        for id in 3..=6 {
            b.op(8, &layout_payload(id, 40., 10., 0));
        }
        e.flush(&b.finish()).unwrap();
        assert_eq!(size(&e, 2), (40., 40.));
    }
}

#[test]
fn a_column_without_a_maximum_height_does_not_wrap_at_the_window() {
    let mut e = text_engine();
    let mut b = BatchBuilder::default();
    b.viewport(300., 100.).create(1, 1).create(2, 1);
    for id in 3..=6 {
        b.create(id, 1).op(8, &layout_payload(id, 40., 40., 0));
    }
    b.children(1, &[2]).children(2, &[3, 4, 5, 6]).root(1).op(
        16,
        &extended_layout_payload(2, [0.; 4], [-1.; 5], 1, 0, NONE),
    );
    e.flush(&b.finish()).unwrap();
    assert_eq!(e.frame(2).unwrap().height, 160.);
    assert_eq!(e.frame(6).unwrap().y, 120.);
}

/// Wrapping needs a second layout with temporary styles. No later change may see them.
#[test]
fn changing_a_wrapping_column_gives_the_same_layout_as_a_new_tree() {
    let mut steps = vec![];
    for (parent, align) in [(0, 0), (1, 0), (0, 2), (1, 2)] {
        for max_height in [100., -1., 60., 300., 100.] {
            for (grow, shrink) in [(0., 0.), (1., 0.), (0., 1.), (1., 1.)] {
                steps.push(Column {
                    parent,
                    max_height,
                    grow,
                    shrink,
                    align,
                });
            }
        }
    }
    let mut e = text_engine();
    for (index, step) in steps.iter().enumerate() {
        wrapping_column(&mut e, *step);
        let mut fresh = text_engine();
        wrapping_column(&mut fresh, *step);
        assert_eq!(frames(&e, 1..=8), frames(&fresh, 1..=8), "step {index}");
    }
    // The column can also stop wrapping, or disappear.
    wrapping_column(&mut e, COLUMN);
    e.flush(
        &BatchBuilder::default()
            .children(8, &[7])
            .children(2, &[])
            .delete(3)
            .delete(4)
            .delete(5)
            .delete(6)
            .delete(2)
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(7).unwrap().x, 0.);
}

/// The main threads of iOS and Windows have about 1 MB of stack, and layout
/// recurses once per level. Unoptimized builds need more.
#[test]
fn the_deepest_tree_leaves_room_on_a_main_thread_stack() {
    const DEPTH: u32 = 255;
    let stack = if cfg!(debug_assertions) { 2048 } else { 768 };
    std::thread::Builder::new()
        .stack_size(stack * 1024)
        .spawn(|| {
            let mut e = text_engine();
            let mut b = BatchBuilder::default();
            b.viewport(300., 300.).create(1, 1).root(1);
            for id in 2..=DEPTH {
                b.create(id, if id == DEPTH { 2 } else { 1 })
                    .children(id - 1, &[id]);
            }
            b.text(DEPTH, "deep");
            e.flush(&b.finish()).unwrap();
            assert_eq!(size(&e, DEPTH), (300., 20.));
        })
        .unwrap()
        .join()
        .unwrap();
}

struct Random(u64);
impl Random {
    fn below(&mut self, limit: u32) -> u32 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        ((self.0 >> 16) % u64::from(limit)) as u32
    }
    fn one_in(&mut self, limit: u32) -> bool {
        self.below(limit) == 0
    }
    /// `low..low + 100` one time in `odds`, else -1 for "not set".
    fn maybe(&mut self, odds: u32, low: f32) -> f32 {
        if self.one_in(odds) {
            low + self.below(100) as f32
        } else {
            -1.
        }
    }
}

/// Random children of the containers 1 to 6, all of them attached.
fn random_children(r: &mut Random) -> Vec<Vec<u32>> {
    let mut children = vec![vec![]; FIRST_TEXT as usize];
    for id in 2..=NODES {
        // Parents have lower ids, so that no cycle is possible.
        let parent = 1 + r.below(id.min(FIRST_TEXT) - 1);
        children[parent as usize].push(id);
    }
    children
}

/// Sets every layout property of a node.
fn random_style(b: &mut BatchBuilder, r: &mut Random, id: u32) {
    let container = id < FIRST_TEXT;
    let grid = container && r.one_in(4);
    let mut layout = layout_payload(id, r.maybe(4, 20.), r.maybe(4, 20.), r.below(2) as u8);
    layout[12..16].copy_from_slice(&(r.below(3) as f32 * 4.).to_le_bytes());
    layout[16..20].copy_from_slice(&((r.below(4) / 3) as f32).to_le_bytes());
    layout[22] = r.below(4) as u8;
    // A minimum above the maximum is invalid: minimums stay below 40.
    let min = [(); 2].map(|()| r.below(8) as f32 * 5.);
    let limits = [
        min[0],
        min[1],
        r.maybe(4, 40.),
        r.maybe(3, 40.),
        r.maybe(6, 10.),
    ];
    let limits = if r.one_in(2) {
        [-1., -1., limits[2], limits[3], limits[4]]
    } else {
        limits
    };
    let wrap = u8::from(container && r.one_in(3));
    let padding = [r.below(2) as f32 * 7.; 4];
    let align = r.below(3) as u8;
    let position = u8::from(id > 1 && r.one_in(8));
    let ratio = if r.one_in(8) { 2. } else { -1. };
    let mut advanced = advanced_payload(id, grid, 1);
    advanced[5] = 0;
    b.op(8, &layout)
        .op(14, &shrink_payload(id, r.below(2) as f32))
        .op(
            16,
            &extended_layout_payload(id, [0.; 4], limits, wrap, align, padding),
        )
        .op(
            19,
            &behavior_payload(id, r.maybe(8, 1.), ratio, position, 0, 0, [0.; 4]),
        )
        .op(20, &advanced);
}
const FIRST_TEXT: u32 = 7;
const NODES: u32 = 14;

/// Only changed nodes get a new style. Everything a style depends on besides its own
/// node, such as the kind of its parent, has to be tracked.
#[test]
fn restyling_and_moving_random_nodes_gives_the_same_layout_as_a_new_tree() {
    let create = |b: &mut BatchBuilder| {
        b.viewport(300., 200.);
        for id in 1..=NODES {
            if id < FIRST_TEXT {
                b.create(id, 1);
            } else {
                b.create(id, 2).text(id, &"w".repeat(id as usize));
            }
        }
        b.root(1);
    };
    for seed in 1..=300u64 {
        let mut r = Random(seed.wrapping_mul(0x9e37_79b9_7f4a_7c15));
        let mut e = text_engine();
        // The random state that made the current style of each node.
        let mut styles = [0; NODES as usize + 1];
        let mut children = vec![];
        for step in 0..8 {
            let mut b = BatchBuilder::default();
            if step == 0 {
                create(&mut b);
            }
            for id in 1..=NODES {
                if step == 0 || r.one_in(6) {
                    styles[id as usize] = r.0;
                    random_style(&mut b, &mut Random(styles[id as usize]), id);
                }
            }
            let moves = step == 0 || r.one_in(3);
            if moves {
                children = random_children(&mut r);
                for (id, children) in (0..).zip(&children).skip(1) {
                    b.children(id, children);
                }
            }
            e.flush(&b.finish()).unwrap();
            let mut fresh = text_engine();
            let mut b = BatchBuilder::default();
            create(&mut b);
            for id in 1..=NODES {
                random_style(&mut b, &mut Random(styles[id as usize]), id);
            }
            for (id, children) in (0..).zip(&children).skip(1) {
                b.children(id, children);
            }
            fresh.flush(&b.finish()).unwrap();
            assert_eq!(
                frames(&e, 1..=NODES),
                frames(&fresh, 1..=NODES),
                "seed {seed}, step {step}"
            );
        }
    }
}
