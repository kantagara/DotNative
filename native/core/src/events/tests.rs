// Test code: unwrap on known-good fixtures and small literal casts.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
#[test]
fn activation_export_retains_launch_and_rejects_invalid_input() {
    super::EVENTS.with(|q| q.borrow_mut().clear());
    let link = "https://example.test/game/1".as_bytes();
    // SAFETY: `link` is a live slice and `link.len()` its length; the null call has length 1 and the
    //         oversized call has length 16385, both rejected by `borrow_bytes` before any read.
    unsafe {
        super::dotnative_open_activation(20, link.as_ptr(), link.len());
        super::dotnative_open_activation(1, link.as_ptr(), link.len());
        super::dotnative_open_activation(21, std::ptr::null(), 1);
        super::dotnative_open_activation(21, link.as_ptr(), 16385);
    }
    assert_eq!(
        super::take_for_test(),
        Some((0, 20, 0., String::from_utf8(link.to_vec()).unwrap()))
    );
    assert!(super::take_for_test().is_none());
}

#[test]
fn off_thread_activation_is_rejected_and_queues_nothing() {
    super::EVENTS.with(|q| q.borrow_mut().clear());
    let link = b"https://example.test/x";
    {
        let _foreign = crate::ForeignThread::enter();
        // SAFETY: `link` is a live slice and `link.len()` its length; the call is dropped as off-thread.
        unsafe { super::dotnative_open_activation(20, link.as_ptr(), link.len()) };
    }
    assert!(super::take_for_test().is_none());
    let dangling = std::ptr::NonNull::<u8>::dangling().as_ptr();
    // SAFETY: 16385 exceeds the 16384-byte cap and is rejected before the dangling pointer is read.
    unsafe { super::dotnative_open_activation(20, dangling, 16385) };
    assert!(super::take_for_test().is_none());
    // SAFETY: `link` is a live slice and `link.len()` its length.
    unsafe { super::dotnative_open_activation(20, link.as_ptr(), link.len()) };
    assert!(super::take_for_test().is_some());
}

#[test]
fn text_changes_coalesce_only_when_adjacent() {
    super::EVENTS.with(|q| q.borrow_mut().clear());
    super::emit(3, 2, 0., "a".into());
    super::emit(3, 2, 0., "ab".into());
    super::emit(9, 1, 0., String::new());
    super::emit(3, 2, 0., "abc".into());
    assert_eq!(super::take_for_test(), Some((3, 2, 0., "ab".into())));
    assert_eq!(super::take_for_test(), Some((9, 1, 0., String::new())));
    assert_eq!(super::take_for_test(), Some((3, 2, 0., "abc".into())));
    assert!(super::take_for_test().is_none());
}

#[test]
fn full_queue_sheds_oldest_lossy_event_instead_of_aborting() {
    super::EVENTS.with(|q| q.borrow_mut().clear());
    let before = super::dropped_for_test();
    super::emit(1, 5, 0., String::new());
    for i in 0..2000u32 {
        super::emit(2 + i, 1, 0., String::new());
    }
    assert_eq!(
        super::dropped_for_test() - before,
        2001 - super::MAX_QUEUED_EVENTS as u64
    );
    assert_eq!(super::take_for_test().map(|e| e.1), Some(5));
    super::emit(1, 2, f32::NAN, String::new());
    super::EVENTS.with(|q| assert_eq!(q.borrow().len(), super::MAX_QUEUED_EVENTS - 1));
    super::EVENTS.with(|q| q.borrow_mut().clear());
}

#[test]
fn scroll_events_coalesce_without_reordering_other_input() {
    super::EVENTS.with(|q| q.borrow_mut().clear());
    super::emit(4, 10, 1., "0:400".into());
    super::emit(5, 1, 0., String::new());
    for i in 0..10000 {
        super::emit(4, 10, i as f32, "0:400".into());
    }
    super::EVENTS.with(|q| {
        let mut q = q.borrow_mut();
        assert_eq!(q.len(), 2);
        assert_eq!(q.pop_front().unwrap().id, 5);
        assert_eq!(q.pop_front().unwrap().value, 9999.);
    });
}
#[test]
fn typed_events_preserve_order_and_text() {
    super::enqueue(3);
    super::emit(7, 2, 0., "Živeli 🙂".into());
    super::EVENTS.with(|q| {
        let mut q = q.borrow_mut();
        assert_eq!(q.pop_front().unwrap().id, 3);
        assert_eq!(q.pop_front().unwrap().text, "Živeli 🙂");
        assert!(q.is_empty());
    });
}
