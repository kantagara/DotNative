//! Native font metrics and PostScript-name checks, run on the host (AppKit).
//! The expected PostScript names were recorded on the commit before the UIKit and
//! AppKit text code were merged, so they pin `styled_font`'s selection logic.
fn font_fixture(name: &str, embedded: &[u8]) -> Vec<u8> {
    if let Some(directory) = std::env::var_os("DOTNATIVE_FONT_COLLECTION_FIXTURES") {
        std::fs::read(std::path::Path::new(&directory).join(name)).unwrap()
    } else {
        embedded.to_vec()
    }
}
#[test]
fn asset_family_and_variation_change_native_glyph_metrics() {
    let mut engine = crate::tests::engine();
    engine.flush(&crate::tests::initial()).unwrap();
    let mut node = engine.node(2).unwrap().clone();
    node.typography.family = std::sync::Arc::from("DotNativeTest");
    node.font_asset = Some(
        crate::font_assets::FontAsset::new(
            "DotNativeTest",
            &font_fixture(
                "DotNativeTest.ttf",
                include_bytes!("../../../../tests/fixtures/DotNativeTest.ttf"),
            ),
        )
        .unwrap(),
    );
    crate::platform::apple::fonts::register(&node).unwrap();
    let regular_asset = node.font_asset.clone();
    let font = super::styled_font(&node);
    assert_eq!(font.fontName().to_string(), "DotNativeTest-Regular");
    assert_eq!(font.familyName().unwrap().to_string(), "DotNativeTest");
    let narrow = font.advancementForGlyph(2).width;
    node.font_axes = std::sync::Arc::from([(*b"wdth", 200.)]);
    let wide = super::styled_font(&node).advancementForGlyph(2).width;
    assert!(
        wide > narrow * 1.5,
        "native variation metrics: {narrow} -> {wide}"
    );
    node.font_axes = std::sync::Arc::from([]);
    assert_eq!(
        super::styled_font(&node).advancementForGlyph(2).width,
        narrow
    );
    node.font_asset = Some(
        crate::font_assets::FontAsset::new(
            "DotNativeTest",
            &font_fixture(
                "DotNativeTest-Bold.ttf",
                include_bytes!("../../../../tests/fixtures/DotNativeTest-Bold.ttf"),
            ),
        )
        .unwrap(),
    );
    crate::platform::apple::fonts::register(&node).unwrap();
    node.typography.weight = 700;
    let bold = super::styled_font(&node);
    assert_eq!(bold.fontName().to_string(), "DotNativeTest-Bold");
    assert_eq!(bold.familyName().unwrap().to_string(), "DotNativeTest");
    assert!(bold.advancementForGlyph(2).width > narrow * 1.4);
    node.typography.weight = 400;
    // An explicitly selected Bold asset stays Bold even with the default
    // weight. Restore the regular asset to test switching back to that face.
    assert_eq!(
        super::styled_font(&node).fontName().to_string(),
        bold.fontName().to_string()
    );
    // Italic on a custom face without an italic variant keeps the upright face:
    // AppKit returns nil for the descriptor, which must not panic.
    node.typography.italic = true;
    assert_eq!(
        super::styled_font(&node).fontName().to_string(),
        "DotNativeTest-Bold"
    );
    node.typography.italic = false;
    node.font_asset = regular_asset;
    assert_eq!(
        super::styled_font(&node).fontName().to_string(),
        "DotNativeTest-Regular"
    );
    // System font, the system italic, and a family descriptor without an asset.
    node.font_asset = None;
    node.typography.family = "".into();
    assert_eq!(
        super::styled_font(&node).fontName().to_string(),
        ".SFNS-Regular"
    );
    node.typography.italic = true;
    assert_eq!(
        super::styled_font(&node).fontName().to_string(),
        ".SFNS-RegularItalic"
    );
    node.typography.italic = false;
    node.typography.weight = 700;
    node.typography.family = "Helvetica".into();
    assert_eq!(
        super::styled_font(&node).fontName().to_string(),
        "Helvetica-Bold"
    );
    node.typography.weight = 400;
    node.typography.family = "DotNativeTest".into();
    node.font_asset = Some(
        crate::font_assets::FontAsset::new(
            "DotNativeTest",
            &font_fixture(
                "DotNativeTest.ttf",
                include_bytes!("../../../../tests/fixtures/DotNativeTest.ttf"),
            ),
        )
        .unwrap(),
    );
    assert_eq!(
        super::styled_font(&node).advancementForGlyph(2).width,
        narrow
    );
    if let Some(directory) = std::env::var_os("DOTNATIVE_FONT_COLLECTION_FIXTURES") {
        let cff = std::fs::read(std::path::Path::new(&directory).join("DotNativeCff.otf")).unwrap();
        node.typography.family = "DotNativeCff".into();
        node.font_asset = Some(crate::font_assets::FontAsset::new("DotNativeCff", &cff).unwrap());
        crate::platform::apple::fonts::register(&node).unwrap();
        let font = super::styled_font(&node);
        assert_eq!(font.familyName().unwrap().to_string(), "DotNativeCff");
        assert!(
            (font.advancementForGlyph(1).width - node.style.font_size as f64 * 0.6).abs() < 0.01
        );
    }
}
