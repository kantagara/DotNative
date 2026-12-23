//! Which views of a departed row an incoming row of another shape can take over.
//!
//! Chat rows differ by a reply, an image or a reaction. Most of their views still
//! serve the same purpose, so only the difference has to be created.
/// (kind, child count) of every node of a row tree in preorder.
type Nodes = [(u8, usize)];

/// Pairs (old, new) of preorder positions with the same kind, parents before children.
/// A pair's children pair only with each other and keep their order. Empty when the
/// roots differ.
pub(super) fn align(old: &Nodes, new: &Nodes) -> Vec<(usize, usize)> {
    let mut pairs = Vec::new();
    if let (Some((from, _)), Some((to, _))) = (old.first(), new.first()) {
        if from == to {
            pair(old, 0, new, 0, &mut pairs);
        }
    }
    pairs
}

fn pair(old: &Nodes, from: usize, new: &Nodes, to: usize, pairs: &mut Vec<(usize, usize)>) {
    pairs.push((from, to));
    let candidates = children(old, from);
    let mut next = 0;
    for child in children(new, to) {
        let matching = candidates[next..]
            .iter()
            .position(|candidate| old[*candidate].0 == new[child].0);
        // Without a match the candidates stay available for the next child.
        if let Some(skipped) = matching {
            pair(old, candidates[next + skipped], new, child, pairs);
            next += skipped + 1;
        }
    }
}

/// The positions of the direct children of the node at `parent`.
fn children(shape: &Nodes, parent: usize) -> Vec<usize> {
    let mut positions = Vec::with_capacity(shape[parent].1);
    let mut position = parent + 1;
    for _ in 0..shape[parent].1 {
        positions.push(position);
        position = after(shape, position);
    }
    positions
}

/// The position behind the subtree that starts at `position`.
fn after(shape: &Nodes, position: usize) -> usize {
    let mut unread = 1;
    let mut next = position;
    while unread > 0 {
        unread += shape[next].1;
        unread -= 1;
        next += 1;
    }
    next
}

#[cfg(test)]
mod tests {
    use super::*;

    const BOX: u8 = 1;
    const TEXT: u8 = 2;
    const IMAGE: u8 = 8;

    #[test]
    fn equal_shapes_pair_completely() {
        let row = vec![(BOX, 2), (BOX, 1), (TEXT, 0), (TEXT, 0)];
        assert_eq!(align(&row, &row), [(0, 0), (1, 1), (2, 2), (3, 3)]);
    }

    #[test]
    fn a_missing_or_an_extra_child_leaves_the_others_paired() {
        // avatar, [name, body, picture] and avatar, [name, body]
        let picture = vec![
            (BOX, 2),
            (IMAGE, 0),
            (BOX, 3),
            (TEXT, 0),
            (TEXT, 0),
            (IMAGE, 0),
        ];
        let plain = vec![(BOX, 2), (IMAGE, 0), (BOX, 2), (TEXT, 0), (TEXT, 0)];
        let shared = [(0, 0), (1, 1), (2, 2), (3, 3), (4, 4)];
        assert_eq!(align(&picture, &plain), shared);
        assert_eq!(align(&plain, &picture), shared);
    }

    #[test]
    fn a_kind_without_a_match_does_not_use_up_the_candidates() {
        let old = vec![(BOX, 2), (TEXT, 0), (TEXT, 0)];
        let new = vec![(BOX, 3), (IMAGE, 0), (TEXT, 0), (TEXT, 0)];
        assert_eq!(align(&old, &new), [(0, 0), (1, 2), (2, 3)]);
    }

    #[test]
    fn different_roots_share_nothing() {
        assert!(align(&[(BOX, 0)], &[(TEXT, 0)]).is_empty());
        assert!(align(&[], &[(TEXT, 0)]).is_empty());
    }
}
