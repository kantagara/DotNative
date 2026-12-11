use super::*;

pub(super) fn attributed_text(
    node: &Node,
) -> Retained<objc2_foundation::NSMutableAttributedString> {
    use objc2::AnyThread;
    use objc2_app_kit::{
        NSFontAttributeName, NSForegroundColorAttributeName, NSKernAttributeName,
        NSMutableParagraphStyle, NSParagraphStyleAttributeName, NSStrikethroughStyleAttributeName,
        NSUnderlineStyleAttributeName,
    };
    use objc2_foundation::{NSMutableAttributedString, NSNumber, NSRange};
    let text = NSString::from_str(&node.text);
    let result =
        NSMutableAttributedString::initWithString(NSMutableAttributedString::alloc(), &text);
    let range = NSRange::new(0, text.length());
    let paragraph = NSMutableParagraphStyle::new();
    paragraph.setAlignment(text_alignment(node));
    paragraph.setLineBreakMode(line_break(node));
    paragraph.setMinimumLineHeight(node.typography.line_height as _);
    paragraph.setMaximumLineHeight(node.typography.line_height as _);
    // Native attribute keys require these exact value classes and a UTF-16 range.
    unsafe {
        result.addAttribute_value_range(NSFontAttributeName, &styled_font(node), range);
        result.addAttribute_value_range(
            NSForegroundColorAttributeName,
            &color(node.style.foreground),
            range,
        );
        result.addAttribute_value_range(
            NSKernAttributeName,
            &NSNumber::new_f32(node.typography.letter_spacing),
            range,
        );
        result.addAttribute_value_range(NSParagraphStyleAttributeName, &paragraph, range);
        result.addAttribute_value_range(
            NSUnderlineStyleAttributeName,
            &NSNumber::new_i32((node.typography.decoration & 1 != 0) as i32),
            range,
        );
        result.addAttribute_value_range(
            NSStrikethroughStyleAttributeName,
            &NSNumber::new_i32((node.typography.decoration & 2 != 0) as i32),
            range,
        );
    }
    let mut offset = 0;
    for run in node.text_runs.iter() {
        let styled = node.run_style(run);
        let length = run.text.encode_utf16().count();
        let range = NSRange::new(offset, length);
        offset += length;
        unsafe {
            result.addAttribute_value_range(NSFontAttributeName, &styled_font(&styled), range);
            result.addAttribute_value_range(
                NSForegroundColorAttributeName,
                &color(styled.style.foreground),
                range,
            );
            result.addAttribute_value_range(
                NSUnderlineStyleAttributeName,
                &NSNumber::new_i32((styled.typography.decoration & 1 != 0) as i32),
                range,
            );
            result.addAttribute_value_range(
                NSStrikethroughStyleAttributeName,
                &NSNumber::new_i32((styled.typography.decoration & 2 != 0) as i32),
                range,
            );
        }
    }
    result
}
pub(super) fn styled_font(node: &Node) -> Retained<NSFont> {
    let weight = [-0.8, -0.6, -0.4, 0., 0.23, 0.3, 0.4, 0.56, 0.62]
        [(node.typography.weight / 100 - 1) as usize];
    let size = node.style.font_size as _;
    let base = NSFont::systemFontOfSize_weight(size, weight);
    // Same PostScript lookup as iOS: the Windows family name is not the AppKit family.
    let mut descriptor = if let Some(face) = node
        .font_asset
        .as_ref()
        .and_then(|asset| NSFont::fontWithName_size(&NSString::from_str(&asset.face), size))
    {
        face.fontDescriptor()
    } else {
        let mut descriptor = base.fontDescriptor();
        if !node.typography.family.is_empty() {
            // A system descriptor retains a concrete font name; changing only its
            // family can still resolve to the system font. Start with family + traits.
            let family = NSString::from_str(&node.typography.family);
            descriptor = unsafe {
                let weight = objc2_foundation::NSNumber::new_f64(weight);
                let traits = objc2_foundation::NSDictionary::from_slices(
                    &[objc2_app_kit::NSFontWeightTrait],
                    &[&*weight as &objc2::runtime::AnyObject],
                );
                let keys = [
                    objc2_app_kit::NSFontFamilyAttribute,
                    objc2_app_kit::NSFontTraitsAttribute,
                ];
                let values: [&objc2::runtime::AnyObject; 2] = [&*family, &*traits];
                objc2_app_kit::NSFontDescriptor::fontDescriptorWithFontAttributes(Some(
                    &objc2_foundation::NSDictionary::from_slices(&keys, &values),
                ))
            };
        }
        descriptor
    };
    if node.typography.italic {
        let traits = descriptor.symbolicTraits()
            | objc2_app_kit::NSFontDescriptorSymbolicTraits::TraitItalic;
        descriptor = descriptor.fontDescriptorWithSymbolicTraits(traits);
    }
    if !node.font_axes.is_empty() {
        descriptor = unsafe {
            descriptor.fontDescriptorByAddingAttributes(
                &crate::platform::apple::fonts::variation_attributes(node),
            )
        };
    }
    NSFont::fontWithDescriptor_size(&descriptor, size).unwrap_or(base)
}
pub(super) fn line_break(node: &Node) -> NSLineBreakMode {
    match node.typography.overflow {
        1 => NSLineBreakMode::ByWordWrapping,
        2 => NSLineBreakMode::ByClipping,
        3 => NSLineBreakMode::ByTruncatingHead,
        4 => NSLineBreakMode::ByTruncatingMiddle,
        5 => NSLineBreakMode::ByTruncatingTail,
        _ if node.kind == Kind::Text => NSLineBreakMode::ByWordWrapping,
        _ => NSLineBreakMode::ByTruncatingTail,
    }
}
pub(super) fn text_alignment(node: &Node) -> objc2_app_kit::NSTextAlignment {
    use objc2_app_kit::NSTextAlignment;
    match node.text_alignment() {
        1 => NSTextAlignment::Center,
        2 => NSTextAlignment::Right,
        3 => NSTextAlignment::Justified,
        _ => NSTextAlignment::Left,
    }
}
pub(super) fn max_lines(node: &Node) -> isize {
    if node.typography.max_lines >= 0 {
        node.typography.max_lines as isize
    } else if node.kind == Kind::Text {
        0
    } else {
        1
    }
}
#[cfg(test)]
mod font_tests {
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
                    include_bytes!("../../../tests/fixtures/DotNativeTest.ttf"),
                ),
            )
            .unwrap(),
        );
        crate::platform::apple::fonts::register(&node).unwrap();
        let regular_asset = node.font_asset.clone();
        let font = super::styled_font(&node);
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
                    include_bytes!("../../../tests/fixtures/DotNativeTest-Bold.ttf"),
                ),
            )
            .unwrap(),
        );
        crate::platform::apple::fonts::register(&node).unwrap();
        node.typography.weight = 700;
        let bold = super::styled_font(&node);
        assert_eq!(bold.familyName().unwrap().to_string(), "DotNativeTest");
        assert!(bold.advancementForGlyph(2).width > narrow * 1.4);
        node.typography.weight = 400;
        // An explicitly selected Bold asset stays Bold even with the default
        // weight. Restore the regular asset to test switching back to that face.
        assert_eq!(
            super::styled_font(&node).fontName().to_string(),
            bold.fontName().to_string()
        );
        node.font_asset = regular_asset;
        assert_eq!(
            super::styled_font(&node).advancementForGlyph(2).width,
            narrow
        );
        if let Some(directory) = std::env::var_os("DOTNATIVE_FONT_COLLECTION_FIXTURES") {
            let cff =
                std::fs::read(std::path::Path::new(&directory).join("DotNativeCff.otf")).unwrap();
            node.typography.family = "DotNativeCff".into();
            node.font_asset =
                Some(crate::font_assets::FontAsset::new("DotNativeCff", &cff).unwrap());
            crate::platform::apple::fonts::register(&node).unwrap();
            let font = super::styled_font(&node);
            assert_eq!(font.familyName().unwrap().to_string(), "DotNativeCff");
            assert!(
                (font.advancementForGlyph(1).width - node.style.font_size as f64 * 0.6).abs()
                    < 0.01
            );
        }
    }
}
