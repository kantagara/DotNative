//! Reads the pixel dimensions from an encoded image header without decoding it,
//! so the wire parser can refuse decompression bombs before any platform
//! decoder sees the bytes. Unknown formats and unparseable headers are not an
//! error here: the platform decoder still validates them.

use crate::{Error, Result};

/// Largest accepted width or height in pixels.
const MAX_SIDE: u32 = 16_384;
/// Largest accepted pixel count (64 megapixels).
const MAX_PIXELS: u64 = 64_000_000;

fn be16(b: &[u8], at: usize) -> Option<u32> {
    Some(u32::from(u16::from_be_bytes(
        b.get(at..at.checked_add(2)?)?.try_into().ok()?,
    )))
}
fn le16(b: &[u8], at: usize) -> Option<u32> {
    Some(u32::from(u16::from_le_bytes(
        b.get(at..at.checked_add(2)?)?.try_into().ok()?,
    )))
}
fn be32(b: &[u8], at: usize) -> Option<u32> {
    Some(u32::from_be_bytes(
        b.get(at..at.checked_add(4)?)?.try_into().ok()?,
    ))
}
fn le32(b: &[u8], at: usize) -> Option<u32> {
    Some(u32::from_le_bytes(
        b.get(at..at.checked_add(4)?)?.try_into().ok()?,
    ))
}
fn le24(b: &[u8], at: usize) -> Option<u32> {
    let s = b.get(at..at.checked_add(3)?)?;
    Some(u32::from(s[0]) | u32::from(s[1]) << 8 | u32::from(s[2]) << 16)
}

/// Width and height declared by the header of a PNG, JPEG, GIF, WebP or BMP
/// image, or `None` for other formats and for truncated or malformed headers.
pub(crate) fn dimensions(bytes: &[u8]) -> Option<(u32, u32)> {
    if bytes.starts_with(b"\x89PNG\r\n\x1a\n") {
        png(bytes)
    } else if bytes.starts_with(&[0xFF, 0xD8]) {
        jpeg(bytes)
    } else if bytes.starts_with(b"GIF87a") || bytes.starts_with(b"GIF89a") {
        Some((le16(bytes, 6)?, le16(bytes, 8)?))
    } else if bytes.starts_with(b"RIFF") && bytes.get(8..12) == Some(b"WEBP") {
        webp(bytes)
    } else if bytes.starts_with(b"BM") {
        bmp(bytes)
    } else {
        None
    }
}

fn png(b: &[u8]) -> Option<(u32, u32)> {
    // Signature, then the IHDR chunk: length, "IHDR", width, height.
    if b.get(12..16)? != b"IHDR" {
        return None;
    }
    Some((be32(b, 16)?, be32(b, 20)?))
}

fn jpeg(b: &[u8]) -> Option<(u32, u32)> {
    let mut i = 2;
    // Each iteration consumes at least two bytes, so the loop is bounded by the input.
    while i < b.len() {
        if b[i] != 0xFF {
            // Not at a marker: entropy data or garbage before any frame header.
            return None;
        }
        // Skip fill bytes.
        while *b.get(i)? == 0xFF {
            i += 1;
        }
        let marker = *b.get(i)?;
        i += 1;
        match marker {
            // Stuffed zero, TEM, RSTn, SOI: no length field.
            0x00 | 0x01 | 0xD0..=0xD8 => continue,
            // EOI or start of scan before any frame header.
            0xD9 | 0xDA => return None,
            _ => {}
        }
        let length = be16(b, i)? as usize;
        if length < 2 {
            return None;
        }
        // SOF0..SOF15 except DHT (C4), JPG (C8) and DAC (CC).
        if matches!(marker, 0xC0..=0xCF) && !matches!(marker, 0xC4 | 0xC8 | 0xCC) {
            // Length, precision, height, width.
            return Some((be16(b, i + 5)?, be16(b, i + 3)?));
        }
        i = i.checked_add(length)?;
    }
    None
}

fn webp(b: &[u8]) -> Option<(u32, u32)> {
    match b.get(12..16)? {
        b"VP8 " => {
            // Frame tag (3 bytes), start code, 14-bit width and height.
            if b.get(23..26)? != [0x9D, 0x01, 0x2A] {
                return None;
            }
            Some((le16(b, 26)? & 0x3FFF, le16(b, 28)? & 0x3FFF))
        }
        b"VP8L" => {
            if *b.get(20)? != 0x2F {
                return None;
            }
            let bits = le32(b, 21)?;
            Some(((bits & 0x3FFF) + 1, ((bits >> 14) & 0x3FFF) + 1))
        }
        b"VP8X" => Some((le24(b, 24)? + 1, le24(b, 27)? + 1)),
        _ => None,
    }
}

fn bmp(b: &[u8]) -> Option<(u32, u32)> {
    match le32(b, 14)? {
        12 => Some((le16(b, 18)?, le16(b, 20)?)),
        size if size >= 16 => {
            let width = i32::from_le_bytes(le32(b, 18)?.to_le_bytes());
            let height = i32::from_le_bytes(le32(b, 22)?.to_le_bytes());
            Some((width.unsigned_abs(), height.unsigned_abs()))
        }
        _ => None,
    }
}

/// Rejects images whose declared size exceeds 16 384 pixels per side or 64
/// megapixels. Unknown formats and unreadable headers pass.
pub(crate) fn check(bytes: &[u8]) -> Result<()> {
    match dimensions(bytes) {
        Some((w, h))
            if w > MAX_SIDE || h > MAX_SIDE || u64::from(w) * u64::from(h) > MAX_PIXELS =>
        {
            Err(Error::Wire("image dimensions exceed limit"))
        }
        _ => Ok(()),
    }
}

#[cfg(test)]
#[allow(
    clippy::unwrap_used,
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss
)]
pub(crate) mod fixtures {
    pub fn png(w: u32, h: u32) -> Vec<u8> {
        let mut v = b"\x89PNG\r\n\x1a\n\0\0\0\x0dIHDR".to_vec();
        v.extend(w.to_be_bytes());
        v.extend(h.to_be_bytes());
        v.extend([8, 6, 0, 0, 0]);
        v
    }
    pub fn gif(w: u16, h: u16) -> Vec<u8> {
        let mut v = b"GIF89a".to_vec();
        v.extend(w.to_le_bytes());
        v.extend(h.to_le_bytes());
        v.extend([0, 0, 0]);
        v
    }
    pub fn jpeg(w: u16, h: u16) -> Vec<u8> {
        let mut v = vec![0xFF, 0xD8];
        // APP0 and DHT segments to skip, then SOF2 after a fill byte.
        v.extend([0xFF, 0xE0, 0, 6, 1, 2, 3, 4]);
        v.extend([0xFF, 0xC4, 0, 4, 0, 0]);
        v.extend([0xFF, 0xFF, 0xC2, 0, 11, 8]);
        v.extend(h.to_be_bytes());
        v.extend(w.to_be_bytes());
        v.extend([1, 1, 0x11, 0]);
        v
    }
    fn webp_chunk(kind: &[u8; 4], body: &[u8]) -> Vec<u8> {
        let mut v = b"RIFF".to_vec();
        v.extend(((body.len() + 12) as u32).to_le_bytes());
        v.extend(b"WEBP");
        v.extend(kind);
        v.extend((body.len() as u32).to_le_bytes());
        v.extend(body);
        v
    }
    pub fn webp_lossy(w: u16, h: u16) -> Vec<u8> {
        let mut body = vec![0, 0, 0, 0x9D, 0x01, 0x2A];
        body.extend(w.to_le_bytes());
        body.extend(h.to_le_bytes());
        webp_chunk(b"VP8 ", &body)
    }
    pub fn webp_lossless(w: u32, h: u32) -> Vec<u8> {
        let bits = (w - 1) | ((h - 1) << 14);
        let mut body = vec![0x2F];
        body.extend(bits.to_le_bytes());
        webp_chunk(b"VP8L", &body)
    }
    pub fn webp_extended(w: u32, h: u32) -> Vec<u8> {
        let mut body = vec![0, 0, 0, 0];
        body.extend(&(w - 1).to_le_bytes()[..3]);
        body.extend(&(h - 1).to_le_bytes()[..3]);
        webp_chunk(b"VP8X", &body)
    }
    pub fn bmp(w: i32, h: i32) -> Vec<u8> {
        let mut v = b"BM".to_vec();
        v.extend([0; 12]);
        v.extend(40u32.to_le_bytes());
        v.extend(w.to_le_bytes());
        v.extend(h.to_le_bytes());
        v.extend([1, 0, 24, 0]);
        v
    }
}

#[cfg(test)]
#[allow(
    clippy::unwrap_used,
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss
)]
mod tests {
    use super::fixtures::*;
    use super::{check, dimensions, Error};

    fn exceeds(bytes: &[u8]) -> bool {
        matches!(
            check(bytes),
            Err(Error::Wire("image dimensions exceed limit"))
        )
    }

    #[test]
    fn reads_every_format() {
        assert_eq!(dimensions(&png(3, 4)), Some((3, 4)));
        assert_eq!(dimensions(&gif(5, 6)), Some((5, 6)));
        assert_eq!(dimensions(&jpeg(7, 8)), Some((7, 8)));
        assert_eq!(dimensions(&webp_lossy(9, 10)), Some((9, 10)));
        assert_eq!(dimensions(&webp_lossless(11, 12)), Some((11, 12)));
        assert_eq!(dimensions(&webp_extended(13, 14)), Some((13, 14)));
        assert_eq!(dimensions(&bmp(15, 16)), Some((15, 16)));
        assert_eq!(dimensions(&bmp(15, -16)), Some((15, 16)));
        assert_eq!(dimensions(b"not an image"), None);
        assert_eq!(dimensions(&[]), None);
    }

    #[test]
    fn limits_are_inclusive() {
        for ok in [
            png(16_384, 1),
            png(8_000, 8_000),
            jpeg(16_384, 1),
            gif(16_384, 1),
            webp_lossless(16_384, 1),
            webp_extended(8_000, 8_000),
            bmp(16_384, 1),
        ] {
            assert!(check(&ok).is_ok());
        }
        for bad in [
            png(16_385, 1),
            png(1, 16_385),
            png(8_000, 8_001),
            png(u32::MAX, u32::MAX),
            jpeg(u16::MAX, u16::MAX),
            gif(u16::MAX, 1),
            webp_lossy(16_383, 16_383),
            webp_lossless(16_384, 16_384),
            webp_extended(16_385, 1),
            webp_extended(1 << 24, 1 << 24),
            bmp(16_385, 1),
            bmp(i32::MIN, i32::MIN),
        ] {
            assert!(exceeds(&bad), "{:?}", dimensions(&bad));
        }
    }

    #[test]
    fn truncated_and_malformed_headers_never_panic() {
        let samples = [
            png(100, 100),
            gif(100, 100),
            jpeg(100, 100),
            webp_lossy(100, 100),
            webp_lossless(100, 100),
            webp_extended(100, 100),
            bmp(100, 100),
        ];
        for sample in &samples {
            for len in 0..=sample.len() {
                let _ = dimensions(&sample[..len]);
                assert!(check(&sample[..len]).is_ok());
            }
        }
        // Marker soup: lengths pointing past the end, tiny lengths, fill bytes.
        for tail in [
            &[0xFF, 0xE0, 0xFF, 0xFF][..],
            &[0xFF, 0xE0, 0, 0],
            &[0xFF, 0xE0, 0, 1],
            &[0xFF, 0xFF, 0xFF, 0xFF],
            &[0xFF],
            &[0xFF, 0xC0],
            &[0xFF, 0xC0, 0, 2],
            &[0x12, 0x34],
        ] {
            let mut v = vec![0xFF, 0xD8];
            v.extend(tail);
            assert_eq!(dimensions(&v), None);
            assert!(check(&v).is_ok());
        }
    }
}
