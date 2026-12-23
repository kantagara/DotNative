//! Applies an engine commit to the collection.
use super::*;
use crate::list_anchor::Rows;

/// The list as the user saw it, and what the commit changes about it.
struct Before {
    ids: Vec<u32>,
    rows: Rows,
    offset: CGFloat,
    end: CGFloat,
    rows_changed: bool,
    geometry_changed: bool,
    /// A row that stays has another size. It keeps its cell.
    resized: bool,
}

impl NativeCollection {
    pub(in crate::platform::ios) fn begin_update(&self) {
        self.ivars().updating.set(true);
    }
    pub(in crate::platform::ios) fn configure(
        &self,
        engine: &Engine,
        views: &HashMap<u32, Retained<UIView>>,
        node: &Node,
        new: bool,
    ) {
        let document = node.children[0];
        let ids = &engine
            .node(document)
            .expect("validated virtual document")
            .children;
        let geometry = self.committed_geometry(engine, document, ids);
        let before = self.before(ids, &geometry);
        let view = |id: &u32| Row {
            id: *id,
            view: views[id].clone(),
        };
        self.replace_rows(&before, ids.iter().map(view).collect(), geometry);
        self.place(node, new, &before);
        // A row may change size without receiving a new cell or data-source callback.
        if before.resized {
            self.fit_visible_rows();
        }
        self.track(Follow::presented);
        self.ivars().updating.set(false);
        self.report();
    }
    fn committed_geometry(&self, engine: &Engine, document: u32, ids: &[u32]) -> Geometry {
        let row = |id: &u32| {
            let f = engine.frame(*id).expect("committed row");
            CGRect::new(
                CGPoint::new(f.x as CGFloat, f.y as CGFloat),
                CGSize::new(f.width as CGFloat, f.height as CGFloat),
            )
        };
        let height = engine.frame(document).expect("committed document").height;
        let bounds = self.bounds().size;
        Geometry {
            frames: ids.iter().map(row).collect(),
            size: CGSize::new(bounds.width, (height as CGFloat).max(bounds.height)),
        }
    }
    fn before(&self, next: &[u32], geometry: &Geometry) -> Before {
        let state = self.ivars();
        let old = state.geometry.borrow();
        let ids: Vec<u32> = state.rows.borrow().iter().map(|r| r.id).collect();
        let sizes: HashMap<u32, CGSize> = ids
            .iter()
            .copied()
            .zip(old.frames.iter().map(|f| f.size))
            .collect();
        Before {
            rows: Rows::new(&ids, old.spans()),
            offset: self.contentOffset().y,
            end: old.size.height - state.viewport.get(),
            rows_changed: ids != next,
            geometry_changed: old.frames != geometry.frames || old.size != geometry.size,
            resized: next
                .iter()
                .zip(&geometry.frames)
                .any(|(id, f)| sizes.get(id).is_some_and(|s| *s != f.size)),
            ids,
        }
    }
    fn replace_rows(&self, before: &Before, rows: Vec<Row>, geometry: Geometry) {
        let state = self.ivars();
        let mounted = !before.ids.is_empty() && self.window().is_some();
        let diff = (before.rows_changed && mounted)
            .then(|| rows.iter().map(|r| r.id).collect::<Vec<_>>())
            .and_then(|ids| row_diff(&before.ids, &ids));
        if let Some((deleted, inserted)) = diff {
            self.update_rows(rows, geometry, &deleted, &inserted);
        } else {
            *state.rows.borrow_mut() = rows;
            *state.geometry.borrow_mut() = geometry;
            if before.rows_changed {
                self.reloadData();
            } else if before.geometry_changed {
                self.collectionViewLayout().invalidateLayout();
            }
        }
        // Offsets alone move nothing here: layout is only needed when rows or geometry changed.
        if before.rows_changed || before.geometry_changed {
            self.layoutIfNeeded();
        }
    }
    /// Identity-preserving update: surviving rows keep their cell and row view; only the rows
    /// that left or entered the realized window are removed or added. The model changes inside
    /// the updates block so UIKit's before/after counts agree.
    fn update_rows(
        &self,
        rows: Vec<Row>,
        geometry: Geometry,
        deleted: &[usize],
        inserted: &[usize],
    ) {
        let state = self.ivars();
        let pending = Cell::new(Some((rows, geometry)));
        let updates = block2::RcBlock::new(|| {
            if let Some((rows, geometry)) = pending.take() {
                *state.rows.borrow_mut() = rows;
                *state.geometry.borrow_mut() = geometry;
            }
            if !deleted.is_empty() {
                self.deleteItemsAtIndexPaths(&index_paths(deleted));
            }
            if !inserted.is_empty() {
                self.insertItemsAtIndexPaths(&index_paths(inserted));
            }
        });
        let apply = block2::RcBlock::new(|| {
            self.performBatchUpdates_completion(Some(&updates), None);
        });
        UIView::performWithoutAnimation(&apply, self.mtm());
    }
    /// Scrolls to where the user was, or to where the application asked.
    fn place(&self, node: &Node, new: bool, before: &Before) {
        let state = self.ivars();
        let viewport = self.bounds().size.height;
        let end = (state.geometry.borrow().size.height - viewport).max(0.);
        let jumped = new || self.is_jump(node);
        if jumped {
            state.moved.set(false);
        }
        let target = CGPoint::new(0., self.target_offset(node, jumped, end, before));
        state.revision.set(node.scroll_position.0);
        state.observed.set(node.scroll_position.2);
        state.anchor.set(node.scroll_anchor);
        state.viewport.set(viewport);
        if self.contentOffset() != target {
            self.setContentOffset(target);
            self.layoutIfNeeded();
        }
    }
    fn is_jump(&self, node: &Node) -> bool {
        match (node.scroll_anchor, self.ivars().anchor.get()) {
            (Some(next), Some(old)) => next.jump != old.jump,
            (None, None) => self.ivars().revision.get() != node.scroll_position.0,
            _ => true,
        }
    }
    fn target_offset(&self, node: &Node, jumped: bool, end: CGFloat, before: &Before) -> CGFloat {
        let state = self.ivars();
        let requested = (node.scroll_position.1 as CGFloat).clamp(0., end);
        if jumped {
            let to_end = node.scroll_anchor.is_some_and(|a| a.end);
            return if to_end { end } else { requested };
        }
        let (Some(next), Some(old)) = (node.scroll_anchor, state.anchor.get()) else {
            return before.offset.clamp(0., end);
        };
        let base = if next.tolerance >= 0. && state.follow.get().following {
            end
        } else if !state.moved.get() {
            // Rows near a jump target are still being measured. The managed list knows
            // which row was asked for.
            requested
        } else {
            self.held_offset(before, next.shift - old.shift)
                .clamp(0., end)
        };
        let pull = self.pull(before);
        if pull < 0. && base > 0. {
            base
        } else {
            base + pull
        }
    }
    /// Keeps the first visible row in place. `shift` is the managed estimate for when none of
    /// the visible rows is left.
    fn held_offset(&self, before: &Before, shift: f32) -> CGFloat {
        let state = self.ivars();
        let ids: Vec<u32> = state.rows.borrow().iter().map(|r| r.id).collect();
        before
            .rows
            .hold(before.offset, &ids, state.geometry.borrow().spans())
            .unwrap_or(before.offset + shift as CGFloat)
    }
    /// How far the finger has pulled the list past an edge. UIKit owns that distance; clamping
    /// it would cut the bounce.
    fn pull(&self, before: &Before) -> CGFloat {
        if !self.isDragging() && !self.isDecelerating() {
            return 0.;
        }
        before.offset.min(0.) + (before.offset - before.end.max(0.)).max(0.)
    }
    fn fit_visible_rows(&self) {
        for path in self.indexPathsForVisibleItems() {
            // SAFETY: `path` is a live NSIndexPath returned by `indexPathsForVisibleItems`;
            //         `item` takes no arguments and returns NSInteger.
            let index: NSInteger = unsafe { msg_send![&*path, item] };
            if let (Some(cell), Some(row)) = (
                self.cellForItemAtIndexPath(&path),
                self.ivars().rows.borrow().get(index as usize),
            ) {
                attach(&cell, &row.view);
            }
        }
    }
}
