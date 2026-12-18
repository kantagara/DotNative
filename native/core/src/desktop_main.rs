//! CLI-owned native runner. A bundled preview may put a self-contained managed
//! host beside it, allowing the sample to open without an SDK or terminal.
#![cfg_attr(target_os = "windows", windows_subsystem = "windows")]
// Toolkit geometry and handle conversions (CGFloat, f32, i32, JNI jint); each value is produced by the adapter and validated before it reaches here, and invariants are documented where they are established.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]

#[path = "dev_host_support.rs"]
mod support;

#[cfg(target_os = "windows")]
struct BundledHost {
    child: std::process::Child,
    port_file: Option<std::path::PathBuf>,
}
#[cfg(target_os = "windows")]
impl Drop for BundledHost {
    fn drop(&mut self) {
        if let Some(directory) = self.port_file.as_ref().and_then(|file| file.parent()) {
            let _ = std::fs::remove_dir_all(directory);
        }
        // --once lets the managed host dispose DI scopes after socket shutdown.
        for _ in 0..60 {
            if self.child.try_wait().ok().flatten().is_some() {
                return;
            }
            std::thread::sleep(std::time::Duration::from_millis(50));
        }
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}

/// Starts the adjacent self-contained managed host with a fresh per-launch
/// token. Unless the caller pinned `DOTNATIVE_PREVIEW_PORT`, the host binds an
/// ephemeral loopback port and publishes it through a private port file.
///
/// Runs before any other thread exists, so updating this process's
/// environment for the transport thread is race-free.
#[cfg(target_os = "windows")]
fn start_bundled_host(host: &std::path::Path) -> Result<BundledHost, String> {
    use std::os::windows::process::CommandExt;
    use std::time::{Duration, Instant};
    let mut secret = [0u8; 32];
    support::os_random(&mut secret).map_err(|e| format!("generate preview token: {e}"))?;
    let token = support::hex(&secret);
    std::env::set_var(support::TOKEN_ENV, &token);
    let mut command = std::process::Command::new(host);
    command
        .args(["WINDOWS", "--once"])
        .env(support::TOKEN_ENV, &token)
        .creation_flags(0x08000000); // CREATE_NO_WINDOW for the managed host
    let port_file = if std::env::var_os(support::PORT_ENV).is_none() {
        let mut nonce = [0u8; 8];
        support::os_random(&mut nonce).map_err(|e| format!("generate port file name: {e}"))?;
        let directory = std::env::temp_dir().join(format!("dotnative-{}", support::hex(&nonce)));
        std::fs::create_dir_all(&directory).map_err(|e| format!("create {directory:?}: {e}"))?;
        let file = directory.join("port");
        command
            .env(support::PORT_ENV, "0")
            .env(support::PORT_FILE_ENV, &file);
        Some(file)
    } else {
        None
    };
    let child = command
        .spawn()
        .map_err(|e| format!("start bundled managed preview host {host:?}: {e}"))?;
    let mut bundled = BundledHost { child, port_file };
    if let Some(file) = bundled.port_file.clone() {
        let started = Instant::now();
        let port = loop {
            if let Some(port) = std::fs::read_to_string(&file)
                .ok()
                .and_then(|text| text.trim().parse::<u16>().ok())
                .filter(|port| *port != 0)
            {
                break port;
            }
            if let Ok(Some(status)) = bundled.child.try_wait() {
                return Err(format!(
                    "bundled managed preview host exited before listening ({status})"
                ));
            }
            if started.elapsed() > Duration::from_secs(60) {
                return Err(
                    "bundled managed preview host did not publish its port within 60 s".into(),
                );
            }
            std::thread::sleep(Duration::from_millis(25));
        };
        std::env::set_var(support::PORT_ENV, port.to_string());
    }
    Ok(bundled)
}

#[cfg(any(target_os = "linux", target_os = "windows"))]
fn explain_direct_launch() -> ! {
    #[cfg(target_os = "linux")]
    let example = "/tmp/dn-out/Counter/Counter";
    #[cfg(target_os = "windows")]
    let example = r"Counter\Counter.exe";
    let message = format!(
        "dotnative-desktop is the DotNative hot reload renderer. The C# development host supplies its UI.\n\n\
         For development, run 'dotnet run' in your app's project directory.\n\
         For a published app, run the executable in its publish folder, for example {example}."
    );
    support::diagnostic(&message);

    #[cfg(target_os = "linux")]
    {
        // Desktop launchers may discard stderr. Keep terminal and CI launches noninteractive.
        use gtk::prelude::*;
        let desktop_launch = std::env::var_os("GIO_LAUNCHED_DESKTOP_FILE").is_some()
            || std::fs::read_link("/proc/self/fd/2")
                .is_ok_and(|p| p == std::path::Path::new("/dev/null"));
        if desktop_launch && gtk::init().is_ok() {
            let dialog = gtk::MessageDialog::builder()
                .text("How to start a DotNative app")
                .secondary_text(&message)
                .buttons(gtk::ButtonsType::Close)
                .build();
            gtk::glib::MainContext::default().block_on(dialog.run_future());
        }
    }
    #[cfg(target_os = "windows")]
    {
        use windows_sys::Win32::UI::WindowsAndMessaging::{MessageBoxW, MB_ICONINFORMATION, MB_OK};
        let text: Vec<u16> = message.encode_utf16().chain([0]).collect();
        // SAFETY: Both strings are NUL-terminated and live until the synchronous call returns.
        unsafe {
            MessageBoxW(
                std::ptr::null_mut(),
                text.as_ptr(),
                windows_sys::w!("DotNative"),
                MB_OK | MB_ICONINFORMATION,
            );
        }
    }
    std::process::exit(2);
}

fn main() {
    std::panic::set_hook(Box::new(|info| {
        support::diagnostic(&format!("DotNative desktop runner panicked: {info}"));
    }));
    let smoke = std::env::args().any(|arg| arg == "--smoke");
    #[cfg(target_os = "windows")]
    let _host = {
        let executable = match std::env::current_exe() {
            Ok(path) => path,
            Err(error) => {
                support::diagnostic(&format!(
                    "DotNative: cannot resolve the runner path: {error}"
                ));
                std::process::exit(1);
            }
        };
        let host = executable
            .parent()
            .map(|directory| directory.join("managed/DotNative.DevHost.exe"));
        // A launcher that already issued a token (the CLI) owns the host.
        let external = std::env::var_os(support::TOKEN_ENV).is_some();
        match host {
            Some(host) if !smoke && !external && host.is_file() => {
                match start_bundled_host(&host) {
                    Ok(host) => Some(host),
                    Err(error) => {
                        support::diagnostic(&format!("DotNative: {error}"));
                        std::process::exit(1);
                    }
                }
            }
            _ => None,
        }
    };
    #[cfg(any(target_os = "linux", target_os = "windows"))]
    {
        // A bundled Windows host sets its own token above. External hosts can use
        // the default port with a token or explicitly configure a preview port.
        if !smoke
            && ![support::TOKEN_ENV, support::PORT_ENV]
                .iter()
                .any(|name| std::env::var(name).is_ok_and(|value| !value.trim().is_empty()))
        {
            explain_direct_launch();
        }
        if let Some(directory) = support::log_directory() {
            if std::env::var_os("DOTNATIVE_DEVHOST_TRACE").is_some() {
                support::diagnostic(&format!("DotNative diagnostics: {}", directory.display()));
            }
        }
        core::platform::desktop::run_preview(smoke);
    }
    #[cfg(not(any(target_os = "linux", target_os = "windows")))]
    {
        let _ = smoke;
        support::diagnostic("Build and run this desktop preview on Windows or Linux.");
        std::process::exit(2);
    }
}
