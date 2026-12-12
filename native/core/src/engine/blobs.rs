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
    let key = sample_hash(bytes);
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

/// Hashes the length and a bounded sample of `bytes` (both ends plus evenly
/// spaced words). A row scrolled into a list re-sends hundreds of kilobytes of
/// thumbnails; hashing all of it cost more than the comparison that follows a
/// match and decides alone whether two payloads are the same.
fn sample_hash(bytes: &[u8]) -> u64 {
    const EDGE: usize = 64;
    const WORDS: usize = 64;
    let mut hasher = std::collections::hash_map::DefaultHasher::new();
    bytes.len().hash(&mut hasher);
    if bytes.len() <= 2 * EDGE + 8 * WORDS {
        bytes.hash(&mut hasher);
    } else {
        bytes[..EDGE].hash(&mut hasher);
        bytes[bytes.len() - EDGE..].hash(&mut hasher);
        let step = (bytes.len() - 2 * EDGE) / WORDS;
        for word in 0..WORDS {
            let at = EDGE + word * step;
            bytes[at..at + 8].hash(&mut hasher);
        }
    }
    hasher.finish()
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
    fn large_payloads_differing_outside_the_hashed_sample_stay_distinct() {
        let a = vec![7u8; 100_000];
        let mut b = a.clone();
        // Byte 1000 is in neither edge nor any sampled word (the first word is
        // at 64..72 and the next more than a kilobyte later).
        b[1000] = 8;
        assert_eq!(super::sample_hash(&a), super::sample_hash(&b));
        let (first, second, again) = (intern(&a), intern(&b), intern(&a));
        assert!(!Arc::ptr_eq(&first, &second));
        assert!(Arc::ptr_eq(&first, &again));
        assert_eq!(&*second, &b[..]);
        let mut c = a.clone();
        c.push(7);
        assert_ne!(super::sample_hash(&a), super::sample_hash(&c));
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
