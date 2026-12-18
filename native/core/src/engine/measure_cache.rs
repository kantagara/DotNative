//! Native sizes of text-bearing leaves, shared by every node with the same
//! measured content. A row scrolled into a virtual list is a set of new nodes,
//! but most of its labels repeat ones measured before (and all of them do when
//! the row is scrolled back in), so their sizes never reach the platform again.

use super::Node;
use std::{
    collections::HashMap,
    hash::{Hash, Hasher},
    sync::Arc,
};
use taffy::prelude::*;

/// Taffy's exact question about a leaf.
pub(super) type Query = (Size<Option<f32>>, Size<AvailableSpace>);

/// Distinct contents kept per generation; two generations are alive at most.
const LIMIT: usize = 2048;
/// Distinct queries kept per content.
const QUERIES: usize = 16;

struct Content {
    /// Never reused; names this content to `Measure::measure_content`.
    token: u64,
    node: Arc<Node>,
    sizes: Vec<(Query, Size<f32>)>,
}

/// Where a node's content lives: the node state it was resolved for, the
/// content hash and the content token.
type Resolved = (Arc<Node>, u64, u64);

#[derive(Default)]
pub(super) struct MeasureCache {
    /// Skips hashing while a node is unchanged. The `Arc` keeps the address
    /// from being reused by another node state.
    by_id: HashMap<u32, Resolved>,
    /// Contents by hash. Lookups promote from `previous`; once `current` is
    /// full it becomes `previous`, so contents unused for a generation go.
    current: HashMap<u64, Vec<Content>>,
    previous: HashMap<u64, Vec<Content>>,
    /// Contents in `current`.
    live: usize,
    last_token: u64,
    /// Tests: every question goes to the platform (the from-scratch oracle).
    #[cfg(test)]
    bypass: bool,
}

impl MeasureCache {
    /// The content token of `node` and its cached answer to `query`, if any.
    pub(super) fn get(
        &mut self,
        id: u32,
        node: &Arc<Node>,
        query: &Query,
    ) -> (u64, Option<Size<f32>>) {
        let content = self.content(id, node);
        let size = content.sizes.iter().find(|(q, _)| q == query).map(|e| e.1);
        (content.token, size)
    }

    /// Records the platform's answer for the content of `node`.
    pub(super) fn insert(&mut self, id: u32, node: &Arc<Node>, query: Query, size: Size<f32>) {
        let content = self.content(id, node);
        if content.sizes.len() >= QUERIES {
            content.sizes.clear();
        }
        content.sizes.push((query, size));
    }

    /// Forgets a deleted node. Its content stays for nodes that repeat it.
    pub(super) fn forget(&mut self, id: u32) {
        self.by_id.remove(&id);
    }

    /// Rejected candidates may leave entries for nodes that never committed,
    /// so the per-node map is bounded by the committed tree.
    pub(super) fn retain_nodes(&mut self, nodes: usize, live: impl Fn(u32, &Arc<Node>) -> bool) {
        if self.by_id.len() > 2 * nodes + 1024 {
            self.by_id.retain(|id, (node, ..)| live(*id, node));
        }
    }

    #[cfg(test)]
    pub(super) fn node_count(&self) -> usize {
        self.by_id.len()
    }

    /// Tests: stop sharing and caching sizes; see `bypassed`.
    #[cfg(test)]
    pub(super) fn bypass(&mut self) {
        self.bypass = true;
    }

    /// Always false outside tests.
    pub(super) fn bypassed(&self) -> bool {
        #[cfg(test)]
        return self.bypass;
        #[cfg(not(test))]
        false
    }

    fn content(&mut self, id: u32, node: &Arc<Node>) -> &mut Content {
        let known = self
            .by_id
            .get(&id)
            .filter(|(resolved, ..)| Arc::ptr_eq(resolved, node))
            .map(|(_, hash, token)| (*hash, *token));
        let hash = known.map_or_else(|| content_hash(node), |(hash, _)| hash);
        let matches = |content: &Content| {
            known.is_some_and(|(_, token)| content.token == token)
                || measured_alike(&content.node, node)
        };
        let found = self
            .current
            .get(&hash)
            .and_then(|bucket| bucket.iter().position(&matches));
        let index = match found {
            Some(index) => index,
            None => {
                if self.live >= LIMIT {
                    self.previous = std::mem::take(&mut self.current);
                    self.live = 0;
                }
                let kept = self.previous.get_mut(&hash).and_then(|bucket| {
                    let index = bucket.iter().position(&matches)?;
                    Some(bucket.swap_remove(index))
                });
                let content = kept.unwrap_or_else(|| {
                    self.last_token += 1;
                    Content {
                        token: self.last_token,
                        node: node.clone(),
                        sizes: Vec::new(),
                    }
                });
                self.live += 1;
                let bucket = self.current.entry(hash).or_default();
                bucket.push(content);
                bucket.len() - 1
            }
        };
        let bucket = self.current.entry(hash).or_default();
        let content = &mut bucket[index];
        if known.is_none_or(|(_, token)| token != content.token) {
            self.by_id.insert(id, (node.clone(), hash, content.token));
        }
        content
    }
}

/// Narrows the search; `measured_alike` decides.
fn content_hash(node: &Node) -> u64 {
    let mut hasher = std::collections::hash_map::DefaultHasher::new();
    (node.kind as u8).hash(&mut hasher);
    node.text.hash(&mut hasher);
    node.style.font_size.to_bits().hash(&mut hasher);
    node.typography.weight.hash(&mut hasher);
    node.text_runs.len().hash(&mut hasher);
    hasher.finish()
}

/// Whether the platform measures both nodes identically. Everything a native
/// measurer may read is compared; what is skipped is tree structure, identity
/// and state that never takes part in layout (`Engine::needs_layout`).
/// The pattern is exhaustive so a new `Node` field has to be classified here.
fn measured_alike(a: &Node, b: &Node) -> bool {
    let Node {
        kind,
        text,
        style,
        layout,
        advanced_layout,
        resolved_flow,
        extended_layout,
        visual: _,
        projection: _,
        background_image: _,
        background_fit: _,
        image_tint: _,
        image_fit: _,
        font_revision,
        revision: _,
        font_asset,
        font_axes,
        text_runs,
        enabled: _,
        decoration: _,
        z_index: _,
        paint_children: _,
        gradient: _,
        typography,
        behavior,
        control,
        text_input,
        image,
        header,
        bottom_navigation: _,
        desktop_navigation: _,
        contain_scroll,
        scroll_axis,
        scroll_position: _,
        layout_observer: _,
        virtual_list: _,
        navigation_transition: _,
        navigation_duration: _,
        navigation_easing: _,
        platform_view: _,
        modal: _,
        back_intercept: _,
        gestures: _,
        refresh: _,
        swipe_actions: _,
        children: _,
        widget,
        mirror_in_rtl,
        semantics: _,
        accessibility_actions: _,
    } = a;
    *kind == b.kind
        && *text == b.text
        && *style == b.style
        && *layout == b.layout
        && *advanced_layout == b.advanced_layout
        && *resolved_flow == b.resolved_flow
        && *extended_layout == b.extended_layout
        && *font_revision == b.font_revision
        && *font_asset == b.font_asset
        && *font_axes == b.font_axes
        && *text_runs == b.text_runs
        && *typography == b.typography
        && *behavior == b.behavior
        && *control == b.control
        && *text_input == b.text_input
        && (Arc::ptr_eq(image, &b.image) || *image == b.image)
        && *header == b.header
        && *contain_scroll == b.contain_scroll
        && *scroll_axis == b.scroll_axis
        && *widget == b.widget
        && *mirror_in_rtl == b.mirror_in_rtl
}

#[cfg(test)]
#[allow(clippy::unwrap_used)]
mod tests {
    use super::*;
    use crate::{
        engine::{test_tree::CountingMeasure, Engine},
        protocol::Kind,
        testing::BatchBuilder,
    };

    const QUERY: Query = (
        Size {
            width: None,
            height: None,
        },
        Size {
            width: AvailableSpace::MaxContent,
            height: AvailableSpace::MaxContent,
        },
    );
    const SIZE: Size<f32> = Size {
        width: 30.,
        height: 20.,
    };

    fn engine(build: impl FnOnce(&mut BatchBuilder)) -> Engine {
        let mut e = Engine::new(Box::new(CountingMeasure(Default::default())));
        let mut b = BatchBuilder::default();
        b.viewport(300., 2000.).create(1, 1);
        build(&mut b);
        b.root(1);
        e.flush(&b.finish()).unwrap();
        e
    }

    #[test]
    fn nodes_share_a_content_only_when_everything_measured_is_equal() {
        let e = engine(|b| {
            b.create(10, 2).text(10, "a");
            // Alike: same text, and state that never takes part in layout.
            b.create(11, 2).text(11, "a");
            b.create(12, 2).text(12, "a").z_index(12, 3);
            // Not alike: text, style, padding, kind.
            b.create(13, 2).text(13, "b");
            b.create(14, 2).text(14, "a").background(14, [9, 9, 9, 255]);
            b.create(15, 2).text(15, "a").padding(15, 4.);
            b.create(16, 3).text(16, "a");
            b.children(1, &[10, 11, 12, 13, 14, 15, 16]);
        });
        let mut cache = MeasureCache::default();
        let node = |id: u32| e.model.nodes[&id].clone();
        let (token, size) = cache.get(10, &node(10), &QUERY);
        assert_eq!(size, None);
        cache.insert(10, &node(10), QUERY, SIZE);
        for id in [11, 12] {
            assert_eq!(
                cache.get(id, &node(id), &QUERY),
                (token, Some(SIZE)),
                "{id}"
            );
        }
        let mut tokens = vec![token];
        for id in [13, 14, 15, 16] {
            let (other, size) = cache.get(id, &node(id), &QUERY);
            assert_eq!(size, None, "{id}");
            assert!(!tokens.contains(&other), "{id}");
            tokens.push(other);
        }
        // Another question about a known content is not answered from this one.
        let mut wider = QUERY;
        wider.1.width = AvailableSpace::Definite(10.);
        assert_eq!(cache.get(11, &node(11), &wider), (token, None));
        // A changed node is resolved again, to the content it has now.
        let other = Arc::new(Node {
            text: "b".into(),
            ..(*node(10)).clone()
        });
        assert_eq!(cache.get(10, &other, &QUERY).0, tokens[1]);
        cache.forget(10);
        assert_eq!(cache.node_count(), 6);
    }

    #[test]
    fn alike_means_equal_in_every_measured_field() {
        let e = engine(|b| {
            b.create(10, 2).text(10, "text").children(1, &[10]);
        });
        let base = (*e.model.nodes[&10]).clone();
        let alike = |change: &dyn Fn(&mut Node)| {
            let mut other = base.clone();
            change(&mut other);
            measured_alike(&base, &other) && measured_alike(&other, &base)
        };
        assert!(alike(&|_| {}));
        // Same length, same hash inputs otherwise: the text itself is compared.
        assert!(!alike(&|n| n.text = "tex7".into()));
        assert!(!alike(&|n| n.kind = Kind::Button));
        assert!(!alike(&|n| n.style.font_size = 18.));
        assert!(!alike(&|n| n.style.padding = 2.));
        assert!(!alike(&|n| n.typography.weight = 700));
        assert!(!alike(&|n| n.typography.max_lines = 1));
        assert!(!alike(&|n| n.typography.letter_spacing = 1.));
        assert!(!alike(&|n| n.font_revision = 1));
        assert!(!alike(&|n| n.font_axes = Arc::from([(*b"wght", 500.)])));
        assert!(!alike(&|n| n.resolved_flow = 2));
        assert!(!alike(&|n| n.layout.width = Some(40.)));
        assert!(!alike(&|n| n.extended_layout.padding[0] = Some(3.)));
        assert!(!alike(&|n| n.advanced_layout.logical[2] = Some(3.)));
        assert!(!alike(&|n| n.control.placeholder = "p".into()));
        assert!(!alike(&|n| n.image = Arc::from([1u8, 2])));
        // Identity, tree structure and presentation-only state are not.
        assert!(alike(&|n| n.revision = 99));
        assert!(alike(&|n| n.z_index = 4));
        assert!(alike(&|n| n.enabled = false));
        assert!(alike(&|n| n.children = vec![5]));
        assert!(alike(&|n| n.layout_observer = 7));
        assert!(alike(&|n| n.visual.opacity = 0.5));
    }

    #[test]
    fn contents_unused_for_a_generation_go_and_tokens_are_never_reused() {
        let e = engine(|b| {
            b.create(10, 2).text(10, "base").children(1, &[10]);
        });
        let content = |index: usize| {
            Arc::new(Node {
                text: format!("text {index}").into(),
                ..(*e.model.nodes[&10]).clone()
            })
        };
        let mut cache = MeasureCache::default();
        let first = content(0);
        let (token, _) = cache.get(10, &first, &QUERY);
        cache.insert(10, &first, QUERY, SIZE);
        let mut last = token;
        // Fill the generation; the first content moves to the previous one...
        for index in 1..=LIMIT {
            let (next, size) = cache.get(11, &content(index), &QUERY);
            assert_eq!(size, None);
            assert!(next > last);
            last = next;
        }
        assert!(cache.previous.values().flatten().any(|c| c.token == token));
        // ...from where a use brings it back, sizes and token included.
        assert_eq!(cache.get(12, &content(0), &QUERY), (token, Some(SIZE)));
        assert!(cache.current.values().flatten().any(|c| c.token == token));
        // Unused for a whole generation it is dropped; the content then gets a
        // new token, so a prototype configured for the old one is never trusted.
        for index in 0..2 * LIMIT {
            cache.get(11, &content(LIMIT + 1 + index), &QUERY);
        }
        let contents = |cache: &MeasureCache| {
            cache
                .current
                .values()
                .chain(cache.previous.values())
                .flatten()
                .count()
        };
        assert!(contents(&cache) <= 2 * LIMIT);
        let (again, size) = cache.get(12, &content(0), &QUERY);
        assert_eq!(size, None);
        assert!(again > last + 2 * LIMIT as u64 - 1);
        cache.retain_nodes(0, |_, _| false);
        assert_eq!(cache.node_count(), 3);
    }

    #[test]
    fn the_questions_kept_per_content_are_bounded() {
        let e = engine(|b| {
            b.create(10, 2).text(10, "base").children(1, &[10]);
        });
        let node = e.model.nodes[&10].clone();
        let mut cache = MeasureCache::default();
        let query = |width: usize| {
            let mut query = QUERY;
            query.1.width = AvailableSpace::Definite(width as f32);
            query
        };
        for width in 0..=QUERIES {
            cache.insert(10, &node, query(width), SIZE);
        }
        assert_eq!(cache.get(10, &node, &query(0)).1, None);
        assert_eq!(cache.get(10, &node, &query(QUERIES)).1, Some(SIZE));
    }
}
