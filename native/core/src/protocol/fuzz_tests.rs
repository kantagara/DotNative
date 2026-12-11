//! Deterministic mutation test for the batch parser: valid batches are
//! corrupted with a fixed-seed generator and `parse` must return `Ok` or
//! `Err` without panicking, never producing more commands than input bytes.

use super::image_probe::fixtures;
use super::{parse, MAX_BYTES};

const MUTATIONS: usize = 200_000;

/// Minimal batch writer, independent of the engine tests.
#[derive(Default)]
struct Batch {
    records: Vec<u8>,
    count: u32,
}
impl Batch {
    fn op(mut self, op: u8, payload: &[u8]) -> Self {
        self.records.push(op);
        self.records.extend((payload.len() as u32).to_le_bytes());
        self.records.extend(payload);
        self.count += 1;
        self
    }
    fn bytes(&self) -> Vec<u8> {
        let mut v = b"DNTV".to_vec();
        v.extend(3u16.to_le_bytes());
        v.extend(16u16.to_le_bytes());
        v.extend(((self.records.len() + 16) as u32).to_le_bytes());
        v.extend(self.count.to_le_bytes());
        v.extend(&self.records);
        v
    }
}

fn id(n: u32) -> Vec<u8> {
    n.to_le_bytes().to_vec()
}
fn with(mut base: Vec<u8>, tail: &[u8]) -> Vec<u8> {
    base.extend(tail);
    base
}
fn f(v: f32) -> [u8; 4] {
    v.to_le_bytes()
}
fn string(id_: u32, s: &str) -> Vec<u8> {
    let mut p = id(id_);
    p.extend((s.len() as u32).to_le_bytes());
    p.extend(s.as_bytes());
    p
}
fn image(id_: u32, data: &[u8]) -> Vec<u8> {
    let mut p = id(id_);
    p.extend((data.len() as u32).to_le_bytes());
    p.extend(data);
    p
}
fn background(id_: u32, fit: u8, data: &[u8]) -> Vec<u8> {
    let mut p = id(id_);
    p.push(fit);
    p.extend((data.len() as u32).to_le_bytes());
    p.extend(data);
    p
}

fn corpus() -> Vec<Vec<u8>> {
    let mut out = Vec::new();
    // A realistic tree: containers, text, controls, layout and style.
    let mut tree = Batch::default()
        .op(7, &[f(320.).as_slice(), &f(600.)].concat())
        .op(1, &with(id(1), &[1]))
        .op(1, &with(id(2), &[2]))
        .op(1, &with(id(3), &[3]))
        .op(1, &with(id(4), &[7]))
        .op(1, &with(id(5), &[5]))
        .op(1, &with(id(6), &[8]))
        .op(2, &string(2, "hello wörld"))
        .op(2, &string(3, "Press"))
        .op(
            3,
            &[
                id(2),
                f(4.).to_vec(),
                vec![255, 0, 0, 255],
                f(2.).to_vec(),
                vec![0, 0, 0, 255],
                f(14.).to_vec(),
            ]
            .concat(),
        )
        .op(
            4,
            &[id(1), id(5), id(2), id(3), id(4), id(5), id(6)].concat(),
        )
        .op(5, &id(1))
        .op(
            8,
            &[
                id(1),
                f(-1.).to_vec(),
                f(100.).to_vec(),
                f(8.).to_vec(),
                f(0.).to_vec(),
                vec![0, 1, 2, 0],
            ]
            .concat(),
        )
        .op(
            9,
            &[
                id(4),
                f(0.5).to_vec(),
                f(0.).to_vec(),
                f(1.).to_vec(),
                id(0),
                id(0),
                id(3),
                b"hey".to_vec(),
            ]
            .concat(),
        )
        .op(12, &with(id(1), &[1]))
        .op(13, &[id(1), f(0.5).to_vec()].concat())
        .op(14, &[id(2), f(1.).to_vec()].concat())
        .op(15, &with(id(1), &[0]))
        .op(27, &with(id(3), &[1]))
        .op(36, &[id(2), id(7)].concat())
        .op(37, &id(1))
        .op(56, &with(id(1), &[1]))
        .op(75, &[id(0), vec![1]].concat())
        .op(76, &with(id(2), &[1]))
        .op(
            29,
            &[id(2), vec![1], b"wght".to_vec(), f(500.).to_vec()].concat(),
        )
        .op(35, &[id(1), id(2), f(10.).to_vec(), vec![1]].concat());
    tree = tree.op(
        11,
        &[
            id(1),
            id(3),
            id(1),
            id(1),
            id(2),
            b"Ed".to_vec(),
            id(4),
            b"More".to_vec(),
        ]
        .concat(),
    );
    out.push(tree.bytes());

    // Images in every supported format, plus background images.
    let mut images = Batch::default();
    for (n, data) in [
        fixtures::png(32, 32),
        fixtures::jpeg(32, 32),
        fixtures::gif(32, 32),
        fixtures::webp_lossy(32, 32),
        fixtures::webp_lossless(32, 32),
        fixtures::webp_extended(32, 32),
        fixtures::bmp(32, 32),
        b"opaque but accepted".to_vec(),
    ]
    .into_iter()
    .enumerate()
    {
        images = images
            .op(10, &image(n as u32 + 1, &data))
            .op(25, &background(n as u32 + 1, 1, &data));
    }
    images = images.op(25, &background(1, 0, &[]));
    out.push(images.bytes());

    // One record for every opcode with a zeroed or tiny payload: mostly invalid,
    // but it puts every opcode's reader next to the mutations.
    for opcode in 1..=80u8 {
        for payload in [vec![], vec![0; 4], vec![0; 24], vec![1; 64]] {
            out.push(Batch::default().op(opcode, &payload).bytes());
        }
    }
    out.push(Batch::default().bytes());
    out
}

struct Xorshift(u64);
impl Xorshift {
    fn next(&mut self) -> u64 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        self.0
    }
    fn below(&mut self, n: usize) -> usize {
        (self.next() % n.max(1) as u64) as usize
    }
}

fn mutate(rng: &mut Xorshift, corpus: &[Vec<u8>]) -> Vec<u8> {
    let mut b = corpus[rng.below(corpus.len())].clone();
    for _ in 0..1 + rng.below(4) {
        match rng.below(7) {
            0 if !b.is_empty() => {
                let at = rng.below(b.len());
                b[at] ^= 1 << rng.below(8);
            }
            1 if !b.is_empty() => {
                let at = rng.below(b.len());
                b[at] = rng.next() as u8;
            }
            2 if b.len() >= 4 => {
                // Edit a 32-bit length or count field.
                let at = rng.below(b.len() - 3);
                let value = match rng.below(6) {
                    0 => 0,
                    1 => u32::MAX,
                    2 => u32::MAX - 1,
                    3 => b.len() as u32,
                    4 => rng.below(64) as u32,
                    _ => rng.next() as u32,
                };
                b[at..at + 4].copy_from_slice(&value.to_le_bytes());
            }
            3 => {
                let keep = rng.below(b.len() + 1);
                b.truncate(keep);
            }
            4 => {
                let other = &corpus[rng.below(corpus.len())];
                if !other.is_empty() && !b.is_empty() {
                    let from = rng.below(other.len());
                    let len = 1 + rng.below((other.len() - from).min(48));
                    let at = rng.below(b.len());
                    let chunk = &other[from..from + len];
                    b.splice(at..at, chunk.iter().copied());
                }
            }
            5 if !b.is_empty() => {
                let at = rng.below(b.len());
                let len = 1 + rng.below((b.len() - at).min(16));
                b.drain(at..at + len);
            }
            _ => {
                let at = rng.below(b.len() + 1);
                b.insert(at, rng.next() as u8);
            }
        }
    }
    // Half of the time repair the batch length so the records themselves are read.
    if b.len() >= 12 && rng.below(2) == 0 {
        let len = b.len() as u32;
        b[8..12].copy_from_slice(&len.to_le_bytes());
    }
    b
}

fn assert_bounded(bytes: &[u8]) {
    if let Ok(commands) = parse(bytes) {
        assert!(commands.len() <= bytes.len());
    }
}

#[test]
fn corpus_is_valid_where_expected() {
    let corpus = corpus();
    parse(&corpus[0]).unwrap();
    assert!(parse(&corpus[1]).is_ok());
}

#[test]
fn mutated_batches_never_panic() {
    let corpus = corpus();
    let mut rng = Xorshift(0x9E37_79B9_7F4A_7C15);
    let mut accepted = 0usize;
    for _ in 0..MUTATIONS {
        let bytes = mutate(&mut rng, &corpus);
        if let Ok(commands) = parse(&bytes) {
            assert!(commands.len() <= bytes.len());
            accepted += 1;
        }
    }
    // The generator must keep reaching deep parser states, not only the header check.
    assert!(accepted > 0);
}

#[test]
fn hostile_sizes_are_rejected_without_allocating() {
    let valid = corpus()[0].clone();

    // Count and payload-length fields at their extremes.
    let mut huge_count = Batch::default().bytes();
    huge_count[12..16].copy_from_slice(&u32::MAX.to_le_bytes());
    assert!(parse(&huge_count).is_err());

    let mut length_past_end = Batch::default().op(2, &[1, 0, 0, 0]).bytes();
    length_past_end[17..21].copy_from_slice(&u32::MAX.to_le_bytes());
    assert!(parse(&length_past_end).is_err());

    let mut text_past_end = Batch::default().op(2, &string(1, "ab")).bytes();
    let at = text_past_end.len() - 6;
    text_past_end[at..at + 4].copy_from_slice(&u32::MAX.to_le_bytes());
    assert!(parse(&text_past_end).is_err());

    let mut children_huge = Batch::default()
        .op(4, &[id(1), id(u32::MAX)].concat())
        .bytes();
    assert!(parse(&children_huge).is_err());
    children_huge.truncate(children_huge.len() - 3);
    assert!(parse(&children_huge).is_err());

    // Mismatched batch length, truncation at every prefix.
    let mut wrong_total = valid.clone();
    wrong_total[8..12].copy_from_slice(&u32::MAX.to_le_bytes());
    assert!(parse(&wrong_total).is_err());
    for len in 0..valid.len() {
        assert!(parse(&valid[..len]).is_err(), "prefix {len}");
    }

    // One byte over the batch limit is refused before any parsing.
    assert!(parse(&vec![0; MAX_BYTES + 1]).is_err());
    assert!(parse(&vec![0; MAX_BYTES]).is_err());
    assert!(parse(&[]).is_err());
}

#[test]
fn image_dimension_limit_applies_to_images_and_backgrounds() {
    let opcode = |op: u8, data: &[u8]| {
        let payload = if op == 10 {
            image(1, data)
        } else {
            background(1, 1, data)
        };
        parse(&Batch::default().op(op, &payload).bytes()).map(|commands| commands.len())
    };
    for op in [10, 25] {
        for ok in [
            fixtures::png(16_384, 1),
            fixtures::png(8_000, 8_000),
            fixtures::jpeg(16_384, 1),
            fixtures::gif(16_384, 1),
            fixtures::webp_lossless(16_384, 1),
            fixtures::webp_extended(8_000, 8_000),
            fixtures::bmp(16_384, 1),
            b"not a known image format".to_vec(),
        ] {
            assert!(opcode(op, &ok).is_ok(), "opcode {op}");
        }
        for bad in [
            fixtures::png(16_385, 1),
            fixtures::png(8_000, 8_001),
            fixtures::jpeg(1, 16_385),
            fixtures::gif(16_385, 1),
            fixtures::webp_lossy(16_383, 16_383),
            fixtures::webp_lossless(16_384, 16_384),
            fixtures::webp_extended(1, 16_385),
            fixtures::bmp(16_385, 1),
        ] {
            let err = opcode(op, &bad).unwrap_err();
            assert!(
                matches!(err, crate::Error::Wire("image dimensions exceed limit")),
                "opcode {op}: {err:?}"
            );
        }
    }
    // An empty background image clears it and skips the probe; an empty image is invalid.
    assert!(opcode(25, &[]).is_ok());
    assert!(opcode(10, &[]).is_err());
    // A truncated header of a known format passes the probe for the platform decoder.
    assert!(opcode(10, &fixtures::png(1, 1)[..20]).is_ok());
}

#[test]
fn bounded_output_holds_for_handmade_garbage() {
    let mut rng = Xorshift(0x1234_5678_9ABC_DEF1);
    for _ in 0..2_000 {
        let len = rng.below(256);
        let mut bytes: Vec<u8> = (0..len).map(|_| rng.next() as u8).collect();
        if bytes.len() >= 16 {
            bytes[..4].copy_from_slice(b"DNTV");
            bytes[4..6].copy_from_slice(&3u16.to_le_bytes());
            bytes[6..8].copy_from_slice(&16u16.to_le_bytes());
            let total = bytes.len() as u32;
            bytes[8..12].copy_from_slice(&total.to_le_bytes());
        }
        assert_bounded(&bytes);
    }
}
