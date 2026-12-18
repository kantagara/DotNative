use super::index::{touched_lists, RowHost};
use super::*;

impl Registry {
    /// Mounts the rows of the virtual lists whose own node or document changed
    /// into recycled cell views and records the cells in `index.row_hosts`.
    /// A row that keeps its cell only moves it when the row's frame changed.
    pub(super) fn attach_row_cells(&mut self, engine: &Engine, delta: &PresentDelta) -> Result<()> {
        for list_id in touched_lists(engine, delta) {
            let list = engine
                .node(list_id)
                .ok_or(Error::Tree("virtual list missing"))?;
            let document = *list
                .children
                .first()
                .ok_or(Error::Tree("virtual list without a document"))?;
            let rows = &engine
                .node(document)
                .ok_or(Error::Tree("virtual list document missing"))?
                .children;
            if let Some(old) = self.applied.get(&document).filter(|_| !delta.full) {
                // Rows that left the document no longer have a host.
                let keep: HashSet<_> = rows.iter().copied().collect();
                for row in old.children.iter().filter(|row| !keep.contains(row)) {
                    if self
                        .index
                        .row_hosts
                        .get(row)
                        .is_some_and(|host| host.document == document)
                    {
                        self.index.row_hosts.remove(row);
                    }
                }
            }
            let views: Vec<_> = rows
                .iter()
                .map(|id| {
                    self.entries
                        .get(id)
                        .map(|entry| (*id, entry.view.clone()))
                        .ok_or(Error::Tree("virtual list row without a view"))
                })
                .collect::<Result<_>>()?;
            let entry = self
                .entries
                .get_mut(&document)
                .ok_or(Error::Tree("virtual list document without a view"))?;
            entry.cells.sync(
                rows,
                || Ok(FlippedView::make(self.mtm)),
                |cell| {
                    for child in cell.subviews() {
                        child.removeFromSuperview();
                    }
                    cell.removeFromSuperview();
                },
            )?;
            for (id, view) in views {
                let cell = entry.cells.get(id);
                let known = self
                    .index
                    .row_hosts
                    .get(&id)
                    .is_some_and(|host| host.document == document && host.cell == *cell);
                if !known {
                    // SAFETY: `cell` is a live row host view and `superview` is a plain getter
                    //         returning an optional live view; main thread only.
                    if unsafe { cell.superview() }.as_deref() != Some(&entry.view) {
                        entry.view.addSubview(cell);
                    }
                    // SAFETY: `view` is a live node view and `superview` is a plain getter returning an
                    //         optional live view; main thread only.
                    if unsafe { view.superview() }.as_deref() != Some(cell) {
                        cell.addSubview(&view);
                    }
                }
                if !known || delta.moved.contains(&id) {
                    let f = engine.frame(id)?;
                    cell.setFrame(CGRect::new(
                        CGPoint::new(f.x as f64, f.y as f64),
                        CGSize::new(f.width as f64, f.height as f64),
                    ));
                }
                if !known {
                    self.index.row_hosts.insert(
                        id,
                        RowHost {
                            document,
                            cell: cell.clone(),
                        },
                    );
                }
            }
        }
        // A row can move or resize while its document node is unchanged (a row's content
        // changed height), so cells of every moved row follow their row's frame.
        for id in &delta.moved {
            if let Some(host) = self.index.host(engine, *id) {
                let f = engine.frame(*id)?;
                host.cell.setFrame(CGRect::new(
                    CGPoint::new(f.x as f64, f.y as f64),
                    CGSize::new(f.width as f64, f.height as f64),
                ));
            }
        }
        Ok(())
    }

    /// Unmounts the views of children that left their parent. Only a node whose
    /// value was replaced can have lost children.
    pub(super) fn detach_removed_children(&self, engine: &Engine, delta: &PresentDelta) {
        let ids: Vec<u32> = if delta.full {
            self.applied.keys().copied().collect()
        } else {
            delta.changed.iter().copied().collect()
        };
        for id in &ids {
            let Some(old) = self.applied.get(id) else {
                continue;
            };
            if let Some(new) = engine
                .node(*id)
                .filter(|n| !std::ptr::eq(&**old, *n) && n.children != old.children)
            {
                // Children that stay keep their view mounted: removing a view
                // from its window resigns a focused text field.
                let stable = old
                    .children
                    .iter()
                    .filter(|c| new.children.contains(c))
                    .eq(new.children.iter().filter(|c| old.children.contains(c)));
                for child in &old.children {
                    // Modal hosts live in their sheet window.
                    if engine
                        .node(*child)
                        .is_some_and(|n| n.kind == Kind::ModalHost)
                    {
                        continue;
                    }
                    if stable && new.children.contains(child) {
                        continue;
                    }
                    if let Some(e) = self
                        .entries
                        .get(child)
                        .filter(|_| !self.index.is_row(engine, *child))
                    {
                        e.view.removeFromSuperview();
                    }
                }
            }
        }
    }

    /// Mounts the views of children that joined their parent, for nodes whose
    /// value is new or was replaced.
    pub(super) fn attach_children(&self, engine: &Engine, touched: &[u32]) {
        for id in touched {
            let Some(n) = engine.node(*id) else { continue };
            if self
                .applied
                .get(id)
                .is_none_or(|old| !std::ptr::eq(&**old, n) && (old.children != n.children))
            {
                for child in &n.children {
                    if self.index.is_row(engine, *child)
                        || engine
                            .node(*child)
                            .is_some_and(|c| c.kind == Kind::ModalHost)
                    {
                        continue;
                    }
                    let parent = self.entries[id]
                        .document
                        .as_deref()
                        .unwrap_or(&self.entries[id].view);
                    let view = &self.entries[child].view;
                    // SAFETY: plain property read on the main thread.
                    if unsafe { view.superview() }
                        .is_some_and(|superview| std::ptr::eq(&*superview, parent))
                    {
                        continue;
                    }
                    parent.addSubview(view);
                }
            }
        }
    }

    /// Sorts subviews into paint order wherever the paint list changed.
    pub(super) fn order_children(&self, engine: &Engine, touched: &[u32]) {
        for id in touched {
            let Some(node) = engine.node(*id) else {
                continue;
            };
            if self.applied.get(id).is_none_or(|old| {
                !std::ptr::eq(&**old, node)
                    && ({
                        old.paint_children != node.paint_children || old.children != node.children
                    })
            }) {
                let mut order: HashMap<usize, usize> = node
                    .paint_children
                    .iter()
                    .enumerate()
                    .map(|(index, child)| {
                        (
                            Retained::as_ptr(
                                self.index
                                    .host(engine, *child)
                                    .map_or(&self.entries[child].view, |host| &host.cell),
                            ) as usize,
                            index + 1,
                        )
                    })
                    .collect();
                let parent = self.entries[id]
                    .document
                    .as_deref()
                    .unwrap_or(&self.entries[id].view);
                // SAFETY: AppKit invokes the comparator synchronously; the map and retained views live through this call,
                // and the context pointer is the `HashMap<usize, usize>` that `compare_paint_order` casts it back to.
                unsafe {
                    parent.sortSubviewsUsingFunction_context(
                        compare_paint_order,
                        (&mut order as *mut HashMap<usize, usize>).cast(),
                    );
                }
            }
        }
    }

    /// Mounts a new root view in the host.
    pub(super) fn attach_root(&self, engine: &Engine) {
        if engine.root() != 0 && self.root != engine.root() {
            self.host.addSubview(&self.entries[&engine.root()].view);
        }
    }
}

unsafe extern "C-unwind" fn compare_paint_order(
    a: std::ptr::NonNull<NSView>,
    b: std::ptr::NonNull<NSView>,
    context: *mut std::ffi::c_void,
) -> objc2_foundation::NSComparisonResult {
    // SAFETY: `order_children` passes a pointer to a live `HashMap<usize, usize>` as the context.
    let order = unsafe { &*context.cast::<HashMap<usize, usize>>() };
    match order
        .get(&(a.as_ptr() as usize))
        .unwrap_or(&0)
        .cmp(order.get(&(b.as_ptr() as usize)).unwrap_or(&0))
    {
        std::cmp::Ordering::Less => objc2_foundation::NSComparisonResult::Ascending,
        std::cmp::Ordering::Greater => objc2_foundation::NSComparisonResult::Descending,
        _ => objc2_foundation::NSComparisonResult::Same,
    }
}
