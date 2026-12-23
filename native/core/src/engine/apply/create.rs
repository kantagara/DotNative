use crate::engine::{
    model::{is_special, Model},
    Node, MAX_NODES,
};
use crate::{
    protocol::{self, Command, Kind, Style as UiStyle},
    Error, Result,
};
use std::sync::Arc;

impl Model {
    pub(super) fn apply_create(&mut self, command: &Command<'_>) -> Result<()> {
        let Command::Create(id, kind) = command else {
            unreachable!("routed by apply_command")
        };
        if *id <= self.last_id {
            return Err(Error::Tree("IDs must increase and never be reused"));
        }
        if self.nodes.len() >= MAX_NODES {
            return Err(Error::Tree("node limit exceeded"));
        }
        self.last_id = *id;
        self.nodes
            .insert(*id, Arc::new(new_node(*kind, self.font_revision)));
        if is_special(*kind) {
            self.special.insert(*id);
        }
        self.changes.ids.insert(*id);
        self.changes.created.push(*id);
        Ok(())
    }
}

/// A node with the protocol defaults for `kind`.
fn new_node(kind: Kind, font_revision: u64) -> Node {
    Node {
        kind,
        text: Arc::from(""),
        style: UiStyle::default(),
        layout: protocol::LayoutStyle::default(),
        advanced_layout: protocol::AdvancedLayout::default(),
        resolved_flow: 1,
        extended_layout: protocol::ExtendedLayout::default(),
        visual: protocol::VisualStyle::default(),
        projection: [
            1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1.,
        ],
        gradient: None,
        background_image: Arc::from([]),
        background_fit: 1,
        image_tint: None,
        image_fit: 0,
        font_revision,
        revision: 0,
        font_asset: None,
        font_axes: Arc::from([]),
        text_runs: Arc::from([]),
        enabled: true,
        decoration: protocol::BoxDecoration::default(),
        z_index: 0,
        paint_children: vec![],
        typography: protocol::TypographyStyle::default(),
        behavior: protocol::LayoutBehavior::default(),
        control: protocol::ControlProperties::default(),
        image: Arc::from([]),
        header: protocol::HeaderOptions::default(),
        bottom_navigation: protocol::BottomNavigation::default(),
        desktop_navigation: protocol::DesktopNavigation::default(),
        text_input: protocol::TextInputOptions::default(),
        contain_scroll: true,
        scroll_axis: 0,
        scroll_position: (0, 0., false),
        scroll_anchor: None,
        layout_observer: 0,
        virtual_list: false,
        navigation_transition: 0,
        navigation_duration: 0.18,
        navigation_easing: 1,
        platform_view: Arc::from(""),
        modal: protocol::ModalOptions::default(),
        back_intercept: false,
        gestures: Default::default(),
        refresh: Default::default(),
        swipe_actions: Default::default(),
        children: vec![],
        widget: Default::default(),
        mirror_in_rtl: false,
        semantics: protocol::Semantics::default(),
        accessibility_actions: protocol::AccessibilityActions::default(),
    }
}
