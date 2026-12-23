//! The pre-commit estimate of live native views (one `GlobalRef` each).
use super::{log, presentation, LOG_ERROR, MAX_ANDROID_VIEWS};
use crate::{protocol::Command, Engine, Error, Result};

/// Number of nodes in the committed subtree rooted at `id` (0 if absent).
fn subtree_size(e: &Engine, id: u32) -> usize {
    let mut stack = vec![id];
    let mut count = 0;
    while let Some(id) = stack.pop() {
        if let Some(node) = e.node(id) {
            count += 1;
            stack.extend(node.children.iter().copied());
        }
    }
    count
}
/// Rejects, before commit, a batch whose created nodes would push live native views
/// past `MAX_ANDROID_VIEWS`. Parked row views hold a `GlobalRef` too. Only walks
/// the commands when it could possibly matter.
pub(super) fn check_view_budget(e: &Engine, commands: &[Command<'_>]) -> Result<()> {
    let parked = presentation::parked_views();
    // Every created node is one command.
    let max_creates = commands.len();
    if e.node_count() + parked + max_creates <= MAX_ANDROID_VIEWS {
        return Ok(());
    }
    let mut projected = e.node_count() + parked;
    for command in commands {
        match command {
            Command::Create(..) => projected += 1,
            Command::Delete(id) => projected = projected.saturating_sub(subtree_size(e, *id)),
            _ => {}
        }
    }
    if projected > MAX_ANDROID_VIEWS {
        log(
            LOG_ERROR,
            &format!(
                "batch rejected: {projected} native views would exceed the Android limit of {MAX_ANDROID_VIEWS} (ART global reference table); virtualize long lists"
            ),
        );
        return Err(Error::Tree(
            "Android native view limit (40000) exceeded; virtualize long lists",
        ));
    }
    Ok(())
}
