//! Pango text attributes and GtkLabel configuration for a node's typography.
use crate::{Kind, Node};

pub(super) fn rgba(c: [u8; 4]) -> gtk::gdk::RGBA {
    gtk::gdk::RGBA::new(
        c[0] as f32 / 255.,
        c[1] as f32 / 255.,
        c[2] as f32 / 255.,
        c[3] as f32 / 255.,
    )
}
pub(super) fn attributes(node: &Node) -> gtk::pango::AttrList {
    let attrs = gtk::pango::AttrList::new();
    attrs.insert(gtk::pango::AttrSize::new_size_absolute(
        (node.style.font_size * gtk::pango::SCALE as f32) as i32,
    ));
    if !node.font_axes.is_empty() {
        let mut description = gtk::pango::FontDescription::new();
        let axes = node
            .font_axes
            .iter()
            .map(|(tag, value)| format!("{}={value}", std::str::from_utf8(tag).unwrap()))
            .collect::<Vec<_>>()
            .join(",");
        description.set_variations(Some(&axes));
        attrs.insert(gtk::pango::AttrFontDesc::new(&description));
    }
    let t = &node.typography;
    attrs.insert(gtk::pango::AttrInt::new_letter_spacing(
        (t.letter_spacing * gtk::pango::SCALE as f32) as i32,
    ));
    if t.line_height > 0. {
        attrs.insert(gtk::pango::AttrInt::new_line_height_absolute(
            (t.line_height * gtk::pango::SCALE as f32) as i32,
        ));
    }
    attrs.insert(gtk::pango::AttrInt::new_underline(
        if t.decoration & 1 != 0 {
            gtk::pango::Underline::Single
        } else {
            gtk::pango::Underline::None
        },
    ));
    attrs.insert(gtk::pango::AttrInt::new_strikethrough(
        t.decoration & 2 != 0,
    ));
    attrs.insert(gtk::pango::AttrInt::new_weight(match t.weight {
        100 => gtk::pango::Weight::Thin,
        200 => gtk::pango::Weight::Ultralight,
        300 => gtk::pango::Weight::Light,
        500 => gtk::pango::Weight::Medium,
        600 => gtk::pango::Weight::Semibold,
        700 => gtk::pango::Weight::Bold,
        800 => gtk::pango::Weight::Ultrabold,
        900 => gtk::pango::Weight::Heavy,
        _ => gtk::pango::Weight::Normal,
    }));
    attrs.insert(gtk::pango::AttrInt::new_style(if t.italic {
        gtk::pango::Style::Italic
    } else {
        gtk::pango::Style::Normal
    }));
    if !t.family.is_empty() {
        attrs.insert(gtk::pango::AttrString::new_family(&t.family));
    }
    let c = node.style.foreground;
    attrs.insert(gtk::pango::AttrColor::new_foreground(
        c[0] as u16 * 257,
        c[1] as u16 * 257,
        c[2] as u16 * 257,
    ));
    attrs.insert(gtk::pango::AttrInt::new_foreground_alpha(c[3] as u16 * 257));
    let mut offset = 0u32;
    for run in node.text_runs.iter() {
        let styled = node.run_style(run);
        let end = offset + run.text.len() as u32;
        let run_attrs = attributes(&styled);
        for mut attribute in run_attrs.attributes() {
            attribute.set_start_index(offset);
            attribute.set_end_index(end);
            attrs.change(attribute);
        }
        offset = end;
    }
    attrs
}
pub(super) fn configure_label(label: &gtk::Label, node: &Node) {
    label.set_text(&node.text);
    label.set_attributes(Some(&attributes(node)));
    let t = &node.typography;
    label.set_xalign(match node.text_alignment() {
        1 => 0.5,
        2 => 1.,
        _ => 0.,
    });
    label.set_justify(match node.text_alignment() {
        1 => gtk::Justification::Center,
        2 => gtk::Justification::Right,
        3 => gtk::Justification::Fill,
        _ => gtk::Justification::Left,
    });
    label.set_lines(if t.max_lines <= 0 { -1 } else { t.max_lines });
    let mode = if t.overflow == 0 {
        if node.kind == Kind::Text && t.max_lines <= 0 {
            1
        } else {
            5
        }
    } else {
        t.overflow
    };
    label.set_wrap(mode == 1 || t.max_lines > 1);
    label.set_ellipsize(match mode {
        3 => gtk::pango::EllipsizeMode::Start,
        4 => gtk::pango::EllipsizeMode::Middle,
        5 => gtk::pango::EllipsizeMode::End,
        _ => gtk::pango::EllipsizeMode::None,
    });
}
