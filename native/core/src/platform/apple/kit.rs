//! Type aliases and constructors that name the UIKit or AppKit item behind one
//! shared concept, so the code in `apple/` is written once. Only the items whose
//! name differs between the toolkits are aliased; where a call differs in
//! signature the shared code uses a small `cfg` block next to the call instead.
use objc2::rc::Retained;
use objc2_core_foundation::CGFloat;

#[cfg(target_os = "ios")]
pub(crate) use objc2_ui_kit::{
    NSFontAttributeName, NSForegroundColorAttributeName, NSKernAttributeName, NSLineBreakMode,
    NSMutableParagraphStyle, NSParagraphStyleAttributeName, NSStrikethroughStyleAttributeName,
    NSTextAlignment, NSUnderlineStyleAttributeName, UIColor as PlatformColor,
    UIFont as PlatformFont, UIFontDescriptor as PlatformFontDescriptor,
    UIFontDescriptorFamilyAttribute as FontFamilyAttribute,
    UIFontDescriptorSymbolicTraits as PlatformSymbolicTraits,
    UIFontDescriptorTraitsAttribute as FontTraitsAttribute, UIFontWeightTrait as FontWeightTrait,
    UIGestureRecognizer as PlatformGestureRecognizer,
    UIGestureRecognizerState as PlatformGestureState,
    UIPanGestureRecognizer as PlatformPanRecognizer, UIView as PlatformView,
};

#[cfg(target_os = "macos")]
pub(crate) use objc2_app_kit::{
    NSColor as PlatformColor, NSFont as PlatformFont, NSFontAttributeName,
    NSFontDescriptor as PlatformFontDescriptor,
    NSFontDescriptorSymbolicTraits as PlatformSymbolicTraits,
    NSFontFamilyAttribute as FontFamilyAttribute, NSFontTraitsAttribute as FontTraitsAttribute,
    NSFontWeightTrait as FontWeightTrait, NSForegroundColorAttributeName,
    NSGestureRecognizer as PlatformGestureRecognizer,
    NSGestureRecognizerState as PlatformGestureState, NSKernAttributeName, NSLineBreakMode,
    NSMutableParagraphStyle, NSPanGestureRecognizer as PlatformPanRecognizer,
    NSParagraphStyleAttributeName, NSStrikethroughStyleAttributeName, NSTextAlignment,
    NSUnderlineStyleAttributeName, NSView as PlatformView,
};

/// The protocol's RGBA bytes as a native color. UIKit takes the extended sRGB
/// initializer, AppKit the explicit sRGB one; each is the call the toolkit's own
/// adapter used before the two were merged.
pub(crate) fn color(rgba: [u8; 4]) -> Retained<PlatformColor> {
    let [r, g, b, a] = rgba.map(|v| v as CGFloat / 255.);
    #[cfg(target_os = "ios")]
    return PlatformColor::colorWithRed_green_blue_alpha(r, g, b, a);
    #[cfg(target_os = "macos")]
    return PlatformColor::colorWithSRGBRed_green_blue_alpha(r, g, b, a);
}
