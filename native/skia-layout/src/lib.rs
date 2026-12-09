//! Experimental, independent layout session for the managed Skia renderer.
//! No platform registry or global native engine is initialized by this library.
use core::{AvailableSpace, Engine, Error, Kind, Measure, Node, Result, Size};
use std::{ffi::c_void, panic::AssertUnwindSafe};

type MeasureText = unsafe extern "C" fn(*const PaintNode, f32, *mut f32, *mut f32) -> i32;
type Visit = unsafe extern "C" fn(*const PaintNode, *mut c_void);

#[repr(C)]
pub struct PaintNode {
    pub id: u32,
    pub parent: u32,
    pub kind: i32,
    pub enabled: i32,
    pub x: f32,
    pub y: f32,
    pub width: f32,
    pub height: f32,
    pub font_size: f32,
    pub radius: f32,
    pub opacity: f32,
    pub clip: i32,
    pub background: [u8; 4],
    pub foreground: [u8; 4],
    pub padding: [f32; 4],
    pub text: *const u8,
    pub text_len: usize,
    pub family: *const u8,
    pub family_len: usize,
    pub font: *const u8,
    pub font_len: usize,
    pub weight: i32,
    pub italic: i32,
    pub alignment: i32,
    pub max_lines: i32,
    pub overflow: i32,
    pub line_height: f32,
    pub image: *const u8,
    pub image_len: usize,
    pub image_fit: i32,
    pub tint: [u8; 4],
    pub has_tint: i32,
    pub border_width: f32,
    pub border_color: [u8; 4],
    pub translate_x: f32,
    pub translate_y: f32,
    pub scale_x: f32,
    pub scale_y: f32,
    pub rotation: f32,
    pub placeholder: *const u8,
    pub placeholder_len: usize,
    pub placeholder_color: [u8; 4],
    pub password: i32,
    pub scroll_axis: i32,
    pub scroll_revision: u32,
    pub scroll_offset: f32,
    pub layout_observer: u32,
    pub focus_revision: u32,
    pub focus_requested: i32,
    pub corners: [f32; 4],
    pub border_widths: [f32; 4],
    pub border_colors: [[u8; 4]; 4],
    pub border_styles: [i32; 4],
    pub gradient_kind: i32,
    pub gradient_count: i32,
    pub gradient_points: [f32; 4],
    pub gradient_offsets: [f32; 64],
    pub gradient_colors: [[u8; 4]; 64],
    pub background_image: *const u8,
    pub background_image_len: usize,
    pub background_fit: i32,
    pub shadow_color: [u8; 4],
    pub shadow_blur: f32,
    pub shadow_x: f32,
    pub shadow_y: f32,
    pub runs: *const PaintNode,
    pub run_count: usize,
    pub decoration: i32,
    pub projection: [f32; 16],
    pub multiline: i32,
    pub keyboard: i32,
    pub input_action: i32,
    pub capitalization: i32,
    pub autofill: i32,
    pub autocorrect: i32,
    /// `Node::revision`: identical for identical node content within a session.
    pub revision: u64,
    /// Resolved layout direction: 1 LTR, 2 RTL.
    pub direction: i32,
    /// Image/Icon content opted into RTL mirroring and resolved RTL.
    pub mirrored: i32,
}

/// Picker and DatePicker render as basic, display-only fields: a button-like box
/// showing the selection (or placeholder) and an invariant date/time text.
fn basic_field(n: &Node) -> Option<Node> {
    let text = match n.kind {
        Kind::Picker => n.widget.picker()?.label(),
        Kind::DatePicker => n.widget.date().display_text().into(),
        _ => return None,
    };
    let mut field = n.clone();
    field.kind = Kind::Button;
    field.text = text;
    field.text_runs = std::sync::Arc::from([]);
    Some(field)
}

fn paint_node(n: &Node) -> PaintNode {
    let font = n
        .font_asset
        .as_ref()
        .map(|f| f.data.as_ref())
        .unwrap_or(&[]);
    PaintNode {
        projection: n.projection,
        multiline: i32::from(n.text_input.multiline()),
        keyboard: n.text_input.keyboard as i32,
        input_action: n.text_input.action as i32,
        capitalization: n.text_input.capitalization as i32,
        autofill: n.text_input.autofill as i32,
        autocorrect: i32::from(n.text_input.flags & 4 != 0),
        revision: n.revision,
        direction: if n.is_rtl() { 2 } else { 1 },
        mirrored: i32::from(n.mirrored()),
        runs: std::ptr::null(),
        run_count: 0,
        decoration: n.typography.decoration as i32,
        id: 0,
        parent: 0,
        kind: n.kind.wire_id(),
        enabled: i32::from(n.enabled),
        x: 0.,
        y: 0.,
        width: 0.,
        height: 0.,
        font_size: n.style.font_size,
        radius: n.style.radius,
        opacity: n.visual.opacity,
        clip: i32::from(n.visual.clip),
        background: n.style.background,
        foreground: n.style.foreground,
        padding: n.padding(),
        text: n.text.as_ptr(),
        text_len: n.text.len(),
        family: n.typography.family.as_ptr(),
        family_len: n.typography.family.len(),
        font: font.as_ptr(),
        font_len: font.len(),
        weight: n.typography.weight as i32,
        italic: i32::from(n.typography.italic),
        alignment: n.text_alignment() as i32,
        max_lines: n.typography.max_lines,
        overflow: n.typography.overflow as i32,
        line_height: n.typography.line_height,
        image: n.image.as_ptr(),
        image_len: n.image.len(),
        image_fit: n.image_fit as i32,
        tint: n.image_tint.unwrap_or([0; 4]),
        has_tint: i32::from(n.image_tint.is_some()),
        border_width: n.visual.border_width,
        border_color: n.visual.border_color,
        translate_x: n.visual.translate_x,
        translate_y: n.visual.translate_y,
        scale_x: n.visual.scale_x,
        scale_y: n.visual.scale_y,
        rotation: n.visual.rotation,
        placeholder: n.control.placeholder.as_ptr(),
        placeholder_len: n.control.placeholder.len(),
        placeholder_color: n
            .text_input
            .placeholder_color
            .unwrap_or([128, 128, 128, 255]),
        password: i32::from(n.text_input.password()),
        scroll_axis: n.scroll_axis as i32,
        scroll_revision: n.scroll_position.0,
        scroll_offset: n.scroll_position.1,
        layout_observer: n.layout_observer,
        focus_revision: n.control.focus_revision,
        focus_requested: i32::from(n.control.focus_requested),
        corners: n.decoration.corners.unwrap_or([n.style.radius; 4]),
        border_widths: std::array::from_fn(|i| {
            n.decoration.borders[i].map_or(n.visual.border_width, |b| b.width)
        }),
        border_colors: std::array::from_fn(|i| {
            n.decoration.borders[i].map_or(n.visual.border_color, |b| b.color)
        }),
        gradient_kind: n.gradient.as_ref().map_or(-1, |g| g.kind as i32 - 1),
        gradient_count: n.gradient.as_ref().map_or(0, |g| g.stops.len() as i32),
        gradient_points: n
            .gradient
            .as_ref()
            .map_or([0.; 4], |g| [g.start[0], g.start[1], g.end[0], g.end[1]]),
        gradient_offsets: std::array::from_fn(|i| {
            n.gradient
                .as_ref()
                .and_then(|g| g.stops.get(i))
                .map_or(0., |s| s.0)
        }),
        gradient_colors: std::array::from_fn(|i| {
            n.gradient
                .as_ref()
                .and_then(|g| g.stops.get(i))
                .map_or([0; 4], |s| s.1)
        }),
        background_image: n.background_image.as_ptr(),
        background_image_len: n.background_image.len(),
        background_fit: n.background_fit as i32,
        shadow_color: n.visual.shadow_color,
        shadow_blur: n.visual.shadow_blur,
        shadow_x: n.visual.shadow_x,
        shadow_y: n.visual.shadow_y,
        border_styles: std::array::from_fn(|i| {
            n.decoration.borders[i].map_or(0, |b| b.style as i32)
        }),
    }
}

struct SkiaMeasure(MeasureText);
impl Measure for SkiaMeasure {
    fn validate_style(&self, n: &Node) -> Result<()> {
        if !matches!(
            n.kind,
            Kind::VStack
                | Kind::Text
                | Kind::Button
                | Kind::Image
                | Kind::TextField
                | Kind::ScrollView
                | Kind::Picker
                | Kind::DatePicker
        ) {
            return Err(Error::Measurement(
                "Skia backend does not yet support this control kind",
            ));
        }
        // Fail explicitly instead of silently presenting a different UI.
        for (unsupported, message) in [
            (
                n.typography.letter_spacing != 0.,
                "Skia letter spacing is not supported",
            ),
            (
                n.typography.alignment == 3,
                "Skia text alignment is not supported",
            ),
            (
                !n.text_runs.is_empty() && n.typography.overflow == 5,
                "Skia rich text ellipsis is not supported",
            ),
            (
                matches!(n.typography.overflow, 3..=4),
                "Skia text overflow is not supported",
            ),
            (
                !n.font_axes.is_empty(),
                "Skia variable font axes are not supported",
            ),
        ] {
            if unsupported {
                return Err(Error::Measurement(message));
            }
        }
        Ok(())
    }
    fn measure(
        &mut self,
        n: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        let field = basic_field(n);
        let n = field.as_ref().unwrap_or(n);
        let (mut width, mut height) = (0., 0.);
        let available_width = known.width.unwrap_or(match available.width {
            AvailableSpace::Definite(w) => w,
            AvailableSpace::MinContent => 0.,
            AvailableSpace::MaxContent => f32::INFINITY,
        });
        let styles: Vec<_> = n.text_runs.iter().map(|r| n.run_style(r)).collect();
        let runs: Vec<_> = styles.iter().map(paint_node).collect();
        let node = PaintNode {
            runs: runs.as_ptr(),
            run_count: runs.len(),
            ..paint_node(n)
        };
        let status = unsafe { (self.0)(&node, available_width, &mut width, &mut height) };
        if status != 0 || !width.is_finite() || !height.is_finite() || width < 0. || height < 0. {
            return Err(Error::Measurement("Skia text measurement failed"));
        }
        if n.kind == Kind::Button {
            width += 24.;
            height += 16.;
        }
        Ok(Size {
            width: known.width.unwrap_or(width),
            height: known.height.unwrap_or(height),
        })
    }
}

pub struct Session {
    engine: Engine,
    owner: std::thread::ThreadId,
    error: String,
}

/// # Safety
/// The callback must remain valid until destroy and must not unwind or reenter.
#[no_mangle]
pub unsafe extern "C" fn dn_skia_create(measure: Option<MeasureText>) -> *mut Session {
    core::diagnostics::install_panic_hook();
    let Some(measure) = measure else {
        return std::ptr::null_mut();
    };
    Box::into_raw(Box::new(Session {
        engine: Engine::new(Box::new(SkiaMeasure(measure))),
        owner: std::thread::current().id(),
        error: String::new(),
    }))
}

/// # Safety
/// `session` must be a live, exclusively borrowed handle from create. Bytes must
/// be readable for len and must not alias the session. No callback may reenter.
#[no_mangle]
pub unsafe extern "C" fn dn_skia_flush(session: *mut Session, bytes: *const u8, len: usize) -> i32 {
    if session.is_null() || bytes.is_null() || !(16..=16 * 1024 * 1024).contains(&len) {
        return -1;
    }
    let s = unsafe { &mut *session };
    if s.owner != std::thread::current().id() {
        return -1;
    }
    match std::panic::catch_unwind(AssertUnwindSafe(|| {
        s.engine
            .flush(unsafe { std::slice::from_raw_parts(bytes, len) })
    })) {
        Ok(Ok(())) => {
            s.error.clear();
            0
        }
        Ok(Err(e)) => {
            s.error = format!("{e}{}", core::diagnostics::context());
            -1
        }
        Err(_) => {
            s.error = format!(
                "panic in Skia layout session; discard this session{}",
                core::diagnostics::context()
            );
            -1
        }
    }
}

fn walk(
    engine: &Engine,
    id: u32,
    parent: u32,
    x: f32,
    y: f32,
    visit: Visit,
    context: *mut c_void,
) -> Result<()> {
    let n = engine.node(id).ok_or(Error::Tree("missing paint node"))?;
    if n.behavior.visibility != 0 {
        return Ok(());
    }
    let f = engine.frame(id)?;
    let field = basic_field(n);
    let n = field.as_ref().unwrap_or(n);
    let styles: Vec<_> = n.text_runs.iter().map(|r| n.run_style(r)).collect();
    let runs: Vec<_> = styles.iter().map(paint_node).collect();
    let node = PaintNode {
        runs: runs.as_ptr(),
        run_count: runs.len(),
        id,
        parent,
        x: x + f.x,
        y: y + f.y,
        width: f.width,
        height: f.height,
        ..paint_node(n)
    };
    unsafe {
        visit(&node, context);
    }
    for child in &n.paint_children {
        walk(engine, *child, id, node.x, node.y, visit, context)?;
    }
    Ok(())
}

/// # Safety
/// Handle must be live and exclusively borrowed on its owner thread. Visitor must
/// copy borrowed text before returning, must not throw/unwind and must not reenter.
#[no_mangle]
pub unsafe extern "C" fn dn_skia_visit(
    session: *mut Session,
    visit: Option<Visit>,
    context: *mut c_void,
) -> i32 {
    if session.is_null() {
        return -1;
    }
    let s = unsafe { &mut *session };
    if s.owner != std::thread::current().id() {
        return -1;
    }
    let Some(visit) = visit else {
        return -1;
    };
    match std::panic::catch_unwind(AssertUnwindSafe(|| {
        if s.engine.root() == 0 {
            Ok(())
        } else {
            walk(&s.engine, s.engine.root(), 0, 0., 0., visit, context)
        }
    })) {
        Ok(Ok(())) => 0,
        Ok(Err(e)) => {
            s.error = e.to_string();
            -1
        }
        Err(_) => {
            s.error = "panic exporting Skia scene; discard this session".into();
            -1
        }
    }
}

/// # Safety
/// Live handle on owner thread. Copies UTF-8 into writable buffer if it fits.
#[no_mangle]
pub unsafe extern "C" fn dn_skia_error(
    session: *const Session,
    buffer: *mut u8,
    capacity: usize,
) -> usize {
    if session.is_null() {
        return 0;
    }
    let s = unsafe { &*session };
    if s.owner != std::thread::current().id() {
        return 0;
    }
    if !buffer.is_null() && capacity >= s.error.len() {
        unsafe {
            std::ptr::copy_nonoverlapping(s.error.as_ptr(), buffer, s.error.len());
        }
    }
    s.error.len()
}

/// # Safety
/// Must be called once on a live handle, with no pending/reentrant callbacks.
#[no_mangle]
pub unsafe extern "C" fn dn_skia_destroy(session: *mut Session) {
    if !session.is_null() {
        drop(unsafe { Box::from_raw(session) });
    }
}

/// Internal ABI revision: callers must check before passing presentation structures.
#[no_mangle]
pub extern "C" fn dn_skia_abi_version() -> u32 {
    7
}

#[no_mangle]
pub extern "C" fn dn_skia_node_size() -> usize {
    std::mem::size_of::<PaintNode>()
}

/// One visual-order BiDi level run of a single line. Offsets are UTF-8 bytes.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct BidiRun {
    pub start: u32,
    pub end: u32,
    /// Unicode embedding level; odd levels are right-to-left.
    pub level: u32,
}

fn bidi_runs(text: &str, base: i32) -> Vec<BidiRun> {
    use unicode_bidi::{BidiInfo, Level};
    if text.is_empty() {
        return vec![];
    }
    let level = match base {
        1 => Some(Level::ltr()),
        2 => Some(Level::rtl()),
        _ => None,
    };
    let info = BidiInfo::new(text, level);
    let mut out = Vec::new();
    for paragraph in &info.paragraphs {
        let (levels, runs) = info.visual_runs(paragraph, paragraph.range.clone());
        for run in runs {
            if run.is_empty() {
                continue;
            }
            out.push(BidiRun {
                start: run.start as u32,
                end: run.end as u32,
                level: levels[run.start].number() as u32,
            });
        }
    }
    out
}

/// Visual-order BiDi runs for one line of UTF-8 text.
/// `base`: 0 auto (first strong character), 1 LTR, 2 RTL.
/// Returns the run count; when it exceeds `capacity` nothing is written and the
/// caller retries with a larger buffer. Returns -1 for invalid input.
///
/// # Safety
/// `text` must be readable for `len` bytes; `out` writable for `capacity` runs.
#[no_mangle]
pub unsafe extern "C" fn dotnative_skia_bidi_runs(
    text: *const u8,
    len: usize,
    base: i32,
    out: *mut BidiRun,
    capacity: usize,
) -> isize {
    if (text.is_null() && len != 0) || len > u32::MAX as usize || !(0..=2).contains(&base) {
        return -1;
    }
    let bytes = if len == 0 {
        &[][..]
    } else {
        unsafe { std::slice::from_raw_parts(text, len) }
    };
    let Ok(text) = std::str::from_utf8(bytes) else {
        return -1;
    };
    match std::panic::catch_unwind(|| bidi_runs(text, base)) {
        Ok(runs) => {
            if runs.len() <= capacity && !runs.is_empty() {
                if out.is_null() {
                    return -1;
                }
                unsafe { std::ptr::copy_nonoverlapping(runs.as_ptr(), out, runs.len()) };
            }
            runs.len() as isize
        }
        Err(_) => -1,
    }
}

#[cfg(test)]
mod bidi_tests {
    use super::*;

    fn runs(text: &str, base: i32) -> Vec<(String, u32)> {
        let mut buffer = [BidiRun::default(); 16];
        let count = unsafe {
            dotnative_skia_bidi_runs(text.as_ptr(), text.len(), base, buffer.as_mut_ptr(), 16)
        };
        assert!(count >= 0);
        buffer[..count as usize]
            .iter()
            .map(|r| (text[r.start as usize..r.end as usize].to_owned(), r.level))
            .collect()
    }

    #[test]
    fn mixed_hebrew_latin_numbers_in_ltr_and_rtl_paragraphs() {
        let text = "שלום world 123";
        assert_eq!(
            runs(text, 1),
            [("שלום".into(), 1), (" world 123".into(), 0)]
        );
        // RTL base: the Latin+digits run is placed visually left of Hebrew.
        let rtl = runs(text, 2);
        assert_eq!(rtl.first().unwrap().0, "world 123");
        assert_eq!(rtl.last().unwrap().0, "שלום ");
        assert!(rtl.last().unwrap().1 % 2 == 1);
        // Auto picks RTL from the first strong character.
        assert_eq!(runs(text, 0), rtl);
    }

    #[test]
    fn arabic_with_arabic_indic_and_european_digits() {
        let text = "مرحبا ABC ١٢٣ 456";
        let rtl = runs(text, 2);
        // Visual order, leftmost first: European number, Arabic-Indic digits, Latin, Arabic.
        let visual: Vec<_> = rtl
            .iter()
            .map(|r| r.0.trim())
            .filter(|t| !t.is_empty())
            .collect();
        assert_eq!(visual, ["456", "١٢٣", "ABC", "مرحبا"]);
        assert!(rtl.iter().all(|r| r.0.trim() != "ABC" || r.1 == 2));
    }

    #[test]
    fn rejects_invalid_input_and_reports_capacity() {
        let bad = [0xff_u8, 0xfe];
        assert_eq!(
            unsafe { dotnative_skia_bidi_runs(bad.as_ptr(), 2, 0, std::ptr::null_mut(), 0) },
            -1
        );
        let text = "abc שלום";
        assert_eq!(
            unsafe {
                dotnative_skia_bidi_runs(text.as_ptr(), text.len(), 1, std::ptr::null_mut(), 0)
            },
            2
        );
        assert_eq!(
            unsafe {
                dotnative_skia_bidi_runs(text.as_ptr(), text.len(), 3, std::ptr::null_mut(), 0)
            },
            -1
        );
        assert_eq!(
            unsafe { dotnative_skia_bidi_runs(std::ptr::null(), 0, 0, std::ptr::null_mut(), 0) },
            0
        );
    }
}
