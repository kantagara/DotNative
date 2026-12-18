use super::Node;
use crate::protocol::{self, Kind};
use taffy::geometry::AbsoluteAxis;
use taffy::prelude::*;
use taffy::{Overflow, Point};

/// Maps one node to its Taffy style.
pub(super) fn layout_style(
    node: &Node,
    root: bool,
    viewport: [f32; 2],
    parent_axis: Option<AbsoluteAxis>,
) -> taffy::Style {
    let a = &node.advanced_layout;
    let (margin, insets) = logical_edges(node);
    let mut shrink = node.layout.shrink;
    let mut min = min_size(node);
    // Taffy 0.11 over-scales a negative intrinsic contribution for shrink < 1.
    // Only a net negative main margin can trigger this dropdown sizing bug.
    // Leave definite containers and cross-axis constraints alone.
    if let Some(axis) = intrinsic_fix_axis(node, parent_axis) {
        let main_min = match axis {
            AbsoluteAxis::Horizontal => &mut min.width,
            AbsoluteAxis::Vertical => &mut min.height,
        };
        if shrink == 0. && main_min.is_auto() {
            *main_min = size(node, false, viewport).get_abs(axis);
        }
        shrink = 1.;
    }
    taffy::Style {
        direction: if node.resolved_flow == 2 {
            taffy::style::Direction::Rtl
        } else {
            taffy::style::Direction::Ltr
        },
        grid_template_columns: tracks(&a.columns),
        grid_template_rows: tracks(&a.rows),
        grid_column: placement(a.column, a.column_span),
        grid_row: placement(a.row, a.row_span),
        align_content: align_content(a.align_content),
        display: if node.behavior.visibility == 2 {
            Display::None
        } else if a.grid {
            Display::Grid
        } else {
            Display::Flex
        },
        position: if node.behavior.position == 1 {
            Position::Absolute
        } else {
            Position::Relative
        },
        aspect_ratio: node.behavior.aspect_ratio,
        inset: Rect {
            left: inset(insets[0]),
            top: inset(insets[1]),
            right: inset(insets[2]),
            bottom: inset(insets[3]),
        },
        overflow: overflow(node),
        flex_direction: flex_direction(node),
        flex_grow: node.layout.grow,
        gap: Size {
            width: LengthPercentage::length(a.column_gap.unwrap_or(node.layout.gap)),
            height: LengthPercentage::length(a.row_gap.unwrap_or(node.layout.gap)),
        },
        justify_content: Some(justify_content(node.layout.main_alignment)),
        align_items: Some(align_items(node.layout.cross_alignment)),
        flex_shrink: shrink,
        min_size: min,
        max_size: max_size(node),
        margin: Rect {
            left: LengthPercentageAuto::length(margin[0]),
            top: LengthPercentageAuto::length(margin[1]),
            right: LengthPercentageAuto::length(margin[2]),
            bottom: LengthPercentageAuto::length(margin[3]),
        },
        flex_basis: node
            .extended_layout
            .basis
            .map(Dimension::length)
            .unwrap_or(Dimension::auto()),
        flex_wrap: match node.extended_layout.wrap {
            1 => FlexWrap::Wrap,
            2 => FlexWrap::WrapReverse,
            _ => FlexWrap::NoWrap,
        },
        align_self: match node.extended_layout.align_self {
            1 => Some(AlignSelf::STRETCH),
            2 => Some(AlignSelf::START),
            3 => Some(AlignSelf::CENTER),
            4 => Some(AlignSelf::END),
            _ => None,
        },
        padding: Rect {
            left: LengthPercentage::length(node.padding()[0]),
            top: LengthPercentage::length(node.padding()[1]),
            right: LengthPercentage::length(node.padding()[2]),
            bottom: LengthPercentage::length(node.padding()[3]),
        },
        size: size(node, root, viewport),
        ..Default::default()
    }
}

/// Margins and insets with the logical (start/end) overrides applied to the
/// physical left/right slots for the node's resolved writing direction.
fn logical_edges(node: &Node) -> ([f32; 4], [Option<f32>; 4]) {
    let a = &node.advanced_layout;
    let mut margin = node.extended_layout.margin;
    let mut insets = node.behavior.insets;
    let (start, end) = if node.resolved_flow == 2 {
        (2, 0)
    } else {
        (0, 2)
    };
    if let Some(v) = a.logical[0] {
        margin[start] = v;
    }
    if let Some(v) = a.logical[1] {
        margin[end] = v;
    }
    if let Some(v) = a.logical[4] {
        insets[start] = Some(v);
    }
    if let Some(v) = a.logical[5] {
        insets[end] = Some(v);
    }
    (margin, insets)
}

fn inset(value: Option<f32>) -> LengthPercentageAuto {
    value
        .map(LengthPercentageAuto::length)
        .unwrap_or(LengthPercentageAuto::auto())
}

fn tracks(tracks: &[protocol::GridTrack]) -> Vec<GridTemplateComponent<String>> {
    tracks
        .iter()
        .map(|t| match t.unit {
            1 => length(t.value),
            2 => percent(t.value / 100.),
            3 => fr(t.value),
            _ => auto(),
        })
        .collect()
}

fn placement(start: u16, count: u16) -> taffy::geometry::Line<GridPlacement> {
    taffy::geometry::Line {
        start: if start == 0 {
            GridPlacement::Auto
        } else {
            line(i16::try_from(start).unwrap_or(i16::MAX))
        },
        end: span(count),
    }
}

fn align_content(value: u8) -> Option<AlignContent> {
    match value {
        1 => Some(AlignContent::START),
        2 => Some(AlignContent::CENTER),
        3 => Some(AlignContent::END),
        4 => Some(AlignContent::STRETCH),
        5 => Some(AlignContent::SPACE_BETWEEN),
        6 => Some(AlignContent::SPACE_AROUND),
        7 => Some(AlignContent::SPACE_EVENLY),
        _ => None,
    }
}

fn justify_content(value: u8) -> JustifyContent {
    match value {
        1 => JustifyContent::CENTER,
        2 => JustifyContent::END,
        3 => JustifyContent::SPACE_BETWEEN,
        4 => JustifyContent::SPACE_AROUND,
        5 => JustifyContent::SPACE_EVENLY,
        _ => JustifyContent::START,
    }
}

fn align_items(value: u8) -> AlignItems {
    match value {
        1 => AlignItems::START,
        2 => AlignItems::CENTER,
        3 => AlignItems::END,
        _ => AlignItems::STRETCH,
    }
}

fn overflow(node: &Node) -> Point<Overflow> {
    if node.kind == Kind::ScrollView {
        Point {
            x: if node.scroll_axis == 1 {
                Overflow::Scroll
            } else {
                Overflow::Hidden
            },
            y: if node.scroll_axis == 0 {
                Overflow::Scroll
            } else {
                Overflow::Hidden
            },
        }
    } else {
        Point {
            x: Overflow::Visible,
            y: Overflow::Visible,
        }
    }
}

fn flex_direction(node: &Node) -> FlexDirection {
    let a = &node.advanced_layout;
    if (if node.kind == Kind::ScrollView {
        node.scroll_axis
    } else {
        node.layout.direction
    }) == 0
    {
        if a.reverse {
            FlexDirection::ColumnReverse
        } else {
            FlexDirection::Column
        }
    } else if a.reverse {
        FlexDirection::RowReverse
    } else {
        FlexDirection::Row
    }
}

/// The axis on which this container may need intrinsic flex contributions.
pub(super) fn intrinsic_axis(node: &Node) -> Option<AbsoluteAxis> {
    if node.advanced_layout.grid {
        return None;
    }
    let preferred = size(node, false, [0., 0.]);
    match flex_direction(node) {
        FlexDirection::Row | FlexDirection::RowReverse => preferred
            .width
            .is_auto()
            .then_some(AbsoluteAxis::Horizontal),
        FlexDirection::Column | FlexDirection::ColumnReverse => {
            preferred.height.is_auto().then_some(AbsoluteAxis::Vertical)
        }
    }
}

pub(super) fn intrinsic_fix_axis(
    node: &Node,
    parent_axis: Option<AbsoluteAxis>,
) -> Option<AbsoluteAxis> {
    if node.layout.shrink >= 1. || node.behavior.position == 1 {
        return None;
    }
    let axis = parent_axis?;
    let (margin, _) = logical_edges(node);
    let total = match axis {
        AbsoluteAxis::Horizontal => margin[0] + margin[2],
        AbsoluteAxis::Vertical => margin[1] + margin[3],
    };
    (total < 0.).then_some(axis)
}

fn min_size(node: &Node) -> Size<Dimension> {
    let default = if node.layout.shrink > 0. {
        Dimension::length(0.)
    } else {
        Dimension::auto()
    };
    Size {
        width: node
            .extended_layout
            .min_width
            .map(Dimension::length)
            .unwrap_or(default),
        height: node
            .extended_layout
            .min_height
            .map(Dimension::length)
            .unwrap_or(default),
    }
}

fn max_size(node: &Node) -> Size<Dimension> {
    Size {
        width: node
            .extended_layout
            .max_width
            .map(Dimension::length)
            .unwrap_or(Dimension::auto()),
        height: node
            .extended_layout
            .max_height
            .map(Dimension::length)
            .unwrap_or(Dimension::auto()),
    }
}

fn size(node: &Node, root: bool, viewport: [f32; 2]) -> Size<Dimension> {
    if root {
        Size {
            width: Dimension::length(viewport[0]),
            height: Dimension::length(viewport[1]),
        }
    } else {
        Size {
            width: node
                .behavior
                .width_percent
                .map(|v| Dimension::percent(v / 100.))
                .or_else(|| node.layout.width.map(Dimension::length))
                .unwrap_or(Dimension::auto()),
            height: node
                .behavior
                .height_percent
                .map(|v| Dimension::percent(v / 100.))
                .or_else(|| node.layout.height.map(Dimension::length))
                .unwrap_or(Dimension::auto()),
        }
    }
}
