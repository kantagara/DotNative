use crate::{Error, Result};

mod decode;
#[cfg(test)]
mod fuzz_tests;
mod image_probe;
mod reader;
mod types;

pub(crate) use reader::Reader;
pub use types::*;

pub const MAX_BYTES: usize = 16 * 1024 * 1024;

/// Wire/ABI protocol version written by current managed `CommandBuffer`s and
/// spoken by this native core. Bump it whenever the batch format, an opcode or
/// payload, the event/plugin encodings or an exported C function changes.
/// Additive changes (new opcodes, new exports) keep `MIN_PROTOCOL_VERSION`;
/// changing or removing an existing payload or export also raises the minimum.
/// Shared with the dev-host TCP hello.
pub(crate) const PROTOCOL_VERSION: u16 = 4;
/// Oldest batch version this core still parses. v1 batches have the identical
/// layout and opcode numbering; v2 only adds the startup handshake, v3 only
/// adds opcodes (50–53 accessibility, 55–56 modals/back, 60–62 gestures, 65–73
/// native controls, 75–76 layout direction) and v4 only adds opcode 42 and
/// `dotnative_release_memory`, so they stay accepted (native-generated smoke
/// batches still write v1).
pub(crate) const MIN_PROTOCOL_VERSION: u16 = 1;
const _: () = assert!(MIN_PROTOCOL_VERSION <= PROTOCOL_VERSION);
const HEADER_SIZE: u16 = 16;

/// Protocol version spoken by this native core (see `PROTOCOL_VERSION`).
/// Pure, thread-safe and callable before any initialization.
#[no_mangle]
pub extern "C" fn dotnative_protocol_version() -> u32 {
    u32::from(PROTOCOL_VERSION)
}

/// Oldest managed protocol version this native core accepts.
/// Pure, thread-safe and callable before any initialization.
#[no_mangle]
pub extern "C" fn dotnative_min_protocol_version() -> u32 {
    u32::from(MIN_PROTOCOL_VERSION)
}

// `Error::Wire` carries a static string, so the accepted range is spelled out;
// a unit test keeps it in sync with the constants above.
pub(crate) const VERSION_TOO_NEW: &str = "unsupported protocol version: batch is newer than \
this native core (accepts 1..=4); update the native core library to the same DotNative \
release as the managed DotNative package";
pub(crate) const VERSION_TOO_OLD: &str = "unsupported protocol version: batch is older than \
this native core (accepts 1..=4); update the managed DotNative package to the same DotNative \
release as the native core library";

fn check_header(reader: &mut Reader<'_>) -> Result<()> {
    if reader.take(4)? != b"DNTV" {
        return Err(Error::Wire("unsupported header: missing DNTV magic"));
    }
    let version = reader.u16()?;
    if version > PROTOCOL_VERSION {
        return Err(Error::Wire(VERSION_TOO_NEW));
    }
    if version < MIN_PROTOCOL_VERSION {
        return Err(Error::Wire(VERSION_TOO_OLD));
    }
    if reader.u16()? != HEADER_SIZE {
        return Err(Error::Wire("unsupported header size"));
    }
    Ok(())
}
#[derive(Debug)]
pub(crate) enum Command<'a> {
    Create(u32, Kind),
    Text(u32, &'a str),
    Style(u32, Style),
    Children(u32, Vec<u32>),
    Root(u32),
    Delete(u32),
    Viewport([f32; 2]),
    Layout(u32, LayoutStyle),
    Control(u32, ControlProperties),
    Image(u32, &'a [u8]),
    Header(u32, HeaderOptions),
    BottomNavigation(u32, BottomNavigation),
    DesktopNavigation(u32, DesktopNavigation),
    TextInput(u32, TextInputOptions),
    ScrollPosition(u32, u32, f32, bool),
    ScrollAnchor(u32, ScrollAnchor),
    ObserveLayout(u32, u32),
    VirtualList(u32),
    Scroll(u32, bool),
    HeaderOpacity(u32, f32),
    FlexShrink(u32, f32),
    ScrollAxis(u32, u8),
    ExtendedLayout(u32, ExtendedLayout),
    Visual(u32, VisualStyle),
    Projection(u32, [f32; 16]),
    Typography(u32, TypographyStyle),
    LayoutBehavior(u32, LayoutBehavior),
    AdvancedLayout(u32, AdvancedLayout),
    BoxDecoration(u32, BoxDecoration),
    Enabled(u32, bool),
    TextRuns(u32, Vec<TextRun>),
    FontVariations(u32, Vec<([u8; 4], f32)>),
    FontSource(u32, Option<crate::font_assets::FontAsset>),
    RegisterFont(u32, crate::font_assets::FontAsset),
    FontReference(u32, u32),
    BackgroundImage(u32, u8, &'a [u8]),
    ImageTint(u32, Option<[u8; 4]>),
    ImageFit(u32, u8),
    ZIndex(u32, i32),
    Gradient(u32, Option<Gradient>),
    NavigationTransition(u32, u8, f32, u8),
    PlatformView(u32, &'a str),
    Semantics(u32, Semantics),
    AccessibilityActions(u32, AccessibilityActions),
    Announce(u32, bool, &'a str),
    AccessibilityFocus(u32),
    Modal(u32, ModalOptions),
    BackInterception(u32, bool),
    Gestures(u32, crate::gestures::Gestures),
    Refresh(u32, crate::gestures::Refresh),
    SwipeActions(u32, crate::gestures::SwipeActions),
    NativeControl(crate::native_controls::ControlCommand<'a>),
    /// Target 0 is the application base direction; nonzero targets set a node's flow.
    LayoutDirection(u32, u8),
    MirrorInRtl(u32, bool),
}
pub(crate) fn parse(bytes: &[u8]) -> Result<Vec<Command<'_>>> {
    if bytes.len() > MAX_BYTES {
        return Err(Error::Wire("batch exceeds 16 MiB"));
    }
    let mut reader = Reader::new(bytes);
    check_header(&mut reader)?;
    if reader.u32()? as usize != bytes.len() {
        return Err(Error::Wire("batch length mismatch"));
    }
    let count = reader.u32()? as usize;
    // Smallest legal record is 9 bytes. Bound allocations by actual input.
    if count > bytes.len().saturating_sub(16) / 9 {
        return Err(Error::Wire("invalid command count"));
    }
    let mut commands = Vec::with_capacity(count);
    for _ in 0..count {
        let opcode = reader.u8()?;
        let payload_len = reader.u32()? as usize;
        let mut payload = Reader::new(reader.take(payload_len)?);
        let command = decode::command(opcode, &mut payload, payload_len)?;
        payload.done()?;
        commands.push(command);
    }
    reader.done()?;
    Ok(commands)
}
