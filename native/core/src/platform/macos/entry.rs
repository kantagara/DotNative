use super::*;

pub(super) struct Entry {
    pub(super) cells: crate::platform::cell_pool::CellPool<Retained<NSView>>,
    pub(super) sidebar: Option<sidebar::Sidebar>,
    pub(super) background: Option<crate::platform::apple::background::Background>,
    pub(super) view: Retained<NSView>,
    pub(super) label: Option<Retained<NSTextField>>,
    pub(super) button: Option<Retained<NSButton>>,
    pub(super) extra: Option<Retained<NSView>>,
    pub(super) document: Option<Retained<NSView>>,
    pub(super) hosted_type: String,
    pub(super) field_events: Option<Retained<FieldEvents>>,
    /// Multiline TextField editor; `extra` is then its enclosing NSScrollView.
    pub(super) text_view: Option<Retained<NativeTextView>>,
}
impl Entry {
    pub(super) fn new(id: u32, node: &Node, mtm: MainThreadMarker) -> Self {
        let kind = node.kind;
        let view = FlippedView::make(mtm);
        let sidebar = (kind == Kind::DesktopNavigation).then(|| sidebar::Sidebar::new(id, mtm));
        if let Some(sidebar) = &sidebar {
            view.addSubview(&sidebar.controller.view());
        }
        view.setWantsLayer(true);
        let label = (kind == Kind::Text).then(|| label(mtm));
        let button = (kind == Kind::Button).then(|| NativeButton::make(id, mtm));
        if let Some(v) = &label {
            view.addSubview(v);
        }
        if let Some(v) = &button {
            view.addSubview(v);
        }
        let extra = match kind {
            Kind::RadioButton => Some(Retained::into_super(Retained::into_super(
                NativeRadio::make(id, mtm),
            ))),
            Kind::TextField => None,
            Kind::BottomNavigationBar => Some(Retained::into_super(NativeSegments::make(id, mtm))),
            Kind::Switch => Some(Retained::into_super(Retained::into_super(
                NativeToggle::make(id, mtm),
            ))),
            Kind::Slider => Some(Retained::into_super(Retained::into_super(
                NativeRange::make(id, mtm),
            ))),
            Kind::Image | Kind::Icon => Some(Retained::into_super(Retained::into_super(
                NSImageView::initWithFrame(NSImageView::alloc(mtm), CGRect::ZERO),
            ))),
            Kind::ScrollView => Some(Retained::into_super(Retained::into_super(
                scroll::NativeScroll::new(id, mtm),
            ))),
            Kind::Picker | Kind::DatePicker | Kind::WebView => controls::make(id, kind, mtm),
            _ => None,
        };
        let document = if let Some(sidebar) = &sidebar {
            Some(sidebar.content.clone())
        } else if kind == Kind::ScrollView {
            // Invariant: the `extra` view of a ScrollView node is the NativeScroll built above.
            let doc = FlippedView::make(mtm);
            let scroll = extra
                .as_ref()
                .unwrap()
                .downcast_ref::<NSScrollView>()
                .unwrap();
            scroll.setDocumentView(Some(&doc));
            scroll.setHasVerticalScroller(true);
            scroll.setDrawsBackground(false);
            Some(doc)
        } else {
            None
        };
        if let Some(v) = &extra {
            view.addSubview(v);
        }
        let mut entry = Self {
            field_events: None,
            text_view: None,
            cells: Default::default(),
            sidebar,
            background: None,
            view,
            label,
            button,
            extra,
            document,
            hosted_type: String::new(),
        };
        if kind == Kind::TextField {
            entry.install_text_input(id, node, mtm);
        }
        entry
    }

    /// (Re)create the native editor for a TextField: NSTextField for single-line
    /// input, NSTextView in an NSScrollView for multiline input.
    pub(super) fn install_text_input(&mut self, id: u32, node: &Node, mtm: MainThreadMarker) {
        let frame = self.extra.as_ref().map(|old| old.frame());
        if let Some(old) = self.extra.take() {
            old.removeFromSuperview();
        }
        self.field_events = None;
        self.text_view = None;
        let extra = if node.text_input.multiline() {
            let (scroll, text) = multiline_input(id, mtm);
            self.text_view = Some(text);
            scroll
        } else {
            let field = NativeField::make(id, mtm);
            self.field_events = Some(FieldEvents::attach(id, &field, mtm));
            Retained::into_super(Retained::into_super(field))
        };
        if let Some(frame) = frame {
            extra.setFrame(frame);
        }
        self.view.addSubview(&extra);
        self.extra = Some(extra);
    }

    /// Releases everything this view holds outside itself and detaches it, as
    /// for a node that left the tree.
    pub(super) fn destroy(&mut self, id: u32) {
        self.release_platform_view(id);
        controls::release(id);
        self.view.removeFromSuperview();
    }

    pub(super) fn release_platform_view(&mut self, id: u32) {
        if self.hosted_type.is_empty() {
            return;
        }
        if let Some(child) = self.extra.take() {
            crate::platform_view::detach(id, &self.hosted_type, Retained::as_ptr(&child).cast());
            child.removeFromSuperview();
        }
        self.hosted_type.clear();
    }
}
