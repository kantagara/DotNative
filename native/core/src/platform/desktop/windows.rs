//! WinUI 3 owns the complete Windows UI. Win32 only owns the top-level HWND,
//! DPI notifications and message pump; no Win32 child controls are created.
#[cfg(any(feature = "dev-host", feature = "managed-host"))]
mod frame_clock;
mod packet;
mod winui;
use crate::session::Presenter;
use crate::{AvailableSpace, Engine, Error, Frame, Kind, Measure, Node, Result, Size};
use std::{
    cell::RefCell,
    collections::HashMap,
    ptr::{null, null_mut},
};
use windows_sys::Win32::{
    Foundation::*,
    System::LibraryLoader::GetModuleHandleW,
    UI::{HiDpi::*, WindowsAndMessaging::*},
};
#[cfg(any(feature = "dev-host", feature = "managed-host"))]
use windows_sys::Win32::{
    System::Registry::{RegGetValueW, HKEY_CURRENT_USER, RRF_RT_REG_DWORD},
    UI::Accessibility::{HCF_HIGHCONTRASTON, HIGHCONTRASTW},
};
static UI_HOST: std::sync::atomic::AtomicIsize = std::sync::atomic::AtomicIsize::new(0);
#[cfg(any(feature = "dev-host", feature = "managed-host"))]
fn system_text_scale() -> f32 {
    let mut percent = 100u32;
    let mut bytes = std::mem::size_of_val(&percent) as u32;
    // SAFETY: both key names are NUL-terminated wide strings that outlive the
    // call; `percent` and `bytes` are valid for the 4-byte DWORD read.
    let result = unsafe {
        RegGetValueW(
            HKEY_CURRENT_USER,
            wide("Software\\Microsoft\\Accessibility").as_ptr(),
            wide("TextScaleFactor").as_ptr(),
            RRF_RT_REG_DWORD,
            null_mut(),
            (&mut percent as *mut u32).cast(),
            &mut bytes,
        )
    };
    if result == ERROR_SUCCESS && bytes == 4 && (100..=225).contains(&percent) {
        percent as f32 / 100.
    } else {
        1.
    }
}
#[cfg(any(feature = "dev-host", feature = "managed-host"))]
fn system_theme() -> i32 {
    let mut light = 1u32;
    let mut bytes = std::mem::size_of_val(&light) as u32;
    // SAFETY: both key names are NUL-terminated wide strings that outlive the
    // call; `light` and `bytes` are valid for the 4-byte DWORD read.
    let result = unsafe {
        RegGetValueW(
            HKEY_CURRENT_USER,
            wide("Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize").as_ptr(),
            wide("AppsUseLightTheme").as_ptr(),
            RRF_RT_REG_DWORD,
            null_mut(),
            (&mut light as *mut u32).cast(),
            &mut bytes,
        )
    };
    if result == ERROR_SUCCESS && bytes == 4 && light == 0 {
        2
    } else {
        1
    }
}
pub(crate) fn wake_ui() {
    let host = UI_HOST.load(std::sync::atomic::Ordering::Acquire);
    if host != 0 {
        // SAFETY: PostMessageW may be called from any thread; a stale HWND only
        // makes the post fail, and `UI_HOST` is cleared in WM_DESTROY.
        unsafe {
            PostMessageW(host as HWND, WM_APP + 1, 0, 0);
        }
    }
}
fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain(Some(0)).collect()
}
fn dpi(hwnd: HWND) -> f32 {
    // SAFETY: GetDpiForWindow returns 0 for an invalid window; no memory is touched.
    unsafe { GetDpiForWindow(hwnd).max(96) as f32 / 96. }
}
struct Registry {
    host: HWND,
    renderer: winui::Renderer,
    presented: bool,
}
thread_local! { static REGISTRY: RefCell<Option<Registry>> = const { RefCell::new(None) }; }
impl Presenter for Registry {
    fn present(&mut self, engine: &mut Engine, delta: &crate::PresentDelta) -> Result<()> {
        let mut rect = RECT::default();
        // SAFETY: `self.host` is the live top-level HWND created by `run_preview`
        // and owned by this thread; `rect` is a valid out-pointer.
        unsafe {
            GetClientRect(self.host, &mut rect);
        }
        self.renderer.sync(engine, delta, rect.right, rect.bottom)?;
        crate::native_controls::decline(engine.take_actions());
        if !self.presented {
            // SAFETY: as above, `self.host` is a live HWND on its owning thread.
            unsafe {
                ShowWindow(self.host, SW_SHOW);
            }
            self.presented = true;
        }
        Ok(())
    }
}
pub(crate) fn flush(bytes: &[u8]) -> Result<()> {
    crate::bind_thread()?;
    crate::session::flush_with(&REGISTRY, bytes)
}
#[cfg(any(feature = "dev-host", feature = "managed-host"))]
unsafe extern "system" fn host_proc(hwnd: HWND, message: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    match message {
        // Regression probe executes in the HWND's activation context, not the caller's.
        // SAFETY (all arms): `host_proc` runs on the UI thread as the window procedure;
        // the module and procedure names are NUL-terminated and WM_DPICHANGED's
        // `l` points to the suggested RECT per the Win32 contract.
        // SAFETY: `host_proc` is the window procedure and runs on the UI thread; both names are
        //         NUL-terminated (`wide` appends the terminator and the other is a C string
        //         literal), and the module handle is checked for null before use.
        message if message == WM_APP + 3 => unsafe {
            let module = GetModuleHandleW(wide("Microsoft.UI.Input.dll").as_ptr());
            (!module.is_null()
                && windows_sys::Win32::System::LibraryLoader::GetProcAddress(
                    module,
                    c"DllGetActivationFactory".as_ptr().cast(),
                )
                .is_some()) as LRESULT
        },
        // SAFETY: Windows supplies a writable MINMAXINFO for the duration of
        // WM_GETMINMAXINFO. Preserve the default frame limits before applying
        // the primary window's logical content minimum at its current DPI.
        WM_GETMINMAXINFO => unsafe {
            extern "C" {
                fn dotnative_window_minimum(host: HWND, bounds: *mut MINMAXINFO);
            }
            let result = DefWindowProcW(hwnd, message, w, l);
            dotnative_window_minimum(hwnd, l as *mut MINMAXINFO);
            result
        },
        // SAFETY: this is the live host HWND on its UI thread. Refresh before
        // a menu is shown or TranslateAccelerator checks a command's state.
        WM_INITMENU => unsafe {
            extern "C" {
                fn dotnative_menu_refresh_history(host: HWND);
            }
            dotnative_menu_refresh_history(hwnd);
            DefWindowProcW(hwnd, message, w, l)
        },
        // SAFETY: only menu and accelerator commands have a null control handle.
        WM_COMMAND if l == 0 => unsafe {
            extern "C" {
                fn dotnative_menu_command(tag: usize) -> i32;
            }
            if dotnative_menu_command(w & 0xffff) != 0 {
                return 0;
            }
            DefWindowProcW(hwnd, message, w, l)
        },
        // SAFETY: `PostQuitMessage` takes no pointers and runs on the UI thread that owns the
        //         message loop.
        WM_CLOSE => unsafe {
            extern "C" {
                fn dotnative_window_intercept_close(host: HWND) -> i32;
            }
            if dotnative_window_intercept_close(hwnd) != 0 {
                return 0;
            }
            // Let the runner dispose the registry before destroying its parent.
            PostQuitMessage(0);
            0
        },
        // SAFETY: `PostQuitMessage` takes no pointers and runs on the UI thread that owns the
        //         message loop; `UI_HOST` is an atomic.
        WM_DESTROY => unsafe {
            UI_HOST.store(0, std::sync::atomic::Ordering::Release);
            PostQuitMessage(0);
            0
        },
        // SAFETY: For WM_DPICHANGED the Win32 contract is that `l` points to the suggested RECT for
        //         the duration of this call, and `hwnd` is the live window this procedure was
        //         invoked for.
        WM_DPICHANGED => unsafe {
            let rect = &*(l as *const RECT);
            SetWindowPos(
                hwnd,
                null_mut(),
                rect.left,
                rect.top,
                rect.right - rect.left,
                rect.bottom - rect.top,
                SWP_NOZORDER | SWP_NOACTIVATE,
            );
            0
        },
        // SAFETY: The arguments are exactly those Windows passed to this window procedure,
        //         forwarded unchanged to the default procedure.
        _ => unsafe { DefWindowProcW(hwnd, message, w, l) },
    }
}
/// Ends the application session. An in-process managed application may finish
/// asynchronous cleanup on its dispatcher, so pending stops keep pumping
/// messages and the dispatcher, for at most five seconds.
#[cfg(any(feature = "dev-host", feature = "managed-host"))]
unsafe fn stop_application(host: HWND) {
    let started = std::time::Instant::now();
    loop {
        match super::app::stop() {
            0 => return,
            1 if started.elapsed() < std::time::Duration::from_secs(5) => {
                let mut message = MSG::default();
                // SAFETY: called on the UI thread that owns `host`'s message queue; `message` is
                //         a valid out-pointer and the retrieved message is dispatched unchanged.
                unsafe {
                    while PeekMessageW(&mut message, null_mut(), 0, 0, PM_REMOVE) != 0 {
                        if message.message != WM_QUIT {
                            TranslateMessage(&message);
                            DispatchMessageW(&message);
                        }
                    }
                }
                let _ = host;
                super::require(super::app::tick(false));
                std::thread::sleep(std::time::Duration::from_millis(5));
            }
            1 => {
                super::report("application cleanup did not finish within 5 s");
                return;
            }
            status => {
                super::require(status);
                return;
            }
        }
    }
}
#[cfg(any(feature = "dev-host", feature = "managed-host"))]
pub fn run_preview(smoke: bool) {
    // SAFETY: Win32 calls on the UI thread that creates and owns `host`; every
    // wide string passed outlives its call, and `host` is destroyed only at the end.
    unsafe {
        use super::app;
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        // Window procedures inherit the activation context present at creation.
        // Initialize the self-contained WinUI runtime before creating ANY host HWND.
        if let Err(error) = winui::initialize() {
            super::fail(&format!("cannot start the WinUI 3 runtime: {error}"));
        }
        let instance = GetModuleHandleW(null());
        let name = wide("DotNativeWinUIHost");
        let class = WNDCLASSW {
            lpfnWndProc: Some(host_proc),
            hInstance: instance,
            lpszClassName: name.as_ptr(),
            hCursor: LoadCursorW(null_mut(), IDC_ARROW),
            ..std::mem::zeroed()
        };
        assert_ne!(RegisterClassW(&class), 0);
        let host = CreateWindowExW(
            0,
            name.as_ptr(),
            wide(&super::window_title("DotNative — WinUI 3")).as_ptr(),
            WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN,
            CW_USEDEFAULT,
            CW_USEDEFAULT,
            960,
            720,
            null_mut(),
            null_mut(),
            instance,
            null(),
        );
        assert!(!host.is_null());
        let scale = dpi(host);
        let (width, height) = super::window_size(960., 720.);
        SetWindowPos(
            host,
            null_mut(),
            0,
            0,
            ((width * scale) as i32).min(GetSystemMetrics(SM_CXSCREEN) - 64),
            ((height * scale) as i32).min(GetSystemMetrics(SM_CYSCREEN) - 96),
            SWP_NOMOVE | SWP_NOZORDER,
        );
        let renderer = match winui::Renderer::new(host) {
            Ok(renderer) => renderer,
            Err(error) => super::fail(&format!("cannot create the WinUI 3 renderer: {error}")),
        };
        crate::initialize(Box::<winui::NativeMeasurer>::default())
            .expect("initialize WinUI measured layout");
        REGISTRY.with(|slot| {
            *slot.borrow_mut() = Some(Registry {
                host,
                renderer,
                presented: false,
            })
        });
        UI_HOST.store(host as isize, std::sync::atomic::Ordering::Release);
        super::register_plugins(host);
        #[cfg(feature = "dev-host")]
        if smoke {
            flush(&super::smoke_commands()).expect("WinUI create/layout");
            REGISTRY.with(|slot| slot.borrow().as_ref().unwrap().renderer.smoke(0));
            let mut msg = MSG::default();
            for tick in 0..60 {
                if tick == 30 {
                    REGISTRY.with(|slot| slot.borrow().as_ref().unwrap().renderer.smoke(3));
                }
                while PeekMessageW(&mut msg, null_mut(), 0, 0, PM_REMOVE) != 0 {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
                std::thread::sleep(std::time::Duration::from_millis(10));
            }
            assert_eq!(crate::events::dotnative_poll_click(), 3);
            flush(&super::smoke_commands_update()).expect("WinUI update/delete");
            frame_clock::smoke(host);
            REGISTRY.with(|slot| slot.borrow_mut().take());
            DestroyWindow(host);
            println!("PASS WinUI 3 native create, measure, layout, invoke, update and delete");
            return;
        }
        let _ = smoke;
        let frame_clock = frame_clock::FrameClock::start(host);
        let fallback_interval = if frame_clock.is_some() { 100 } else { 16 };
        assert_ne!(
            SetTimer(host, 1, fallback_interval, None),
            0,
            "create UI tick"
        );
        let mut last_frame = std::time::Instant::now();
        let mut message: MSG = std::mem::zeroed();
        let mut previous = (0, 0, 0u32);
        let mut activity = crate::platform::window_activity::WindowActivity::default();
        let mut text_scale = system_text_scale();
        let mut theme = system_theme();
        super::require(app::system_theme(theme));
        #[cfg(feature = "dev-host")]
        let inspection = ["DOTNATIVE_INSPECT", "DOTNATIVE_PREVIEW_TOKEN"]
            .iter()
            .all(|key| std::env::var(key).is_ok_and(|v| !v.trim().is_empty()));
        #[cfg(feature = "dev-host")]
        let mut armed = false;
        let mut last_text_scale_read = std::time::Instant::now();
        loop {
            let status = GetMessageW(&mut message, null_mut(), 0, 0);
            if status == -1 {
                panic!("Win32 message pump failed");
            }
            if status == 0 {
                break;
            }
            #[cfg(feature = "dev-host")]
            if inspection && route_inspection(&message, &mut armed) {
                continue;
            }
            if (message.message == WM_TIMER
                || message.message == WM_APP + 1
                || message.message == frame_clock::FRAME_MESSAGE)
                && message.hwnd == host
            {
                let emit_frame = if message.message == frame_clock::FRAME_MESSAGE {
                    if let Some(clock) = &frame_clock {
                        clock.acknowledge();
                    }
                    last_frame = std::time::Instant::now();
                    true
                } else {
                    message.message == WM_TIMER
                        && (frame_clock.is_none()
                            || last_frame.elapsed() >= std::time::Duration::from_millis(100))
                };
                if last_text_scale_read.elapsed() >= std::time::Duration::from_millis(250) {
                    text_scale = system_text_scale();
                    let next_theme = system_theme();
                    if next_theme != theme {
                        theme = next_theme;
                        super::require(app::system_theme(theme));
                    }
                    last_text_scale_read = std::time::Instant::now();
                }
                let mut animations: i32 = 1;
                SystemParametersInfoW(
                    SPI_GETCLIENTAREAANIMATION,
                    0,
                    (&mut animations as *mut i32).cast(),
                    0,
                );
                let mut contrast = HIGHCONTRASTW {
                    cbSize: std::mem::size_of::<HIGHCONTRASTW>() as u32,
                    ..Default::default()
                };
                SystemParametersInfoW(
                    SPI_GETHIGHCONTRAST,
                    contrast.cbSize,
                    (&mut contrast as *mut HIGHCONTRASTW).cast(),
                    0,
                );
                super::require(app::accessibility(
                    (animations == 0) as i32,
                    text_scale,
                    (contrast.dwFlags & HCF_HIGHCONTRASTON != 0) as i32,
                ));
                let mut rect = RECT::default();
                GetClientRect(host, &mut rect);
                let size = (rect.right, rect.bottom, GetDpiForWindow(host));
                let scale = dpi(host);
                if size.0 > 0 && size.1 > 0 && size != previous {
                    if previous == (0, 0, 0) {
                        super::require(app::start(size.0 as f32 / scale, size.1 as f32 / scale));
                    } else {
                        super::require(app::resize(size.0 as f32 / scale, size.1 as f32 / scale));
                    }
                    previous = size;
                }
                if previous != (0, 0, 0) {
                    if let Some(next) = activity.changed(
                        IsWindowVisible(host) != 0,
                        IsIconic(host) != 0,
                        windows_sys::Win32::UI::Input::KeyboardAndMouse::GetActiveWindow() == host,
                    ) {
                        super::require(app::activity(next));
                    }
                    super::require(app::tick(emit_frame));
                }
            }
            // XAML owns keyboard navigation and text entry inside its island; the dialog
            // manager would consume WM_CHAR/WM_KEYDOWN before the island's HWND sees them.
            let keyboard = (WM_KEYFIRST..=WM_KEYLAST).contains(&message.message);
            extern "C" {
                fn dotnative_menu_key(message: *mut MSG) -> i32;
            }
            if keyboard && dotnative_menu_key(&mut message) != 0 {
                continue;
            }
            if keyboard || IsDialogMessageW(host, &message) == 0 {
                TranslateMessage(&message);
                DispatchMessageW(&message);
            }
        }
        KillTimer(host, 1);
        drop(frame_clock);
        stop_application(host);
        REGISTRY.with(|r| r.borrow_mut().take());
        DestroyWindow(host);
    }
}

#[cfg(feature = "dev-host")]
fn inspect(command: u32) -> Option<u32> {
    REGISTRY.with(|slot| {
        let state = slot.try_borrow().ok()?;
        state.as_ref()?.renderer.inspect(command)
    })
}

#[cfg(feature = "dev-host")]
pub(crate) fn selection() -> Option<u32> {
    inspect(0)
}

#[cfg(feature = "dev-host")]
fn route_inspection(message: &MSG, armed: &mut bool) -> bool {
    use windows_sys::Win32::UI::Input::KeyboardAndMouse::{
        GetKeyState, VK_CONTROL, VK_ESCAPE, VK_SHIFT,
    };
    if !matches!(
        message.message,
        WM_KEYDOWN | WM_KEYUP | WM_SYSKEYDOWN | WM_SYSKEYUP | WM_TIMER
    ) {
        return false;
    }
    // SAFETY: Query this UI thread's key state only for the foreground preview.
    let active = unsafe {
        GetForegroundWindow() == UI_HOST.load(std::sync::atomic::Ordering::Acquire) as HWND
            && GetKeyState(VK_CONTROL as i32) < 0
            && GetKeyState(VK_SHIFT as i32) < 0
    };
    if active != *armed {
        *armed = active;
        inspect(if active { 1 } else { 2 });
    }
    if message.message == WM_KEYDOWN
        && message.wParam == VK_ESCAPE as usize
        && selection().is_some()
    {
        inspect(3);
        return true;
    }
    false
}
