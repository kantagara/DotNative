//! Attributed text, fonts, line breaking and alignment for labels and buttons,
//! written once against the `kit` aliases. All calls require the main thread.
use super::kit::*;
use crate::{Kind, Node};
use objc2::rc::Retained;
use objc2_core_foundation::CGFloat;
use objc2_foundation::{NSDictionary, NSMutableAttributedString, NSNumber, NSRange, NSString};

// UIKit marks several of the calls below `unsafe` that AppKit exposes safely.
#[allow(unused_unsafe)]
pub(crate) fn attributed_text(node: &Node) -> Retained<NSMutableAttributedString> {
    use objc2::AnyThread;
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
    // SAFETY: `result` is a live NSMutableAttributedString and `range` covers exactly its UTF-16 length;
    //         each value has the class its key requires (font, colour, number, paragraph style).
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
        // SAFETY: `result` is a live NSMutableAttributedString and `range` is this run's UTF-16 span inside it;
        //         each value has the class its key requires.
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

// UIKit marks several of the calls below `unsafe` that AppKit exposes safely.
#[allow(unused_unsafe)]
pub(crate) fn styled_font(node: &Node) -> Retained<PlatformFont> {
    let weight = [-0.8, -0.6, -0.4, 0., 0.23, 0.3, 0.4, 0.56, 0.62]
        [(node.typography.weight / 100 - 1) as usize];
    let size = node.style.font_size as CGFloat;
    let base = PlatformFont::systemFontOfSize_weight(size, weight);
    // The protocol family is the Windows name ("Rounded Mplus 1c Bold"). Core Text
    // publishes that file under the Mac family and its PostScript name, so a family
    // descriptor misses the face and the toolkit substitutes the system font.
    let mut descriptor =
        if let Some(face) = node.font_asset.as_ref().and_then(|asset| {
            PlatformFont::fontWithName_size(&NSString::from_str(&asset.face), size)
        }) {
            // SAFETY: `face` is a live font returned by `fontWithName:size:`; `fontDescriptor` is a plain getter.
            unsafe { face.fontDescriptor() }
        } else {
            // SAFETY: `base` is a live font; `fontDescriptor` is a plain getter.
            let mut descriptor = unsafe { base.fontDescriptor() };
            if !node.typography.family.is_empty() {
                descriptor = family_descriptor(&node.typography.family, weight, descriptor);
            }
            descriptor
        };
    if node.typography.italic {
        descriptor = with_italic(descriptor);
    }
    if !node.font_axes.is_empty() {
        descriptor = with_attributes(descriptor, &super::fonts::variation_attributes(node));
    }
    from_descriptor(&descriptor, size, base)
}

/// A system descriptor retains a concrete font name; changing only its family can
/// still resolve to the system font. Start with family + traits instead. If AppKit
/// cannot build a descriptor from them, `fallback` is kept.
fn family_descriptor(
    family: &str,
    weight: f64,
    fallback: Retained<PlatformFontDescriptor>,
) -> Retained<PlatformFontDescriptor> {
    let family = NSString::from_str(family);
    // SAFETY: Every object passed to the dictionary and descriptor constructors is created in this block
    //         and outlives the calls; the key and value slices have equal lengths and the key constants
    //         are process-lifetime framework values.
    unsafe {
        let weight = NSNumber::new_f64(weight);
        let traits = NSDictionary::from_slices(
            &[FontWeightTrait],
            &[&*weight as &objc2::runtime::AnyObject],
        );
        let keys = [FontFamilyAttribute, FontTraitsAttribute];
        let values: [&objc2::runtime::AnyObject; 2] = [&*family, &*traits];
        let attributes = NSDictionary::from_slices(&keys, &values);
        #[cfg(target_os = "ios")]
        {
            let _ = fallback;
            return PlatformFontDescriptor::fontDescriptorWithFontAttributes(&attributes);
        }
        #[cfg(target_os = "macos")]
        {
            // SAFETY: `+fontDescriptorWithFontAttributes:` is `(NSDictionary *) -> NSFontDescriptor *`; the
            //         binding declares the result non-null, but AppKit can return nil for attributes it
            //         cannot resolve, so the result is received as an `Option`.
            let descriptor: Option<Retained<PlatformFontDescriptor>> = objc2::msg_send![
                objc2::class!(NSFontDescriptor),
                fontDescriptorWithFontAttributes: &*attributes
            ];
            return descriptor.unwrap_or(fallback);
        }
    }
}

/// Add attributes (variation axes) to a descriptor, keeping `descriptor` itself if
/// AppKit returns nil for them.
#[allow(unused_unsafe)]
fn with_attributes(
    descriptor: Retained<PlatformFontDescriptor>,
    attributes: &NSDictionary<NSString, objc2::runtime::AnyObject>,
) -> Retained<PlatformFontDescriptor> {
    #[cfg(target_os = "ios")]
    // SAFETY: `descriptor` is a live font descriptor and `attributes` is built by `variation_attributes`
    //         with the variation-axis key and a dictionary value.
    return unsafe { descriptor.fontDescriptorByAddingAttributes(attributes) };
    #[cfg(target_os = "macos")]
    {
        // SAFETY: `-fontDescriptorByAddingAttributes:` is `(NSDictionary *) -> NSFontDescriptor *` and
        //         `attributes` is built by `variation_attributes` with the variation-axis key and a
        //         dictionary value. The binding declares the result non-null, but AppKit can return nil,
        //         so the result is received as an `Option`.
        let changed: Option<Retained<PlatformFontDescriptor>> =
            unsafe { objc2::msg_send![&*descriptor, fontDescriptorByAddingAttributes: attributes] };
        changed.unwrap_or(descriptor)
    }
}

/// Both toolkits keep the upright descriptor when the face has no italic variant
/// (UIKit returns an `Option`; AppKit's binding is non-optional, so it is sent raw).
#[allow(unused_unsafe)]
fn with_italic(descriptor: Retained<PlatformFontDescriptor>) -> Retained<PlatformFontDescriptor> {
    // SAFETY: `descriptor` is a live font descriptor and `symbolicTraits` is a plain getter.
    let traits = unsafe { descriptor.symbolicTraits() } | PlatformSymbolicTraits::TraitItalic;
    #[cfg(target_os = "ios")]
    return descriptor
        .fontDescriptorWithSymbolicTraits(traits)
        .unwrap_or(descriptor);
    #[cfg(target_os = "macos")]
    {
        // SAFETY: `-fontDescriptorWithSymbolicTraits:` is `(NSFontDescriptorSymbolicTraits) -> NSFontDescriptor *`
        //         and `traits` is that integer type. The binding declares the result non-null, but AppKit
        //         returns nil when the face has no variant with these traits, so the result is received as an
        //         `Option` and the upright descriptor is kept.
        let changed: Option<Retained<PlatformFontDescriptor>> =
            unsafe { objc2::msg_send![&*descriptor, fontDescriptorWithSymbolicTraits: traits] };
        changed.unwrap_or(descriptor)
    }
}

/// UIKit always returns a font; AppKit can return none and falls back to `base`.
fn from_descriptor(
    descriptor: &PlatformFontDescriptor,
    size: CGFloat,
    base: Retained<PlatformFont>,
) -> Retained<PlatformFont> {
    #[cfg(target_os = "ios")]
    {
        let _ = base;
        PlatformFont::fontWithDescriptor_size(descriptor, size)
    }
    #[cfg(target_os = "macos")]
    PlatformFont::fontWithDescriptor_size(descriptor, size).unwrap_or(base)
}

pub(crate) fn line_break(node: &Node) -> NSLineBreakMode {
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

pub(crate) fn text_alignment(node: &Node) -> NSTextAlignment {
    match node.text_alignment() {
        1 => NSTextAlignment::Center,
        2 => NSTextAlignment::Right,
        3 => NSTextAlignment::Justified,
        _ => NSTextAlignment::Left,
    }
}

pub(crate) fn max_lines(node: &Node) -> isize {
    if node.typography.max_lines >= 0 {
        node.typography.max_lines as isize
    } else if node.kind == Kind::Text {
        0
    } else {
        1
    }
}

#[cfg(all(test, target_os = "macos"))]
mod font_tests;
