//! Wire-batch writer shared by the iOS smoke examples (`#[path]` module).
//!
//! Examples are separate crates and cannot see the library's `pub(crate)`
//! `testing::BatchBuilder`, so they keep this short copy of its base operations.
// Each example uses a different subset of the base operations.
#![allow(dead_code)]

#[derive(Default)]
pub struct Batch {
    data: Vec<u8>,
    count: u32,
}
impl Batch {
    pub fn op(&mut self, code: u8, payload: &[u8]) -> &mut Self {
        self.data.push(code);
        self.data.extend((payload.len() as u32).to_le_bytes());
        self.data.extend(payload);
        self.count += 1;
        self
    }
    pub fn create(&mut self, id: u32, kind: u8) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.push(kind);
        self.op(1, &p)
    }
    pub fn text(&mut self, id: u32, text: &str) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend((text.len() as u32).to_le_bytes());
        p.extend(text.as_bytes());
        self.op(2, &p)
    }
    pub fn children(&mut self, id: u32, ids: &[u32]) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend((ids.len() as u32).to_le_bytes());
        for id in ids {
            p.extend(id.to_le_bytes());
        }
        self.op(4, &p)
    }
    pub fn root(&mut self, id: u32) -> &mut Self {
        self.op(5, &id.to_le_bytes())
    }
    pub fn delete(&mut self, id: u32) -> &mut Self {
        self.op(6, &id.to_le_bytes())
    }
    pub fn viewport(&mut self, width: f32, height: f32) -> &mut Self {
        let mut p = width.to_le_bytes().to_vec();
        p.extend(height.to_le_bytes());
        self.op(7, &p)
    }
    /// The finished batch with the given protocol version in the header.
    pub fn finish(&self, version: u16) -> Vec<u8> {
        let mut b = b"DNTV".to_vec();
        b.extend(version.to_le_bytes());
        b.extend(16u16.to_le_bytes());
        b.extend(((16 + self.data.len()) as u32).to_le_bytes());
        b.extend(self.count.to_le_bytes());
        b.extend(&self.data);
        b
    }
}
