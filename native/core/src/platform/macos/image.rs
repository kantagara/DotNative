use super::*;

/// One decoded NSImage per interned payload (see `apple::image_cache`). The bitmap
/// is decoded up front so Core Animation does not decode it during a commit.
fn data_image(bytes: &std::sync::Arc<[u8]>) -> Option<Retained<NSImage>> {
    thread_local! {
        static CACHE: std::cell::RefCell<crate::platform::apple::image_cache::ImageCache<NSImage>> =
            const { std::cell::RefCell::new(crate::platform::apple::image_cache::ImageCache::new()) };
    }
    CACHE.with(|cache| {
        cache.borrow_mut().get_or_decode(bytes, |bytes| {
            NSImage::initWithData(NSImage::alloc(), &NSData::with_bytes(bytes))
        })
    })
}
pub(in crate::platform) fn decoded_image(node: &Node) -> Result<Retained<NSImage>> {
    let image = if node.kind == Kind::Icon {
        Some(icon_image(&node.text))
    } else {
        data_image(&node.image)
    };
    let image = image.ok_or(Error::Measurement("AppKit could not decode image"))?;
    if !node.background_image.is_empty()
        // SAFETY: `image` is the live NSImage under validation; a null rect, context and hints are
        //         the documented "no hint" arguments, and the call runs on the main thread.
        && unsafe {
            image
                .CGImageForProposedRect_context_hints(std::ptr::null_mut(), None, None)
                .is_none()
        }
    {
        return Err(Error::Measurement(
            "AppKit could not rasterize background image",
        ));
    }
    if node.kind == Kind::Image {
        image.setTemplate(node.image_tint.is_some());
    }
    Ok(image)
}
/// Resolve a DSL icon name to an SF Symbol. Unknown names degrade to a
/// placeholder symbol (or an empty image) with a one-time warning.
pub(super) fn icon_image(name: &str) -> Retained<NSImage> {
    let symbol = |name: &str| {
        NSImage::imageWithSystemSymbolName_accessibilityDescription(&NSString::from_str(name), None)
    };
    if let Some(image) = sf_symbols::candidates(name)
        .iter()
        .find_map(|candidate| symbol(candidate))
    {
        return image;
    }
    sf_symbols::warn_once(&format!("icon:{name}"), || {
        format!("unknown icon {name:?} has no SF Symbol on macOS; showing a placeholder")
    });
    symbol(sf_symbols::PLACEHOLDER_SYMBOL)
        .unwrap_or_else(|| NSImage::initWithSize(NSImage::alloc(), CGSize::new(16., 16.)))
}
