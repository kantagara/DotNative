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
