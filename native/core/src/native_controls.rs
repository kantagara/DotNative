//! Picker, DatePicker, WebView and dialog protocol state (opcodes 65–74,
//! node kinds 18–20, event kinds 47–55). See docs/native-controls.md.
//!
//! Node state (picker items, date ranges, web sources and policies) is retained
//! in [`Widget`] on the node. Imperative requests (dialogs, script evaluation and
//! web history commands) become [`Action`]s that the engine queues only after a
//! batch commits; platform adapters drain them with `Engine::take_actions`.
use crate::{Error, Result};
use std::{
    cell::RefCell,
    collections::{HashMap, HashSet},
    sync::Arc,
};

pub const OP_PICKER: u8 = 65;
pub const OP_DATE_PICKER: u8 = 66;
pub const OP_WEB_SOURCE: u8 = 67;
pub const OP_WEB_POLICY: u8 = 68;
pub const OP_WEB_EVALUATE: u8 = 69;
pub const OP_WEB_BRIDGE: u8 = 70;
pub const OP_SHOW_DIALOG: u8 = 71;
pub const OP_DISMISS_DIALOG: u8 = 72;
pub const OP_WEB_COMMAND: u8 = 73;

/// Event kinds owned by this module. Picker selection uses ValueChanged (3).
pub const EVENT_DATE_CHANGED: u32 = 47;
pub const EVENT_WEB_STARTED: u32 = 48;
pub const EVENT_WEB_FINISHED: u32 = 49;
pub const EVENT_WEB_FAILED: u32 = 50;
pub const EVENT_WEB_URL: u32 = 51;
pub const EVENT_WEB_BLOCKED: u32 = 52;
pub const EVENT_WEB_SCRIPT: u32 = 53;
pub const EVENT_WEB_MESSAGE: u32 = 54;
pub const EVENT_DIALOG: u32 = 55;

/// DialogResult value reported once the platform has presented the dialog.
pub const DIALOG_PRESENTED: f32 = -2.;
/// DialogResult value for a dismissal without a button (e.g. tapping outside).
pub const DIALOG_DISMISSED: f32 = -1.;

/// `DateTime.MaxValue.Ticks`.
pub const MAX_TICKS: i64 = 3_155_378_975_999_999_999;
/// .NET ticks at the Unix epoch.
pub const UNIX_EPOCH_TICKS: i64 = 621_355_968_000_000_000;
pub const TICKS_PER_MILLISECOND: i64 = 10_000;
pub const TICKS_PER_DAY: i64 = 864_000_000_000;

pub const DATE_MODE_DATE: u8 = 0;
pub const DATE_MODE_TIME: u8 = 1;
pub const DATE_MODE_DATE_TIME: u8 = 2;

pub const PICKER_MENU: u8 = 0;
pub const PICKER_WHEEL: u8 = 1;

pub const DATE_STYLE_AUTOMATIC: u8 = 0;
pub const DATE_STYLE_INLINE: u8 = 1;
pub const DATE_STYLE_WHEELS: u8 = 2;

pub const SOURCE_NONE: u8 = 0;
pub const SOURCE_URL: u8 = 1;
pub const SOURCE_HTML: u8 = 2;

pub const WEB_BACK: u8 = 0;
pub const WEB_FORWARD: u8 = 1;
pub const WEB_RELOAD: u8 = 2;
pub const WEB_STOP: u8 = 3;
pub const WEB_LOAD_APPROVED: u8 = 4;

pub const ROLE_DEFAULT: u8 = 0;
pub const ROLE_CANCEL: u8 = 1;
pub const ROLE_DESTRUCTIVE: u8 = 2;

const MAX_PICKER_ITEMS: usize = 10_000;
const MAX_HOSTS: usize = 256;
const MAX_URL: usize = 8 * 1024;
const MAX_SCRIPT: usize = 1024 * 1024;
const MAX_DIALOG_BUTTONS: usize = 16;
const MAX_ALERT_BUTTONS: usize = 8;

#[derive(Clone, Debug, PartialEq)]
pub struct PickerSpec {
    /// Selected index or -1 for no selection.
    pub selected: i32,
    pub style: u8,
    pub placeholder: Arc<str>,
    pub items: Arc<[Arc<str>]>,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct DateSpec {
    pub mode: u8,
    pub style: u8,
    /// UTC ticks (date: UTC midnight; dateTime: instant) or minutes after midnight (time).
    pub value: i64,
    pub min: Option<i64>,
    pub max: Option<i64>,
}
impl Default for DateSpec {
    fn default() -> Self {
        Self {
            mode: DATE_MODE_DATE,
            style: DATE_STYLE_AUTOMATIC,
            value: UNIX_EPOCH_TICKS,
            min: None,
            max: None,
        }
    }
}
impl DateSpec {
    /// Milliseconds since the Unix epoch for date/dateTime values. For time mode
    /// the value is the minute offset applied to 1970-01-01 UTC.
    pub fn unix_millis(&self, value: i64) -> f64 {
        if self.mode == DATE_MODE_TIME {
            value as f64 * 60_000.
        } else {
            ((value - UNIX_EPOCH_TICKS) / TICKS_PER_MILLISECOND) as f64
        }
    }
    /// Converts a native Unix-millisecond selection back to wire units,
    /// normalized for the mode (date: UTC midnight, time: minutes) and clamped.
    pub fn from_unix_millis(&self, millis: f64) -> i64 {
        let value = if !millis.is_finite() {
            self.value
        } else if self.mode == DATE_MODE_TIME {
            let minutes = (millis / 60_000.).floor() as i64;
            minutes.rem_euclid(1440)
        } else {
            let ticks = (millis.floor() as i64)
                .saturating_mul(TICKS_PER_MILLISECOND)
                .saturating_add(UNIX_EPOCH_TICKS)
                .clamp(0, MAX_TICKS);
            if self.mode == DATE_MODE_DATE {
                ticks - ticks.rem_euclid(TICKS_PER_DAY)
            } else {
                ticks
            }
        };
        value
            .max(self.min.unwrap_or(i64::MIN))
            .min(self.max.unwrap_or(i64::MAX))
    }
}

impl PickerSpec {
    /// Selected option text, or the placeholder when nothing is selected.
    pub fn label(&self) -> Arc<str> {
        usize::try_from(self.selected)
            .ok()
            .and_then(|index| self.items.get(index).cloned())
            .unwrap_or_else(|| self.placeholder.clone())
    }
}

impl DateSpec {
    /// Invariant ISO-like text for renderers without a native picker:
    /// `yyyy-MM-dd`, `HH:mm` or `yyyy-MM-dd HH:mm UTC`.
    pub fn display_text(&self) -> String {
        if self.mode == DATE_MODE_TIME {
            return format!("{:02}:{:02}", self.value / 60, self.value % 60);
        }
        // Days since 0001-01-01 → civil date (Howard Hinnant's algorithm,
        // shifted to the 0000-03-01 era base).
        let days = self.value.div_euclid(TICKS_PER_DAY);
        let minutes = self.value.rem_euclid(TICKS_PER_DAY) / 600_000_000;
        let z = days + 306;
        let era = z.div_euclid(146_097);
        let doe = z - era * 146_097;
        let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
        let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
        let mp = (5 * doy + 2) / 153;
        let day = doy - (153 * mp + 2) / 5 + 1;
        let month = if mp < 10 { mp + 3 } else { mp - 9 };
        let year = yoe + era * 400 + i64::from(month <= 2);
        if self.mode == DATE_MODE_DATE {
            format!("{year:04}-{month:02}-{day:02}")
        } else {
            format!(
                "{year:04}-{month:02}-{day:02} {:02}:{:02} UTC",
                minutes / 60,
                minutes % 60
            )
        }
    }
}

#[derive(Clone, Debug, PartialEq)]
pub struct WebSpec {
    /// Incremented by the managed writer for every new source request.
    pub revision: u32,
    pub source: u8,
    pub content: Arc<str>,
    pub base_url: Arc<str>,
    pub restrict: bool,
    pub javascript: bool,
    pub hosts: Arc<[Arc<str>]>,
    /// JavaScript global name of the message bridge; empty disables it.
    pub bridge: Arc<str>,
}
impl Default for WebSpec {
    fn default() -> Self {
        Self {
            revision: 0,
            source: SOURCE_NONE,
            content: Arc::from(""),
            base_url: Arc::from(""),
            restrict: false,
            javascript: true,
            hosts: Arc::from([]),
            bridge: Arc::from(""),
        }
    }
}

/// Retained per-node state of the native controls in this module.
#[derive(Clone, Debug, Default, PartialEq)]
pub enum Widget {
    #[default]
    None,
    Picker(Arc<PickerSpec>),
    Date(DateSpec),
    Web(Arc<WebSpec>),
}
impl Widget {
    pub fn picker(&self) -> Option<&PickerSpec> {
        match self {
            Self::Picker(spec) => Some(spec),
            _ => None,
        }
    }
    pub fn date(&self) -> DateSpec {
        match self {
            Self::Date(spec) => *spec,
            _ => DateSpec::default(),
        }
    }
    pub fn web(&self) -> Arc<WebSpec> {
        match self {
            Self::Web(spec) => spec.clone(),
            _ => Arc::new(WebSpec::default()),
        }
    }
    fn web_mut(&mut self) -> &mut WebSpec {
        if !matches!(self, Self::Web(_)) {
            *self = Self::Web(Arc::new(WebSpec::default()));
        }
        match self {
            Self::Web(spec) => Arc::make_mut(spec),
            _ => unreachable!(),
        }
    }
}

#[derive(Clone, Debug, PartialEq)]
pub struct DialogButton {
    pub role: u8,
    pub label: String,
}

#[derive(Clone, Debug, PartialEq)]
pub struct Dialog {
    pub request: u32,
    /// 0 alert, 1 action sheet.
    pub style: u8,
    pub input: bool,
    pub secure: bool,
    /// Node used as the popover anchor (iPad action sheets); 0 for none.
    pub anchor: u32,
    pub title: String,
    pub message: String,
    pub placeholder: String,
    pub initial: String,
    pub buttons: Vec<DialogButton>,
}
impl Dialog {
    /// Index of the cancel button, if any; used for Escape/outside-tap dismissal.
    pub fn cancel_index(&self) -> Option<usize> {
        self.buttons.iter().position(|b| b.role == ROLE_CANCEL)
    }
}

#[derive(Debug)]
pub(crate) enum ControlCommand<'a> {
    Picker(u32, PickerSpec),
    Date(u32, DateSpec),
    WebSource(u32, u32, u8, &'a str, &'a str),
    WebPolicy(u32, bool, bool, Vec<Arc<str>>),
    WebEvaluate(u32, u32, &'a str),
    WebBridge(u32, &'a str),
    ShowDialog(Dialog),
    DismissDialog(u32),
    WebCommand(u32, u8, &'a str),
}

/// Imperative work queued for presentation after a successful commit.
#[derive(Clone, Debug, PartialEq)]
pub enum Action {
    ShowDialog(Dialog),
    DismissDialog(u32),
    Evaluate {
        id: u32,
        request: u32,
        script: String,
    },
    WebCommand {
        id: u32,
        command: u8,
        argument: String,
    },
}

pub(crate) enum Target {
    /// Mutates retained node state.
    Mutate(u32),
    /// Requires an existing WebView node; does not change it.
    WebView(u32),
    /// Requires an existing node or 0.
    Anchor(u32),
    None,
}

impl ControlCommand<'_> {
    pub(crate) fn target(&self) -> Target {
        match self {
            Self::Picker(id, _)
            | Self::Date(id, _)
            | Self::WebSource(id, ..)
            | Self::WebPolicy(id, ..)
            | Self::WebBridge(id, _) => Target::Mutate(*id),
            Self::WebEvaluate(id, ..) | Self::WebCommand(id, ..) => Target::WebView(*id),
            Self::ShowDialog(dialog) => Target::Anchor(dialog.anchor),
            Self::DismissDialog(_) => Target::None,
        }
    }
    pub(crate) fn affects_layout(&self) -> bool {
        matches!(self, Self::Picker(..) | Self::Date(..))
    }
    pub(crate) fn action(&self) -> Option<Action> {
        Some(match self {
            Self::ShowDialog(dialog) => Action::ShowDialog(dialog.clone()),
            Self::DismissDialog(request) => Action::DismissDialog(*request),
            Self::WebEvaluate(id, request, script) => Action::Evaluate {
                id: *id,
                request: *request,
                script: (*script).to_owned(),
            },
            Self::WebCommand(id, command, argument) => Action::WebCommand {
                id: *id,
                command: *command,
                argument: (*argument).to_owned(),
            },
            _ => return None,
        })
    }
}

/// Applies a node-targeted command to the candidate node of kind `kind`.
pub(crate) fn apply(
    command: &ControlCommand<'_>,
    kind: crate::Kind,
    widget: &mut Widget,
) -> Result<()> {
    use crate::Kind;
    match command {
        ControlCommand::Picker(_, spec) => {
            if kind != Kind::Picker {
                return Err(Error::Tree("picker options require a picker node"));
            }
            *widget = Widget::Picker(Arc::new(spec.clone()));
        }
        ControlCommand::Date(_, spec) => {
            if kind != Kind::DatePicker {
                return Err(Error::Tree("date options require a date picker node"));
            }
            *widget = Widget::Date(*spec);
        }
        ControlCommand::WebSource(_, revision, source, content, base) => {
            if kind != Kind::WebView {
                return Err(Error::Tree("web source requires a web view node"));
            }
            let web = widget.web_mut();
            web.revision = *revision;
            web.source = *source;
            web.content = Arc::from(*content);
            web.base_url = Arc::from(*base);
        }
        ControlCommand::WebPolicy(_, restrict, javascript, hosts) => {
            if kind != Kind::WebView {
                return Err(Error::Tree("web policy requires a web view node"));
            }
            let web = widget.web_mut();
            web.restrict = *restrict;
            web.javascript = *javascript;
            web.hosts = Arc::from(hosts.as_slice());
        }
        ControlCommand::WebBridge(_, name) => {
            if kind != Kind::WebView {
                return Err(Error::Tree("web bridge requires a web view node"));
            }
            widget.web_mut().bridge = Arc::from(*name);
        }
        _ => (),
    }
    Ok(())
}

struct Bytes<'a> {
    bytes: &'a [u8],
    cursor: usize,
}
impl<'a> Bytes<'a> {
    fn take(&mut self, count: usize) -> Result<&'a [u8]> {
        let end = self
            .cursor
            .checked_add(count)
            .ok_or(Error::Wire("length overflow"))?;
        let value = self
            .bytes
            .get(self.cursor..end)
            .ok_or(Error::Wire("truncated field"))?;
        self.cursor = end;
        Ok(value)
    }
    fn u8(&mut self) -> Result<u8> {
        Ok(self.take(1)?[0])
    }
    fn u32(&mut self) -> Result<u32> {
        Ok(u32::from_le_bytes(self.take(4)?.try_into().unwrap()))
    }
    fn i64(&mut self) -> Result<i64> {
        Ok(i64::from_le_bytes(self.take(8)?.try_into().unwrap()))
    }
    fn id(&mut self) -> Result<u32> {
        match self.u32()? {
            0 => Err(Error::Wire("zero node ID")),
            id => Ok(id),
        }
    }
    fn str(&mut self) -> Result<&'a str> {
        let len = self.u32()? as usize;
        std::str::from_utf8(self.take(len)?).map_err(|_| Error::Wire("invalid UTF-8"))
    }
    fn done(&self) -> Result<()> {
        if self.cursor == self.bytes.len() {
            Ok(())
        } else {
            Err(Error::Wire("trailing bytes"))
        }
    }
}

fn valid_web_url(url: &str) -> bool {
    if url.len() > MAX_URL || url.chars().any(|c| c.is_control() || c == ' ') {
        return false;
    }
    if url == "about:blank" {
        return true;
    }
    let lower = url.to_ascii_lowercase();
    (lower.starts_with("https://") || lower.starts_with("http://")) && host(url).is_some()
}

fn valid_host_pattern(pattern: &str) -> bool {
    if pattern == "*" {
        return true;
    }
    let name = pattern.strip_prefix("*.").unwrap_or(pattern);
    !name.is_empty()
        && name.len() <= 253
        && name.split('.').all(|label| {
            !label.is_empty()
                && label.len() <= 63
                && label
                    .bytes()
                    .all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'-')
        })
}

fn valid_bridge(name: &str) -> bool {
    name.is_empty()
        || (name.len() <= 64
            && name
                .bytes()
                .next()
                .is_some_and(|b| b.is_ascii_alphabetic() || b == b'_' || b == b'$')
            && name
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || b == b'_' || b == b'$'))
}

/// Parses one complete payload of opcodes 65–74.
pub(crate) fn parse(opcode: u8, payload: &[u8]) -> Result<ControlCommand<'_>> {
    let mut p = Bytes {
        bytes: payload,
        cursor: 0,
    };
    let command = match opcode {
        OP_PICKER => {
            let id = p.id()?;
            let selected = p.u32()? as i32;
            let style = p.u8()?;
            let count = p.u32()? as usize;
            if style > PICKER_WHEEL || count > MAX_PICKER_ITEMS {
                return Err(Error::Wire("invalid picker options"));
            }
            if selected < -1 || selected >= count as i32 {
                return Err(Error::Wire("invalid picker selection"));
            }
            let placeholder = Arc::from(p.str()?);
            // Each item needs at least its 4-byte length; bound the allocation.
            if count > (payload.len() - p.cursor) / 4 {
                return Err(Error::Wire("truncated field"));
            }
            let mut items = Vec::with_capacity(count);
            for _ in 0..count {
                items.push(Arc::<str>::from(p.str()?));
            }
            ControlCommand::Picker(
                id,
                PickerSpec {
                    selected,
                    style,
                    placeholder,
                    items: Arc::from(items),
                },
            )
        }
        OP_DATE_PICKER => {
            let id = p.id()?;
            let mode = p.u8()?;
            let style = p.u8()?;
            let flags = p.u8()?;
            let value = p.i64()?;
            let min = p.i64()?;
            let max = p.i64()?;
            if mode > DATE_MODE_DATE_TIME || style > DATE_STYLE_WHEELS || flags > 3 {
                return Err(Error::Wire("invalid date picker options"));
            }
            let limit = if mode == DATE_MODE_TIME {
                1439
            } else {
                MAX_TICKS
            };
            let in_range = |v: i64| (0..=limit).contains(&v);
            let min = (flags & 1 != 0).then_some(min);
            let max = (flags & 2 != 0).then_some(max);
            let unused_zero = (flags & 1 != 0 || p.bytes[15..23] == [0; 8])
                && (flags & 2 != 0 || p.bytes[23..31] == [0; 8]);
            if !in_range(value)
                || !min.is_none_or(in_range)
                || !max.is_none_or(in_range)
                || !unused_zero
                || min.zip(max).is_some_and(|(a, b)| a > b)
                || min.is_some_and(|m| value < m)
                || max.is_some_and(|m| value > m)
                || (mode == DATE_MODE_DATE
                    && [Some(value), min, max]
                        .into_iter()
                        .flatten()
                        .any(|v| v % TICKS_PER_DAY != 0))
            {
                return Err(Error::Wire("invalid date picker value"));
            }
            ControlCommand::Date(
                id,
                DateSpec {
                    mode,
                    style,
                    value,
                    min,
                    max,
                },
            )
        }
        OP_WEB_SOURCE => {
            let id = p.id()?;
            let revision = p.u32()?;
            let source = p.u8()?;
            let content = p.str()?;
            let base = p.str()?;
            let valid = match source {
                SOURCE_NONE => content.is_empty() && base.is_empty(),
                SOURCE_URL => valid_web_url(content) && base.is_empty(),
                SOURCE_HTML => base.is_empty() || valid_web_url(base),
                _ => false,
            };
            if !valid {
                return Err(Error::Wire("invalid web view source"));
            }
            ControlCommand::WebSource(id, revision, source, content, base)
        }
        OP_WEB_POLICY => {
            let id = p.id()?;
            let flags = p.u8()?;
            let count = p.u32()? as usize;
            if flags > 3 || count > MAX_HOSTS {
                return Err(Error::Wire("invalid web view policy"));
            }
            let mut hosts = Vec::with_capacity(count);
            for _ in 0..count {
                let host = p.str()?;
                if !valid_host_pattern(host) {
                    return Err(Error::Wire("invalid web view host pattern"));
                }
                hosts.push(Arc::from(host));
            }
            // Bit 0: restrict navigation to the hosts; bit 1: disable JavaScript.
            ControlCommand::WebPolicy(id, flags & 1 != 0, flags & 2 == 0, hosts)
        }
        OP_WEB_EVALUATE => {
            let id = p.id()?;
            let request = p.u32()?;
            let script = p.str()?;
            if request == 0 || script.len() > MAX_SCRIPT {
                return Err(Error::Wire("invalid script evaluation"));
            }
            ControlCommand::WebEvaluate(id, request, script)
        }
        OP_WEB_BRIDGE => {
            let id = p.id()?;
            let name = p.str()?;
            if !valid_bridge(name) {
                return Err(Error::Wire("invalid web bridge name"));
            }
            ControlCommand::WebBridge(id, name)
        }
        OP_SHOW_DIALOG => {
            let request = p.u32()?;
            let style = p.u8()?;
            let flags = p.u8()?;
            let anchor = p.u32()?;
            let title = p.str()?.to_owned();
            let message = p.str()?.to_owned();
            let placeholder = p.str()?.to_owned();
            let initial = p.str()?.to_owned();
            let count = p.u32()? as usize;
            let limit = if style == 0 {
                MAX_ALERT_BUTTONS
            } else {
                MAX_DIALOG_BUTTONS
            };
            if request == 0
                || style > 1
                || flags > 3
                || (flags & 2 != 0 && flags & 1 == 0)
                || (style == 1 && flags != 0)
                || !(1..=limit).contains(&count)
            {
                return Err(Error::Wire("invalid dialog"));
            }
            let mut buttons = Vec::with_capacity(count);
            for _ in 0..count {
                let role = p.u8()?;
                let label = p.str()?;
                if role > ROLE_DESTRUCTIVE || label.trim().is_empty() {
                    return Err(Error::Wire("invalid dialog button"));
                }
                buttons.push(DialogButton {
                    role,
                    label: label.to_owned(),
                });
            }
            if buttons.iter().filter(|b| b.role == ROLE_CANCEL).count() > 1 {
                return Err(Error::Wire("dialog has more than one cancel button"));
            }
            ControlCommand::ShowDialog(Dialog {
                request,
                style,
                input: flags & 1 != 0,
                secure: flags & 2 != 0,
                anchor,
                title,
                message,
                placeholder,
                initial,
                buttons,
            })
        }
        OP_DISMISS_DIALOG => {
            let request = p.u32()?;
            if request == 0 {
                return Err(Error::Wire("invalid dialog request"));
            }
            ControlCommand::DismissDialog(request)
        }
        OP_WEB_COMMAND => {
            let id = p.id()?;
            let command = p.u8()?;
            let argument = p.str()?;
            let valid = match command {
                WEB_BACK..=WEB_STOP => argument.is_empty(),
                WEB_LOAD_APPROVED => valid_web_url(argument) && argument != "about:blank",
                _ => false,
            };
            if !valid {
                return Err(Error::Wire("invalid web view command"));
            }
            ControlCommand::WebCommand(id, command, argument)
        }
        _ => return Err(Error::Wire("unknown opcode")),
    };
    p.done()?;
    Ok(command)
}

/// Lowercased host of an absolute hierarchical URL (`scheme://host[:port]/…`).
///
/// Returns `None` for URLs that WHATWG parsers and this simple splitter could
/// read differently: any backslash, ASCII control character or whitespace
/// anywhere in the URL, and userinfo (an `@` in the authority). Such URLs never
/// match an allow-list.
pub fn host(url: &str) -> Option<String> {
    if url
        .chars()
        .any(|c| c == '\\' || c.is_ascii_control() || c.is_whitespace())
    {
        return None;
    }
    let (_, rest) = url.split_once("://")?;
    let authority = rest.split(['/', '?', '#']).next()?;
    if authority.contains('@') {
        return None;
    }
    let host = if let Some(stripped) = authority.strip_prefix('[') {
        stripped.split_once(']')?.0
    } else {
        authority.split(':').next()?
    };
    (!host.is_empty()).then(|| host.trim_end_matches('.').to_ascii_lowercase())
}

fn scheme(url: &str) -> String {
    url.split(':').next().unwrap_or("").to_ascii_lowercase()
}

/// Whether `url` may be navigated to. Unrestricted views allow everything.
/// Restricted views always allow `about:` and `data:` documents; `http(s)` URLs
/// must have a host (see [`host`]: backslashes, control characters, whitespace
/// and userinfo make it `None`, which is denied) that matches the allow-list.
pub fn policy_allows(spec: &WebSpec, url: &str) -> bool {
    if !spec.restrict {
        return true;
    }
    match scheme(url).as_str() {
        "about" | "data" => return true,
        "http" | "https" => (),
        _ => return false,
    }
    let Some(host) = host(url) else {
        return false;
    };
    spec.hosts
        .iter()
        .any(|pattern| match pattern.strip_prefix("*.") {
            _ if pattern.as_ref() == "*" => true,
            Some(suffix) => host.len() > suffix.len() + 1 && host.ends_with(&format!(".{suffix}")),
            None => host == pattern.as_ref(),
        })
}

#[derive(Default)]
struct Policies {
    specs: HashMap<u32, Arc<WebSpec>>,
    approved: HashMap<u32, HashSet<String>>,
}
thread_local! { static POLICIES: RefCell<Policies> = RefCell::new(Policies::default()); }

/// Records the presented policy of a web view; adapters call this during sync.
pub fn register_web(id: u32, spec: Arc<WebSpec>) {
    POLICIES.with(|p| {
        p.borrow_mut().specs.insert(id, spec);
    });
}
/// Forgets a removed web view.
pub fn unregister_web(id: u32) {
    POLICIES.with(|p| {
        let mut p = p.borrow_mut();
        p.specs.remove(&id);
        p.approved.remove(&id);
    });
}
/// Allows one navigation to exactly `url` regardless of the allow-list: app
/// source loads and URLs the managed policy callback approved.
pub fn approve_once(id: u32, url: &str) {
    POLICIES.with(|p| {
        let mut p = p.borrow_mut();
        let set = p.approved.entry(id).or_default();
        if set.len() < 16 {
            set.insert(url.to_owned());
        }
    });
}
/// Main-frame navigation decision. Denied requests are reported as
/// WebNavigationBlocked so the managed policy callback can approve them.
pub fn decide_navigation(id: u32, url: &str) -> bool {
    let allowed = POLICIES.with(|p| {
        let mut p = p.borrow_mut();
        if p.approved.get_mut(&id).is_some_and(|set| set.remove(url)) {
            return true;
        }
        p.specs.get(&id).is_none_or(|spec| policy_allows(spec, url))
    });
    if !allowed {
        crate::events::emit(id, EVENT_WEB_BLOCKED, 0., url.to_owned());
    }
    allowed
}
/// Whether a page currently at `url` may use the message bridge. Only
/// `http`/`https` pages with a well-formed host (see [`host`]) that satisfy the
/// view's allow-list qualify (unrestricted views allow any such page);
/// `data:` and `about:` documents never get the bridge, even though restricted
/// views may navigate to them.
pub fn bridge_allows(id: u32, url: &str) -> bool {
    if !matches!(scheme(url).as_str(), "http" | "https") || host(url).is_none() {
        return false;
    }
    POLICIES.with(|p| {
        p.borrow()
            .specs
            .get(&id)
            .is_some_and(|spec| !spec.bridge.is_empty() && policy_allows(spec, url))
    })
}

pub fn emit_picker(id: u32, index: i32) {
    crate::events::emit(id, 3, index as f32, String::new());
}
pub fn emit_date(id: u32, value: i64) {
    crate::events::emit(id, EVENT_DATE_CHANGED, 0., value.to_string());
}
pub fn emit_web(id: u32, kind: u32, url: &str) {
    crate::events::emit(id, kind, 0., url.to_owned());
}
pub fn emit_web_failed(id: u32, code: i64, url: &str, message: &str) {
    crate::events::emit(
        id,
        EVENT_WEB_FAILED,
        code.clamp(-(1 << 24), 1 << 24) as f32,
        format!("{url}\n{message}"),
    );
}
/// `ok` results carry JSON text; errors carry a message.
pub fn emit_script(id: u32, request: u32, ok: bool, payload: &str) {
    crate::events::emit(
        id,
        EVENT_WEB_SCRIPT,
        if ok { 0. } else { 1. },
        format!("{request}:{payload}"),
    );
}
pub fn emit_message(id: u32, message: &str) {
    crate::events::emit(id, EVENT_WEB_MESSAGE, 0., message.to_owned());
}
/// `index` is a button index, [`DIALOG_DISMISSED`] or [`DIALOG_PRESENTED`].
pub fn emit_dialog(request: u32, index: f32, text: &str) {
    crate::events::emit(request, EVENT_DIALOG, index, text.to_owned());
}

/// Layout size of a Picker/DatePicker/WebView on adapters that present them as
/// empty slots: explicit sizes win; fields get a typical control box.
#[allow(dead_code)]
pub fn placeholder_size(
    node: &crate::Node,
    known: crate::Size<Option<f32>>,
) -> Option<crate::Size<f32>> {
    let (width, height) = match node.kind {
        crate::Kind::Picker | crate::Kind::DatePicker => (160., 34.),
        crate::Kind::WebView => (0., 0.),
        _ => return None,
    };
    Some(crate::Size {
        width: known.width.unwrap_or(width),
        height: known.height.unwrap_or(height),
    })
}

/// Answers imperative requests on platforms without dialogs or web views, so
/// managed callers resolve immediately instead of waiting for their timeouts:
/// dialogs report a dismissal (cancel) and scripts fail.
#[allow(dead_code)]
pub fn decline(actions: Vec<Action>) {
    for action in actions {
        match action {
            Action::ShowDialog(dialog) => emit_dialog(dialog.request, DIALOG_DISMISSED, ""),
            Action::Evaluate { id, request, .. } => emit_script(
                id,
                request,
                false,
                "WebView is not supported on this platform",
            ),
            Action::DismissDialog(_) | Action::WebCommand { .. } => (),
        }
    }
}

/// Encodes `value` as a JavaScript/JSON string literal.
pub fn js_string(value: &str) -> String {
    let mut out = String::with_capacity(value.len() + 2);
    out.push('"');
    for c in value.chars() {
        match c {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            '\u{2028}' => out.push_str("\\u2028"),
            '\u{2029}' => out.push_str("\\u2029"),
            c if (c as u32) < 0x20 => out.push_str(&format!("\\u{:04x}", c as u32)),
            c => out.push(c),
        }
    }
    out.push('"');
    out
}

/// Wraps a script so engines that return native objects (WebKit) produce the
/// same JSON text Android's `evaluateJavascript` reports. `undefined` → `null`.
pub fn json_script(script: &str) -> String {
    format!(
        "(function(){{var r=(0,eval)({});var j=JSON.stringify(r);return j===undefined?\"null\":j;}})()",
        js_string(script)
    )
}

/// Script that installs `window.<bridge>.postMessage(string)` on WebKit.
pub fn webkit_bridge_script(bridge: &str) -> String {
    format!(
        "(function(){{var h=window.webkit&&window.webkit.messageHandlers&&window.webkit.messageHandlers[{name}];if(!h)return;window[{name}]=Object.freeze({{postMessage:function(m){{h.postMessage(String(m));}}}});}})();",
        name = js_string(bridge)
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::Kind;

    #[derive(Default)]
    struct Batch {
        payload: Vec<u8>,
        count: u32,
    }
    fn s(out: &mut Vec<u8>, value: &str) {
        out.extend((value.len() as u32).to_le_bytes());
        out.extend(value.as_bytes());
    }
    impl Batch {
        fn op(&mut self, op: u8, p: &[u8]) -> &mut Self {
            self.payload.push(op);
            self.payload.extend((p.len() as u32).to_le_bytes());
            self.payload.extend(p);
            self.count += 1;
            self
        }
        fn create(&mut self, id: u32, kind: u8) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.push(kind);
            self.op(1, &p)
        }
        fn root(&mut self, id: u32) -> &mut Self {
            self.op(5, &id.to_le_bytes())
        }
        fn viewport(&mut self) -> &mut Self {
            let mut p = 320f32.to_le_bytes().to_vec();
            p.extend(480f32.to_le_bytes());
            self.op(7, &p)
        }
        fn children(&mut self, id: u32, children: &[u32]) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.extend((children.len() as u32).to_le_bytes());
            for child in children {
                p.extend(child.to_le_bytes());
            }
            self.op(4, &p)
        }
        fn picker(&mut self, id: u32, selected: i32, items: &[&str]) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.extend(selected.to_le_bytes());
            p.push(0);
            p.extend((items.len() as u32).to_le_bytes());
            s(&mut p, "Choose");
            for item in items {
                s(&mut p, item);
            }
            self.op(OP_PICKER, &p)
        }
        fn date(
            &mut self,
            id: u32,
            mode: u8,
            value: i64,
            min: Option<i64>,
            max: Option<i64>,
        ) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.extend([mode, 0, min.is_some() as u8 | (max.is_some() as u8) << 1]);
            p.extend(value.to_le_bytes());
            p.extend(min.unwrap_or(0).to_le_bytes());
            p.extend(max.unwrap_or(0).to_le_bytes());
            self.op(OP_DATE_PICKER, &p)
        }
        fn source(&mut self, id: u32, revision: u32, kind: u8, content: &str) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.extend(revision.to_le_bytes());
            p.push(kind);
            s(&mut p, content);
            s(&mut p, "");
            self.op(OP_WEB_SOURCE, &p)
        }
        fn policy(&mut self, id: u32, flags: u8, hosts: &[&str]) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.push(flags);
            p.extend((hosts.len() as u32).to_le_bytes());
            for host in hosts {
                s(&mut p, host);
            }
            self.op(OP_WEB_POLICY, &p)
        }
        fn evaluate(&mut self, id: u32, request: u32, script: &str) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.extend(request.to_le_bytes());
            s(&mut p, script);
            self.op(OP_WEB_EVALUATE, &p)
        }
        fn bridge(&mut self, id: u32, name: &str) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            s(&mut p, name);
            self.op(OP_WEB_BRIDGE, &p)
        }
        fn dialog(
            &mut self,
            request: u32,
            style: u8,
            flags: u8,
            anchor: u32,
            buttons: &[(u8, &str)],
        ) -> &mut Self {
            let mut p = request.to_le_bytes().to_vec();
            p.extend([style, flags]);
            p.extend(anchor.to_le_bytes());
            for text in ["Title", "Message", "Name", "Ada"] {
                s(&mut p, text);
            }
            p.extend((buttons.len() as u32).to_le_bytes());
            for (role, label) in buttons {
                p.push(*role);
                s(&mut p, label);
            }
            self.op(OP_SHOW_DIALOG, &p)
        }
        fn dismiss(&mut self, request: u32) -> &mut Self {
            self.op(OP_DISMISS_DIALOG, &request.to_le_bytes())
        }
        fn command(&mut self, id: u32, command: u8, argument: &str) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.push(command);
            s(&mut p, argument);
            self.op(OP_WEB_COMMAND, &p)
        }
        fn bytes(&self) -> Vec<u8> {
            let mut b = b"DNTV".to_vec();
            b.extend(crate::protocol::PROTOCOL_VERSION.to_le_bytes());
            b.extend(16u16.to_le_bytes());
            b.extend(((16 + self.payload.len()) as u32).to_le_bytes());
            b.extend(self.count.to_le_bytes());
            b.extend(&self.payload);
            b
        }
    }

    fn mounted() -> crate::Engine {
        let mut engine = crate::tests::engine();
        engine
            .flush(
                &Batch::default()
                    .viewport()
                    .create(1, 1)
                    .create(2, 18)
                    .create(3, 19)
                    .create(4, 20)
                    .children(1, &[2, 3, 4])
                    .root(1)
                    .bytes(),
            )
            .unwrap();
        engine
    }

    const DAY: i64 = TICKS_PER_DAY;
    const JAN_2024: i64 = 638_396_640_000_000_000;

    #[test]
    fn new_kinds_round_trip_wire_ids() {
        assert_eq!(Kind::Picker.wire_id(), 18);
        assert_eq!(Kind::DatePicker.wire_id(), 19);
        assert_eq!(Kind::WebView.wire_id(), 20);
        let engine = mounted();
        assert_eq!(engine.node(2).unwrap().kind, Kind::Picker);
        assert_eq!(engine.node(4).unwrap().kind, Kind::WebView);
        assert!(!Kind::WebView.is_container());
    }

    #[test]
    fn picker_options_are_stored_and_validated_transactionally() {
        let mut engine = mounted();
        engine
            .flush(&Batch::default().picker(2, 1, &["Red", "Green"]).bytes())
            .unwrap();
        let spec = engine.node(2).unwrap().widget.picker().unwrap().clone();
        assert_eq!(spec.selected, 1);
        assert_eq!(&*spec.items[1], "Green");
        assert_eq!(&*spec.placeholder, "Choose");
        for bad in [
            Batch::default().picker(2, 2, &["Red", "Green"]).bytes(),
            Batch::default().picker(2, -2, &["Red"]).bytes(),
            // Wrong kind, after a valid change in the same batch.
            Batch::default()
                .picker(2, 0, &["Blue"])
                .picker(3, 0, &["Blue"])
                .bytes(),
        ] {
            assert!(engine.flush(&bad).is_err());
            assert_eq!(engine.node(2).unwrap().widget.picker().unwrap(), &spec);
        }
        let mut truncated = Batch::default().picker(2, 0, &["Red"]).bytes();
        truncated.truncate(truncated.len() - 1);
        assert!(engine.flush(&truncated).is_err());
        // Empty option lists with no selection are legal.
        engine
            .flush(&Batch::default().picker(2, -1, &[]).bytes())
            .unwrap();
        assert!(engine
            .node(2)
            .unwrap()
            .widget
            .picker()
            .unwrap()
            .items
            .is_empty());
    }

    #[test]
    fn date_values_are_range_checked() {
        let mut engine = mounted();
        engine
            .flush(
                &Batch::default()
                    .date(
                        3,
                        DATE_MODE_DATE,
                        JAN_2024,
                        Some(JAN_2024 - DAY),
                        Some(JAN_2024 + DAY),
                    )
                    .bytes(),
            )
            .unwrap();
        let spec = engine.node(3).unwrap().widget.date();
        assert_eq!(
            (spec.value, spec.min, spec.max),
            (JAN_2024, Some(JAN_2024 - DAY), Some(JAN_2024 + DAY))
        );
        for bad in [
            Batch::default()
                .date(3, DATE_MODE_DATE, JAN_2024 + 1, None, None)
                .bytes(),
            Batch::default()
                .date(3, DATE_MODE_DATE, JAN_2024, Some(JAN_2024 + DAY), None)
                .bytes(),
            Batch::default()
                .date(3, DATE_MODE_TIME, 1440, None, None)
                .bytes(),
            Batch::default()
                .date(3, DATE_MODE_DATE_TIME, -1, None, None)
                .bytes(),
            Batch::default().date(3, 3, 0, None, None).bytes(),
            Batch::default()
                .date(3, DATE_MODE_TIME, 10, Some(20), Some(5))
                .bytes(),
            Batch::default()
                .date(2, DATE_MODE_TIME, 10, None, None)
                .bytes(),
        ] {
            assert!(engine.flush(&bad).is_err());
            assert_eq!(engine.node(3).unwrap().widget.date(), spec);
        }
        // Unused min/max slots must be zero.
        let mut dirty = Batch::default()
            .date(3, DATE_MODE_TIME, 10, None, None)
            .bytes();
        let len = dirty.len();
        dirty[len - 1] = 1;
        assert!(engine.flush(&dirty).is_err());
        engine
            .flush(
                &Batch::default()
                    .date(3, DATE_MODE_TIME, 615, Some(0), Some(1439))
                    .bytes(),
            )
            .unwrap();
        assert_eq!(engine.node(3).unwrap().widget.date().value, 615);
    }

    #[test]
    fn date_conversion_normalizes_native_values() {
        let date = DateSpec {
            mode: DATE_MODE_DATE,
            value: JAN_2024,
            min: Some(JAN_2024),
            ..DateSpec::default()
        };
        let millis = date.unix_millis(JAN_2024);
        assert_eq!(millis, 1_704_067_200_000.);
        assert_eq!(date.from_unix_millis(millis + 3_600_000. * 13.), JAN_2024);
        assert_eq!(date.from_unix_millis(millis - 1.), JAN_2024);
        assert_eq!(date.from_unix_millis(millis + 86_400_000.), JAN_2024 + DAY);
        let time = DateSpec {
            mode: DATE_MODE_TIME,
            value: 0,
            ..DateSpec::default()
        };
        assert_eq!(time.from_unix_millis(615. * 60_000. + 59_000.), 615);
        assert_eq!(time.unix_millis(615), 615. * 60_000.);
        let instant = DateSpec {
            mode: DATE_MODE_DATE_TIME,
            ..DateSpec::default()
        };
        assert_eq!(instant.from_unix_millis(1.5), UNIX_EPOCH_TICKS + 10_000);
    }

    #[test]
    fn web_state_is_retained_and_validated() {
        let mut engine = mounted();
        engine
            .flush(
                &Batch::default()
                    .source(4, 1, SOURCE_URL, "https://example.com/a")
                    .policy(4, 1, &["example.com", "*.cdn.example.com"])
                    .bridge(4, "host")
                    .bytes(),
            )
            .unwrap();
        let web = engine.node(4).unwrap().widget.web();
        assert_eq!(
            (web.revision, web.source, &*web.content),
            (1, SOURCE_URL, "https://example.com/a")
        );
        assert!(web.restrict && web.javascript);
        assert_eq!(&*web.bridge, "host");
        for bad in [
            Batch::default()
                .source(4, 2, SOURCE_URL, "javascript:alert(1)")
                .bytes(),
            Batch::default()
                .source(4, 2, SOURCE_URL, "https://")
                .bytes(),
            Batch::default().source(4, 2, 3, "").bytes(),
            Batch::default().source(4, 2, SOURCE_NONE, "x").bytes(),
            Batch::default().policy(4, 4, &[]).bytes(),
            Batch::default().policy(4, 1, &["Example.com"]).bytes(),
            Batch::default().policy(4, 1, &["*.*.com"]).bytes(),
            Batch::default().bridge(4, "1bad").bytes(),
            Batch::default().bridge(4, "a.b").bytes(),
            Batch::default().source(2, 2, SOURCE_HTML, "<p>").bytes(),
            Batch::default().evaluate(2, 1, "1").bytes(),
            Batch::default().evaluate(4, 0, "1").bytes(),
            Batch::default().command(4, 5, "").bytes(),
            Batch::default().command(4, WEB_BACK, "x").bytes(),
            Batch::default()
                .command(4, WEB_LOAD_APPROVED, "ftp://x")
                .bytes(),
        ] {
            assert!(engine.flush(&bad).is_err());
            assert_eq!(engine.node(4).unwrap().widget.web(), web);
            assert!(engine.take_actions().is_empty());
        }
        engine
            .flush(
                &Batch::default()
                    .source(4, 2, SOURCE_HTML, "<p>hi</p>")
                    .policy(4, 2, &[])
                    .bytes(),
            )
            .unwrap();
        let web = engine.node(4).unwrap().widget.web();
        assert_eq!(
            (web.source, web.restrict, web.javascript),
            (SOURCE_HTML, false, false)
        );
        assert_eq!(&*web.bridge, "host");
    }

    #[test]
    fn imperative_actions_queue_only_after_commit() {
        let mut engine = mounted();
        assert!(engine
            .flush(
                &Batch::default()
                    .evaluate(4, 7, "document.title")
                    .dialog(1, 0, 0, 0, &[(ROLE_DEFAULT, "OK")])
                    .picker(3, 0, &["x"])
                    .bytes()
            )
            .is_err());
        assert!(engine.take_actions().is_empty());
        engine
            .flush(
                &Batch::default()
                    .evaluate(4, 7, "document.title")
                    .command(4, WEB_LOAD_APPROVED, "https://example.org/")
                    .dialog(
                        9,
                        1,
                        0,
                        2,
                        &[(ROLE_DESTRUCTIVE, "Delete"), (ROLE_CANCEL, "Cancel")],
                    )
                    .dismiss(9)
                    .bytes(),
            )
            .unwrap();
        let actions = engine.take_actions();
        assert_eq!(actions.len(), 4);
        assert_eq!(
            actions[0],
            Action::Evaluate {
                id: 4,
                request: 7,
                script: "document.title".into()
            }
        );
        match &actions[2] {
            Action::ShowDialog(dialog) => {
                assert_eq!((dialog.request, dialog.style, dialog.anchor), (9, 1, 2));
                assert_eq!(dialog.cancel_index(), Some(1));
                assert_eq!(dialog.initial, "Ada");
            }
            other => panic!("{other:?}"),
        }
        assert_eq!(actions[3], Action::DismissDialog(9));
        assert!(engine.take_actions().is_empty());
        // The web view node itself is not marked changed by imperative commands.
        let revision = engine.node(4).unwrap().revision;
        engine
            .flush(&Batch::default().evaluate(4, 8, "1").bytes())
            .unwrap();
        assert_eq!(engine.node(4).unwrap().revision, revision);
        engine.take_actions();
    }

    #[test]
    fn dialogs_are_validated() {
        let mut engine = mounted();
        for bad in [
            Batch::default().dialog(0, 0, 0, 0, &[(0, "OK")]).bytes(),
            Batch::default().dialog(1, 2, 0, 0, &[(0, "OK")]).bytes(),
            Batch::default().dialog(1, 0, 2, 0, &[(0, "OK")]).bytes(),
            Batch::default().dialog(1, 1, 1, 0, &[(0, "OK")]).bytes(),
            Batch::default().dialog(1, 0, 0, 0, &[]).bytes(),
            Batch::default().dialog(1, 0, 0, 0, &[(3, "OK")]).bytes(),
            Batch::default().dialog(1, 0, 0, 0, &[(0, "  ")]).bytes(),
            Batch::default()
                .dialog(1, 0, 0, 0, &[(1, "A"), (1, "B")])
                .bytes(),
            Batch::default().dialog(1, 0, 0, 99, &[(0, "OK")]).bytes(),
            Batch::default().dialog(1, 0, 0, 0, &[(0, "OK"); 9]).bytes(),
            Batch::default().dismiss(0).bytes(),
        ] {
            assert!(engine.flush(&bad).is_err());
            assert!(engine.take_actions().is_empty());
        }
        engine
            .flush(
                &Batch::default()
                    .dialog(1, 0, 3, 0, &[(0, "OK"), (1, "Cancel")])
                    .bytes(),
            )
            .unwrap();
        match &engine.take_actions()[0] {
            Action::ShowDialog(d) => assert!(d.input && d.secure),
            other => panic!("{other:?}"),
        }
    }

    #[test]
    fn navigation_policy_matches_hosts() {
        let spec = WebSpec {
            restrict: true,
            hosts: Arc::from([Arc::from("example.com"), Arc::from("*.cdn.test")]),
            ..WebSpec::default()
        };
        assert!(policy_allows(&spec, "https://example.com/path?q"));
        assert!(policy_allows(&spec, "https://EXAMPLE.com:8443/"));
        assert!(!policy_allows(&spec, "https://user@EXAMPLE.com:8443/"));
        assert!(!policy_allows(&spec, "https://evil.com/?example.com"));
        assert!(!policy_allows(&spec, "https://example.com.evil.com/"));
        assert!(policy_allows(&spec, "https://a.cdn.test/x"));
        assert!(!policy_allows(&spec, "https://cdn.test/x"));
        assert!(!policy_allows(&spec, "https://acdn.test/x"));
        assert!(policy_allows(&spec, "about:blank"));
        assert!(!policy_allows(&spec, "mailto:a@example.com"));
        assert!(!policy_allows(&spec, "file:///etc/passwd"));
        assert!(policy_allows(&WebSpec::default(), "file:///x"));

        crate::events::retain_bindings(|_| false);
        while crate::events::take_for_test().is_some() {}
        register_web(77, Arc::new(spec));
        assert!(!decide_navigation(77, "https://other.test/"));
        assert_eq!(
            crate::events::take_for_test(),
            Some((77, EVENT_WEB_BLOCKED, 0., "https://other.test/".into()))
        );
        approve_once(77, "https://other.test/");
        assert!(decide_navigation(77, "https://other.test/"));
        assert!(!decide_navigation(77, "https://other.test/"));
        while crate::events::take_for_test().is_some() {}
        assert!(!bridge_allows(77, "https://example.com/"));
        unregister_web(77);
        assert!(decide_navigation(77, "https://other.test/"));
    }

    #[test]
    fn hostile_urls_have_no_host_and_are_denied() {
        let spec = WebSpec {
            restrict: true,
            hosts: Arc::from([Arc::from("ok.example")]),
            bridge: Arc::from("app"),
            ..WebSpec::default()
        };
        for url in [
            "https://evil.example\\@ok.example/",
            "https://ok.example@evil.example/",
            "https://ok.example#@evil.example",
            "https://ok.example\t.evil.example/",
            "https://ok.example\n.evil.example/",
            "https://ok.example\\.evil.example/",
            "https://ok.example /",
            "https://ok.example\u{1}/",
        ] {
            let allowed = url == "https://ok.example#@evil.example";
            assert_eq!(host(url).is_some(), allowed, "{url:?}");
            assert_eq!(policy_allows(&spec, url), allowed, "{url:?}");
        }
        assert_eq!(
            host("https://ok.example#@evil.example").as_deref(),
            Some("ok.example")
        );
        assert_eq!(host("https://[::1]:8080/x").as_deref(), Some("::1"));
        assert_eq!(host("https://OK.Example./x").as_deref(), Some("ok.example"));
        assert!(policy_allows(&spec, "HTTPS://OK.EXAMPLE./x"));
        assert!(policy_allows(&spec, "data:text/html,<p>hi there</p>"));
        assert!(policy_allows(&spec, "about:blank"));

        register_web(78, Arc::new(spec));
        assert!(bridge_allows(78, "https://ok.example/"));
        assert!(bridge_allows(78, "HTTPS://ok.example./x"));
        assert!(!bridge_allows(78, "https://evil.example\\@ok.example/"));
        assert!(!bridge_allows(78, "https://ok.example@evil.example/"));
        assert!(!bridge_allows(78, "data:text/html,<p>x</p>"));
        assert!(!bridge_allows(78, "about:blank"));
        assert!(!bridge_allows(78, "https://evil.example/"));
        assert!(decide_navigation(78, "data:text/html,<p>x</p>"));
        assert!(decide_navigation(78, "about:blank"));
        assert!(!decide_navigation(78, "https://evil.example\\@ok.example/"));
        crate::events::retain_bindings(|_| false);
        while crate::events::take_for_test().is_some() {}
        unregister_web(78);

        let open = WebSpec {
            bridge: Arc::from("app"),
            ..WebSpec::default()
        };
        register_web(79, Arc::new(open));
        assert!(bridge_allows(79, "https://anything.example/"));
        assert!(!bridge_allows(79, "data:text/html,x"));
        assert!(!bridge_allows(79, "about:blank"));
        unregister_web(79);
    }

    #[test]
    fn fallback_labels_describe_the_value() {
        let date = |mode, value| DateSpec {
            mode,
            value,
            ..DateSpec::default()
        };
        assert_eq!(date(DATE_MODE_DATE, JAN_2024).display_text(), "2024-01-01");
        assert_eq!(date(DATE_MODE_DATE, 0).display_text(), "0001-01-01");
        assert_eq!(
            date(DATE_MODE_DATE, MAX_TICKS - MAX_TICKS % DAY).display_text(),
            "9999-12-31"
        );
        assert_eq!(
            date(DATE_MODE_DATE, JAN_2024 + 59 * DAY).display_text(),
            "2024-02-29"
        );
        assert_eq!(date(DATE_MODE_TIME, 615).display_text(), "10:15");
        assert_eq!(
            date(
                DATE_MODE_DATE_TIME,
                JAN_2024 + 13 * 36_000_000_000 + 5 * 600_000_000
            )
            .display_text(),
            "2024-01-01 13:05 UTC"
        );
        let picker = PickerSpec {
            selected: -1,
            style: 0,
            placeholder: Arc::from("Pick"),
            items: Arc::from([Arc::from("A")]),
        };
        assert_eq!(&*picker.label(), "Pick");
        assert_eq!(
            &*PickerSpec {
                selected: 0,
                ..picker
            }
            .label(),
            "A"
        );

        crate::events::retain_bindings(|_| false);
        while crate::events::take_for_test().is_some() {}
        decline(vec![
            Action::ShowDialog(Dialog {
                request: 4,
                style: 0,
                input: false,
                secure: false,
                anchor: 0,
                title: String::new(),
                message: String::new(),
                placeholder: String::new(),
                initial: String::new(),
                buttons: vec![],
            }),
            Action::DismissDialog(4),
            Action::Evaluate {
                id: 2,
                request: 5,
                script: String::new(),
            },
        ]);
        assert_eq!(
            crate::events::take_for_test(),
            Some((4, EVENT_DIALOG, DIALOG_DISMISSED, String::new()))
        );
        assert_eq!(
            crate::events::take_for_test().map(|e| (e.1, e.2)),
            Some((EVENT_WEB_SCRIPT, 1.))
        );
        assert!(crate::events::take_for_test().is_none());
    }

    /// Bytes written by the managed CommandBuffer (tests/DotNative.Tests/NativeControlTests.cs).
    const MANAGED_GOLDEN: &[&str] = &[
    "444E545603001000B4010000100000000105000000010000000101050000000200000012010500000003000000130105000000040000001404140000",
    "00010000000300000002000000030000000400000005040000000100000041270000000200000001000000000200000006000000436F6C6F75720300",
    "000052656405000000477265656E421F0000000300000000000100C000995C0ADC080000976E9309DC08000000000000000043260000000400000001",
    "000000011500000068747470733A2F2F6578616D706C652E636F6D2F610000000044290000000400000001020000000B0000006578616D706C652E63",
    "6F6D0D0000002A2E6578616D706C652E636F6D460C0000000400000004000000686F737445200000000400000007000000140000006A736F6E28646F",
    "63756D656E742E7469746C6529491D00000004000000041400000068747470733A2F2F6578616D706C652E6F72672F473E0000000900000001000200",
    "0000050000005469746C650600000020446F756E210000000000000000020000000205000000446C6574650106000000436F6E63656C480400000009",
    "00000007080000000000A0430000F043",
    ];

    #[test]
    fn managed_golden_batch_is_accepted() {
        let hex: String = MANAGED_GOLDEN.concat();
        let bytes: Vec<u8> = (0..hex.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
            .collect();
        let mut engine = crate::tests::engine();
        engine.flush(&bytes).unwrap();
        let picker = engine.node(2).unwrap().widget.picker().unwrap().clone();
        assert_eq!((picker.selected, &*picker.placeholder), (1, "Colour"));
        assert_eq!(&*picker.label(), "Green");
        let date = engine.node(3).unwrap().widget.date();
        assert_eq!(
            (date.value, date.min, date.max),
            (JAN_2024, Some(JAN_2024 - DAY), None)
        );
        let web = engine.node(4).unwrap().widget.web();
        assert_eq!(&*web.content, "https://example.com/a");
        assert!(web.restrict && web.javascript);
        assert_eq!(&*web.hosts[1], "*.example.com");
        assert_eq!(&*web.bridge, "host");
        let actions = engine.take_actions();
        assert_eq!(actions.len(), 4);
        match &actions[2] {
            Action::ShowDialog(dialog) => {
                assert_eq!((dialog.request, dialog.style, dialog.anchor), (9, 1, 2));
                assert_eq!(dialog.buttons[0].role, ROLE_DESTRUCTIVE);
                assert_eq!(dialog.cancel_index(), Some(1));
            }
            other => panic!("{other:?}"),
        }
    }

    #[test]
    fn javascript_helpers_escape_text() {
        assert_eq!(
            js_string("a\"b\\c\n\u{2028}\u{1}"),
            "\"a\\\"b\\\\c\\n\\u2028\\u0001\""
        );
        assert!(json_script("1+1").contains("(0,eval)(\"1+1\")"));
        assert!(webkit_bridge_script("host").contains("messageHandlers[\"host\"]"));
    }

    #[test]
    fn dialog_and_script_events_survive_queue_pressure_and_bindings() {
        crate::events::retain_bindings(|_| false);
        while crate::events::take_for_test().is_some() {}
        // A rebound physical id must not redirect a dialog request id.
        crate::events::rebind(5, 6);
        emit_dialog(5, 1., "text");
        assert_eq!(
            crate::events::take_for_test(),
            Some((5, EVENT_DIALOG, 1., "text".into()))
        );
        emit_script(9, 3, true, "{\"a\":1}");
        for i in 0..2000u32 {
            crate::events::emit(100 + i, 1, 0., String::new());
        }
        assert_eq!(
            crate::events::take_for_test(),
            Some((9, EVENT_WEB_SCRIPT, 0., "3:{\"a\":1}".into()))
        );
        crate::events::retain_bindings(|_| false);
        while crate::events::take_for_test().is_some() {}
        emit_date(3, 10);
        emit_date(3, 11);
        assert_eq!(
            crate::events::take_for_test(),
            Some((3, EVENT_DATE_CHANGED, 0., "11".into()))
        );
        assert!(crate::events::take_for_test().is_none());
    }
}
