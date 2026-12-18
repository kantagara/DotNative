use super::*;

#[test]
fn date_values_are_range_checked() {
    let mut engine = mounted();
    engine
        .flush(
            &BatchBuilder::default()
                .date(
                    3,
                    DATE_MODE_DATE,
                    JAN_2024,
                    Some(JAN_2024 - DAY),
                    Some(JAN_2024 + DAY),
                )
                .finish(),
        )
        .unwrap();
    let spec = engine.node(3).unwrap().widget.date();
    assert_eq!(
        (spec.value, spec.min, spec.max),
        (JAN_2024, Some(JAN_2024 - DAY), Some(JAN_2024 + DAY))
    );
    for bad in [
        BatchBuilder::default()
            .date(3, DATE_MODE_DATE, JAN_2024 + 1, None, None)
            .finish(),
        BatchBuilder::default()
            .date(3, DATE_MODE_DATE, JAN_2024, Some(JAN_2024 + DAY), None)
            .finish(),
        BatchBuilder::default()
            .date(3, DATE_MODE_TIME, 1440, None, None)
            .finish(),
        BatchBuilder::default()
            .date(3, DATE_MODE_DATE_TIME, -1, None, None)
            .finish(),
        BatchBuilder::default().date(3, 3, 0, None, None).finish(),
        BatchBuilder::default()
            .date(3, DATE_MODE_TIME, 10, Some(20), Some(5))
            .finish(),
        BatchBuilder::default()
            .date(2, DATE_MODE_TIME, 10, None, None)
            .finish(),
    ] {
        assert!(engine.flush(&bad).is_err());
        assert_eq!(engine.node(3).unwrap().widget.date(), spec);
    }
    // Unused min/max slots must be zero.
    let mut dirty = BatchBuilder::default()
        .date(3, DATE_MODE_TIME, 10, None, None)
        .finish();
    let len = dirty.len();
    dirty[len - 1] = 1;
    assert!(engine.flush(&dirty).is_err());
    engine
        .flush(
            &BatchBuilder::default()
                .date(3, DATE_MODE_TIME, 615, Some(0), Some(1439))
                .finish(),
        )
        .unwrap();
    assert_eq!(engine.node(3).unwrap().widget.date().value, 615);
}
#[test]
fn date_conversion_normalizes_native_values() {
    let date = DateSpec {
        mode: DATE_MODE_DATE,
        value: JAN_2024,
        min: Some(JAN_2024),
        ..DateSpec::default()
    };
    let millis = date.unix_millis(JAN_2024);
    assert_eq!(millis, 1_704_067_200_000.);
    assert_eq!(date.from_unix_millis(millis + 3_600_000. * 13.), JAN_2024);
    assert_eq!(date.from_unix_millis(millis - 1.), JAN_2024);
    assert_eq!(date.from_unix_millis(millis + 86_400_000.), JAN_2024 + DAY);
    let time = DateSpec {
        mode: DATE_MODE_TIME,
        value: 0,
        ..DateSpec::default()
    };
    assert_eq!(time.from_unix_millis(615. * 60_000. + 59_000.), 615);
    assert_eq!(time.unix_millis(615), 615. * 60_000.);
    let instant = DateSpec {
        mode: DATE_MODE_DATE_TIME,
        ..DateSpec::default()
    };
    assert_eq!(instant.from_unix_millis(1.5), UNIX_EPOCH_TICKS + 10_000);
}
