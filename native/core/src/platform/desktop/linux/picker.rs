//! Capture inspection clicks before GTK routes them to embedded controls.
//! GTK performs hit testing, including clipping, scrolling and transforms.
use super::{Registry, Surface, REGISTRY};
use gtk::{gdk, glib, prelude::*};

pub(super) const CLASS: &str = "dotnative-inspected";
pub(super) type Selection = Option<(u32, Surface)>;

pub(crate) fn selection() -> Option<u32> {
    REGISTRY.with(|slot| {
        let guard = slot.try_borrow().ok()?;
        Some(guard.as_ref()?.selection.as_ref()?.0)
    })
}

fn clear(reg: &mut Registry) {
    if let Some((_, view)) = reg.selection.take() {
        view.remove_css_class(CLASS);
        view.queue_draw();
    }
}

pub(super) fn present(reg: &mut Registry, delta: &crate::PresentDelta) {
    let Some((id, surface)) = &reg.selection else {
        return;
    };
    if delta.full
        || delta.removed.contains(id)
        || reg.entries.get(id).is_none_or(|e| &e.surface != surface)
    {
        clear(reg);
    }
}

pub(super) fn install(host: &gtk::Fixed, window: &gtk::Window) {
    if ["DOTNATIVE_INSPECT", "DOTNATIVE_PREVIEW_TOKEN"]
        .iter()
        .any(|key| std::env::var(key).map_or(true, |v| v.trim().is_empty()))
    {
        return;
    }
    let click = gtk::GestureClick::new();
    click.set_button(1);
    click.set_propagation_phase(gtk::PropagationPhase::Capture);
    click.connect_pressed(|gesture, _, x, y| {
        let modifiers = gdk::ModifierType::CONTROL_MASK | gdk::ModifierType::SHIFT_MASK;
        if !gesture.current_event_state().contains(modifiers) {
            return;
        }
        gesture.set_state(gtk::EventSequenceState::Claimed);
        REGISTRY.with(|slot| {
            let Ok(mut guard) = slot.try_borrow_mut() else {
                return;
            };
            let Some(reg) = guard.as_mut() else { return };
            clear(reg);
            let mut target = reg.host.pick(x, y, gtk::PickFlags::INSENSITIVE);
            while let Some(widget) = target {
                if let Some(surface) = widget.downcast_ref::<Surface>() {
                    if let Some((&id, _)) = reg.entries.iter().find(|(_, e)| e.surface == *surface)
                    {
                        surface.add_css_class(CLASS);
                        surface.queue_draw();
                        reg.selection = Some((id, surface.clone()));
                        break;
                    }
                }
                target = widget.parent();
            }
        });
    });
    host.add_controller(click);
    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    keys.connect_key_pressed(|_, key, _, _| {
        if key != gdk::Key::Escape {
            return glib::Propagation::Proceed;
        }
        REGISTRY.with(|slot| {
            if let Ok(mut guard) = slot.try_borrow_mut() {
                if let Some(reg) = guard.as_mut().filter(|r| r.selection.is_some()) {
                    clear(reg);
                    return glib::Propagation::Stop;
                }
            }
            glib::Propagation::Proceed
        })
    });
    window.add_controller(keys);
}
