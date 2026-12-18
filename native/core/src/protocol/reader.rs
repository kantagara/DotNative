//! Bounds-checked little-endian cursor over one batch or one record payload.
use crate::{Error, Result};

pub(crate) struct Reader<'a> {
    bytes: &'a [u8],
    cursor: usize,
}
impl<'a> Reader<'a> {
    pub(crate) fn new(bytes: &'a [u8]) -> Self {
        Self { bytes, cursor: 0 }
    }
    pub(crate) fn take(&mut self, count: usize) -> Result<&'a [u8]> {
        let end = self
            .cursor
            .checked_add(count)
            .ok_or(Error::Wire("length overflow"))?;
        let value = self
            .bytes
            .get(self.cursor..end)
            .ok_or(Error::Wire("truncated field"))?;
        self.cursor = end;
        Ok(value)
    }
    /// Exactly `N` bytes as an array; a short read is a truncated field.
    fn array<const N: usize>(&mut self) -> Result<[u8; N]> {
        self.take(N)?
            .try_into()
            .map_err(|_| Error::Wire("truncated field"))
    }
    pub(crate) fn u8(&mut self) -> Result<u8> {
        Ok(self.array::<1>()?[0])
    }
    pub(crate) fn u16(&mut self) -> Result<u16> {
        Ok(u16::from_le_bytes(self.array()?))
    }
    pub(crate) fn u32(&mut self) -> Result<u32> {
        Ok(u32::from_le_bytes(self.array()?))
    }
    /// A signed 32-bit field (two's complement on the wire, so `-1` is `0xFFFFFFFF`).
    pub(crate) fn i32(&mut self) -> Result<i32> {
        Ok(i32::from_le_bytes(self.array()?))
    }
    pub(crate) fn i64(&mut self) -> Result<i64> {
        Ok(i64::from_le_bytes(self.array()?))
    }
    pub(crate) fn rgba(&mut self) -> Result<[u8; 4]> {
        self.array()
    }
    /// Four raw bytes, such as an OpenType axis tag.
    pub(crate) fn tag(&mut self) -> Result<[u8; 4]> {
        self.array()
    }
    /// One byte that must be `0` or `1`; anything else fails with `message`.
    pub(crate) fn flag(&mut self, message: &'static str) -> Result<bool> {
        match self.u8()? {
            0 => Ok(false),
            1 => Ok(true),
            _ => Err(Error::Wire(message)),
        }
    }
    /// `u32` length prefix followed by that many UTF-8 bytes.
    pub(crate) fn str(&mut self) -> Result<&'a str> {
        let len = self.u32()? as usize;
        std::str::from_utf8(self.take(len)?).map_err(|_| Error::Wire("invalid UTF-8"))
    }
    /// Bytes not consumed yet.
    pub(crate) fn remaining(&self) -> usize {
        self.bytes.len() - self.cursor
    }
    pub(crate) fn id(&mut self) -> Result<u32> {
        let id = self.u32()?;
        if id == 0 {
            return Err(Error::Wire("zero node ID"));
        }
        Ok(id)
    }
    pub(crate) fn f32(&mut self) -> Result<f32> {
        Ok(f32::from_le_bytes(self.array()?))
    }
    pub(crate) fn distance(&mut self) -> Result<f32> {
        let value = self.f32()?;
        if !value.is_finite() || value < 0. {
            return Err(Error::Wire("invalid distance"));
        }
        Ok(value)
    }
    pub(crate) fn finite(&mut self) -> Result<f32> {
        let value = self.f32()?;
        if !value.is_finite() {
            return Err(Error::Wire("nonfinite layout value"));
        }
        Ok(value)
    }
    /// Finite `f32` of a control record (opcode 9).
    pub(crate) fn control_value(&mut self) -> Result<f32> {
        let value = self.f32()?;
        if !value.is_finite() {
            return Err(Error::Wire("nonfinite control value"));
        }
        Ok(value)
    }
    /// `-1` is "unset"; any other value must be finite and non-negative.
    /// Nonfinite values report `invalid dimension` (layout record, opcode 8).
    pub(crate) fn layout_dimension(&mut self) -> Result<Option<f32>> {
        let value = self.f32()?;
        if value == -1. {
            Ok(None)
        } else if value.is_finite() && value >= 0. {
            Ok(Some(value))
        } else {
            Err(Error::Wire("invalid dimension"))
        }
    }
    /// Like [`Self::layout_dimension`] but nonfinite values report
    /// `nonfinite layout value` (extended layout records).
    pub(crate) fn dimension(&mut self) -> Result<Option<f32>> {
        let value = self.finite()?;
        if value == -1. {
            Ok(None)
        } else if value >= 0. {
            Ok(Some(value))
        } else {
            Err(Error::Wire("invalid dimension"))
        }
    }
    pub(crate) fn at_end(&self) -> bool {
        self.cursor == self.bytes.len()
    }
    pub(crate) fn done(&self) -> Result<()> {
        if self.at_end() {
            Ok(())
        } else {
            Err(Error::Wire("trailing bytes"))
        }
    }
}
