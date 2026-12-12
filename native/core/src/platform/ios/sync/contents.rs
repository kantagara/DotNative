//! Sync phase 7: virtual-list and scroll content, and focus requests.
use super::super::*;

impl NativeRegistry {
    /// `content` are the scroll views and virtual lists to reconfigure (their
    /// `begin_update` already ran); created and changed nodes also get their
    /// focus request applied.
    pub(super) fn configure_contents(
        &mut self,
        engine: &Engine,
        visit: &delta::Visit,
        content: &[u32],
    ) {
        let mut ids: Vec<u32> = visit.configure.iter().chain(content).copied().collect();
        // A scroll view whose adjusted inset UIKit changed since it was sized is
        // reconfigured too (O(scroll views), no children walk). It reports again
        // only once configured, as for the content ids.
        for (id, last) in &self.scroll_insets {
            let Some(scroll) = self
                .views
                .get(id)
                .and_then(|v| v.downcast_ref::<UIScrollView>())
            else {
                continue;
            };
            if scroll.adjustedContentInset() != *last && !ids.contains(id) {
                if let Some(native) = scroll.downcast_ref::<scroll::NativeScroll>() {
                    native.begin_update();
                    ids.push(*id);
                }
            }
        }
        ids.sort_unstable();
        ids.dedup();
        for id in ids {
            let node = engine.node(id).expect("content ids are live");
            if node.virtual_list {
                self.views[&id]
                    .downcast_ref::<collection::NativeCollection>()
                    .unwrap()
                    .configure(engine, &self.views, node, !self.applied.contains_key(&id));
            } else if node.kind == Kind::ScrollView {
                let extent = node
                    .children
                    .iter()
                    .filter_map(|id| engine.frame(*id).ok())
                    .fold(CGSize::ZERO, |size, f| {
                        CGSize::new(
                            size.width.max((f.x + f.width) as CGFloat),
                            size.height.max((f.y + f.height) as CGFloat),
                        )
                    });
                let scroll = self.views[&id].downcast_ref::<UIScrollView>().unwrap();
                let frame = engine.frame(id).expect("committed scroll frame");
                let horizontal = node.scroll_axis == 1;
                let inset = scroll.adjustedContentInset();
                self.scroll_insets.insert(id, inset);
                let viewport = CGSize::new(
                    (frame.width as CGFloat - inset.left - inset.right).max(0.),
                    (frame.height as CGFloat - inset.top - inset.bottom).max(0.),
                );
                if self.applied.get(&id).is_none_or(|old| {
                    !std::ptr::eq(&**old, node) && (old.scroll_axis != node.scroll_axis)
                }) {
                    scroll.setShowsHorizontalScrollIndicator(horizontal);
                    scroll.setShowsVerticalScrollIndicator(!horizontal);
                    scroll.setAlwaysBounceHorizontal(false);
                    scroll.setAlwaysBounceVertical(false);
                }
                let content_size = if horizontal {
                    CGSize::new(extent.width.max(viewport.width), viewport.height)
                } else {
                    CGSize::new(viewport.width, extent.height.max(viewport.height))
                };
                if scroll.contentSize() != content_size {
                    scroll.setContentSize(content_size);
                }
                if self.applied.get(&id).is_some_and(|old| {
                    !std::ptr::eq(&**old, node) && (old.scroll_axis != node.scroll_axis)
                }) {
                    scroll.setContentOffset(CGPoint::new(-inset.left, -inset.top));
                }
                scroll
                    .downcast_ref::<scroll::NativeScroll>()
                    .unwrap()
                    .configure(node, !self.applied.contains_key(&id));
            }
            if node.kind == Kind::TextField
                && node.control.focus_revision > 0
                && self.applied.get(&id).is_none_or(|old| {
                    !std::ptr::eq(&**old, node)
                        && (old.control.focus_revision != node.control.focus_revision)
                })
            {
                if node.control.focus_requested {
                    self.views[&id].becomeFirstResponder();
                } else {
                    self.views[&id].resignFirstResponder();
                }
            }
        }
    }
}
