//! Whole-window WinUI 3 presentation. Win32 is used only to host the XAML island.
use super::packet::{bytes, f, node_packet, u};
use super::*;
use std::ffi::CStr;
use windows_sys::Win32::System::LibraryLoader::{
    GetProcAddress, LoadLibraryExW, LOAD_LIBRARY_SEARCH_DEFAULT_DIRS,
    LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR,
};
type Emit = extern "C" fn(u32, u32, f32, *const u8, i32);
type Create = unsafe extern "C" fn(HWND, Emit) -> isize;
type Update = unsafe extern "C" fn(isize, *const u8, i32, i32, i32) -> i32;
type MeasureNode = unsafe extern "C" fn(*const u8, i32, f32, f32, *mut f32) -> i32;
type Destroy = unsafe extern "C" fn(isize);
type Smoke = unsafe extern "C" fn(isize, u32) -> i32;
#[derive(Clone, Copy)]
struct Api {
    #[cfg(feature = "dev-host")]
    inspect: Option<unsafe extern "C" fn(isize, u32) -> u32>,
    initialize: unsafe extern "C" fn() -> i32,
    create: Create,
    update: Update,
    measure: MeasureNode,
    destroy: Destroy,
    // Only the dev-host `--smoke` scenario invokes a control natively.
    #[cfg_attr(not(feature = "dev-host"), allow(dead_code))]
    smoke: Smoke,
}
static API: std::sync::OnceLock<Option<Api>> = std::sync::OnceLock::new();
/// Resolves the export `name` of `module` as the function-pointer type `T`.
///
/// # Safety
/// `module` must be a loaded library, and `T` must be the `extern "C"` function
/// pointer type that matches the managed signature of the export `name`. The
/// exports are the `[UnmanagedCallersOnly(EntryPoint = ..., CallConvs =
/// [typeof(CallConvCdecl)])]` methods in `native/winui`:
/// - `dotnative_winui_initialize`: `AppRuntime.InitializeRuntime() -> int`
/// - `dotnative_winui_create`: `RendererBridge.RendererCreate(nint host, emit) -> nint`
/// - `dotnative_winui_update`: `RendererBridge.RendererUpdate(nint, byte*, int, int, int) -> int`
/// - `dotnative_winui_measure`: `RendererBridge.RendererMeasure(byte*, int, float, float, float*) -> int`
/// - `dotnative_winui_destroy`: `RendererBridge.RendererDestroy(nint) -> void`
/// - Optional `dotnative_winui_inspect`: `WinUIBridge.Inspect(nint, uint) -> uint`
/// - `dotnative_winui_smoke`: `RendererBridge.RendererSmoke(nint, uint) -> int`
unsafe fn symbol<T: Copy>(module: HMODULE, name: &CStr) -> Option<T> {
    const {
        assert!(std::mem::size_of::<T>() == std::mem::size_of::<usize>());
    }
    // SAFETY: `module` is loaded (caller contract) and `name` is NUL-terminated.
    let address = unsafe { GetProcAddress(module, name.as_ptr().cast())? };
    // SAFETY: `address` is a function pointer, and the const assertion above
    // makes `T` pointer-sized; by the caller contract `T` is the matching
    // function pointer type, so reinterpreting the address as `T` is sound.
    Some(unsafe { std::mem::transmute_copy::<_, T>(&address) })
}
fn api() -> Result<Api> {
    API.get_or_init(|| {
        let path = std::env::current_exe()
            .ok()?
            .parent()?
            .join("DotNative.WinUI.dll");
        // SAFETY: the wide path is NUL-terminated and outlives the call.
        let module = unsafe {
            LoadLibraryExW(
                wide(&path.to_string_lossy()).as_ptr(),
                null_mut(),
                LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS,
            )
        };
        if module.is_null() {
            return None;
        }
        // SAFETY: each type below is the `extern "C"` function pointer type of the
        // export it names (see `symbol`). The module is never unloaded, so the
        // pointers stay valid for the life of the process.
        unsafe {
            Some(Api {
                initialize: symbol(module, c"dotnative_winui_initialize")?,
                create: symbol(module, c"dotnative_winui_create")?,
                update: symbol(module, c"dotnative_winui_update")?,
                measure: symbol(module, c"dotnative_winui_measure")?,
                destroy: symbol(module, c"dotnative_winui_destroy")?,
                #[cfg(feature = "dev-host")]
                inspect: symbol(module, c"dotnative_winui_inspect"),
                smoke: symbol(module, c"dotnative_winui_smoke")?,
            })
        }
    })
    .ok_or(Error::Tree(
        "WinUI 3 runtime unavailable; publish DotNative.WinUI beside the host",
    ))
}
pub(super) fn initialize() -> Result<()> {
    // SAFETY: `initialize` was resolved from `dotnative_winui_initialize`, which
    // takes no arguments and is callable from the thread that loaded the library.
    if unsafe { (api()?.initialize)() } != 0 {
        return Err(Error::Tree("WinUI runtime initialization failed"));
    }
    Ok(())
}
extern "C" fn emit(id: u32, kind: u32, value: f32, text: *const u8, length: i32) {
    if !(0..=1024 * 1024).contains(&length) || (length > 0 && text.is_null()) {
        return;
    }
    let text = if length == 0 {
        String::new()
    } else {
        // SAFETY: the managed caller passes `length` readable bytes at `text` for
        // the duration of this call; null and out-of-range lengths are rejected above.
        String::from_utf8_lossy(unsafe { std::slice::from_raw_parts(text, length as usize) })
            .into_owned()
    };
    crate::events::emit(id, kind, value, text);
    wake_ui();
}
pub(super) struct Renderer {
    handle: isize,
    api: Api,
    applied: crate::ids::SharedIdMap<std::sync::Arc<Node>>,
    frames: HashMap<u32, Frame>,
}
impl Renderer {
    #[cfg(feature = "dev-host")]
    pub(super) fn inspect(&self, command: u32) -> Option<u32> {
        let callback = self.api.inspect?;
        // SAFETY: The optional export receives the live handle on the renderer thread.
        let id = unsafe { callback(self.handle, command) };
        (id != 0).then_some(id)
    }
    pub(super) fn new(host: HWND) -> Result<Self> {
        let api = api()?;
        // SAFETY: `host` is the live top-level HWND; `emit` matches the callback
        // type of `dotnative_winui_create` and is a plain function that never unwinds.
        let handle = unsafe { (api.create)(host, emit) };
        if handle == 0 {
            return Err(Error::Tree("WinUI initialization failed"));
        }
        Ok(Self {
            handle,
            api,
            applied: crate::ids::SharedIdMap::default(),
            frames: HashMap::new(),
        })
    }
    /// Builds the update packet. A full delta diffs every node against the
    /// previous snapshot; otherwise only the delta's ids are visited: a node
    /// outside created/changed is the identical `Arc<Node>` and outside
    /// created/moved has the identical frame, so it cannot need a packet.
    pub(super) fn sync(
        &mut self,
        engine: &Engine,
        delta: &crate::PresentDelta,
        width: i32,
        height: i32,
    ) -> Result<()> {
        #[cfg(feature = "dev-host")]
        if delta.full {
            self.inspect(3);
        }
        let next = engine.presentation_nodes();
        let ids: Vec<u32> = if delta.full {
            next.keys().copied().collect()
        } else {
            delta.touched().collect()
        };
        let mut frames = Vec::with_capacity(ids.len());
        let mut changed = Vec::new();
        for id in ids {
            let Some(node) = next.get(&id) else {
                continue;
            };
            let frame = engine.frame(id)?;
            if self
                .applied
                .get(&id)
                .is_none_or(|old| !std::sync::Arc::ptr_eq(old, node))
                || self.frames.get(&id) != Some(&frame)
            {
                changed.push(node_packet(id, node, frame));
            }
            frames.push((id, frame));
        }
        let deleted: Vec<_> = if delta.full {
            self.applied
                .keys()
                .filter(|id| !next.contains_key(*id))
                .copied()
                .collect()
        } else {
            delta
                .removed
                .iter()
                .filter(|id| self.applied.contains_key(*id))
                .copied()
                .collect()
        };
        let mut packet = Vec::new();
        u(&mut packet, 3);
        u(&mut packet, engine.root());
        u(&mut packet, deleted.len() as u32);
        for id in &deleted {
            u(&mut packet, *id);
        }
        u(&mut packet, changed.len() as u32);
        for node in changed {
            bytes(&mut packet, &node);
        }
        // SAFETY: `handle` came from `create` and is destroyed only in `Drop`;
        // `packet` is a valid buffer of `packet.len()` bytes for this call.
        if unsafe {
            (self.api.update)(
                self.handle,
                packet.as_ptr(),
                packet.len() as i32,
                width,
                height,
            )
        } != 0
        {
            return Err(Error::Tree("WinUI presentation failed"));
        }
        crate::events::retain_bindings(|id| engine.node(id).is_some());
        if delta.full {
            self.frames.clear();
        } else {
            for id in &deleted {
                self.frames.remove(id);
            }
        }
        self.frames.extend(frames);
        self.applied = next;
        #[cfg(debug_assertions)]
        if !delta.full {
            // Incremental sync must leave the caches equal to the live tree.
            debug_assert_eq!(self.frames.len(), self.applied.len());
            debug_assert!(self.applied.keys().all(|id| self.frames.contains_key(id)));
        }
        Ok(())
    }
    #[cfg(feature = "dev-host")]
    pub(super) fn smoke(&self, id: u32) {
        assert_eq!(
            // SAFETY: `handle` is a live renderer handle owned by `self`.
            unsafe { (self.api.smoke)(self.handle, id) },
            0,
            "WinUI native control smoke"
        );
    }
}
impl Drop for Renderer {
    fn drop(&mut self) {
        // SAFETY: `handle` was returned by `create` and is destroyed exactly once, here.
        unsafe { (self.api.destroy)(self.handle) };
    }
}
#[derive(Default)]
pub(super) struct NativeMeasurer {
    cache: HashMap<Vec<u8>, Size<f32>>,
    order: std::collections::VecDeque<Vec<u8>>,
}
impl Measure for NativeMeasurer {
    // Styling never rejects a batch. Linear/radial gradients, image tint
    // (composition mask) and elevation shadows (ThemeShadow) render natively;
    // the rest degrades to the closest WinUI look with a one-time warning.
    fn validate_style(&self, node: &Node) -> Result<()> {
        use crate::platform::desktop::warn_once;
        if node.font_asset.is_some() {
            warn_once("WinUI: embedded fonts are not registered; the family name resolves against installed fonts");
        }
        if !node.font_axes.is_empty() {
            warn_once("WinUI: variable font axes are ignored");
        }
        if node.gradient.as_ref().is_some_and(|g| g.kind == 3) {
            warn_once("WinUI: conic gradients render as radial gradients");
        }
        if node.visual.shadow_color[3] != 0 {
            warn_once(
                "WinUI: shadows render as ThemeShadow elevation; color and offset are approximated",
            );
        }
        Ok(())
    }
    fn measure(
        &mut self,
        node: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        if node.kind == Kind::PlatformView {
            return Ok(Size {
                width: known.width.unwrap_or(0.),
                height: known.height.unwrap_or(0.),
            });
        }
        // WinUI has no Picker/DatePicker/WebView backend yet: empty layout slots.
        if let Some(size) = crate::native_controls::placeholder_size(node, known) {
            return Ok(size);
        }
        let constraint = |known: Option<f32>, space: AvailableSpace| {
            known
                .unwrap_or(match space {
                    AvailableSpace::Definite(v) => v,
                    AvailableSpace::MinContent => 0.,
                    AvailableSpace::MaxContent => 1_000_000.,
                })
                .max(0.)
        };
        let packet = node_packet(
            0,
            node,
            Frame {
                x: 0.,
                y: 0.,
                width: 0.,
                height: 0.,
            },
        );
        let width = constraint(known.width, available.width);
        let height = constraint(known.height, available.height);
        // Bound cached keys as well as entry count; do not retain large images or text.
        let key = if packet.len() <= 8192 && node.image.is_empty() {
            let mut key = packet.clone();
            f(&mut key, width);
            f(&mut key, height);
            u(&mut key, known.width.is_some() as u32);
            u(&mut key, known.height.is_some() as u32);
            Some(key)
        } else {
            None
        };
        if let Some(value) = key.as_ref().and_then(|key| self.cache.get(key)) {
            return Ok(*value);
        }
        let mut result = [0f32; 2];
        // SAFETY: `packet` is valid for `packet.len()` bytes and `result` has room
        // for the two floats `dotnative_winui_measure` writes.
        if unsafe {
            (api()?.measure)(
                packet.as_ptr(),
                packet.len() as i32,
                width,
                height,
                result.as_mut_ptr(),
            )
        } != 0
        {
            return Err(Error::Measurement("WinUI native measurement failed"));
        }
        let size = Size {
            width: known.width.unwrap_or(result[0]),
            height: known.height.unwrap_or(result[1]),
        };
        if let Some(key) = key {
            if self.order.len() == 256 {
                if let Some(old) = self.order.pop_front() {
                    self.cache.remove(&old);
                }
            }
            self.order.push_back(key.clone());
            self.cache.insert(key, size);
        }
        Ok(size)
    }
}
