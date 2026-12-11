//! Picker, DatePicker, WebView and dialog protocol state (opcodes 65–74,
//! node kinds 18–20, event kinds 47–55). See docs/native-controls.md.
//!
//! Node state (picker items, date ranges, web sources and policies) is retained
//! in [`Widget`] on the node. Imperative requests (dialogs, script evaluation and
//! web history commands) become [`Action`]s that the engine queues only after a
//! batch commits; platform adapters drain them with `Engine::take_actions`.
mod dates;
mod script;
#[cfg(test)]
mod tests;
mod web_policy;
mod wire;

use crate::{Error, Result};
use std::sync::Arc;

pub use dates::*;
pub use script::*;
pub use web_policy::*;
pub(crate) use wire::parse;

pub const OP_PICKER: u8 = 65;
pub const OP_DATE_PICKER: u8 = 66;
pub const OP_WEB_SOURCE: u8 = 67;
pub const OP_WEB_POLICY: u8 = 68;
pub const OP_WEB_EVALUATE: u8 = 69;
pub const OP_WEB_BRIDGE: u8 = 70;
pub const OP_SHOW_DIALOG: u8 = 71;
pub const OP_DISMISS_DIALOG: u8 = 72;
pub const OP_WEB_COMMAND: u8 = 73;

/// Event kinds owned by this module (numbers live in `events::kinds`).
pub use crate::events::kinds::{
    EVENT_DATE_CHANGED, EVENT_DIALOG, EVENT_WEB_BLOCKED, EVENT_WEB_FAILED, EVENT_WEB_FINISHED,
    EVENT_WEB_MESSAGE, EVENT_WEB_SCRIPT, EVENT_WEB_STARTED, EVENT_WEB_URL,
};

/// DialogResult value reported once the platform has presented the dialog.
pub const DIALOG_PRESENTED: f32 = -2.;
/// DialogResult value for a dismissal without a button (e.g. tapping outside).
pub const DIALOG_DISMISSED: f32 = -1.;

pub const PICKER_MENU: u8 = 0;
pub const PICKER_WHEEL: u8 = 1;

pub const WEB_BACK: u8 = 0;
pub const WEB_FORWARD: u8 = 1;
pub const WEB_RELOAD: u8 = 2;
pub const WEB_STOP: u8 = 3;
pub const WEB_LOAD_APPROVED: u8 = 4;

pub const ROLE_DEFAULT: u8 = 0;
pub const ROLE_CANCEL: u8 = 1;
pub const ROLE_DESTRUCTIVE: u8 = 2;

#[derive(Clone, Debug, PartialEq)]
pub struct PickerSpec {
    /// Selected index or -1 for no selection.
    pub selected: i32,
    pub style: u8,
    pub placeholder: Arc<str>,
    pub items: Arc<[Arc<str>]>,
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
