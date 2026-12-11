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
    pub(super) fn attach_children(&mut self, engine: &Engine, virtual_parents: &HashSet<u32>) {
        // Detach dropped children first, so reparenting cannot temporarily create
        // a UIKit ancestor cycle when the new valid tree inverts old ancestry.
        // A child that stays under its parent keeps its view in place: removing
        // a view from the window resigns its first responder, so a text field
        // would lose focus (and dismiss the keyboard) whenever a sibling changed.
        for (id, old) in &self.applied {
            let Some(new) = engine
                .node(*id)
                .filter(|new| !std::ptr::eq(*new, &**old) && new.children != old.children)
            else {
                continue;
            };
            if old.kind == Kind::Navigation || virtual_parents.contains(id) {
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
        for (id, node) in engine.nodes() {
            if self
                .applied
                .get(&id)
                .is_none_or(|old| !std::ptr::eq(&**old, node) && (old.children != node.children))
            {
                if node.kind == Kind::Navigation || virtual_parents.contains(&id) {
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
        for (id, node) in engine.nodes() {
            if node.kind != Kind::Navigation
                && !virtual_parents.contains(&id)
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
