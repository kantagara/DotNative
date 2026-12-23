use super::{
    model::{at, Model},
    MAX_DEPTH,
};
use crate::ids::IdSet;
use crate::{protocol::Kind, Error, Result};
use std::sync::Arc;

/// Tree maintenance for one `Model`: parent index, reachability, writing
/// direction and paint order.
impl Model {
    /// Keeps the child -> parent index exact for one `Children` command.
    pub(super) fn relink(&mut self, parent: u32, old: &[u32], new: &[u32]) {
        self.changes.paint.insert(parent);
        let mut listed = IdSet::with_capacity_and_hasher(new.len(), Default::default());
        for child in new {
            if !listed.insert(*child) {
                self.changes.ambiguous = true;
                self.changes.full = true;
            }
        }
        let previous: IdSet = old.iter().copied().collect();
        for child in old {
            if !listed.contains(child) && self.parents.get(child) == Some(&parent) {
                self.parents.remove(child);
                self.changes.detached.push(*child);
            }
        }
        for child in new {
            if previous.contains(child) {
                continue;
            }
            if self.parents.get(child).is_some_and(|p| *p != parent) {
                // Listed by two parents (possibly transiently). Fall back to a
                // full scan; the old parent still lists it.
                self.changes.ambiguous = true;
                self.changes.full = true;
            }
            self.parents.insert(*child, parent);
            self.changes.new_edges.push((parent, *child));
        }
    }

    /// Whether `id` is currently reachable from the root.
    pub(super) fn attached(&self, id: u32, live: &mut Option<IdSet>) -> Result<bool> {
        if self.changes.ambiguous {
            if live.is_none() {
                *live = Some(self.reachable()?);
            }
            return Ok(live.get_or_insert_with(IdSet::default).contains(&id));
        }
        let mut current = id;
        for _ in 0..=MAX_DEPTH + 1 {
            if current == self.root {
                return Ok(true);
            }
            match self.parents.get(&current) {
                Some(parent) => current = *parent,
                None => return Ok(false),
            }
        }
        Err(at(id, Error::Tree("depth limit exceeded")))
    }

    pub(super) fn finish_deletes(&mut self, deleted: &IdSet) {
        if deleted.is_empty() {
            return;
        }
        for id in deleted {
            self.nodes.remove(id);
            self.special.remove(id);
            self.observers.remove(id);
            self.changes.ids.insert(*id);
        }
        let parents: IdSet = if self.changes.ambiguous {
            self.nodes
                .iter()
                .filter(|(_, node)| node.children.iter().any(|id| deleted.contains(id)))
                .map(|(id, _)| *id)
                .collect()
        } else {
            deleted
                .iter()
                .filter_map(|id| self.parents.get(id).copied())
                .filter(|parent| self.nodes.contains_key(parent))
                .collect()
        };
        for id in deleted {
            self.parents.remove(id);
        }
        for id in parents {
            self.changes.ids.insert(id);
            self.changes.paint.insert(id);
            let node = self
                .nodes
                .get_mut(&id)
                .expect("parents are drawn from, or filtered against, the live node map");
            Arc::make_mut(node)
                .children
                .retain(|id| !deleted.contains(id));
        }
    }

    pub(super) fn reachable(&self) -> Result<IdSet> {
        let mut seen = IdSet::with_capacity_and_hasher(self.nodes.len(), Default::default());
        let mut pending = if self.root == 0 {
            vec![]
        } else {
            vec![(self.root, 0)]
        };
        while let Some((id, depth)) = pending.pop() {
            if depth > MAX_DEPTH {
                return Err(at(id, Error::Tree("depth limit exceeded")));
            }
            if !seen.insert(id) {
                return Err(at(id, Error::Tree("cycle or duplicate parent")));
            }
            let n = self
                .nodes
                .get(&id)
                .ok_or_else(|| at(id, Error::Tree("missing node")))?;
            pending.extend(n.children.iter().map(|child| (*child, depth + 1)));
        }
        Ok(seen)
    }

    /// Whole-tree validation, parent index, writing direction and paint order.
    /// Used when the root changes or a node was listed by two parents.
    pub(super) fn resolve_all(&mut self) -> Result<()> {
        if self.reachable()?.len() != self.nodes.len() {
            return Err(Error::Tree("unreachable nodes"));
        }
        let mut parents = crate::ids::SharedIdMap::default();
        for (id, node) in &self.nodes {
            for child in &node.children {
                parents.insert(*child, *id);
            }
        }
        self.parents = parents;
        let mut pending = if self.root == 0 {
            vec![]
        } else {
            vec![(self.root, self.base_flow.max(1))]
        };
        while let Some((id, inherited)) = pending.pop() {
            let node = &self.nodes[&id];
            let flow = if node.advanced_layout.flow == 0 {
                inherited
            } else {
                node.advanced_layout.flow
            };
            pending.extend(node.children.iter().map(|child| (*child, flow)));
            let flow_changed = node.resolved_flow != flow;
            if let Some(painting) = self.paint_order(id)? {
                self.node_mut(id)?.paint_children = painting;
            }
            if flow_changed {
                self.node_mut(id)?.resolved_flow = flow;
            }
        }
        Ok(())
    }

    /// Paint order for `id`, or `None` when unchanged.
    pub(super) fn paint_order(&self, id: u32) -> Result<Option<Vec<u32>>> {
        let node = &self.nodes[&id];
        if node.kind == Kind::Navigation
            && node.children.iter().any(|id| self.nodes[id].z_index != 0)
        {
            return Err(at(
                id,
                Error::Tree("navigation pages cannot override stack order"),
            ));
        }
        if node.children.iter().all(|id| self.nodes[id].z_index == 0) {
            // Stable sort of equal keys is the identity.
            return Ok((node.paint_children != node.children).then(|| node.children.clone()));
        }
        let mut painting = node.children.clone();
        painting.sort_by_key(|id| self.nodes[id].z_index);
        Ok((painting != node.paint_children).then_some(painting))
    }

    /// Depth of an attached node (root is 0).
    pub(super) fn depth(&self, id: u32) -> Result<usize> {
        let mut depth = 0;
        let mut current = id;
        while current != self.root {
            current = *self
                .parents
                .get(&current)
                .ok_or_else(|| at(current, Error::Tree("unreachable nodes")))?;
            depth += 1;
            if depth > MAX_DEPTH {
                return Err(at(id, Error::Tree("depth limit exceeded")));
            }
        }
        Ok(depth)
    }

    /// Validates and resolves only what this batch touched. The committed tree
    /// was valid, so every new cycle, orphan or depth overflow involves a
    /// created node, a detached node or a new parent/child edge.
    pub(super) fn resolve_changed(&mut self) -> Result<()> {
        let root = self.root;
        for id in self.changes.created.iter().chain(&self.changes.detached) {
            if *id != root && self.nodes.contains_key(id) && !self.parents.contains_key(id) {
                return Err(at(*id, Error::Tree("unreachable nodes")));
            }
        }
        let mut moved = Vec::new();
        for (parent, child) in &self.changes.new_edges {
            if self.parents.get(child) != Some(parent) || !self.nodes.contains_key(child) {
                continue;
            }
            let mut depth = 1;
            let mut current = *parent;
            loop {
                if current == *child {
                    return Err(at(*child, Error::Tree("cycle or duplicate parent")));
                }
                if current == root {
                    break;
                }
                current = *self
                    .parents
                    .get(&current)
                    .ok_or_else(|| at(current, Error::Tree("unreachable nodes")))?;
                depth += 1;
                if depth > MAX_DEPTH {
                    return Err(at(*child, Error::Tree("depth limit exceeded")));
                }
            }
            moved.push((depth, *child));
        }
        moved.sort_unstable();
        moved.dedup();
        // Moved or created subtrees may now be deeper than the limit.
        let mut visited = IdSet::default();
        for (depth, child) in &moved {
            let mut pending = vec![(*child, *depth)];
            while let Some((id, depth)) = pending.pop() {
                if depth > MAX_DEPTH {
                    return Err(at(id, Error::Tree("depth limit exceeded")));
                }
                if !visited.insert(id) {
                    continue;
                }
                pending.extend(self.nodes[&id].children.iter().map(|c| (*c, depth + 1)));
            }
        }
        let mut paint = std::mem::take(&mut self.changes.paint);
        for id in &self.changes.z_changed {
            if let Some(parent) = self.parents.get(id) {
                paint.insert(*parent);
            }
        }
        for id in paint {
            if !self.nodes.contains_key(&id) {
                continue;
            }
            if let Some(painting) = self.paint_order(id)? {
                self.node_mut(id)?.paint_children = painting;
            }
        }
        // Writing direction is inherited: re-resolve from the shallowest
        // changed node down, stopping wherever the resolved value is unchanged.
        let mut flow_roots = moved;
        for id in std::mem::take(&mut self.changes.flow) {
            if self.nodes.contains_key(&id) {
                flow_roots.push((self.depth(id)?, id));
            }
        }
        flow_roots.sort_unstable();
        flow_roots.dedup();
        for (_, id) in flow_roots {
            let inherited = self
                .parents
                .get(&id)
                .map_or(self.base_flow.max(1), |parent| {
                    self.nodes[parent].resolved_flow
                });
            let mut pending = vec![(id, inherited)];
            while let Some((id, inherited)) = pending.pop() {
                let node = &self.nodes[&id];
                let flow = if node.advanced_layout.flow == 0 {
                    inherited
                } else {
                    node.advanced_layout.flow
                };
                if node.resolved_flow != flow {
                    pending.extend(node.children.iter().map(|child| (*child, flow)));
                    self.node_mut(id)?.resolved_flow = flow;
                }
            }
        }
        Ok(())
    }
}
