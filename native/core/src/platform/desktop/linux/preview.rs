//! The dev-host preview window: creates the GTK host, runs either the smoke
//! scenarios or the live frame pump, and tears everything down again.
use super::measure::NativeMeasurer;
use super::{radio_smoke, smoke, virtual_list_smoke, Registry, REGISTRY};
use crate::Kind;
use gtk::{glib, prelude::*};
use std::{
    cell::{Cell, RefCell},
    collections::HashMap,
};

fn schedule_frames(host: &gtk::Fixed, pump: impl FnMut(bool) + 'static) -> impl FnOnce() {
    let pump = std::rc::Rc::new(RefCell::new(pump));
    let last_frame = std::rc::Rc::new(Cell::new(std::time::Instant::now()));
    let frame_pump = pump.clone();
    let frame_time = last_frame.clone();
    let callback = host.add_tick_callback(move |_, _| {
        frame_time.set(std::time::Instant::now());
        (frame_pump.borrow_mut())(true);
        glib::ControlFlow::Continue
    });
    // GTK pauses the frame clock for invisible windows. Async work still needs a pump.
    let timer = glib::timeout_add_local(std::time::Duration::from_millis(100), move || {
        if last_frame.get().elapsed() >= std::time::Duration::from_millis(100) {
            (pump.borrow_mut())(false);
        }
        glib::ControlFlow::Continue
    });
    move || {
        callback.remove();
        timer.remove();
    }
}

pub fn run_preview(smoke: bool) {
    use crate::dev_host;
    gtk::init().expect("GTK initialization failed: run inside an X11 or Wayland desktop session");
    let host = gtk::Fixed::new();
    host.set_hexpand(true);
    host.set_vexpand(true);
    let viewport = gtk::Overlay::new();
    viewport.add_overlay(&host);
    viewport.set_measure_overlay(&host, false);
    viewport.set_clip_overlay(&host, true);
    let window = gtk::Window::builder()
        .title("DotNative Preview — Linux")
        .default_width(640)
        .default_height(720)
        .child(&viewport)
        .build();
    crate::initialize(Box::new(NativeMeasurer::default())).expect("initialize engine");
    // GTK follows the POSIX locale environment; report it for the managed side.
    crate::locale::publish_from_environment(|key| std::env::var(key).ok());
    REGISTRY.with(|r| {
        *r.borrow_mut() = Some(Registry {
            navigation: HashMap::new(),
            host: host.clone(),
            entries: HashMap::new(),
        })
    });
    crate::platform::desktop::register_plugins(window.as_ptr().cast());
    let keys = gtk::EventControllerKey::new();
    keys.connect_key_pressed(|_, key, _, modifiers| {
        if key == gtk::gdk::Key::Left && modifiers.contains(gtk::gdk::ModifierType::ALT_MASK) {
            let header = REGISTRY.with(|r| {
                r.borrow().as_ref().and_then(|r| {
                    r.entries
                        .iter()
                        .find(|(_, e)| {
                            e.applied.as_ref().is_some_and(|n| {
                                n.kind == Kind::NavigationHeader
                                    && n.header.can_pop
                                    && e.surface.is_visible()
                            })
                        })
                        .map(|(id, _)| *id)
                })
            });
            if let Some(id) = header {
                crate::events::emit(id, 3, -1., String::new());
                return glib::Propagation::Stop;
            }
        }
        glib::Propagation::Proceed
    });
    window.add_controller(keys);
    let main_loop = glib::MainLoop::new(None, false);
    let closing = main_loop.clone();
    window.connect_close_request(move |_| {
        if !smoke {
            crate::platform::desktop::require(dev_host::dotnative_app_stop());
        }
        closing.quit();
        glib::Propagation::Proceed
    });
    window.present();
    let stop_frames: Box<dyn FnOnce()>;
    let smoke_frames = std::rc::Rc::new(Cell::new((0u32, 0u32)));
    if smoke {
        radio_smoke::run();
        virtual_list_smoke::run();
        let frames = smoke_frames.clone();
        stop_frames = Box::new(schedule_frames(&host, move |display| {
            let (visible, hidden) = frames.get();
            frames.set((visible + u32::from(display), hidden + u32::from(!display)));
        }));
        smoke::run(&host, &viewport, &window);
        let end = main_loop.clone();
        glib::timeout_add_local_once(std::time::Duration::from_millis(150), move || end.quit());
    } else {
        stop_frames = live_frames(&host);
    }
    main_loop.run();
    if smoke {
        assert!(smoke_frames.get().0 > 0, "GTK frame clock did not tick");
        window.set_visible(false);
        let end = main_loop.clone();
        glib::timeout_add_local_once(std::time::Duration::from_millis(350), move || end.quit());
        main_loop.run();
        assert!(
            smoke_frames.get().1 > 0,
            "hidden window stopped async progress"
        );
    }
    stop_frames();
    if smoke {
        let stopped = smoke_frames.get();
        let end = main_loop.clone();
        glib::timeout_add_local_once(std::time::Duration::from_millis(150), move || end.quit());
        main_loop.run();
        assert_eq!(smoke_frames.get(), stopped, "callbacks survived shutdown");
        println!("PASS GTK display frames, hidden-window progress and callback cleanup");
    }
    window.destroy();
    REGISTRY.with(|r| r.borrow_mut().take());
    if smoke {
        println!("PASS GTK native create, measure, layout, click, update and delete");
    }
}

/// Frame pump of the live preview: forwards theme, accessibility and size changes
/// to the managed app and ticks it once per frame.
fn live_frames(host: &gtk::Fixed) -> Box<dyn FnOnce()> {
    use crate::dev_host;
    // Keep the OS preference independent of the per-app GTK dark override.
    let system_theme = super::theme::SystemTheme::new();
    let mut previous_theme = 0;
    let mut previous = (0, 0);
    let mounted_host = host.clone();
    Box::new(schedule_frames(host, move |_| {
        let host = &mounted_host;
        let theme = system_theme.current();
        if theme != previous_theme {
            crate::platform::desktop::require(dev_host::dotnative_app_system_theme(theme));
            previous_theme = theme;
        }
        if let Some(settings) = gtk::Settings::default() {
            let dpi = settings.gtk_xft_dpi();
            let scale = if dpi > 0 {
                (dpi as f32 / (96. * 1024.)).clamp(0.5, 5.)
            } else {
                1.
            };
            let contrast = settings
                .gtk_theme_name()
                .is_some_and(|name| name.to_ascii_lowercase().contains("highcontrast"));
            crate::platform::desktop::require(dev_host::dotnative_app_accessibility(
                (!settings.is_gtk_enable_animations()) as i32,
                scale,
                contrast as i32,
            ));
        }
        let size = (host.width(), host.height());
        if size.0 > 0 && size.1 > 0 && size != previous {
            if previous == (0, 0) {
                crate::platform::desktop::require(dev_host::dotnative_app_start(
                    size.0 as f32,
                    size.1 as f32,
                ));
            } else {
                crate::platform::desktop::require(dev_host::dotnative_app_resize(
                    size.0 as f32,
                    size.1 as f32,
                ));
            }
            previous = size;
        }
        if previous != (0, 0) {
            crate::platform::desktop::require(dev_host::dotnative_app_tick());
        }
    }))
}
