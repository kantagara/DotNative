//! The one engine per process: its owner thread, the commit marker and the
//! shared flush path every platform adapter runs through.

#[cfg(any(test, not(target_os = "android")))]
use crate::PresentDelta;
use crate::{diagnostics, protocol::Command, Engine, Error, Measure, Result};
#[cfg(any(test, not(target_os = "android")))]
use std::thread::LocalKey;
use std::{cell::RefCell, sync::OnceLock, thread::ThreadId};

static OWNER: OnceLock<ThreadId> = OnceLock::new();
thread_local! { pub(crate) static ENGINE: RefCell<Option<Engine>> = const { RefCell::new(None) }; }

/// Runner calls this once on the OS main thread, before the first C# flush.
/// On iOS use platform::ios::initialize to install both measurer and registry.
pub fn initialize(measure: Box<dyn Measure>) -> Result<()> {
    diagnostics::install_panic_hook();
    claim_owner()?;
    ENGINE.with(|slot| {
        let mut slot = slot
            .try_borrow_mut()
            .map_err(|_| Error::Tree("reentrant engine access"))?;
        if slot.is_some() {
            return Err(Error::AlreadyInitialized);
        }
        *slot = Some(Engine::new(measure));
        Ok(())
    })
}
/// True when `error` says `initialize` already ran (`Error::AlreadyInitialized`).
// Only the Android adapter calls it (and the unit tests).
#[cfg(any(test, target_os = "android"))]
pub(crate) fn is_already_initialized(error: &Error) -> bool {
    matches!(error, Error::AlreadyInitialized)
}
/// Verifies the caller is the engine's owner thread. On Android the owner is the
/// thread that ran `initialize` (`claim_owner`); a call before that fails instead
/// of letting an arbitrary thread become the owner. Other targets claim lazily.
pub(crate) fn bind_thread() -> Result<()> {
    bind(!cfg!(target_os = "android"))
}
/// Records the calling thread as the owner. Called once by `initialize`.
pub(crate) fn claim_owner() -> Result<()> {
    bind(true)
}
fn bind(claim: bool) -> Result<()> {
    // Unit tests run on many harness threads, each with its own thread-local
    // ENGINE; the process-wide owner only guards real hosts.
    if cfg!(test) {
        #[cfg(test)]
        if FOREIGN_THREAD.with(std::cell::Cell::get) {
            return Err(Error::Tree("engine accessed from another thread"));
        }
        return Ok(());
    }
    #[cfg(any(target_os = "ios", target_os = "macos"))]
    if objc2::MainThreadMarker::new().is_none() {
        return Err(Error::Tree("UIKit requires the OS main thread"));
    }
    check_owner(&OWNER, std::thread::current().id(), claim)
}
fn check_owner(owner: &OnceLock<ThreadId>, current: ThreadId, claim: bool) -> Result<()> {
    let owner = if claim {
        *owner.get_or_init(|| current)
    } else {
        *owner
            .get()
            .ok_or(Error::Tree("engine accessed before initialize"))?
    };
    if owner == current {
        Ok(())
    } else {
        Err(Error::Tree("engine accessed from another thread"))
    }
}
#[cfg(test)]
thread_local! { static FOREIGN_THREAD: std::cell::Cell<bool> = const { std::cell::Cell::new(false) }; }
/// Test hook: makes `bind_thread` fail on this thread, as if another thread owned the engine.
#[cfg(test)]
pub(crate) struct ForeignThread;
#[cfg(test)]
impl ForeignThread {
    pub(crate) fn enter() -> Self {
        FOREIGN_THREAD.with(|f| f.set(true));
        Self
    }
}
#[cfg(test)]
impl Drop for ForeignThread {
    fn drop(&mut self) {
        FOREIGN_THREAD.with(|f| f.set(false));
    }
}

thread_local! {
    static COMMITTED: std::cell::Cell<bool> = const { std::cell::Cell::new(false) };
}
/// Called by the engine when a batch replaces the committed model. Errors raised
/// before this point leave engine and native views exactly as they were.
pub(crate) fn mark_committed() {
    COMMITTED.with(|c| c.set(true));
}
/// Clears the commit marker; the flush entry point calls this before each batch.
pub(crate) fn reset_committed() {
    COMMITTED.with(|c| c.set(false));
}
/// Whether the current batch reached the commit point.
pub(crate) fn is_committed() -> bool {
    COMMITTED.with(|c| c.get())
}

/// The native work of a platform adapter that presents on the engine's thread.
#[cfg(any(test, not(target_os = "android")))]
pub(crate) trait Presenter {
    /// Runs after a successful commit and layout report. `delta` is what changed
    /// since the previous successful present. An error makes the next delta full.
    fn present(&mut self, engine: &mut Engine, delta: &PresentDelta) -> Result<()>;
}

/// Lends the engine; a re-entrant call fails instead of panicking.
pub(crate) fn with_engine<T>(run: impl FnOnce(&mut Engine) -> Result<T>) -> Result<T> {
    ENGINE.with(|engine| {
        let mut engine = engine
            .try_borrow_mut()
            .map_err(|_| Error::Tree("reentrant engine"))?;
        run(engine.as_mut().ok_or(Error::Tree("missing engine"))?)
    })
}

/// Parses a batch, lets `check` veto it, commits it and reports the new layouts.
pub(crate) fn commit(
    engine: &mut Engine,
    bytes: &[u8],
    check: impl FnOnce(&Engine, &[Command<'_>]) -> Result<()>,
) -> Result<()> {
    let commands = Engine::parse(bytes)?;
    check(engine, &commands)?;
    engine.commit_parsed(&commands)?;
    engine.report_layouts()
}

/// The flush of such an adapter: borrow the presenter and the engine (re-entrant calls fail
/// instead of panicking), commit, then present.
#[cfg(any(test, not(target_os = "android")))]
pub(crate) fn flush_with<P: Presenter>(
    slot: &'static LocalKey<RefCell<Option<P>>>,
    bytes: &[u8],
) -> Result<()> {
    slot.with(|presenter| {
        let mut presenter = presenter
            .try_borrow_mut()
            .map_err(|_| Error::Tree("reentrant presenter"))?;
        let presenter = presenter
            .as_mut()
            .ok_or(Error::Tree("presenter not initialized"))?;
        with_engine(|engine| {
            commit(engine, bytes, |_, _| Ok(()))?;
            let delta = engine.take_present_delta();
            presenter.present(engine, &delta).inspect_err(|_| {
                engine.invalidate_presentation();
            })
        })
    })
}

#[cfg(test)]
#[allow(
    clippy::unwrap_used,
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss
)]
mod tests {
    use super::*;
    use crate::testing::BatchBuilder;
    use crate::RequireNativeMeasure;

    fn batch(ops: &[(u8, Vec<u8>)]) -> Vec<u8> {
        let mut batch = BatchBuilder::default();
        for (op, payload) in ops {
            batch.op(*op, payload);
        }
        batch.finish()
    }
    /// viewport `width` x 100 with one container (id 1) as root.
    fn valid(width: f32) -> Vec<u8> {
        let mut viewport = width.to_le_bytes().to_vec();
        viewport.extend(100f32.to_le_bytes());
        let mut create = 1u32.to_le_bytes().to_vec();
        create.push(1);
        batch(&[(7, viewport), (1, create), (5, 1u32.to_le_bytes().to_vec())])
    }

    /// Only a new viewport; ids are not reused, so later batches never create again.
    fn resize(width: f32) -> Vec<u8> {
        let mut viewport = width.to_le_bytes().to_vec();
        viewport.extend(100f32.to_le_bytes());
        batch(&[(7, viewport)])
    }

    /// Adds container 2 under root 1.
    fn add_child() -> Vec<u8> {
        let mut b = BatchBuilder::default();
        b.create(2, 1).children(1, &[2]);
        b.finish()
    }

    #[derive(Default)]
    struct Fake {
        presented: usize,
        reenter: Option<Result<()>>,
        reenter_bytes: Vec<u8>,
        fail: bool,
        deltas: Vec<PresentDelta>,
    }
    impl Presenter for Fake {
        fn present(&mut self, _: &mut Engine, delta: &PresentDelta) -> Result<()> {
            self.presented += 1;
            self.deltas.push(delta.clone());
            if self.fail {
                return Err(Error::Tree("present failed"));
            }
            if !self.reenter_bytes.is_empty() {
                // The presenter slot is borrowed here: a nested flush must fail cleanly.
                let bytes = std::mem::take(&mut self.reenter_bytes);
                self.reenter = Some(flush_with(&FAKE, &bytes));
            }
            Ok(())
        }
    }
    thread_local! { static FAKE: RefCell<Option<Fake>> = const { RefCell::new(None) }; }

    fn setup() {
        FAKE.with(|f| *f.borrow_mut() = Some(Fake::default()));
        ENGINE.with(|e| *e.borrow_mut() = Some(Engine::new(Box::new(RequireNativeMeasure))));
    }
    fn fake<T>(f: impl FnOnce(&mut Fake) -> T) -> T {
        FAKE.with(|p| f(p.borrow_mut().as_mut().unwrap()))
    }
    fn width() -> f32 {
        ENGINE.with(|e| e.borrow().as_ref().unwrap().frame(1).unwrap().width)
    }

    #[test]
    fn present_runs_once_per_successful_flush() {
        setup();
        flush_with(&FAKE, &valid(200.)).unwrap();
        assert_eq!(fake(|f| f.presented), 1);
        assert_eq!(width(), 200.);
        flush_with(&FAKE, &resize(120.)).unwrap();
        assert_eq!(fake(|f| f.presented), 2);
        assert_eq!(width(), 120.);
    }

    #[test]
    fn present_receives_a_full_delta_first_and_a_small_one_after() {
        setup();
        flush_with(&FAKE, &valid(200.)).unwrap();
        flush_with(&FAKE, &resize(120.)).unwrap();
        let deltas = fake(|f| f.deltas.clone());
        assert!(deltas[0].full);
        // A viewport change alters the layout context, so it is full too.
        assert!(deltas[1].full);
        flush_with(&FAKE, &add_child()).unwrap();
        let delta = fake(|f| f.deltas[2].clone());
        assert!(!delta.full);
        assert_eq!(delta.created, [2].into_iter().collect());
    }

    #[test]
    fn failing_present_makes_the_next_delta_full() {
        setup();
        flush_with(&FAKE, &valid(200.)).unwrap();
        fake(|f| f.fail = true);
        assert!(flush_with(&FAKE, &add_child()).is_err());
        assert!(!fake(|f| f.deltas[1].full));
        fake(|f| f.fail = false);
        flush_with(&FAKE, &resize(200.)).unwrap();
        assert!(fake(|f| f.deltas[2].full));
        flush_with(&FAKE, &resize(200.)).unwrap();
        assert!(!fake(|f| f.deltas[3].full));
    }

    #[test]
    fn rejected_batch_leaves_engine_and_presenter_untouched() {
        setup();
        flush_with(&FAKE, &valid(200.)).unwrap();
        let mut garbage = resize(50.);
        garbage[0] = b'X'; // bad magic
        assert!(matches!(flush_with(&FAKE, &garbage), Err(Error::Wire(_))));
        assert_eq!(fake(|f| f.presented), 1);
        assert_eq!(width(), 200.);
    }

    #[test]
    fn a_failed_check_rejects_the_batch() {
        setup();
        flush_with(&FAKE, &valid(200.)).unwrap();
        reset_committed();
        let error = with_engine(|engine| {
            commit(engine, &resize(50.), |_, commands| {
                assert!(!commands.is_empty());
                Err(Error::Tree("vetoed"))
            })
        });
        assert!(matches!(error, Err(Error::Tree("vetoed"))));
        assert!(!is_committed());
        assert_eq!(width(), 200.);
    }

    #[test]
    fn reentrant_flush_returns_a_tree_error() {
        setup();
        fake(|f| f.reenter_bytes = resize(60.));
        flush_with(&FAKE, &valid(200.)).unwrap();
        match fake(|f| f.reenter.take()).unwrap() {
            Err(Error::Tree(message)) => assert!(message.starts_with("reentrant")),
            other => panic!("expected reentrant error, got {other:?}"),
        }
        assert_eq!(fake(|f| f.presented), 1);
        assert_eq!(width(), 200.);
    }

    #[test]
    fn missing_presenter_or_engine_is_an_error_not_a_panic() {
        FAKE.with(|f| *f.borrow_mut() = None);
        assert!(flush_with(&FAKE, &valid(10.)).is_err());
        setup();
        ENGINE.with(|e| *e.borrow_mut() = None);
        assert!(matches!(
            flush_with(&FAKE, &valid(10.)),
            Err(Error::Tree("missing engine"))
        ));
    }

    #[test]
    fn second_initialize_reports_already_initialized() {
        ENGINE.with(|e| *e.borrow_mut() = None);
        initialize(Box::new(RequireNativeMeasure)).unwrap();
        let error = initialize(Box::new(RequireNativeMeasure)).unwrap_err();
        assert!(matches!(error, Error::AlreadyInitialized));
        assert!(is_already_initialized(&error));
        assert!(!is_already_initialized(&Error::Tree("other")));
        assert_eq!(error.to_string(), "session already initialized");
        ENGINE.with(|e| *e.borrow_mut() = None);
    }

    #[test]
    fn owner_is_claimed_only_when_allowed_and_other_threads_are_rejected() {
        let owner = OnceLock::new();
        let here = std::thread::current().id();
        assert!(check_owner(&owner, here, false).is_err()); // no owner yet: no claim
        assert!(owner.get().is_none());
        assert!(check_owner(&owner, here, true).is_ok()); // initialize claims
        assert!(check_owner(&owner, here, false).is_ok());
        let other = std::thread::spawn(|| std::thread::current().id())
            .join()
            .unwrap();
        assert!(check_owner(&owner, other, false).is_err());
        assert!(check_owner(&owner, other, true).is_err());
        assert_eq!(owner.get(), Some(&here));
    }
}
