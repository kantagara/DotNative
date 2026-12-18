use super::*;

#[test]
// Native platforms require an OS main-loop host; their FFI path is covered by
// the native runner smoke tests rather than this headless fixture.
#[cfg(not(any(
    target_os = "ios",
    target_os = "macos",
    target_os = "android",
    all(feature = "desktop", any(target_os = "linux", target_os = "windows"))
)))]
fn ffi_valid_container_batch() {
    let b = BatchBuilder::default()
        .viewport(200., 300.)
        .create(1, 1)
        .padding(1, 10.)
        .root(1)
        .finish();
    // SAFETY: `b` is a live Vec, so the pointer is valid for `b.len()` bytes for this call.
    unsafe {
        flush_commands(b.as_ptr(), b.len());
    }
    crate::session::ENGINE.with(|slot| {
        assert_eq!(
            slot.borrow().as_ref().unwrap().frame(1).unwrap().width,
            200.
        )
    });
}
#[test]
fn status_flush_reports_rejection_without_aborting() {
    // SAFETY: A null buffer is rejected before any read.
    let status = unsafe { crate::dotnative_flush(std::ptr::null(), 16) };
    assert_eq!(status, crate::FLUSH_REJECTED);
    // SAFETY: Size probe: null buffer with capacity 0, nothing is written.
    let length = unsafe { crate::dotnative_last_error(std::ptr::null_mut(), 0) };
    let mut message = vec![0u8; length];
    assert_eq!(
        // SAFETY: `message` is a live vector of exactly `message.len()` writable bytes.
        unsafe { crate::dotnative_last_error(message.as_mut_ptr(), message.len()) },
        length
    );
    assert!(String::from_utf8(message)
        .unwrap()
        .contains("invalid buffer"));
}
#[test]
#[cfg(not(any(
    target_os = "ios",
    target_os = "macos",
    target_os = "android",
    all(feature = "desktop", any(target_os = "linux", target_os = "windows"))
)))]
fn status_flush_commits_valid_batch() {
    let valid = BatchBuilder::default()
        .viewport(50., 50.)
        .create(1, 1)
        .root(1)
        .finish();
    assert_eq!(
        // SAFETY: `valid` is a live Vec, so the pointer is valid for `valid.len()` bytes.
        unsafe { crate::dotnative_flush(valid.as_ptr(), valid.len()) },
        crate::FLUSH_OK
    );
}
#[test]
fn ffi_rejects_invalid_input_in_subprocess() {
    if std::env::var_os("DOTNATIVE_ABORT_TEST").is_some() {
        // SAFETY: A null buffer is rejected before any read; `flush_commands` aborts the subprocess.
        unsafe {
            flush_commands(std::ptr::null(), 16);
        }
        unreachable!();
    }
    let output = std::process::Command::new(std::env::current_exe().unwrap())
        .args([
            "--exact",
            "tests::ffi::ffi_rejects_invalid_input_in_subprocess",
        ])
        .env("DOTNATIVE_ABORT_TEST", "1")
        .output()
        .unwrap();
    assert!(!output.status.success());
}
/// Every `#[no_mangle] extern "C"` export must be declared in the public header.
#[test]
fn public_header_declares_every_c_export() {
    fn scan(dir: &std::path::Path, exports: &mut Vec<String>) {
        for entry in std::fs::read_dir(dir).unwrap() {
            let path = entry.unwrap().path();
            if path.is_dir() {
                scan(&path, exports);
            } else if path.extension().is_some_and(|e| e == "rs") {
                let source = std::fs::read_to_string(&path).unwrap();
                let mut lines = source.lines();
                while let Some(line) = lines.next() {
                    if line.trim() != "#[no_mangle]" {
                        continue;
                    }
                    let Some(signature) = lines.next() else {
                        break;
                    };
                    // JNI entry points use extern "system" and are not C ABI surface.
                    let Some((_, rest)) = signature.split_once("extern \"C\" fn ") else {
                        continue;
                    };
                    let name: String = rest
                        .chars()
                        .take_while(|c| c.is_alphanumeric() || *c == '_')
                        .collect();
                    exports.push(name);
                }
            }
        }
    }
    let root = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
    let mut exports = Vec::new();
    scan(&root.join("src"), &mut exports);
    exports.sort();
    exports.dedup();
    assert!(
        exports.len() > 20,
        "export scan found too little: {exports:?}"
    );
    let header = std::fs::read_to_string(root.join("include/dotnative_core.h")).unwrap();
    let missing: Vec<_> = exports
        .iter()
        .filter(|name| !header.contains(&format!(" {name}(")))
        .collect();
    assert!(
        missing.is_empty(),
        "include/dotnative_core.h is missing exports: {missing:?}"
    );
}
