//! Hover and radio pressed-state observers attached to native controls.
use gtk::{glib, prelude::*};
use std::{cell::Cell, rc::Rc};

// GTK can retain a pointer-inside state across sensitivity changes while a
// gesture is active. Reset on disable/unmap, and recover hover on real motion.
pub(super) fn attach_hover(widget: &gtk::Widget, id: u32) {
    let hovered = Rc::new(Cell::new(false));
    let emit: Rc<dyn Fn(bool)> = Rc::new(move |value| {
        if hovered.replace(value) != value {
            crate::events::emit(id, 8, if value { 1. } else { 0. }, String::new());
        }
    });
    let motion = gtk::EventControllerMotion::new();
    let change = emit.clone();
    motion.connect_enter(move |controller, _, _| {
        if controller.widget().is_some_and(|w| w.is_sensitive()) {
            change(true);
        }
    });
    let change = emit.clone();
    motion.connect_motion(move |controller, _, _| {
        if controller.widget().is_some_and(|w| w.is_sensitive()) {
            change(true);
        }
    });
    let change = emit.clone();
    motion.connect_leave(move |_| change(false));
    let weak = motion.downgrade();
    let change = emit.clone();
    widget.connect_state_flags_changed(move |widget, _| {
        if !widget.is_sensitive() {
            if let Some(controller) = weak.upgrade() {
                controller.reset();
            }
            change(false);
        }
    });
    let weak = motion.downgrade();
    widget.connect_unmap(move |_| {
        if let Some(controller) = weak.upgrade() {
            controller.reset();
        }
        emit(false);
    });
    widget.add_controller(motion);
}

// GtkCheckButton does not expose pointer down as StateFlags::ACTIVE (GTK 4.8).
// Observe gestures without claiming them, so native selection/scroll cancellation remain intact.
pub(super) fn attach_radio_pressed(widget: &gtk::Widget, id: u32) {
    let pressed = Rc::new(Cell::new(false));
    let emit: Rc<dyn Fn(bool)> = Rc::new(move |value| {
        if pressed.replace(value) != value {
            crate::events::emit(id, 7, if value { 1. } else { 0. }, String::new());
        }
    });
    let click = gtk::GestureClick::new();
    click.set_name(Some("dotnative-radio-press"));
    click.set_button(1);
    click.set_propagation_phase(gtk::PropagationPhase::Capture);
    let change = emit.clone();
    click.connect_pressed(move |gesture, _, _, _| {
        if gesture.widget().is_some_and(|w| w.is_sensitive()) {
            change(true);
        }
    });
    let change = emit.clone();
    click.connect_released(move |_, _, _, _| change(false));
    let change = emit.clone();
    click.connect_stopped(move |_| change(false));
    let change = emit.clone();
    click.connect_cancel(move |_, _| change(false));
    widget.add_controller(click);
    let keys = gtk::EventControllerKey::new();
    keys.set_name(Some("dotnative-radio-key-press"));
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    let activation = |key| {
        matches!(
            key,
            gtk::gdk::Key::space
                | gtk::gdk::Key::KP_Space
                | gtk::gdk::Key::Return
                | gtk::gdk::Key::KP_Enter
        )
    };
    let change = emit.clone();
    keys.connect_key_pressed(move |keys, key, _, modifiers| {
        if activation(key)
            && !modifiers.intersects(
                gtk::gdk::ModifierType::CONTROL_MASK
                    | gtk::gdk::ModifierType::ALT_MASK
                    | gtk::gdk::ModifierType::SUPER_MASK,
            )
            && keys.widget().is_some_and(|w| w.is_sensitive())
        {
            change(true);
        }
        glib::Propagation::Proceed
    });
    let change = emit.clone();
    keys.connect_key_released(move |_, key, _, _| {
        if activation(key) {
            change(false);
        }
    });
    widget.add_controller(keys);
    let focus = gtk::EventControllerFocus::new();
    let change = emit.clone();
    focus.connect_leave(move |_| change(false));
    widget.add_controller(focus);
    let change = emit.clone();
    widget.connect_sensitive_notify(move |w| {
        if !w.is_sensitive() {
            change(false);
        }
    });
    widget.connect_unmap(move |_| emit(false));
}

// Attach only to explicit pan targets. Retire controllers when a recycled
// surface changes identity, so a delayed release cannot reach the next row.
pub(super) struct Pan {
    id: u32,
    axis: u8,
    drag: gtk::GestureDrag,
    keys: gtk::EventControllerKey,
    focus: gtk::EventControllerFocus,
    active: Rc<Cell<bool>>,
}

fn pan(id: u32, phase: f32, dx: f64, dy: f64, x: f64, y: f64) {
    crate::events::emit(
        id,
        crate::events::kinds::EVENT_PAN,
        phase,
        format!("{dx},{dy},0,0,{x},{y}"),
    );
}

pub(super) fn bind_pan(slot: &mut Option<Pan>, widget: &gtk::Widget, id: u32, node: &crate::Node) {
    let axis = node.gestures.pan_axis;
    let enabled = node.enabled && node.gestures.mask & 4 != 0;
    if slot
        .as_ref()
        .is_some_and(|p| enabled && p.id == id && p.axis == axis)
    {
        return;
    }
    if let Some(old) = slot.take() {
        if old.active.replace(false) {
            pan(old.id, 4., 0., 0., 0., 0.);
        }
        widget.remove_controller(&old.drag);
        widget.remove_controller(&old.keys);
        widget.remove_controller(&old.focus);
        widget.set_cursor_from_name(None);
        widget.set_focusable(false);
    }
    if !enabled {
        return;
    }
    widget.set_focusable(true);
    widget.set_cursor_from_name(Some(match axis {
        1 => "col-resize",
        2 => "row-resize",
        _ => "grab",
    }));
    let drag = gtk::GestureDrag::new();
    drag.set_button(1);
    let active = Rc::new(Cell::new(false));
    // GestureDrag offsets are widget-local. A splitter moves its own widget
    // under the pointer, so calculate cumulative translation in surface space.
    let origin = Rc::new(Cell::new(None));
    let start = origin.clone();
    let flag = active.clone();
    drag.connect_drag_begin(move |g, x, y| {
        if let Some(w) = g.widget() {
            w.grab_focus();
        }
        flag.set(true);
        start.set(g.current_event().and_then(|event| event.position()));
        pan(id, 1., 0., 0., x, y);
    });
    let coordinates = move |g: &gtk::GestureDrag, dx: f64, dy: f64| {
        let (x, y) = g.start_point().unwrap_or_default();
        let current = g.current_event().and_then(|event| event.position());
        let (tx, ty) = match (origin.get(), current) {
            (Some((sx, sy)), Some((cx, cy))) => (cx - sx, cy - sy),
            _ => (dx, dy),
        };
        (tx, ty, x + dx, y + dy)
    };
    let update = coordinates.clone();
    let flag = active.clone();
    drag.connect_drag_update(move |g, dx, dy| {
        if flag.get() {
            let (tx, ty, x, y) = update(g, dx, dy);
            pan(id, 2., tx, ty, x, y);
        }
    });
    let flag = active.clone();
    drag.connect_drag_end(move |g, dx, dy| {
        if flag.replace(false) {
            let (tx, ty, x, y) = coordinates(g, dx, dy);
            pan(id, 3., tx, ty, x, y);
        }
    });
    let flag = active.clone();
    drag.connect_cancel(move |_, _| {
        if flag.replace(false) {
            pan(id, 4., 0., 0., 0., 0.);
        }
    });
    let focus = gtk::EventControllerFocus::new();
    let flag = active.clone();
    focus.connect_leave(move |_| {
        if flag.replace(false) {
            pan(id, 4., 0., 0., 0., 0.);
        }
    });
    let keys = gtk::EventControllerKey::new();
    let flag = active.clone();
    keys.connect_key_pressed(move |k, key, _, mods| {
        use gtk::gdk::Key;
        if key == Key::Escape && flag.replace(false) {
            pan(id, 4., 0., 0., 0., 0.);
            return glib::Propagation::Stop;
        }
        if !mods.is_empty() || !k.widget().is_some_and(|w| w.has_focus()) || flag.get() {
            return glib::Propagation::Proceed;
        }
        let (x, y) = match (axis, key) {
            (1, Key::Left) => (-8., 0.),
            (1, Key::Right) => (8., 0.),
            (2, Key::Up) => (0., -8.),
            (2, Key::Down) => (0., 8.),
            _ => return glib::Propagation::Proceed,
        };
        pan(id, 1., 0., 0., 0., 0.);
        pan(id, 3., x, y, x, y);
        glib::Propagation::Stop
    });
    widget.add_controller(drag.clone());
    widget.add_controller(keys.clone());
    widget.add_controller(focus.clone());
    *slot = Some(Pan {
        id,
        axis,
        drag,
        keys,
        focus,
        active,
    });
}

pub(super) struct Context {
    id: u32,
    click: gtk::GestureClick,
    keys: gtk::EventControllerKey,
}

pub(super) fn bind_context(
    slot: &mut Option<Context>,
    widget: &gtk::Widget,
    id: u32,
    node: &crate::Node,
) {
    let enabled = node.enabled && node.gestures.mask & 64 != 0;
    if slot.as_ref().is_some_and(|c| enabled && c.id == id) {
        return;
    }
    if let Some(old) = slot.take() {
        widget.remove_controller(&old.click);
        widget.remove_controller(&old.keys);
    }
    if !enabled {
        return;
    }
    let click = gtk::GestureClick::new();
    click.set_button(3);
    click.connect_pressed(move |gesture, _, _, _| {
        if gesture.set_state(gtk::EventSequenceState::Claimed) {
            crate::events::emit(id, crate::events::kinds::EVENT_ACTION, -2., String::new());
        }
    });
    let keys = gtk::EventControllerKey::new();
    keys.connect_key_pressed(move |_, key, _, modifiers| {
        if key == gtk::gdk::Key::Menu
            || (key == gtk::gdk::Key::F10 && modifiers.contains(gtk::gdk::ModifierType::SHIFT_MASK))
        {
            crate::events::emit(id, crate::events::kinds::EVENT_ACTION, -2., String::new());
            return glib::Propagation::Stop;
        }
        glib::Propagation::Proceed
    });
    widget.add_controller(click.clone());
    widget.add_controller(keys.clone());
    *slot = Some(Context { id, click, keys });
}
