use super::Node;
use crate::protocol::{self, Kind};
use taffy::prelude::*;
use taffy::{Overflow, Point};

/// Maps one node to its Taffy style.
pub(super) fn layout_style(node: &Node, root: bool, viewport: [f32; 2]) -> taffy::Style {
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
    let tracks = |tracks: &[protocol::GridTrack]| {
        tracks
            .iter()
            .map(|t| match t.unit {
                1 => length(t.value),
                2 => percent(t.value / 100.),
                3 => fr(t.value),
                _ => auto(),
            })
            .collect()
    };
    let placement = |start: u16, count: u16| taffy::geometry::Line {
        start: if start == 0 {
            GridPlacement::Auto
        } else {
            line(start as i16)
        },
        end: span(count),
    };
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
        align_content: match a.align_content {
            1 => Some(AlignContent::START),
            2 => Some(AlignContent::CENTER),
            3 => Some(AlignContent::END),
            4 => Some(AlignContent::STRETCH),
            5 => Some(AlignContent::SPACE_BETWEEN),
            6 => Some(AlignContent::SPACE_AROUND),
            7 => Some(AlignContent::SPACE_EVENLY),
            _ => None,
        },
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
            left: insets[0]
                .map(LengthPercentageAuto::length)
                .unwrap_or(LengthPercentageAuto::auto()),
            top: insets[1]
                .map(LengthPercentageAuto::length)
                .unwrap_or(LengthPercentageAuto::auto()),
            right: insets[2]
                .map(LengthPercentageAuto::length)
                .unwrap_or(LengthPercentageAuto::auto()),
            bottom: insets[3]
                .map(LengthPercentageAuto::length)
                .unwrap_or(LengthPercentageAuto::auto()),
        },
        overflow: if node.kind == Kind::ScrollView {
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
        },
        flex_direction: if (if node.kind == Kind::ScrollView {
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
        } else {
            if a.reverse {
                FlexDirection::RowReverse
            } else {
                FlexDirection::Row
            }
        },
        flex_grow: node.layout.grow,
        gap: Size {
            width: LengthPercentage::length(a.column_gap.unwrap_or(node.layout.gap)),
            height: LengthPercentage::length(a.row_gap.unwrap_or(node.layout.gap)),
        },
        justify_content: Some(match node.layout.main_alignment {
            1 => JustifyContent::CENTER,
            2 => JustifyContent::END,
            3 => JustifyContent::SPACE_BETWEEN,
            4 => JustifyContent::SPACE_AROUND,
            5 => JustifyContent::SPACE_EVENLY,
            _ => JustifyContent::START,
        }),
        align_items: Some(match node.layout.cross_alignment {
            1 => AlignItems::START,
            2 => AlignItems::CENTER,
            3 => AlignItems::END,
            _ => AlignItems::STRETCH,
        }),
        flex_shrink: node.layout.shrink,
        min_size: Size {
            width: node
                .extended_layout
                .min_width
                .map(Dimension::length)
                .unwrap_or(if node.layout.shrink > 0. {
                    Dimension::length(0.)
                } else {
                    Dimension::auto()
                }),
            height: node
                .extended_layout
                .min_height
                .map(Dimension::length)
                .unwrap_or(if node.layout.shrink > 0. {
                    Dimension::length(0.)
                } else {
                    Dimension::auto()
                }),
        },
        max_size: Size {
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
        },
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
        size: if root {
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
        },
        ..Default::default()
    }
}
