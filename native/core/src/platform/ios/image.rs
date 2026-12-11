//! Image decoding: the shared UIImage cache, SF Symbol icons and the
//! `decoded_image` entry point used by sync and measurement.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;
/// Image bytes arrive again with every new node, so each row scrolled into a list
/// carries the same thumbnail. Sharing one UIImage per payload lets ImageIO and
/// Core Animation decode it once instead of during every new row's first commit.
pub(super) type ImageCache = Vec<((u64, usize), Box<[u8]>, Retained<UIImage>)>;
pub(super) fn data_image(bytes: &[u8]) -> Option<Retained<UIImage>> {
    use std::hash::{Hash, Hasher};
    const LIMIT: usize = 32;
    thread_local! {
        static CACHE: std::cell::RefCell<ImageCache> =
            const { std::cell::RefCell::new(Vec::new()) };
    }
    let mut hasher = std::collections::hash_map::DefaultHasher::new();
    bytes.hash(&mut hasher);
    let key = (hasher.finish(), bytes.len());
    CACHE.with(|cache| {
        let mut cache = cache.borrow_mut();
        // The 64-bit hash is only a lookup key: compare the payload too so a
        // collision can never show another image.
        if let Some(index) = cache
            .iter()
            .position(|(k, b, _)| *k == key && **b == *bytes)
        {
            let entry = cache.remove(index);
            let image = entry.2.clone();
            cache.push(entry); // most recently used last
            return Some(image);
        }
        let image = UIImage::imageWithData(&objc2_foundation::NSData::with_bytes(bytes))?;
        if cache.len() == LIMIT {
            cache.remove(0);
        }
        cache.push((key, bytes.into(), image.clone()));
        Some(image)
    })
}
pub(in crate::platform) fn decoded_image(node: &Node) -> Result<Retained<UIImage>> {
    let image = if node.kind == Kind::Icon {
        Some(icon_image(&node.text))
    } else {
        data_image(&node.image)
    };
    let image = image.ok_or(Error::Measurement("UIKit could not decode image"))?;
    // CALayer consumes raw CGImage pixels, unlike UIImageView which honors EXIF orientation.
    let image = if !node.background_image.is_empty()
        // SAFETY: `image` is the live decoded UIImage; `imageOrientation` is a plain getter.
        && unsafe { image.imageOrientation() != objc2_ui_kit::UIImageOrientation::Up }
    {
        use objc2::AnyThread;
        use objc2_ui_kit::{
            UIGraphicsImageRenderer, UIGraphicsImageRendererContext, UIGraphicsImageRendererFormat,
        };
        // SAFETY: `image` is the live decoded UIImage; `size` is a plain getter.
        let size = unsafe { image.size() };
        let format = UIGraphicsImageRendererFormat::preferredFormat();
        // SAFETY: `image` is the live decoded UIImage; `scale` is a plain getter.
        format.setScale(unsafe { image.scale() });
        format.setOpaque(false);
        let renderer = UIGraphicsImageRenderer::initWithSize_format(
            UIGraphicsImageRenderer::alloc(),
            size,
            &format,
        );
        let draw = block2::RcBlock::new(
            move |_: std::ptr::NonNull<UIGraphicsImageRendererContext>| {
                image.drawInRect(CGRect::new(CGPoint::ZERO, size))
            },
        );
        // SAFETY: the renderer runs the block synchronously and copies what it needs;
        // `draw` lives past the call.
        unsafe { renderer.imageWithActions(block2::RcBlock::as_ptr(&draw)) }
    } else {
        image
    };
    // SAFETY: `image` is the live decoded UIImage; `CGImage` is a plain getter returning an
    //         optional retained CGImage.
    if !node.background_image.is_empty() && unsafe { image.CGImage().is_none() } {
        return Err(Error::Measurement(
            "UIKit could not rasterize background image",
        ));
    }
    Ok(if node.kind == Kind::Image {
        image.imageWithRenderingMode(if node.image_tint.is_some() {
            objc2_ui_kit::UIImageRenderingMode::AlwaysTemplate
        } else {
            objc2_ui_kit::UIImageRenderingMode::AlwaysOriginal
        })
    } else {
        image
    })
}
/// Resolve a DSL icon name to an SF Symbol. Unknown names degrade to a
/// placeholder symbol (or an empty image) with a one-time warning.
pub(super) fn icon_image(name: &str) -> Retained<UIImage> {
    let symbol = |name: &str| UIImage::systemImageNamed(&NSString::from_str(name));
    if let Some(image) = sf_symbols::candidates(name)
        .iter()
        .find_map(|candidate| symbol(candidate))
    {
        return image;
    }
    sf_symbols::warn_once(&format!("icon:{name}"), || {
        format!("unknown icon {name:?} has no SF Symbol on iOS; showing a placeholder")
    });
    symbol(sf_symbols::PLACEHOLDER_SYMBOL).unwrap_or_else(UIImage::new)
}
