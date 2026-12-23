//! State that belongs to the running UI session.
//!
//! Android can lay out on another thread than the one that shows the views, and both use this
//! state, so there it sits behind a lock. Elsewhere one thread does everything, and every thread
//! has a value of its own (which also keeps parallel tests apart).

/// Declares session state that is used through `NAME.with(|cell| cell.borrow_mut())`.
macro_rules! session_state {
    ($(#[$meta:meta])* $visibility:vis static $name:ident: $type:ty = $init:expr;) => {
        $(#[$meta])*
        #[cfg(target_os = "android")]
        $visibility static $name: $crate::session_state::Locked<$type> =
            $crate::session_state::Locked::new($init);
        #[cfg(not(target_os = "android"))]
        thread_local! {
            $(#[$meta])*
            $visibility static $name: std::cell::RefCell<$type> =
                const { std::cell::RefCell::new($init) };
        }
    };
}
pub(crate) use session_state;

/// A lock with the interface of a thread-local `RefCell`.
#[cfg(any(test, target_os = "android"))]
pub(crate) struct Locked<T>(std::sync::Mutex<T>);

#[cfg(any(test, target_os = "android"))]
impl<T> Locked<T> {
    pub(crate) const fn new(value: T) -> Self {
        Self(std::sync::Mutex::new(value))
    }
    pub(crate) fn with<R>(&self, use_cell: impl FnOnce(&Self) -> R) -> R {
        use_cell(self)
    }
    pub(crate) fn borrow(&self) -> std::sync::MutexGuard<'_, T> {
        self.borrow_mut()
    }
    /// A panic while the lock was held must not wedge every later use.
    pub(crate) fn borrow_mut(&self) -> std::sync::MutexGuard<'_, T> {
        self.0
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
    }
}

#[cfg(test)]
mod tests {
    use super::Locked;

    #[test]
    fn a_value_written_on_one_thread_is_read_on_another() {
        static VALUE: Locked<u32> = Locked::new(1);
        std::thread::spawn(|| VALUE.with(|value| *value.borrow_mut() = 2))
            .join()
            .expect("the writer does not panic");
        assert_eq!(VALUE.with(|value| *value.borrow()), 2);
    }
}
