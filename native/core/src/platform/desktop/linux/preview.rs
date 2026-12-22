//! The application window: creates the GTK host, runs either the dev-host smoke
//! scenarios or the live frame pump, and tears everything down again. The live
//! pump drives the preview transport or the in-process managed application
//! through `desktop::app`.
use super::measure::NativeMeasurer;
#[cfg(feature = "dev-host")]
use super::{radio_smoke, smoke, virtual_list_smoke};
use super::{Registry, REGISTRY};
use crate::platform::desktop::app;
use crate::Kind;
use gtk::{glib, prelude::*};
use std::cell::{Cell, RefCell};

fn schedule_frames(host: &gtk::Fixed, pump: impl FnMut(bool) + 'static) -> impl FnOnce() {
    let pump = std::rc::Rc::new(RefCell::new(pump));
    let last_frame = std::rc::Rc::new(Cell::new(std::time::Instant::now()));
    let frame_pump = pump.clone();
    let frame_time = last_frame.clone();
    let callback = host.add_tick_callback(move |widget, _| {
        // A compositor may deliver ticks after unmapping. They must not
        // suppress the lower-frequency background pump.
        if !widget.is_mapped() {
            return glib::ControlFlow::Continue;
        }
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

/// Ends the application session. An in-process managed application may finish
/// asynchronous cleanup on its dispatcher, so pending stops keep iterating the
/// GLib main context and the dispatcher, for at most five seconds.
fn stop_application() {
    let started = std::time::Instant::now();
    loop {
        match app::stop() {
            1 if started.elapsed() < std::time::Duration::from_secs(5) => {
                let context = glib::MainContext::default();
                while context.iteration(false) {}
                crate::platform::desktop::require(app::tick(false));
                std::thread::sleep(std::time::Duration::from_millis(5));
            }
            1 => {
                crate::platform::desktop::report("application cleanup did not finish within 5 s");
                return;
            }
            status => {
                crate::platform::desktop::require(status);
                return;
            }
        }
    }
}

pub fn run_preview(smoke: bool) {
    if let Err(error) = gtk::init() {
        crate::platform::desktop::fail(&format!(
            "GTK initialization failed: run inside an X11 or Wayland desktop session ({error})"
        ));
    }
    let host = gtk::Fixed::new();
    host.set_hexpand(true);
    host.set_vexpand(true);
    let viewport = gtk::Overlay::new();
    viewport.add_overlay(&host);
    viewport.set_measure_overlay(&host, false);
    viewport.set_clip_overlay(&host, true);
    let (width, height) = crate::platform::desktop::window_size(640., 720.);
    let window = gtk::Window::builder()
        .title(crate::platform::desktop::window_title(
            "DotNative Preview — Linux",
        ))
        .default_width(width as i32)
        .default_height(height as i32)
        .child(&viewport)
        .build();
    crate::initialize(Box::new(NativeMeasurer::default())).expect("initialize engine");
    // GTK follows the POSIX locale environment; report it for the managed side.
    crate::locale::publish_from_environment(|key| std::env::var(key).ok());
    REGISTRY.with(|r| *r.borrow_mut() = Some(Registry::new(host.clone())));
    #[cfg(feature = "dev-host")]
    super::picker::install(&host, &window);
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
    let stopping = std::rc::Rc::new(Cell::new(false));
    let closing_flag = stopping.clone();
    window.connect_close_request(move |_| {
        // Async stop iterates GLib. Ignore nested close requests and leave
        // dispatcher pumping to stop_application until cleanup finishes.
        if closing_flag.replace(true) {
            return glib::Propagation::Stop;
        }
        if !smoke {
            stop_application();
        }
        closing.quit();
        glib::Propagation::Proceed
    });
    window.present();
    #[cfg(feature = "dev-host")]
    if smoke {
        run_smoke(&host, &viewport, &window, &main_loop);
        return;
    }
    let stop_frames = live_frames(&host, &viewport, &window, stopping);
    main_loop.run();
    stop_frames();
    window.destroy();
    REGISTRY.with(|r| r.borrow_mut().take());
}

/// The dev-host `--smoke` scenarios: native control checks, then frame-clock,
/// hidden-window and shutdown behaviour of the pump.
#[cfg(feature = "dev-host")]
fn run_smoke(
    host: &gtk::Fixed,
    viewport: &gtk::Overlay,
    window: &gtk::Window,
    main_loop: &glib::MainLoop,
) {
    let smoke_frames = std::rc::Rc::new(Cell::new((0u32, 0u32)));
    radio_smoke::run();
    virtual_list_smoke::run();
    let frames = smoke_frames.clone();
    let stop_frames = schedule_frames(host, move |display| {
        let (visible, hidden) = frames.get();
        frames.set((visible + u32::from(display), hidden + u32::from(!display)));
    });
    smoke::run(host, viewport, window);
    let end = main_loop.clone();
    glib::timeout_add_local_once(std::time::Duration::from_millis(150), move || end.quit());
    main_loop.run();
    assert!(smoke_frames.get().0 > 0, "GTK frame clock did not tick");
    window.set_visible(false);
    let hidden_before = smoke_frames.get().1;
    let end = main_loop.clone();
    glib::timeout_add_local_once(std::time::Duration::from_millis(350), move || end.quit());
    main_loop.run();
    assert!(
        smoke_frames.get().1 > hidden_before,
        "hidden window stopped async progress"
    );
    stop_frames();
    let stopped = smoke_frames.get();
    let end = main_loop.clone();
    glib::timeout_add_local_once(std::time::Duration::from_millis(150), move || end.quit());
    main_loop.run();
    assert_eq!(smoke_frames.get(), stopped, "callbacks survived shutdown");
    println!("PASS GTK display frames, hidden-window progress and callback cleanup");
    window.destroy();
    REGISTRY.with(|r| r.borrow_mut().take());
    println!("PASS GTK native create, measure, layout, click, update and delete");
}

/// Frame pump of the live preview: forwards theme, accessibility and size changes
/// to the managed app and ticks it once per frame.
fn live_frames(
    host: &gtk::Fixed,
    viewport: &gtk::Overlay,
    window: &gtk::Window,
    stopping: std::rc::Rc<Cell<bool>>,
) -> Box<dyn FnOnce()> {
    let window = window.clone();
    let mut activity = crate::platform::window_activity::WindowActivity::default();
    // Keep the OS preference independent of the per-app GTK dark override.
    let system_theme = super::theme::SystemTheme::new();
    let mut previous_theme = 0;
    let mut previous = (0, 0);
    // A Fixed can retain the minimum width of the previous absolute layout.
    // The overlay receives the actual allocation from the compositor.
    let viewport = viewport.clone();
    Box::new(schedule_frames(host, move |_| {
        if stopping.get() {
            return;
        }
        let theme = system_theme.current();
        if theme != previous_theme {
            crate::platform::desktop::require(app::system_theme(theme));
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
            crate::platform::desktop::require(app::accessibility(
                (!settings.is_gtk_enable_animations()) as i32,
                scale,
                contrast as i32,
            ));
        }
        let size = (viewport.width(), viewport.height());
        if size.0 > 0 && size.1 > 0 && size != previous {
            if previous == (0, 0) {
                crate::platform::desktop::require(app::start(size.0 as f32, size.1 as f32));
            } else {
                crate::platform::desktop::require(app::resize(size.0 as f32, size.1 as f32));
            }
            previous = size;
        }
        if previous != (0, 0) {
            let minimized = window
                .surface()
                .and_then(|surface| surface.downcast::<gtk::gdk::Toplevel>().ok())
                .is_some_and(|top| top.state().contains(gtk::gdk::ToplevelState::MINIMIZED));
            if let Some(next) = activity.changed(window.is_mapped(), minimized, window.is_active())
            {
                crate::platform::desktop::require(app::activity(next));
            }
            // Hidden windows are pumped by the 100 ms timer; they still advance
            // animations so transitions complete while the window is unmapped.
            crate::platform::desktop::require(app::tick(true));
        }
    }))
}
