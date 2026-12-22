// Test code: unwrap on known-good fixtures and small literal casts.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
use super::*;

fn record(opcode: u8, body: &[u8]) -> Vec<u8> {
    let mut out = 7u32.to_le_bytes().to_vec();
    out.extend_from_slice(body);
    let _ = opcode;
    out
}

fn gestures(mask: u8, taps: u8, press: f32, axis: u8, swipe: u8, flags: u8) -> Vec<u8> {
    let mut body = vec![mask, taps];
    body.extend_from_slice(&press.to_le_bytes());
    body.extend_from_slice(&[axis, swipe, flags]);
    record(60, &body)
}

#[test]
fn gesture_payload_validation() {
    let Ok((7, Payload::Gestures(g))) = parse(60, &gestures(63, 2, 0.8, 1, 3, 1)) else {
        panic!("valid gestures rejected");
    };
    assert_eq!(
        (g.mask, g.tap_count, g.pan_axis, g.swipe, g.flags),
        (63, 2, 1, 3, 1)
    );
    assert!(parse(60, &gestures(0, 1, 0.5, 0, 0, 0)).is_ok());
    assert!(parse(60, &gestures(64, 1, 0.5, 0, 0, 0)).is_ok());
    for bad in [
        gestures(128, 1, 0.5, 0, 0, 0),
        gestures(1, 0, 0.5, 0, 0, 0),
        gestures(1, 4, 0.5, 0, 0, 0),
        gestures(2, 1, 0.05, 0, 0, 0),
        gestures(2, 1, f32::NAN, 0, 0, 0),
        gestures(4, 1, 0.5, 3, 0, 0),
        gestures(32, 1, 0.5, 0, 0, 0),
        gestures(1, 1, 0.5, 0, 1, 0),
        gestures(32, 1, 0.5, 0, 16, 0),
        gestures(4, 1, 0.5, 0, 0, 2),
    ] {
        assert!(parse(60, &bad).is_err());
    }
    let mut long = gestures(1, 1, 0.5, 0, 0, 0);
    long.push(0);
    assert!(parse(60, &long).is_err());
    assert!(parse(60, &long[..long.len() - 2]).is_err());
    assert!(parse(60, &[0, 0, 0, 0, 1, 1, 0, 0, 0, 63, 0, 0, 0]).is_err());
}

#[test]
fn refresh_and_swipe_payload_validation() {
    let refresh = |enabled: u8, refreshing: u8| {
        let mut body = vec![enabled, refreshing];
        body.extend_from_slice(&9u32.to_le_bytes());
        record(61, &body)
    };
    assert!(matches!(
        parse(61, &refresh(1, 1)),
        Ok((
            _,
            Payload::Refresh(Refresh {
                enabled: true,
                refreshing: true,
                revision: 9
            })
        ))
    ));
    assert!(parse(61, &refresh(0, 1)).is_err());
    assert!(parse(61, &refresh(2, 0)).is_err());

    let action = |destructive: u8, title: &str| {
        let mut out = vec![destructive, 255, 0, 0, 255, 255, 255, 255, 255];
        out.extend_from_slice(&(title.len() as u32).to_le_bytes());
        out.extend_from_slice(title.as_bytes());
        out
    };
    let mut body = vec![1, 2];
    body.extend(action(0, "Pin"));
    body.extend(action(1, "Delete"));
    body.extend(action(0, "Flag"));
    let Ok((_, Payload::SwipeActions(actions))) = parse(62, &record(62, &body)) else {
        panic!("valid swipe actions rejected");
    };
    assert_eq!(actions.leading.len(), 1);
    assert_eq!(&*actions.trailing[0].title, "Delete");
    assert!(actions.trailing[0].destructive);
    assert!(parse(62, &record(62, &[0, 0])).is_ok());
    assert!(parse(62, &record(62, &[4, 0])).is_err());
    for bad in [action(2, "x"), action(0, " "), action(0, "")] {
        let mut body = vec![0, 1];
        body.extend(bad);
        assert!(parse(62, &record(62, &body)).is_err());
    }
    let mut invalid = vec![0, 1];
    invalid.extend(action(0, "ab"));
    let last = invalid.len() - 1;
    invalid[last] = 0xff;
    assert!(parse(62, &record(62, &invalid)).is_err());
}

#[test]
fn swipe_classification_and_settling() {
    assert_eq!(swipe_direction(80., 5., 900., 10., 15), 1);
    assert_eq!(swipe_direction(-80., 5., -900., 10., 15), 2);
    assert_eq!(swipe_direction(3., -90., 0., -900., 15), 4);
    assert_eq!(swipe_direction(3., 90., 0., 900., 4), 0);
    assert_eq!(swipe_direction(80., 5., 100., 0., 15), 0);
    let actions = SwipeActions {
        leading: vec![],
        trailing: vec![SwipeAction {
            title: Arc::from("Delete"),
            background: [255, 0, 0, 255],
            foreground: [255; 4],
            destructive: true,
        }],
    };
    assert_eq!(
        settle_swipe(-50., 0., 300., 0., 80., &actions),
        (-80., None)
    );
    assert_eq!(settle_swipe(-30., 0., 300., 0., 80., &actions), (0., None));
    assert_eq!(
        settle_swipe(-250., 0., 300., 0., 80., &actions),
        (0., Some(TRAILING))
    );
    assert_eq!(settle_swipe(40., 0., 300., 0., 80., &actions), (0., None));
    assert_eq!(clamp_swipe(30., 300., 0., 80.), 0.);
    assert!(clamp_swipe(-200., 300., 0., 80.) > -200.);
    assert_eq!(text(&[1.5, -0., 2.]), "1.5,0,2");
}
