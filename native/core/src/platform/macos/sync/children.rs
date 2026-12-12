use super::*;

/// Row hosts: the cell views that virtual lists mount their rows in, by row id.
pub(super) type RowHosts = HashMap<u32, Retained<NSView>>;

impl Registry {
    /// Mounts the rows of every virtual list into recycled cell views and
    /// returns the cells by row id.
    pub(super) fn attach_row_cells(&mut self, engine: &Engine) -> Result<RowHosts> {
        let mut row_hosts = HashMap::new();
        for (_, list) in engine.nodes().filter(|(_, n)| n.virtual_list) {
            let document = *list
                .children
                .first()
                .ok_or(Error::Tree("virtual list without a document"))?;
            let rows = &engine
                .node(document)
                .ok_or(Error::Tree("virtual list document missing"))?
                .children;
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
                let f = engine.frame(id)?;
                cell.setFrame(CGRect::new(
                    CGPoint::new(f.x as f64, f.y as f64),
                    CGSize::new(f.width as f64, f.height as f64),
                ));
                row_hosts.insert(id, cell.clone());
            }
        }
        Ok(row_hosts)
    }

    /// Unmounts the views of children that left their parent.
    pub(super) fn detach_removed_children(&self, engine: &Engine, row_hosts: &RowHosts) {
        for (id, old) in &self.applied {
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
                        .filter(|_| !row_hosts.contains_key(child))
                    {
                        e.view.removeFromSuperview();
                    }
                }
            }
        }
    }

    /// Mounts the views of children that joined their parent.
    pub(super) fn attach_children(&self, engine: &Engine, row_hosts: &RowHosts) {
        for (id, n) in engine.nodes() {
            if self
                .applied
                .get(&id)
                .is_none_or(|old| !std::ptr::eq(&**old, n) && (old.children != n.children))
            {
                for child in &n.children {
                    if row_hosts.contains_key(child)
                        || engine
                            .node(*child)
                            .is_some_and(|c| c.kind == Kind::ModalHost)
                    {
                        continue;
                    }
                    let parent = self.entries[&id]
                        .document
                        .as_deref()
                        .unwrap_or(&self.entries[&id].view);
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
    pub(super) fn order_children(&self, engine: &Engine, row_hosts: &RowHosts) {
        for (id, node) in engine.nodes() {
            if self.applied.get(&id).is_none_or(|old| {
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
                                row_hosts.get(child).unwrap_or(&self.entries[child].view),
                            ) as usize,
                            index + 1,
                        )
                    })
                    .collect();
                let parent = self.entries[&id]
                    .document
                    .as_deref()
                    .unwrap_or(&self.entries[&id].view);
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
