//! Shows committed trees. Everything here runs on the main thread, except for the hand-over from
//! an app that has a thread of its own.
use super::{accessibility, log, Registry, LOG_ERROR, REGISTRY, VM};
use crate::engine::{NodeTree, Scene, SceneUpdate};
use crate::session_state::Locked;
use crate::{Error, PresentDelta, Result};
use std::sync::atomic::{AtomicUsize, Ordering};

/// What was committed but not shown yet. A tree that is replaced before it was shown never is.
static WAITING: Locked<Option<SceneUpdate>> = Locked::new(None);
/// Why an earlier update could not be shown. The next commit reports it to the app.
static FAILURE: Locked<Option<Error>> = Locked::new(None);
/// Views kept for later rows after the last present; the view budget counts them.
static PARKED: AtomicUsize = AtomicUsize::new(0);

pub(super) fn parked_views() -> usize {
    PARKED.load(Ordering::Relaxed)
}

/// Adds an update to the waiting one. True when none was waiting, so the main thread must be woken.
pub(super) fn enqueue(update: SceneUpdate) -> bool {
    let mut waiting = WAITING.borrow_mut();
    if let Some(earlier) = waiting.as_mut() {
        earlier.merge(update);
        return false;
    }
    *waiting = Some(update);
    true
}

/// Shows what is waiting, if anything.
pub(super) fn present_waiting() {
    let update = WAITING.borrow_mut().take();
    if let Some(Err(error)) = update.map(present) {
        log(LOG_ERROR, &format!("presentation failed: {error}"));
        *FAILURE.borrow_mut() = Some(error);
    }
}

pub(super) fn take_failure() -> Result<()> {
    FAILURE.borrow_mut().take().map_or(Ok(()), Err)
}

/// Forgets what belongs to a session that ended.
pub(super) fn reset() {
    WAITING.borrow_mut().take();
    FAILURE.borrow_mut().take();
    PARKED.store(0, Ordering::Relaxed);
}

pub(super) fn present(update: SceneUpdate) -> Result<()> {
    REGISTRY.with(|slot| {
        slot.try_borrow_mut()
            .map_err(|_| Error::Tree("reentrant presenter"))?
            .as_mut()
            .ok_or(Error::Tree("presenter not initialized"))?
            .present(update)
    })
}

impl Registry {
    fn present(&mut self, update: SceneUpdate) -> Result<()> {
        let SceneUpdate {
            scene,
            delta,
            actions,
            requests,
        } = update;
        self.update_semantic(&scene, &delta);
        // Rows that left in this or an earlier commit may be reused by rows that
        // enter now. Computed once: the accessibility plan and the sync phases
        // share it.
        let recycling = self.pool.plan(&self.applied, &scene, &delta);
        let previous = recycling.previous(&self.applied);
        let plan = accessibility::plan(self, &scene, &delta, &recycling.transfers, &previous);
        self.sync(&scene, &delta, &recycling)?;
        PARKED.store(self.parked.len(), Ordering::Relaxed);
        accessibility::apply(self, &scene, plan, requests)?;
        if actions.is_empty() {
            return Ok(());
        }
        let vm = VM.get().ok_or(Error::Tree("Android VM unavailable"))?;
        self.run_actions(&mut vm.get_env()?, actions)
    }

    /// Keeps `semantic` in line with the committed tree (see `accessibility::plan`).
    fn update_semantic(&mut self, scene: &Scene, delta: &PresentDelta) {
        use crate::accessibility::has_semantics;
        if delta.full {
            self.semantic = scene
                .nodes()
                .filter(|(_, n)| has_semantics(n))
                .map(|(id, _)| id)
                .collect();
            return;
        }
        for id in &delta.removed {
            self.semantic.remove(id);
        }
        for id in delta.created.iter().chain(delta.changed.iter()) {
            if scene.node(*id).is_some_and(has_semantics) {
                self.semantic.insert(*id);
            } else {
                self.semantic.remove(id);
            }
        }
    }
}
