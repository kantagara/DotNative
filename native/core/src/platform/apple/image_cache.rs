//! A small most-recently-used cache of decoded images keyed by payload allocation.
//! The engine interns image payloads (`engine::blobs`), so every node showing the
//! same picture holds the same `Arc<[u8]>`: a pointer check finds it, and UIKit or
//! AppKit decode each picture once instead of once per list row.
use objc2::rc::Retained;
use objc2::Message;
use std::sync::Arc;

/// Distinct decoded images kept per thread.
const LIMIT: usize = 32;

pub(crate) struct ImageCache<T: Message> {
    entries: Vec<(Arc<[u8]>, Retained<T>)>,
}

impl<T: Message> ImageCache<T> {
    pub(crate) const fn new() -> Self {
        Self {
            entries: Vec::new(),
        }
    }

    /// The cached image for `bytes`, or `decode(bytes)` stored for next time.
    pub(crate) fn get_or_decode(
        &mut self,
        bytes: &Arc<[u8]>,
        decode: impl FnOnce(&[u8]) -> Option<Retained<T>>,
    ) -> Option<Retained<T>> {
        if let Some(index) = self.entries.iter().position(|(b, _)| Arc::ptr_eq(b, bytes)) {
            let entry = self.entries.remove(index);
            let image = entry.1.clone();
            self.entries.push(entry); // most recently used last
            return Some(image);
        }
        let image = decode(bytes)?;
        if self.entries.len() == LIMIT {
            self.entries.remove(0);
        }
        self.entries.push((bytes.clone(), image.clone()));
        Some(image)
    }
}
