//! The laying-out half of a session. It runs on the app's thread, which is the main thread unless
//! the app has one of its own.
use super::{budget, jni_bridge::Bridge, measure::NativeMeasurer, on_main, presentation, M, VM};
use crate::engine::Scene;
use crate::{session, Engine, Error, Result};
use jni::{objects::JObject, JNIEnv};
use std::{cell::RefCell, collections::HashMap, rc::Rc};

/// What the app's thread keeps between commits.
struct Layout {
    bridge: Rc<Bridge>,
    /// The tree of the previous commit; the next one shares what did not change.
    scene: Scene,
}

thread_local! { static LAYOUT: RefCell<Option<Layout>> = const { RefCell::new(None) }; }

/// Creates the engine with its measurer. The calling thread owns the session from now on.
pub(super) fn initialize(env: &mut JNIEnv, host: &JObject) -> Result<()> {
    let bridge = Rc::new(Bridge::new(env, host)?);
    session::initialize(Box::new(NativeMeasurer {
        bridge: bridge.clone(),
        image_sizes: HashMap::new(),
    }))?;
    LAYOUT.with(|slot| {
        *slot.borrow_mut() = Some(Layout {
            bridge,
            scene: Scene::default(),
        });
    });
    Ok(())
}

/// Whether a commit is on the stack, so that the session cannot be released now.
pub(super) fn is_busy() -> bool {
    LAYOUT.with(|slot| slot.try_borrow_mut().is_err())
        || session::ENGINE.with(|slot| slot.try_borrow_mut().is_err())
}

/// Drops the engine and the class references of its measurer. Not while [`is_busy`].
pub(super) fn release() {
    LAYOUT.with(|slot| slot.borrow_mut().take());
    session::ENGINE.with(|slot| slot.borrow_mut().take());
}

/// Commits a batch and hands the result over to be shown.
pub(crate) fn flush(bytes: &[u8]) -> Result<()> {
    LAYOUT.with(|slot| {
        let mut slot = slot
            .try_borrow_mut()
            .map_err(|_| Error::Tree("reentrant layout"))?;
        let layout = slot
            .as_mut()
            .ok_or(Error::Tree("Android session not started"))?;
        session::with_engine(|engine| {
            session::commit(engine, bytes, budget::check_view_budget)?;
            layout.hand_over(engine).inspect_err(|_| {
                engine.invalidate_presentation();
            })
        })
    })
}

impl Layout {
    fn hand_over(&mut self, engine: &mut Engine) -> Result<()> {
        presentation::take_failure()?;
        let update = engine.take_scene_update(&self.scene)?;
        self.scene = update.scene.clone();
        if on_main() {
            return presentation::present(update);
        }
        if presentation::enqueue(update) {
            self.wake_main_thread()?;
        }
        Ok(())
    }

    fn wake_main_thread(&self) -> Result<()> {
        let vm = VM.get().ok_or(Error::Tree("Android VM unavailable"))?;
        let mut env = vm.get_env()?;
        self.bridge.host(&mut env, M::PostPresent, 0, &[])?;
        Ok(())
    }
}
