//! Crash and error diagnostics: which command and node a failure refers to.
//!
//! Context is tracked out of band (thread-local, owner thread only) so the
//! public [`crate::Error`] variants stay unchanged for existing matches. The
//! FFI status path appends [`context`] to `dotnative_last_error`, and the panic
//! hook prints it before `panic = "abort"` terminates a release process.
use std::{
    cell::{Cell, RefCell},
    fmt::Write,
    sync::Once,
};

/// The batch position and node a failure was attributed to.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct ErrorContext {
    /// Zero-based index of the command being applied, if the failure happened
    /// while applying commands rather than validating or laying out.
    pub command_index: Option<usize>,
    /// Command name and leading payload, e.g. `Children(42, [43, 44`.
    pub command: Option<String>,
    /// Node the failure refers to.
    pub node: Option<u32>,
}

impl std::fmt::Display for ErrorContext {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        let mut parts = vec![];
        if let Some(index) = self.command_index {
            parts.push(match &self.command {
                Some(command) => format!("command #{index} {command}"),
                None => format!("command #{index}"),
            });
        }
        if let Some(node) = self.node {
            parts.push(format!("node {node}"));
        }
        if parts.is_empty() {
            Ok(())
        } else {
            write!(f, " [{}]", parts.join(", "))
        }
    }
}

thread_local! {
    static INDEX: Cell<Option<usize>> = const { Cell::new(None) };
    static NODE: Cell<Option<u32>> = const { Cell::new(None) };
    static COMMAND: RefCell<Option<String>> = const { RefCell::new(None) };
    static PANIC: RefCell<Option<String>> = const { RefCell::new(None) };
}

/// Clears context at the start of a flush.
pub(crate) fn reset() {
    INDEX.set(None);
    NODE.set(None);
    let _ = COMMAND.try_with(|c| c.try_borrow_mut().map(|mut c| *c = None));
}

/// Marks the command currently being applied. Called once per command; cheap.
#[inline]
pub(crate) fn command(index: usize) {
    INDEX.set(Some(index));
}

/// Commands are applied; later failures are batch-level validation or layout.
pub(crate) fn commands_done() {
    INDEX.set(None);
}

/// Records the node a failure refers to.
#[inline]
pub(crate) fn node(id: u32) {
    NODE.set(Some(id));
}

/// Captures a bounded summary of the failing command (error path only).
pub(crate) fn describe_command(commands: &[crate::protocol::Command<'_>]) {
    let Some(command) = INDEX.get().and_then(|index| commands.get(index)) else {
        return;
    };
    let mut summary = Bounded(String::new());
    let _ = write!(summary, "{command:?}");
    if NODE.get().is_none() {
        // `Name(id, ...` — the first field of node commands is the node ID.
        let id = summary.0.split_once('(').and_then(|(name, rest)| {
            (!matches!(name, "Viewport" | "RegisterFont"))
                .then(|| rest.split([',', ')']).next())
                .flatten()
                .and_then(|id| id.trim().parse().ok())
        });
        if let Some(id) = id {
            NODE.set(Some(id));
        }
    }
    let _ = COMMAND.try_with(|c| c.try_borrow_mut().map(|mut c| *c = Some(summary.0)));
}

/// Context of the most recent failure on this thread.
pub fn context() -> ErrorContext {
    ErrorContext {
        command_index: INDEX.try_with(Cell::get).ok().flatten(),
        command: COMMAND
            .try_with(|c| c.try_borrow().ok().and_then(|c| c.clone()))
            .ok()
            .flatten(),
        node: NODE.try_with(Cell::get).ok().flatten(),
    }
}

/// Description of the last panic captured by the hook on this thread.
pub(crate) fn take_panic() -> Option<String> {
    PANIC
        .try_with(|p| p.try_borrow_mut().ok().and_then(|mut p| p.take()))
        .ok()
        .flatten()
}

pub(crate) fn payload_message(payload: &(dyn std::any::Any + Send)) -> &str {
    payload
        .downcast_ref::<&str>()
        .copied()
        .or_else(|| payload.downcast_ref::<String>().map(String::as_str))
        .unwrap_or("non-string panic payload")
}

/// Installs (once per process) a panic hook that logs the message, source
/// location and current command/node context, then chains to the previous
/// hook (which prints a backtrace when `RUST_BACKTRACE` is set). Release
/// builds use `panic = "abort"`, so this line is the last thing written before
/// the OS crash report; symbolicate that report with the guide in
/// `docs/crash-symbolication.md`.
pub fn install_panic_hook() {
    static ONCE: Once = Once::new();
    ONCE.call_once(|| {
        let previous = std::panic::take_hook();
        std::panic::set_hook(Box::new(move |info| {
            let location = info.location().map_or_else(
                || "unknown location".to_owned(),
                |l| format!("{}:{}:{}", l.file(), l.line(), l.column()),
            );
            let thread = std::thread::current();
            let line = format!(
                "{} at {location} on thread '{}'{}",
                payload_message(info.payload()),
                thread.name().unwrap_or("<unnamed>"),
                context()
            );
            eprintln!("DotNative panic: {line}");
            let _ = PANIC.try_with(|p| p.try_borrow_mut().map(|mut p| *p = Some(line)));
            previous(info);
        }));
    });
}

/// `fmt::Write` sink that stops formatting after a small prefix so large
/// payloads (images, fonts, child lists) are never fully formatted.
struct Bounded(String);
impl Write for Bounded {
    fn write_str(&mut self, s: &str) -> std::fmt::Result {
        const LIMIT: usize = 96;
        let room = LIMIT.saturating_sub(self.0.len());
        if s.len() <= room {
            self.0.push_str(s);
            return Ok(());
        }
        let mut end = room;
        while !s.is_char_boundary(end) {
            end -= 1;
        }
        self.0.push_str(&s[..end]);
        self.0.push('…');
        Err(std::fmt::Error)
    }
}
