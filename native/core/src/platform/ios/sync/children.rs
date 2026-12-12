//! Sync phase 5: detach dropped children, attach and z-order the current
//! children, then raise paint-order children.
use super::super::*;

/// True when the children both lists share keep their relative order, so the
/// surviving views can stay mounted and only added or dropped ones move.
fn stable_order(old: &[u32], new: &[u32]) -> bool {
    old.iter()
        .filter(|id| new.contains(id))
        .eq(new.iter().filter(|id| old.contains(id)))
}

impl NativeRegistry {
    pub(super) fn attach_children(
        &mut self,
        engine: &Engine,
        delta: &crate::PresentDelta,
        visit: &delta::Visit,
    ) {
        let virtual_parent = |id: u32| delta::is_virtual_parent(engine, id);
        // Nodes whose previous node (if any) can differ: only changed ones have
        // both an old and a new node to compare, created ones are handled below.
        let previous: Vec<u32> = if delta.full {
            self.applied.keys().copied().collect()
        } else {
            delta.changed.iter().copied().collect()
        };
        // Detach dropped children first, so reparenting cannot temporarily create
        // a UIKit ancestor cycle when the new valid tree inverts old ancestry.
        // A child that stays under its parent keeps its view in place: removing
        // a view from the window resigns its first responder, so a text field
        // would lose focus (and dismiss the keyboard) whenever a sibling changed.
        for id in &previous {
            let Some(old) = self.applied.get(id) else {
                continue;
            };
            let Some(new) = engine
                .node(*id)
                .filter(|new| !std::ptr::eq(*new, &**old) && new.children != old.children)
            else {
                continue;
            };
            if old.kind == Kind::Navigation || virtual_parent(*id) {
                continue;
            }
            let stable = stable_order(&old.children, &new.children);
            for child in &old.children {
                // Presented modal hosts live in their UIKit container.
                if engine
                    .node(*child)
                    .is_some_and(|n| n.kind == Kind::ModalHost)
                {
                    continue;
                }
                if stable && new.children.contains(child) {
                    continue;
                }
                if let Some(view) = self.views.get(child) {
                    view.removeFromSuperview();
                }
            }
        }
        for id in visit.configure.iter().copied() {
            let node = engine.node(id).expect("configure ids are live");
            if self
                .applied
                .get(&id)
                .is_none_or(|old| !std::ptr::eq(&**old, node) && (old.children != node.children))
            {
                if node.kind == Kind::Navigation || virtual_parent(id) {
                    continue;
                }
                let parent = &self.views[&id];
                let children: Vec<u32> = node
                    .children
                    .iter()
                    .copied()
                    .filter(|child| {
                        !engine
                            .node(*child)
                            .is_some_and(|n| n.kind == Kind::ModalHost)
                    })
                    .collect();
                for (index, child) in children.iter().enumerate() {
                    let view = &self.views[child];
                    if view
                        .superview()
                        .is_some_and(|superview| std::ptr::eq(&*superview, &**parent))
                    {
                        continue;
                    }
                    // Z-order follows child order: slot the view in after its
                    // previous sibling, or before the next one already in place.
                    if let Some(previous) = index.checked_sub(1).map(|i| &self.views[&children[i]])
                    {
                        parent.insertSubview_aboveSubview(view, previous);
                    } else if let Some(next) =
                        children[1..].iter().map(|c| &self.views[c]).find(|v| {
                            v.superview()
                                .is_some_and(|superview| std::ptr::eq(&*superview, &**parent))
                        })
                    {
                        parent.insertSubview_belowSubview(view, next);
                    } else {
                        parent.addSubview(view);
                    }
                }
            }
        }
        for id in visit.configure.iter().copied() {
            let node = engine.node(id).expect("configure ids are live");
            if node.kind != Kind::Navigation
                && !virtual_parent(id)
                && self.applied.get(&id).is_none_or(|old| {
                    !std::ptr::eq(&**old, node)
                        && ({
                            old.paint_children != node.paint_children
                                || old.children != node.children
                        })
                })
            {
                for child in &node.paint_children {
                    self.views[&id].bringSubviewToFront(&self.views[child]);
                }
            }
        }
    }
}
