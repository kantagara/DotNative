use super::*;

#[test]
fn font_assets_and_axes_validate_invalidate_and_reset_transactionally() {
    let data = include_bytes!("../../tests/fixtures/DotNativeTest.ttf");
    assert!(crate::font_assets::FontAsset::new("DotNativeTest", data).is_ok());
    assert!(crate::font_assets::FontAsset::new("Wrong", data).is_err());
    // SFNT permits trailing alignment bytes after the final table.
    let table_count = u16::from_be_bytes(data[4..6].try_into().unwrap()) as usize;
    let used = (0..table_count)
        .map(|i| {
            let p = 12 + i * 16;
            u32::from_be_bytes(data[p + 8..p + 12].try_into().unwrap()) as usize
                + u32::from_be_bytes(data[p + 12..p + 16].try_into().unwrap()) as usize
        })
        .max()
        .unwrap();
    for end in 0..used {
        assert!(crate::font_assets::FontAsset::new("DotNativeTest", &data[..end]).is_err());
    }
    let mut e = engine();
    e.flush(&initial()).unwrap();
    let mut axis = 2u32.to_le_bytes().to_vec();
    axis.push(1);
    axis.extend(b"wdth");
    axis.extend(150f32.to_le_bytes());
    let passes = e.layout_passes;
    e.flush(&BatchBuilder::default().op(29, &axis).finish())
        .unwrap();
    assert!(e.layout_passes > passes);
    assert_eq!(&*e.node(2).unwrap().font_axes, &[(*b"wdth", 150.)]);
    for value in [f32::NAN, f32::INFINITY] {
        axis[9..13].copy_from_slice(&value.to_le_bytes());
        assert!(e
            .flush(&BatchBuilder::default().op(29, &axis).finish())
            .is_err());
        assert_eq!(e.node(2).unwrap().font_axes[0].1, 150.);
    }
    axis[9..13].copy_from_slice(&150f32.to_le_bytes());
    axis[4] = 2;
    axis.extend_from_within(5..13);
    assert!(e
        .flush(&BatchBuilder::default().op(29, &axis).finish())
        .is_err());
    let mut asset = 2u32.to_le_bytes().to_vec();
    asset.extend(13u32.to_le_bytes());
    asset.extend(b"DotNativeTest");
    asset.extend((data.len() as u32).to_le_bytes());
    asset.extend(data);
    assert!(e
        .flush(&BatchBuilder::default().op(30, &asset).finish())
        .is_err()); // wrong style family
    assert!(e.node(2).unwrap().font_asset.is_none());
    let mut typography = typography_payload(2, 400);
    typography.truncate(22);
    typography.extend(13u32.to_le_bytes());
    typography.extend(b"DotNativeTest");
    let mut family_user = typography.clone();
    family_user[..4].copy_from_slice(&3u32.to_le_bytes());
    e.flush(
        &BatchBuilder::default()
            .op(18, &typography)
            .op(18, &family_user)
            .op(30, &asset)
            .finish(),
    )
    .unwrap();
    assert!(e.node(2).unwrap().font_asset.is_some());
    assert!(e.node(3).unwrap().font_revision > 0); // other family users must remeasure too
    assert_eq!(e.node(1).unwrap().font_revision, 0); // unrelated nodes keep their cache
    e.flush(
        &BatchBuilder::default()
            .create(4, 2)
            .text(4, "new font user")
            .children(1, &[2, 3, 4])
            .finish(),
    )
    .unwrap();
    assert_eq!(
        e.node(4).unwrap().font_revision,
        e.node(2).unwrap().font_revision
    );
    let mut reset = 2u32.to_le_bytes().to_vec();
    reset.extend([0; 8]);
    e.flush(
        &BatchBuilder::default()
            .op(30, &reset)
            .op(29, &[2, 0, 0, 0, 0])
            .finish(),
    )
    .unwrap();
    assert!(e.node(2).unwrap().font_asset.is_none());
    assert!(e.node(2).unwrap().font_axes.is_empty());
}
#[test]
fn font_registration_is_deduplicated_and_failed_registration_can_retry() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    let mut n = e.node(2).unwrap().clone();
    n.font_asset = Some(
        crate::font_assets::FontAsset::new(
            "DotNativeTest",
            include_bytes!("../../tests/fixtures/DotNativeTest.ttf"),
        )
        .unwrap(),
    );
    assert!(
        crate::font_assets::ensure_asset(n.font_asset.as_ref().unwrap(), |_| Err(
            Error::Measurement("fixture failure")
        ))
        .is_err()
    );
    crate::font_assets::ensure_asset(n.font_asset.as_ref().unwrap(), |_| Ok(Box::new(()))).unwrap();
    crate::font_assets::ensure_asset(n.font_asset.as_ref().unwrap(), |_| {
        panic!("same font registered twice")
    })
    .unwrap();
    let asset = n.font_asset.as_mut().unwrap();
    let mut changed = asset.data.to_vec();
    changed[8] ^= 1;
    asset.data = changed.into();
    assert!(
        crate::font_assets::ensure_asset(n.font_asset.as_ref().unwrap(), |_| panic!(
            "family conflict reached native registration"
        ))
        .is_err()
    );
}
#[test]
fn font_family_registers_distinct_faces_but_rejects_ambiguous_styles() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    let mut node = e.node(2).unwrap().clone();
    let regular = crate::font_assets::FontAsset::new(
        "DotNativeTest",
        include_bytes!("../../tests/fixtures/DotNativeTest.ttf"),
    )
    .unwrap();
    let bold = crate::font_assets::FontAsset::new(
        "DotNativeTest",
        include_bytes!("../../tests/fixtures/DotNativeTest-Bold.ttf"),
    )
    .unwrap();
    assert_eq!(regular.weight, 400);
    assert_eq!(bold.weight, 700);
    assert_ne!(regular.face, bold.face);
    node.font_asset = Some(regular.clone());
    crate::font_assets::ensure_asset(node.font_asset.as_ref().unwrap(), |_| Ok(Box::new(())))
        .unwrap();
    node.font_asset = Some(bold.clone());
    crate::font_assets::ensure_asset(node.font_asset.as_ref().unwrap(), |_| Ok(Box::new(())))
        .unwrap();
    let mut conflict = regular.clone();
    conflict.face = "Another-Regular".into();
    node.font_asset = Some(conflict);
    assert!(
        crate::font_assets::ensure_asset(node.font_asset.as_ref().unwrap(), |_| panic!(
            "ambiguous style registered"
        ))
        .is_err()
    );
    let mut alias = bold;
    alias.family = "Another family".into();
    node.font_asset = Some(alias);
    assert!(
        crate::font_assets::ensure_asset(node.font_asset.as_ref().unwrap(), |_| panic!(
            "alias registered"
        ))
        .is_err()
    );
}
