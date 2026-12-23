//! Which rows left and entered a list.
use super::*;
use std::collections::HashSet;

/// Deleted indices (in the old list) and inserted indices (in the new list), or `None` when the
/// change is not a pure removal/insertion (duplicates, reordered survivors) or too large to be
/// worth a batch update.
pub(super) fn row_diff(old: &[u32], new: &[u32]) -> Option<(Vec<usize>, Vec<usize>)> {
    let new_set: HashSet<u32> = new.iter().copied().collect();
    let old_set: HashSet<u32> = old.iter().copied().collect();
    if new_set.len() != new.len() || old_set.len() != old.len() {
        return None;
    }
    let deleted: Vec<usize> = (0..old.len())
        .filter(|&i| !new_set.contains(&old[i]))
        .collect();
    let inserted: Vec<usize> = (0..new.len())
        .filter(|&i| !old_set.contains(&new[i]))
        .collect();
    if deleted.len() + inserted.len() > 64 {
        return None;
    }
    let kept_old = old.iter().filter(|id| new_set.contains(id));
    let kept_new = new.iter().filter(|id| old_set.contains(id));
    kept_old.eq(kept_new).then_some((deleted, inserted))
}
pub(super) fn index_path(item: usize) -> Retained<NSIndexPath> {
    // SAFETY: `NSIndexPath::class()` is the NSIndexPath class; `indexPathForItem:inSection:` takes
    //         two NSIntegers and returns a retained, non-null index path.
    unsafe {
        msg_send![NSIndexPath::class(), indexPathForItem: item as NSInteger, inSection: 0isize]
    }
}
pub(super) fn index_paths(items: &[usize]) -> Retained<NSArray<NSIndexPath>> {
    let paths: Vec<_> = items.iter().map(|&item| index_path(item)).collect();
    NSArray::from_retained_slice(&paths)
}
