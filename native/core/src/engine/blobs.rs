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
}
