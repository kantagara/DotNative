//! One layout session per WebAssembly instance. DOM callbacks borrow memory
//! synchronously and must never call back into the engine.
use core::{AvailableSpace, Engine, Error, Kind, Measure, Node, Result, Size};
use std::cell::RefCell;

#[link(wasm_import_module = "dom")]
extern "C" {
    fn measure(ptr: *const u8, len: usize, font: f32, max_width: f32, height: *mut f32) -> f32;
    fn present(
        id: u32,
        parent: u32,
        kind: i32,
        x: f32,
        y: f32,
        w: f32,
        h: f32,
        ptr: *const u8,
        len: usize,
        font: f32,
        radius: f32,
        fg: u32,
        bg: u32,
        opacity: f32,
        enabled: i32,
        padding: *const f32,
    );
}

struct Dom;
impl Measure for Dom {
    fn measure(
        &mut self,
        n: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        let max = known.width.unwrap_or(match available.width {
            AvailableSpace::Definite(w) => w,
            AvailableSpace::MinContent => 0.,
            AvailableSpace::MaxContent => f32::INFINITY,
        });
        let mut height = 0.;
        let button = n.kind == Kind::Button;
        let extra = if button { 24. } else { 0. };
        let width = unsafe {
            measure(
                n.text.as_ptr(),
                n.text.len(),
                n.style.font_size,
                (max - extra).max(0.),
                &mut height,
            )
        };
        Ok(Size {
            width: known.width.unwrap_or(width + extra),
            height: known
                .height
                .unwrap_or(height + if button { 16. } else { 0. }),
        })
    }
}

fn render(engine: &Engine, id: u32, parent: u32) -> Result<()> {
    let n = engine.node(id).ok_or(Error::Tree("missing DOM node"))?;
    if n.behavior.visibility != 0 {
        return Ok(());
    }
    let f = engine.frame(id)?;
    unsafe {
        present(
            id,
            parent,
            n.kind.wire_id(),
            f.x,
            f.y,
            f.width,
            f.height,
            n.text.as_ptr(),
            n.text.len(),
            n.style.font_size,
            n.style.radius,
            u32::from_be_bytes(n.style.foreground),
            u32::from_be_bytes(n.style.background),
            n.visual.opacity,
            i32::from(n.enabled),
            n.padding().as_ptr(),
        )
    }
    for child in &n.paint_children {
        render(engine, *child, id)?;
    }
    Ok(())
}

thread_local! {
    static ENGINE:RefCell<Engine>=RefCell::new(Engine::new(Box::new(Dom)));
    static BUFFER:RefCell<Vec<u8>>=const {RefCell::new(Vec::new())};
}

#[no_mangle]
pub extern "C" fn reserve(len: usize) -> *mut u8 {
    if !(16..=16 * 1024 * 1024).contains(&len) {
        return std::ptr::null_mut();
    }
    BUFFER.with_borrow_mut(|bytes| {
        bytes.resize(len, 0);
        bytes.as_mut_ptr()
    })
}

#[no_mangle]
pub extern "C" fn flush() -> i32 {
    ENGINE.with_borrow_mut(|engine| {
        if BUFFER.with_borrow(|bytes| engine.flush(bytes)).is_err() {
            return -1;
        }
        if engine.root() != 0 && render(engine, engine.root(), 0).is_err() {
            return -2;
        }
        0
    })
}
