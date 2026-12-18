//! Node values in the form the Java ABI expects.
use crate::{Kind, Node};

pub(super) fn font_axes(node: &Node) -> String {
    node.font_axes
        .iter()
        .map(|(tag, value)| format!("'{}' {value}", std::str::from_utf8(tag).unwrap()))
        .collect::<Vec<_>>()
        .join(",")
}
pub(super) fn text_run_data(n: &Node) -> Vec<u8> {
    let mut bytes = (n.text_runs.len() as u32).to_le_bytes().to_vec();
    for run in n.text_runs.iter() {
        let styled = n.run_style(run);
        bytes.extend((run.text.encode_utf16().count() as u32).to_le_bytes());
        bytes.extend(styled.style.font_size.to_le_bytes());
        bytes.extend(color(styled.style.foreground).to_le_bytes());
        bytes.extend((styled.typography.weight as i32).to_le_bytes());
        bytes.push(styled.typography.italic as u8);
        bytes.push(styled.typography.decoration);
        bytes.extend((styled.typography.family.len() as u32).to_le_bytes());
        bytes.extend(styled.typography.family.as_bytes());
    }
    bytes
}
/// A node that carries a font asset is drawn with exactly that face (iOS selects it by its PostScript
/// name and ignores the requested weight); a family registered with several weights must not pick
/// another one on Android just because the style asks for a bolder weight.
pub(super) fn face_weight(n: &Node) -> i32 {
    n.font_asset
        .as_ref()
        .map_or(n.typography.weight as i32, |asset| asset.weight as i32)
}

pub(super) fn native_kind(kind: Kind) -> i32 {
    kind.wire_id()
}

pub(super) fn color(v: [u8; 4]) -> i32 {
    u32::from_be_bytes([v[3], v[0], v[1], v[2]]) as i32
}
