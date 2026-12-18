// Test code: unwrap on known-good fixtures and small literal casts.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
use super::*;

#[test]
fn gesture_changes_coalesce_and_phases_survive_shedding() {
    EVENTS.with(|q| q.borrow_mut().clear());
    BINDINGS.with(|b| *b.borrow_mut() = Bindings::default());
    emit(9, 42, 1., "0,0,0,0,1,1".into());
    for i in 0..500 {
        emit(9, 42, 2., format!("{i},0,0,0,1,1"));
        emit(5, 1, 0., String::new());
    }
    emit(9, 42, 3., "499,0,0,0,1,1".into());
    emit(9, 42, 1., "0,0,0,0,1,1".into());
    emit(9, 42, 2., "7,0,0,0,1,1".into());
    emit(9, 43, 2., "2,0,1,1".into());
    emit(9, 42, 2., "8,0,0,0,1,1".into());
    let pan: Vec<_> = EVENTS.with(|q| {
        q.borrow()
            .iter()
            .filter(|e| e.id == 9)
            .map(|e| (e.kind, e.value, e.text.clone()))
            .collect()
    });
    assert_eq!(
        pan,
        vec![
            (42, 1., "0,0,0,0,1,1".into()),
            (42, 2., "499,0,0,0,1,1".into()),
            (42, 3., "499,0,0,0,1,1".into()),
            (42, 1., "0,0,0,0,1,1".into()),
            (42, 2., "8,0,0,0,1,1".into()),
            (43, 2., "2,0,1,1".into()),
        ]
    );
    // Flood the queue: began/ended and discrete gestures are never shed.
    for _ in 0..2 * MAX_QUEUED_EVENTS {
        emit(5, 1, 0., String::new());
    }
    emit(9, 46, -1., String::new());
    for _ in 0..2 * MAX_QUEUED_EVENTS {
        emit(5, 1, 0., String::new());
    }
    let kept: Vec<_> = EVENTS.with(|q| {
        q.borrow()
            .iter()
            .filter(|e| e.id == 9)
            .map(|e| (e.kind, e.value))
            .collect()
    });
    assert_eq!(kept, vec![(42, 1.), (42, 3.), (42, 1.), (46, -1.)]);
    EVENTS.with(|q| q.borrow_mut().clear());
}
