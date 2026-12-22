// Build script: cargo always sets CARGO_CFG_* and OUT_DIR, and the archive path was just
// checked to be an absolute file, so its parent exists. A failure aborts the build.
#![allow(clippy::unwrap_used)]

fn main() {
    println!("cargo:rustc-check-cfg=cfg(dotnative_native_plugins)");
    println!("cargo:rerun-if-env-changed=DOTNATIVE_PLUGIN_ARCHIVE");
    if let Some(archive) = std::env::var_os("DOTNATIVE_PLUGIN_ARCHIVE").filter(|v| !v.is_empty()) {
        let path = std::path::Path::new(&archive);
        assert!(
            path.is_absolute() && path.is_file(),
            "DOTNATIVE_PLUGIN_ARCHIVE must name a built absolute archive"
        );
        println!("cargo:rerun-if-changed={}", path.display());
        println!(
            "cargo:rustc-link-search=native={}",
            path.parent().unwrap().display()
        );
        println!("cargo:rustc-link-lib=static=dotnative_plugins");
        if std::env::var("CARGO_CFG_TARGET_OS").unwrap() == "linux" {
            println!("cargo:rustc-link-lib=dylib=stdc++");
        }
        println!("cargo:rustc-cfg=dotnative_native_plugins");
    }
    // Ship menus in the renderer even when an application has no service plugins.
    #[cfg(feature = "desktop")]
    if std::env::var_os("CARGO_FEATURE_DESKTOP").is_some()
        && (std::env::var_os("CARGO_FEATURE_DEV_HOST").is_some()
            || std::env::var_os("CARGO_FEATURE_MANAGED_HOST").is_some())
    {
        let os = std::env::var("CARGO_CFG_TARGET_OS").unwrap();
        if os == "linux" || os == "windows" {
            println!("cargo:rerun-if-changed=../plugins/desktop");
            println!("cargo:rerun-if-changed=../plugins/cpp");
            let mut build = cc::Build::new();
            build.cpp(true).std("c++17").include("../plugins/cpp");
            if os == "linux" {
                let gtk = pkg_config::Config::new()
                    .cargo_metadata(false)
                    .probe("gtk4")
                    .unwrap();
                build.includes(gtk.include_paths);
            } else {
                build.flag_if_supported("/EHsc");
            }
            build
                .file("../plugins/desktop/DesktopMenu.cpp")
                .compile("desktop_menu");
        }
    }
    // Common Controls v6 is required for native button measurement and themed
    // controls. The crate handles MSVC and GNU resource embedding without an
    // external resource compiler, including cross-compilation.
    if std::env::var_os("CARGO_CFG_WINDOWS").is_some()
        && std::env::var_os("CARGO_FEATURE_DESKTOP").is_some()
        && std::env::var_os("CARGO_FEATURE_DEV_HOST").is_some()
    {
        embed_manifest::embed_manifest(embed_manifest::new_manifest("DotNative.DesktopPreview"))
            .expect("embed desktop application manifest");
        // embed-manifest emits link-arg-bins only. libtest also creates native
        // child windows and needs the same OS compatibility/Controls v6 context.
        let out = std::path::PathBuf::from(std::env::var_os("OUT_DIR").unwrap());
        if std::env::var("CARGO_CFG_TARGET_ENV").unwrap() == "msvc" {
            println!("cargo:rustc-link-arg=/MANIFEST:EMBED");
            println!(
                "cargo:rustc-link-arg=/MANIFESTINPUT:{}",
                out.join("manifest.xml").display()
            );
            println!("cargo:rustc-link-arg=/MANIFESTUAC:NO");
        }
    }
    println!("cargo:rerun-if-changed=build.rs");
}
