use super::*;

// Every `engine.node(id).unwrap()` and `self.entries[&id]` below is on an id taken from `engine.nodes()`
// (or the frames of those nodes), and `create_entry` gave each of them an entry, so they cannot fail.
// The `downcast_ref(..).unwrap()` calls follow the node kind that built the view in `Entry::new`.
impl Registry {
    /// Positions every view from the layout frames and returns the ids whose
    /// geometry changed.
    pub(super) fn apply_frames(
        &mut self,
        engine: &Engine,
        frames: Vec<(u32, crate::engine::Frame)>,
        row_hosts: &RowHosts,
    ) -> HashSet<u32> {
        self.frames.retain(|id, _| engine.node(*id).is_some());
        let mut moved = HashSet::new();
        let sidebar_children: HashSet<_> = engine
            .nodes()
            .filter(|(_, node)| node.kind == Kind::DesktopNavigation)
            .flat_map(|(_, node)| node.children.iter().copied())
            .collect();
        for (id, f) in frames {
            let e = &self.entries[&id];
            if let Some(sidebar) = &e.sidebar {
                sidebar.sync(engine.node(id).unwrap(), f.width as f64, f.height as f64);
            }
            let p = engine.node(id).unwrap().padding().map(f64::from);
            let geometry_changed = self.frames.get(&id) != Some(&f);
            if geometry_changed {
                moved.insert(id);
            }
            let padding_changed = self
                .applied
                .get(&id)
                .is_none_or(|old| old.padding().map(f64::from) != p);
            if geometry_changed {
                if let Some(layer) = e.view.layer() {
                    layer.setTransform(objc2_quartz_core::CATransform3D::new_scale(1., 1., 1.));
                }
                let in_sidebar = sidebar_children.contains(&id);
                e.view.setFrame(CGRect::new(
                    CGPoint::new(
                        if in_sidebar || row_hosts.contains_key(&id) {
                            0.
                        } else {
                            f.x as f64
                        },
                        if row_hosts.contains_key(&id) {
                            0.
                        } else {
                            f.y as f64
                        },
                    ),
                    CGSize::new(f.width as f64, f.height as f64),
                ));
                self.frames.insert(id, f);
            }
            if geometry_changed
                || padding_changed
                || self.applied.get(&id).is_none_or(|old| {
                    old.image_fit != engine.node(id).unwrap().image_fit
                        || old.image != engine.node(id).unwrap().image
                })
            {
                let inner = CGRect::new(
                    CGPoint::new(p[0], p[1]),
                    CGSize::new(
                        (f.width as f64 - p[0] - p[2]).max(0.),
                        (f.height as f64 - p[1] - p[3]).max(0.),
                    ),
                );
                if let Some(v) = &e.label {
                    v.setFrame(inner);
                }
                if let Some(v) = &e.button {
                    v.setFrame(inner);
                }
                if let Some(v) = &e.extra {
                    v.setFrame(if engine.node(id).unwrap().kind == Kind::Image {
                        let size = v
                            .downcast_ref::<NSImageView>()
                            .unwrap()
                            .image()
                            .map_or(CGSize::ZERO, |image| image.size());
                        let r = crate::image_fit::rect(
                            engine.node(id).unwrap().image_fit,
                            [size.width as f32, size.height as f32],
                            [inner.size.width as f32, inner.size.height as f32],
                        );
                        CGRect::new(
                            CGPoint::new(
                                inner.origin.x + r[0] as f64,
                                inner.origin.y + r[1] as f64,
                            ),
                            CGSize::new(r[2] as f64, r[3] as f64),
                        )
                    } else if e.document.is_some() {
                        CGRect::new(CGPoint::ZERO, CGSize::new(f.width as f64, f.height as f64))
                    } else {
                        inner
                    });
                    if let Some(text) = &e.text_view {
                        fit_multiline(v, text);
                    }
                }
            }
            if let Some(doc) = e.document.as_ref().filter(|_| e.sidebar.is_none()) {
                self.sync_scroll_document(engine, id, e, doc, f);
            }
            self.request_focus(engine, id, e);
        }
        moved
    }

    /// Sizes a scroll view's document view to its children and applies the scroll axis.
    fn sync_scroll_document(
        &self,
        engine: &Engine,
        id: u32,
        e: &Entry,
        doc: &NSView,
        f: crate::engine::Frame,
    ) {
        let extent = engine
            .node(id)
            .unwrap()
            .children
            .iter()
            .filter_map(|child| engine.frame(*child).ok())
            .fold(CGSize::new(f.width as f64, 0.), |size, c| {
                CGSize::new(
                    size.width.max((c.x + c.width) as f64),
                    size.height.max((c.y + c.height) as f64),
                )
            });
        let horizontal = engine.node(id).unwrap().scroll_axis == 1;
        let scroll = e
            .extra
            .as_ref()
            .unwrap()
            .downcast_ref::<NSScrollView>()
            .unwrap();
        if self
            .applied
            .get(&id)
            .is_none_or(|old| old.scroll_axis != engine.node(id).unwrap().scroll_axis)
        {
            scroll.setHasHorizontalScroller(horizontal);
            scroll.setHasVerticalScroller(!horizontal);
        }
        // Classic (non-overlay) scrollers consume viewport space.
        let viewport = scroll.contentView().bounds().size;
        let extent = if horizontal {
            CGSize::new(extent.width.max(viewport.width), viewport.height)
        } else {
            CGSize::new(viewport.width, extent.height.max(viewport.height))
        };
        let document_frame = CGRect::new(CGPoint::ZERO, extent);
        if doc.frame() != document_frame {
            doc.setFrame(document_frame);
        }
        if self
            .applied
            .get(&id)
            .is_some_and(|old| old.scroll_axis != engine.node(id).unwrap().scroll_axis)
        {
            doc.scrollPoint(CGPoint::ZERO);
        }
        scroll
            .downcast_ref::<scroll::NativeScroll>()
            .unwrap()
            .configure(engine.node(id).unwrap(), !self.applied.contains_key(&id));
    }

    /// Moves keyboard focus to or away from a TextField whose focus revision changed.
    fn request_focus(&self, engine: &Engine, id: u32, e: &Entry) {
        let n = engine.node(id).unwrap();
        if n.kind == Kind::TextField
            && n.control.focus_revision > 0
            && self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, n) && (old.control.focus_revision != n.control.focus_revision)
            })
        {
            if let Some(window) = e.view.window() {
                let target: Option<&objc2_app_kit::NSResponder> = match &e.text_view {
                    Some(text) => Some(text),
                    None => e.extra.as_deref().map(|v| &**v),
                };
                window.makeFirstResponder(if n.control.focus_requested {
                    target
                } else {
                    None
                });
            }
        }
    }
}
