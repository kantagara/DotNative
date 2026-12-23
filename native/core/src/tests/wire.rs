use super::*;

#[test]
fn malformed_batches_leave_committed_state_untouched() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    for b in [
        BatchBuilder::default().children(1, &[2, 2]).finish(),
        BatchBuilder::default().children(1, &[1]).finish(),
        BatchBuilder::default().children(1, &[999]).finish(),
        BatchBuilder::default().create(4, 1).finish(),
        BatchBuilder::default().delete(2).finish(),
        BatchBuilder::default().text(1, "no").finish(),
        BatchBuilder::default().children(2, &[3]).finish(),
        BatchBuilder::default().create(2, 2).finish(),
        BatchBuilder::default().padding(1, f32::NAN).finish(),
        BatchBuilder::default().viewport(f32::INFINITY, 0.).finish(),
        BatchBuilder::default().op(99, &[0; 4]).finish(),
    ] {
        assert!(e.flush(&b).is_err());
        assert_eq!(e.node_count(), 3);
        assert_eq!(e.frame(2).unwrap().y, 10.);
    }
}
#[test]
fn truncation_and_corrupt_lengths_never_panic() {
    let bytes = initial();
    for end in 0..bytes.len() {
        assert!(parse(&bytes[..end]).is_err());
    }
    let mut corrupt = bytes.clone();
    corrupt[12..16].copy_from_slice(&u32::MAX.to_le_bytes());
    assert!(parse(&corrupt).is_err());
    let mut corrupt = bytes.clone();
    corrupt[17..21].copy_from_slice(&u32::MAX.to_le_bytes());
    assert!(parse(&corrupt).is_err());
    let mut invalid = BatchBuilder::default().text(1, "x").finish();
    *invalid.last_mut().unwrap() = 255;
    assert!(parse(&invalid).is_err());
    let mut rng = 123u32;
    for _ in 0..5000 {
        let mut b = bytes.clone();
        rng = rng.wrapping_mul(1664525).wrapping_add(1013904223);
        let index = rng as usize % b.len();
        b[index] ^= (rng >> 24) as u8;
        let mut e = engine();
        let _ = e.flush(&b);
    }
}
#[test]
fn platform_view_type_is_stored_and_rejected() {
    let mut session = engine();
    session
        .flush(
            &BatchBuilder::default()
                .viewport(200., 100.)
                .create(1, 16)
                .view_type(1, "webview")
                .root(1)
                .finish(),
        )
        .unwrap();
    assert_eq!(&*session.node(1).unwrap().platform_view, "webview");
    let mut fresh = engine();
    fresh.flush(&initial()).unwrap();
    assert!(fresh
        .flush(&BatchBuilder::default().view_type(2, "webview").finish())
        .is_err());
    assert_eq!(&*fresh.node(2).unwrap().text, "é\0🙂");
    assert!(parse(
        &BatchBuilder::default()
            .create(1, 16)
            .view_type(1, "no spaces")
            .root(1)
            .finish()
    )
    .is_err());
}
/// A new export needs a new version, so that a package never calls a core without it.
/// When this fails, raise the version on both sides as docs/protocol.md describes.
#[test]
fn exported_functions_belong_to_this_protocol_version() {
    let header = include_str!("../../include/dotnative_core.h");
    let exports: std::collections::BTreeSet<_> = header
        .split(|c: char| !c.is_ascii_alphanumeric() && c != '_' && c != '(')
        .filter_map(|word| word.split_once('('))
        .map(|(name, _)| name)
        .filter(|name| name.starts_with("dotnative_"))
        .collect();
    assert_eq!((crate::protocol::PROTOCOL_VERSION, exports.len()), (4, 37));
}
#[test]
fn protocol_versions_are_accepted_in_range_and_rejected_clearly() {
    use crate::protocol::{
        dotnative_min_protocol_version, dotnative_protocol_version, MIN_PROTOCOL_VERSION,
        PROTOCOL_VERSION, VERSION_TOO_NEW, VERSION_TOO_OLD,
    };
    assert_eq!(dotnative_protocol_version(), u32::from(PROTOCOL_VERSION));
    assert_eq!(
        dotnative_min_protocol_version(),
        u32::from(MIN_PROTOCOL_VERSION)
    );
    let range = format!("accepts {MIN_PROTOCOL_VERSION}..={PROTOCOL_VERSION}");
    assert!(VERSION_TOO_NEW.contains(&range) && VERSION_TOO_OLD.contains(&range));
    let mut batch = BatchBuilder::default();
    batch.viewport(100., 100.).create(1, 1).root(1);
    for version in MIN_PROTOCOL_VERSION..=PROTOCOL_VERSION {
        assert!(parse(&batch.finish_with_version(version)).is_ok());
    }
    match parse(&batch.finish_with_version(PROTOCOL_VERSION + 1)) {
        Err(Error::Wire(message)) => assert_eq!(message, VERSION_TOO_NEW),
        other => panic!("expected version error, got {other:?}"),
    }
    match parse(&batch.finish_with_version(MIN_PROTOCOL_VERSION - 1)) {
        Err(Error::Wire(message)) => assert_eq!(message, VERSION_TOO_OLD),
        other => panic!("expected version error, got {other:?}"),
    }
    let mut bad_magic = batch.finish();
    bad_magic[0] = b'X';
    assert!(parse(&bad_magic).is_err());
    let mut bad_header = batch.finish();
    bad_header[6] = 20;
    assert!(parse(&bad_header).is_err());
}
