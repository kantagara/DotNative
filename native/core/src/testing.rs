//! Shared helpers for unit tests and the dev-host smokes: one wire-batch writer.
//!
//! Compiled for `cfg(test)` and for the `dev-host` smokes (desktop and macOS
//! build their batches with it). Examples are separate crates and cannot see
//! `pub(crate)` items, so they keep a short local copy.
// Test batch writer: fixtures are small literals, lengths are known to fit.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
use crate::protocol::PROTOCOL_VERSION;

/// Appends records to one `DNTV` batch; `finish` writes the header.
#[derive(Default)]
pub(crate) struct BatchBuilder {
    payload: Vec<u8>,
    count: u32,
}
impl BatchBuilder {
    /// One raw record: opcode, `u32` payload length, payload.
    pub(crate) fn op(&mut self, op: u8, p: &[u8]) -> &mut Self {
        self.payload.push(op);
        self.payload.extend((p.len() as u32).to_le_bytes());
        self.payload.extend(p);
        self.count += 1;
        self
    }
    pub(crate) fn create(&mut self, id: u32, kind: u8) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.push(kind);
        self.op(1, &p)
    }
    #[cfg(any(
        test,
        all(feature = "desktop", any(target_os = "linux", target_os = "windows"))
    ))]
    pub(crate) fn text(&mut self, id: u32, text: &str) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend((text.len() as u32).to_le_bytes());
        p.extend(text.as_bytes());
        self.op(2, &p)
    }
    pub(crate) fn children(&mut self, id: u32, children: &[u32]) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend((children.len() as u32).to_le_bytes());
        for child in children {
            p.extend(child.to_le_bytes());
        }
        self.op(4, &p)
    }
    pub(crate) fn root(&mut self, id: u32) -> &mut Self {
        self.op(5, &id.to_le_bytes())
    }
    pub(crate) fn delete(&mut self, id: u32) -> &mut Self {
        self.op(6, &id.to_le_bytes())
    }
    pub(crate) fn viewport(&mut self, w: f32, h: f32) -> &mut Self {
        let mut p = w.to_le_bytes().to_vec();
        p.extend(h.to_le_bytes());
        self.op(7, &p)
    }
    #[cfg(test)]
    pub(crate) fn view_type(&mut self, id: u32, name: &str) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend((name.len() as u32).to_le_bytes());
        p.extend(name.as_bytes());
        self.op(41, &p)
    }
    #[cfg(test)]
    pub(crate) fn padding(&mut self, id: u32, padding: f32) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend(padding.to_le_bytes());
        p.extend([0; 4]);
        p.extend(0f32.to_le_bytes());
        p.extend([0, 0, 0, 255]);
        p.extend(17f32.to_le_bytes());
        self.op(3, &p)
    }
    #[cfg(test)]
    pub(crate) fn background(&mut self, id: u32, background: [u8; 4]) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend(0f32.to_le_bytes());
        p.extend(background);
        p.extend(0f32.to_le_bytes());
        p.extend([0, 0, 0, 255]);
        p.extend(17f32.to_le_bytes());
        self.op(3, &p)
    }
    #[cfg(test)]
    pub(crate) fn z_index(&mut self, id: u32, z: i32) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend(z.to_le_bytes());
        self.op(22, &p)
    }
    #[cfg(test)]
    pub(crate) fn navigation(&mut self, id: u32, pages: u32) -> &mut Self {
        let mut control = id.to_le_bytes().to_vec();
        for value in [pages as f32, 0., pages as f32] {
            control.extend(value.to_le_bytes());
        }
        control.extend([0u8; 12]);
        self.op(9, &control)
    }
    #[cfg(test)]
    pub(crate) fn register_font(&mut self, key: u32, family: &str, data: &[u8]) -> &mut Self {
        let mut asset = key.to_le_bytes().to_vec();
        asset.extend((family.len() as u32).to_le_bytes());
        asset.extend(family.as_bytes());
        asset.extend((data.len() as u32).to_le_bytes());
        asset.extend(data);
        self.op(39, &asset)
    }
    /// The finished batch, with the current protocol version in the header.
    pub(crate) fn finish(&self) -> Vec<u8> {
        self.finish_with_version(PROTOCOL_VERSION)
    }
    pub(crate) fn finish_with_version(&self, version: u16) -> Vec<u8> {
        let mut b = b"DNTV".to_vec();
        b.extend(version.to_le_bytes());
        b.extend(16u16.to_le_bytes());
        b.extend(((16 + self.payload.len()) as u32).to_le_bytes());
        b.extend(self.count.to_le_bytes());
        b.extend(&self.payload);
        b
    }
}
