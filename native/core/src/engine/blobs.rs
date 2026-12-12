//! Interning for image payloads. The managed side sends an image's bytes again with
//! every node that shows it (each list row scrolled in carries the same thumbnail).
//! Sharing one `Arc<[u8]>` per distinct payload turns every later comparison into a
//! pointer check and lets the platform image caches key on the allocation.
use std::cell::RefCell;
use std::hash::{Hash, Hasher};
use std::sync::Arc;

/// Distinct payloads kept; enough for a screen of thumbnails plus icons.
const LIMIT: usize = 64;

thread_local! {
    static RECENT: RefCell<Vec<(u64, Arc<[u8]>)>> = const { RefCell::new(Vec::new()) };
}

/// The shared allocation for `bytes`: an earlier identical payload when one is
/// still recent, otherwise a new one that later identical payloads will share.
pub(crate) fn intern(bytes: &[u8]) -> Arc<[u8]> {
    if bytes.is_empty() {
        return Arc::from([]);
    }
    let mut hasher = std::collections::hash_map::DefaultHasher::new();
    bytes.hash(&mut hasher);
    let key = hasher.finish();
    RECENT.with(|recent| {
        let mut recent = recent.borrow_mut();
        // The hash only narrows the search; the payload comparison makes a
        // collision harmless.
        if let Some(index) = recent.iter().position(|(k, b)| *k == key && **b == *bytes) {
            let entry = recent.remove(index);
            let shared = entry.1.clone();
            recent.push(entry); // most recently used last
            return shared;
        }
        let shared: Arc<[u8]> = Arc::from(bytes);
        if recent.len() == LIMIT {
            recent.remove(0);
        }
        recent.push((key, shared.clone()));
        shared
    })
}

/// Distinct payload ids remembered; an evicted payload simply gets a fresh id
/// the next time it is asked for (a cache miss on the platform side, never a
/// wrong image).
const ID_LIMIT: usize = 256;

/// The last id handed out and the payloads that still have one.
type Ids = (u64, Vec<(Arc<[u8]>, u64)>);

thread_local! {
    static IDS: RefCell<Ids> = const { RefCell::new((0, Vec::new())) };
}

/// A process-unique, never reused identifier for an interned payload (0 for an
/// empty one). The entry holds a clone of the `Arc`, so the allocation address
/// cannot be reused by another payload while its id is remembered. Platforms
/// that decode images outside Rust (Java, WinUI) key their caches on this
/// instead of hashing or re-sending the bytes.
#[allow(dead_code)]
pub(crate) fn id(bytes: &Arc<[u8]>) -> u64 {
    if bytes.is_empty() {
        return 0;
    }
    IDS.with(|ids| {
        let (next, entries) = &mut *ids.borrow_mut();
        if let Some(index) = entries.iter().position(|(b, _)| Arc::ptr_eq(b, bytes)) {
            let entry = entries.remove(index);
            let id = entry.1;
            entries.push(entry);
            return id;
        }
        *next += 1;
        if entries.len() == ID_LIMIT {
            entries.remove(0);
        }
        entries.push((bytes.clone(), *next));
        *next
    })
}

/// A small most-recently-used cache of decoded values keyed by payload
/// allocation (see [`intern`]). Holding the `Arc` keeps the address unique.
#[allow(dead_code)]
pub(crate) struct BlobCache<T: Clone, const LIMIT: usize> {
    entries: Vec<(Arc<[u8]>, T)>,
}

#[allow(dead_code)]
impl<T: Clone, const LIMIT: usize> BlobCache<T, LIMIT> {
    pub(crate) const fn new() -> Self {
        Self {
            entries: Vec::new(),
        }
    }

    /// The cached value for `bytes`, or `decode(bytes)` stored for next time.
    pub(crate) fn get_or_decode(
        &mut self,
        bytes: &Arc<[u8]>,
        decode: impl FnOnce(&[u8]) -> Option<T>,
    ) -> Option<T> {
        if let Some(index) = self.entries.iter().position(|(b, _)| Arc::ptr_eq(b, bytes)) {
            let entry = self.entries.remove(index);
            let value = entry.1.clone();
            self.entries.push(entry);
            return Some(value);
        }
        let value = decode(bytes)?;
        if self.entries.len() == LIMIT {
            self.entries.remove(0);
        }
        self.entries.push((bytes.clone(), value.clone()));
        Some(value)
    }
}

#[cfg(test)]
mod tests {
    use super::intern;
    use std::sync::Arc;

    #[test]
    fn identical_payloads_share_one_allocation() {
        let a = intern(&[1, 2, 3]);
        let b = intern(&[1, 2, 3]);
        let c = intern(&[1, 2, 4]);
        assert!(Arc::ptr_eq(&a, &b));
        assert!(!Arc::ptr_eq(&a, &c));
        assert_eq!(&*c, &[1, 2, 4]);
        assert!(intern(&[]).is_empty());
    }

    #[test]
    fn ids_are_stable_per_allocation_and_distinct_across_payloads() {
        let a = intern(&[9, 9, 1]);
        let b = intern(&[9, 9, 1]);
        let c = intern(&[9, 9, 2]);
        assert_ne!(super::id(&a), 0);
        assert_eq!(super::id(&a), super::id(&b));
        assert_ne!(super::id(&a), super::id(&c));
        assert_eq!(super::id(&intern(&[])), 0);
    }

    #[test]
    fn blob_cache_decodes_each_allocation_once() {
        let mut cache = super::BlobCache::<u8, 2>::new();
        let a = intern(&[7, 7, 1]);
        let mut calls = 0;
        for _ in 0..3 {
            let value = cache.get_or_decode(&a, |_| {
                calls += 1;
                Some(1)
            });
            assert_eq!(value, Some(1));
        }
        assert_eq!(calls, 1);
        assert_eq!(cache.get_or_decode(&intern(&[7, 7, 2]), |_| None), None);
    }
}
