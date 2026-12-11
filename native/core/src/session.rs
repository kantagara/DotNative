//! The one engine per process: its owner thread, the commit marker and the
//! shared flush path every platform adapter runs through.

use crate::{diagnostics, protocol, protocol::Command, Engine, Error, Measure, Result};
use std::{cell::RefCell, sync::OnceLock, thread::LocalKey, thread::ThreadId};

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
            return Err(Error::Tree("session already initialized"));
        }
        *slot = Some(Engine::new(measure));
        Ok(())
    })
}
/// True when `error` says `initialize` already ran. Matches both the old
/// `Tree` value `initialize` still returns and `Error::AlreadyInitialized`.
// Used by the Android adapter from P11 on; until then it matches the old value itself.
#[allow(dead_code)]
pub(crate) fn is_already_initialized(error: &Error) -> bool {
    matches!(
        error,
        Error::AlreadyInitialized | Error::Tree("session already initialized")
    )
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

/// What a platform adapter adds around the shared flush: native work before
/// and after the engine commits a batch.
// Unused until the adapters (P9-P12 in docs/core-refactor-plan.md) implement it.
#[allow(dead_code)]
pub(crate) trait Presenter {
    /// Runs before commit with the already parsed batch; errors reject the batch.
    fn before_commit(&mut self, _engine: &Engine, _commands: &[Command<'_>]) -> Result<()> {
        Ok(())
    }
    /// Runs after a successful commit and layout report.
    fn present(&mut self, engine: &mut Engine) -> Result<()>;
}

/// The shared part of every adapter's flush: borrow the presenter and the
/// engine (re-entrant calls fail instead of panicking), parse, let the
/// presenter veto, commit, report layouts, then present.
// Unused until the adapters (P9-P12 in docs/core-refactor-plan.md) switch to it.
#[allow(dead_code)]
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
        ENGINE.with(|engine| {
            let mut engine = engine
                .try_borrow_mut()
                .map_err(|_| Error::Tree("reentrant engine"))?;
            let engine = engine.as_mut().ok_or(Error::Tree("missing engine"))?;
            {
                // TODO(wave 3): use Engine::parse + Engine::commit_parsed to avoid the second parse
                let commands = protocol::parse(bytes)?;
                presenter.before_commit(engine, &commands)?;
            }
            engine.flush(bytes)?;
            engine.report_layouts()?;
            presenter.present(engine)
        })
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::RequireNativeMeasure;

    fn batch(ops: &[(u8, Vec<u8>)]) -> Vec<u8> {
        let mut payload = Vec::new();
        for (op, p) in ops {
            payload.push(*op);
            payload.extend((p.len() as u32).to_le_bytes());
            payload.extend(p);
        }
        let mut b = b"DNTV".to_vec();
        b.extend(crate::protocol::PROTOCOL_VERSION.to_le_bytes());
        b.extend(16u16.to_le_bytes());
        b.extend(((16 + payload.len()) as u32).to_le_bytes());
        b.extend((ops.len() as u32).to_le_bytes());
        b.extend(payload);
        b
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

    #[derive(Default)]
    struct Fake {
        before: usize,
        presented: usize,
        veto: bool,
        reenter: Option<Result<()>>,
        reenter_bytes: Vec<u8>,
    }
    impl Presenter for Fake {
        fn before_commit(&mut self, _: &Engine, commands: &[Command<'_>]) -> Result<()> {
            assert!(!commands.is_empty());
            self.before += 1;
            if self.veto {
                return Err(Error::Tree("vetoed"));
            }
            Ok(())
        }
        fn present(&mut self, _: &mut Engine) -> Result<()> {
            self.presented += 1;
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
        assert_eq!((fake(|f| f.before), fake(|f| f.presented)), (1, 1));
        assert_eq!(width(), 200.);
        flush_with(&FAKE, &resize(120.)).unwrap();
        assert_eq!((fake(|f| f.before), fake(|f| f.presented)), (2, 2));
        assert_eq!(width(), 120.);
    }

    #[test]
    fn rejected_batch_leaves_engine_and_presenter_untouched() {
        setup();
        flush_with(&FAKE, &valid(200.)).unwrap();
        let mut garbage = resize(50.);
        garbage[0] = b'X'; // bad magic
        assert!(matches!(flush_with(&FAKE, &garbage), Err(Error::Wire(_))));
        assert_eq!((fake(|f| f.before), fake(|f| f.presented)), (1, 1));
        assert_eq!(width(), 200.);
    }

    #[test]
    fn before_commit_error_rejects_the_batch() {
        setup();
        flush_with(&FAKE, &valid(200.)).unwrap();
        fake(|f| f.veto = true);
        let error = flush_with(&FAKE, &resize(50.)).unwrap_err();
        assert!(matches!(error, Error::Tree("vetoed")));
        assert_eq!((fake(|f| f.before), fake(|f| f.presented)), (2, 1));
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
    fn already_initialized_helper_matches_old_and_new_values() {
        assert!(is_already_initialized(&Error::AlreadyInitialized));
        assert!(is_already_initialized(&Error::Tree(
            "session already initialized"
        )));
        assert!(!is_already_initialized(&Error::Tree("other")));
        assert_eq!(
            Error::AlreadyInitialized.to_string(),
            "session already initialized"
        );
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
