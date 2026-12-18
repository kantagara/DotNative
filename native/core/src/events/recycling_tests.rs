// Test code: unwrap on known-good fixtures and small literal casts.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
#[test]
fn rebind_preserves_queued_identity_and_releases_aliases() {
    use super::*;
    EVENTS.with(|q| q.borrow_mut().clear());
    BINDINGS.with(|b| *b.borrow_mut() = Bindings::default());
    emit(101, 1, 0., String::new());
    rebind(101, 201);
    emit(101, 1, 0., String::new());
    rebind(201, 301);
    emit(101, 1, 0., String::new());
    assert_eq!(take_for_test().unwrap().0, 101);
    assert_eq!(take_for_test().unwrap().0, 201);
    assert_eq!(take_for_test().unwrap().0, 301);
    emit(101, 7, 1., String::new());
    assert!(is_interacting(301));
    emit(101, 7, 0., String::new());
    assert!(!is_interacting(301));
    retain_bindings(|_| false);
    BINDINGS.with(|b| {
        let b = b.borrow();
        assert!(b.physical.is_empty() && b.logical.is_empty() && b.interacting.is_empty());
    });
    EVENTS.with(|q| q.borrow_mut().clear());
}
