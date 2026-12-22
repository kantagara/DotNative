//! Wire encoding of one presentation node for the WinUI renderer. The layout
//! mirrors `RendererBridge.PresentationNode.Read` in `native/winui`.
use crate::{Frame, Kind, Node};
pub(super) fn u(out: &mut Vec<u8>, value: u32) {
    out.extend(value.to_le_bytes());
}
pub(super) fn f(out: &mut Vec<u8>, value: f32) {
    out.extend(value.to_le_bytes());
}
pub(super) fn bytes(out: &mut Vec<u8>, value: &[u8]) {
    u(out, value.len() as u32);
    out.extend(value);
}
pub(super) fn node_packet(id: u32, node: &Node, frame: Frame) -> Vec<u8> {
    let mut out = Vec::new();
    u(&mut out, id);
    u(&mut out, node.kind.wire_id() as u32);
    for v in [frame.x, frame.y, frame.width, frame.height] {
        f(&mut out, v);
    }
    for v in node.padding() {
        f(&mut out, v);
    }
    out.extend(node.style.background);
    out.extend(node.style.foreground);
    for v in [
        node.style.radius,
        node.style.font_size,
        node.visual.opacity,
        node.visual.border_width,
    ] {
        f(&mut out, v);
    }
    out.extend(node.visual.border_color);
    for v in [
        node.visual.translate_x,
        node.visual.translate_y,
        // RTL-mirrored icons flip like a negative X scale about the center.
        if node.mirrored() {
            -node.visual.scale_x
        } else {
            node.visual.scale_x
        },
        node.visual.scale_y,
        node.visual.rotation,
    ] {
        f(&mut out, v);
    }
    for v in node.projection {
        f(&mut out, v);
    }
    for v in [
        // Keep the enabled bit at zero for disabled nodes and compatible
        // with earlier readers. Bits 1..2 encode none/free/horizontal/vertical.
        u32::from(node.enabled)
            | (u32::from(node.enabled && node.gestures.mask & 64 != 0) << 3)
            | if node.enabled && node.gestures.mask & 4 != 0 {
                (u32::from(node.gestures.pan_axis) + 1) << 1
            } else {
                0
            },
        node.visual.clip as u32,
        node.resolved_flow as u32,
        node.behavior.visibility as u32,
        node.z_index as u32,
    ] {
        u(&mut out, v);
    }
    if node.kind == Kind::Icon {
        bytes(&mut out, icon_glyph(&node.text).as_bytes());
    } else {
        bytes(&mut out, node.text.as_bytes());
    }
    bytes(&mut out, node.typography.family.as_bytes());
    for v in [
        node.typography.weight as u32,
        node.typography.italic as u32,
        node.text_alignment() as u32,
        node.typography.max_lines as u32,
        node.typography.overflow as u32,
        node.typography.decoration as u32,
    ] {
        u(&mut out, v);
    }
    f(&mut out, node.typography.letter_spacing);
    f(&mut out, node.typography.line_height);
    for v in [
        node.control.value,
        node.control.minimum,
        node.control.maximum,
    ] {
        f(&mut out, v);
    }
    u(&mut out, node.control.focus_revision);
    u(&mut out, node.control.focus_requested as u32);
    bytes(&mut out, node.control.placeholder.as_bytes());
    for v in [
        node.text_input.keyboard,
        node.text_input.action,
        node.text_input.capitalization,
        node.text_input.autofill,
        node.text_input.flags,
    ] {
        u(&mut out, v as u32);
    }
    u(&mut out, node.virtual_list as u32);
    u(&mut out, node.scroll_axis as u32);
    u(&mut out, node.scroll_position.0);
    f(&mut out, node.scroll_position.1);
    u(&mut out, node.scroll_position.2 as u32);
    bytes(&mut out, &node.image);
    u(&mut out, node.image_fit as u32);
    u(&mut out, node.children.len() as u32);
    for id in &node.children {
        u(&mut out, *id);
    }
    for v in [
        node.header.visible as u32,
        node.header.back_visible as u32,
        node.header.can_pop as u32,
        node.header.leading as u32,
    ] {
        u(&mut out, v);
    }
    u(&mut out, node.header.actions.len() as u32);
    for action in &node.header.actions {
        bytes(&mut out, action.as_bytes());
    }
    let nav = &node.desktop_navigation;
    for v in [nav.theme, nav.selected as u32, nav.open as u32] {
        u(&mut out, v);
    }
    f(&mut out, nav.width);
    bytes(&mut out, nav.title.as_bytes());
    u(&mut out, nav.items.len() as u32);
    for (label, icon) in &nav.items {
        bytes(&mut out, label.as_bytes());
        bytes(&mut out, icon.as_bytes());
    }
    u(&mut out, node.text_runs.len() as u32);
    for run in node.text_runs.iter() {
        bytes(&mut out, run.text.as_bytes());
        u(&mut out, run.mask as u32);
        f(&mut out, run.font_size);
        out.extend(run.foreground);
        u(&mut out, run.weight as u32);
        u(&mut out, run.italic as u32);
        bytes(&mut out, run.family.as_bytes());
        u(&mut out, run.decoration as u32);
    }
    u(&mut out, node.navigation_transition as u32);
    f(&mut out, node.navigation_duration);
    u(&mut out, node.navigation_easing as u32);
    u(
        &mut out,
        node.gradient.as_ref().map_or(0, |g| g.kind) as u32,
    );
    if let Some(g) = &node.gradient {
        for v in g.start.into_iter().chain(g.end) {
            f(&mut out, v);
        }
        u(&mut out, g.stops.len() as u32);
        for (offset, color) in &g.stops {
            f(&mut out, *offset);
            out.extend(color);
        }
    }
    bytes(&mut out, &node.background_image);
    u(&mut out, node.background_fit as u32);
    for radius in node.decoration.corners.unwrap_or([node.style.radius; 4]) {
        f(&mut out, radius);
    }
    bytes(
        &mut out,
        border_svg(node, frame.width, frame.height).as_bytes(),
    );
    bytes(&mut out, node.platform_view.as_bytes());
    // Appended in ABI order; RendererBridge.PresentationNode.Read mirrors this.
    optional_color(&mut out, node.image_tint);
    optional_color(&mut out, node.text_input.placeholder_color);
    out.extend(node.visual.shadow_color);
    for v in [
        node.visual.shadow_blur,
        node.visual.shadow_x,
        node.visual.shadow_y,
    ] {
        f(&mut out, v);
    }
    u(&mut out, node.bottom_navigation.selected as u32);
    u(&mut out, node.bottom_navigation.items.len() as u32);
    for (icon, label) in &node.bottom_navigation.items {
        u(&mut out, *icon);
        bytes(&mut out, label.as_bytes());
    }
    u(&mut out, node.semantics.role as u32);
    u(&mut out, node.semantics.heading as u32);
    u(&mut out, node.semantics.checked as u32);
    u(&mut out, node.semantics.expanded as u32);
    u(&mut out, node.semantics.flags as u32);
    u(&mut out, node.semantics.live as u32);
    f(&mut out, node.semantics.sort_key);
    bytes(&mut out, node.semantics.label.as_bytes());
    bytes(&mut out, node.semantics.hint.as_bytes());
    bytes(&mut out, node.semantics.value.as_bytes());
    // Stable ids of the interned image payloads (0 when empty): the renderer
    // keeps decoded bitmaps by id instead of decoding the bytes for every node.
    out.extend(crate::engine::blobs::id(&node.image).to_le_bytes());
    out.extend(crate::engine::blobs::id(&node.background_image).to_le_bytes());
    out
}

fn optional_color(out: &mut Vec<u8>, color: Option<[u8; 4]>) {
    u(out, color.is_some() as u32);
    out.extend(color.unwrap_or_default());
}

/// Icon names map to Segoe Fluent glyphs. A single character passes through as
/// an explicit glyph; anything else renders the "unknown" glyph with a warning.
fn icon_glyph(name: &str) -> String {
    if let Some(&(_, _, glyph)) = crate::platform::desktop::icon(name) {
        return glyph.to_string();
    }
    let mut chars = name.chars();
    match (chars.next(), chars.next()) {
        (Some(glyph), None) => glyph.to_string(),
        _ => {
            crate::platform::desktop::warn_once(
                "WinUI: unknown icon name; rendering a placeholder glyph",
            );
            '\u{E9CE}'.to_string()
        }
    }
}

fn border_svg(node: &Node, width: f32, height: f32) -> String {
    use crate::box_geometry::{BoxGeometry, Path, Segment};
    use std::fmt::Write;
    if node.decoration == Default::default() || width <= 0. || height <= 0. {
        return String::new();
    }
    fn path(commands: &Path) -> String {
        let mut s = String::new();
        for command in commands {
            match command {
                Segment::Move(x, y) => {
                    let _ = write!(s, "M{x} {y} ");
                }
                Segment::Line(x, y) => {
                    let _ = write!(s, "L{x} {y} ");
                }
                Segment::Curve([a, b, c, d, e, f]) => {
                    let _ = write!(s, "C{a} {b} {c} {d} {e} {f} ");
                }
                Segment::Close => s.push_str("Z "),
            }
        }
        s
    }
    let g = BoxGeometry::new(node, width, height);
    let ring = path(&g.ring);
    let center = path(&g.center);
    let mut svg = format!(
        r#"<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" viewBox="0 0 {width} {height}"><defs><clipPath id="ring"><path d="{ring}" clip-rule="evenodd"/></clipPath>"#
    );
    for (i, wedge) in g.wedges.iter().enumerate() {
        let _ = write!(
            svg,
            r#"<clipPath id="w{i}"><path d="{}"/></clipPath>"#,
            path(wedge)
        );
    }
    svg.push_str(r#"</defs><g clip-path="url(#ring)">"#);
    for (i, b) in g.borders.iter().enumerate() {
        if b.width <= 0. || b.color[3] == 0 {
            continue;
        }
        let [r, g, b_, a] = b.color;
        let opacity = a as f32 / 255.;
        let _ = write!(svg, r#"<g clip-path="url(#w{i})">"#);
        if b.style == 0 {
            let _ = write!(
                svg,
                r#"<path d="{ring}" fill="rgb({r},{g},{b_})" fill-opacity="{opacity}" fill-rule="evenodd"/>"#
            );
        } else {
            let dash = if b.style == 1 {
                b.width * 3.
            } else {
                b.width * 0.001
            };
            let gap = b.width * 2.;
            let cap = if b.style == 2 { "round" } else { "butt" };
            let _ = write!(
                svg,
                r#"<path d="{center}" fill="none" stroke="rgb({r},{g},{b_})" stroke-opacity="{opacity}" stroke-width="{}" stroke-dasharray="{dash} {gap}" stroke-linecap="{cap}"/>"#,
                b.width
            );
        }
        svg.push_str("</g>");
    }
    svg.push_str("</g></svg>");
    svg
}
