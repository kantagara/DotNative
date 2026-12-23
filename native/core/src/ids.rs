//! Maps and sets keyed by node ids.
//!
//! A commit looks ids up thousands of times. The standard hasher resists chosen keys, which costs
//! most of such a lookup; node ids are handed out by the framework in order, so one
//! multiplication spreads them well enough.

use std::hash::{BuildHasherDefault, Hasher};

pub type IdMap<V> = std::collections::HashMap<u32, V, BuildHasherDefault<IdHasher>>;
pub type IdSet = std::collections::HashSet<u32, BuildHasherDefault<IdHasher>>;
/// A map whose clones share their contents.
pub type SharedIdMap<V> =
    imbl::GenericHashMap<u32, V, BuildHasherDefault<IdHasher>, imbl::shared_ptr::DefaultSharedPtr>;

#[derive(Clone, Copy, Default)]
pub struct IdHasher(u64);

impl Hasher for IdHasher {
    fn write_u32(&mut self, id: u32) {
        // 2^64 / golden ratio. The best mixed bits are the high ones, and the maps read both ends.
        let mixed = u64::from(id).wrapping_mul(0x9E37_79B9_7F4A_7C15);
        self.0 = mixed ^ (mixed >> 32);
    }

    fn write(&mut self, _: &[u8]) {
        unreachable!("node ids are u32")
    }

    fn finish(&self) -> u64 {
        self.0
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn neighbouring_ids_do_not_collide() {
        let hashes = |bits: fn(u64) -> u64| {
            let distinct: std::collections::HashSet<u64> = (1..=4096)
                .map(|id| {
                    let mut hasher = IdHasher::default();
                    hasher.write_u32(id);
                    bits(hasher.finish())
                })
                .collect();
            distinct.len()
        };
        assert_eq!(hashes(|hash| hash), 4096);
        // What one level of a shared map and one group of a plain map see.
        assert_eq!(hashes(|hash| hash & 31), 32);
        assert_eq!(hashes(|hash| hash >> 57), 128);
        assert!(hashes(|hash| hash & 0xFFFF) > 3800);
    }
}
