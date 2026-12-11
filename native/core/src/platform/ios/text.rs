//! Attributed text, fonts, line breaking and alignment for labels and buttons.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;
pub(super) fn attributed_text(
    node: &Node,
) -> Retained<objc2_foundation::NSMutableAttributedString> {
    use objc2::AnyThread;
    use objc2_foundation::{NSMutableAttributedString, NSNumber, NSRange};
    use objc2_ui_kit::{
        NSFontAttributeName, NSForegroundColorAttributeName, NSKernAttributeName,
        NSMutableParagraphStyle, NSParagraphStyleAttributeName, NSStrikethroughStyleAttributeName,
        NSUnderlineStyleAttributeName,
    };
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

pub(super) fn styled_font(node: &Node) -> Retained<UIFont> {
    let weight = [-0.8, -0.6, -0.4, 0., 0.23, 0.3, 0.4, 0.56, 0.62]
        [(node.typography.weight / 100 - 1) as usize];
    let size = node.style.font_size as CGFloat;
    let base = UIFont::systemFontOfSize_weight(size, weight);
    // The protocol family is the Windows name ("Rounded Mplus 1c Bold"). Core Text
    // publishes that file under the Mac family and its PostScript name, so a family
    // descriptor misses the face and UIKit substitutes the system font.
    let mut descriptor = if let Some(face) = node
        .font_asset
        .as_ref()
        .and_then(|asset| UIFont::fontWithName_size(&NSString::from_str(&asset.face), size))
    {
        unsafe { face.fontDescriptor() }
    } else {
        let mut descriptor = unsafe { base.fontDescriptor() };
        if !node.typography.family.is_empty() {
            // A system descriptor retains a concrete font name; changing only its
            // family can still resolve to the system font. Start with family + traits.
            let family = NSString::from_str(&node.typography.family);
            descriptor = unsafe {
                let weight = objc2_foundation::NSNumber::new_f64(weight);
                let traits = objc2_foundation::NSDictionary::from_slices(
                    &[objc2_ui_kit::UIFontWeightTrait],
                    &[&*weight as &objc2::runtime::AnyObject],
                );
                let keys = [
                    objc2_ui_kit::UIFontDescriptorFamilyAttribute,
                    objc2_ui_kit::UIFontDescriptorTraitsAttribute,
                ];
                let values: [&objc2::runtime::AnyObject; 2] = [&*family, &*traits];
                objc2_ui_kit::UIFontDescriptor::fontDescriptorWithFontAttributes(
                    &objc2_foundation::NSDictionary::from_slices(&keys, &values),
                )
            };
        }
        descriptor
    };
    if node.typography.italic {
        let traits = unsafe { descriptor.symbolicTraits() }
            | objc2_ui_kit::UIFontDescriptorSymbolicTraits::TraitItalic;
        if let Some(italic) = descriptor.fontDescriptorWithSymbolicTraits(traits) {
            descriptor = italic;
        }
    }
    if !node.font_axes.is_empty() {
        descriptor = unsafe {
            descriptor.fontDescriptorByAddingAttributes(
                &crate::platform::apple::fonts::variation_attributes(node),
            )
        };
    }
    UIFont::fontWithDescriptor_size(&descriptor, size)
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
pub(super) fn text_alignment(node: &Node) -> objc2_ui_kit::NSTextAlignment {
    use objc2_ui_kit::NSTextAlignment;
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
