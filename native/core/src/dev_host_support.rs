//! Dependency-free primitives shared by the development transport
//! (`dev_host.rs`) and the desktop runner (`desktop_main.rs`): the per-launch
//! preview token, OS randomness, HMAC-SHA-256 and desktop diagnostics.
//!
//! Included with `#[path]` by both crate roots so the runner binary does not
//! need a public library module. Never log or format a token or key.
#![allow(dead_code)]
// Toolkit geometry and handle conversions (CGFloat, f32, i32, JNI jint); each value is produced by the adapter and validated before it reaches here, and invariants are documented where they are established.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]

/// Environment variable carrying the per-launch secret (hex, 128–512 bits).
pub const TOKEN_ENV: &str = "DOTNATIVE_PREVIEW_TOKEN";
/// Environment variable carrying the loopback port. `0` asks the managed host
/// to bind an ephemeral port and publish it through [`PORT_FILE_ENV`].
pub const PORT_ENV: &str = "DOTNATIVE_PREVIEW_PORT";
pub const PORT_FILE_ENV: &str = "DOTNATIVE_PREVIEW_PORT_FILE";

/// Parses a hex token. Requires at least 128 bits so a launcher cannot
/// accidentally configure a guessable secret.
pub fn parse_token(value: &str) -> Result<Vec<u8>, &'static str> {
    let value = value.trim().as_bytes();
    if value.len() < 32 || value.len() > 128 || value.len() % 2 != 0 {
        return Err("DOTNATIVE_PREVIEW_TOKEN must be 32-128 hexadecimal characters");
    }
    let digit = |c: u8| match c {
        b'0'..=b'9' => Some(c - b'0'),
        b'a'..=b'f' => Some(c - b'a' + 10),
        b'A'..=b'F' => Some(c - b'A' + 10),
        _ => None,
    };
    value
        .chunks_exact(2)
        .map(|pair| Some((digit(pair[0])? << 4) | digit(pair[1])?))
        .collect::<Option<Vec<u8>>>()
        .ok_or("DOTNATIVE_PREVIEW_TOKEN must be hexadecimal")
}

pub fn hex(bytes: &[u8]) -> String {
    const DIGITS: &[u8; 16] = b"0123456789abcdef";
    let mut text = String::with_capacity(bytes.len() * 2);
    for byte in bytes {
        text.push(DIGITS[(byte >> 4) as usize] as char);
        text.push(DIGITS[(byte & 15) as usize] as char);
    }
    text
}

/// Fills `buffer` from the operating system CSPRNG.
pub fn os_random(buffer: &mut [u8]) -> std::io::Result<()> {
    #[cfg(windows)]
    {
        #[link(name = "bcryptprimitives", kind = "raw-dylib")]
        extern "system" {
            fn ProcessPrng(data: *mut u8, length: usize) -> i32;
        }
        // ProcessPrng is documented to always succeed (it returns TRUE).
        // SAFETY: `buffer` is a live mutable slice and ProcessPrng writes at most `buffer.len()` bytes into it.
        if unsafe { ProcessPrng(buffer.as_mut_ptr(), buffer.len()) } == 0 {
            return Err(std::io::Error::other("ProcessPrng failed"));
        }
        Ok(())
    }
    #[cfg(not(windows))]
    {
        use std::io::Read;
        std::fs::File::open("/dev/urandom")?.read_exact(buffer)
    }
}

pub fn constant_time_eq(left: &[u8], right: &[u8]) -> bool {
    if left.len() != right.len() {
        return false;
    }
    let difference = left
        .iter()
        .zip(right)
        .fold(0u8, |acc, (a, b)| acc | (a ^ b));
    // Prevent the comparison from being optimised into an early exit.
    std::hint::black_box(difference) == 0
}

const K: [u32; 64] = [
    0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
    0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
    0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
    0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
    0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
    0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
    0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
    0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
];

/// FIPS 180-4 SHA-256 (small inputs only: handshake transcripts and keys).
pub fn sha256(parts: &[&[u8]]) -> [u8; 32] {
    let mut message: Vec<u8> = parts.concat();
    let bit_length = (message.len() as u64).wrapping_mul(8);
    message.push(0x80);
    while message.len() % 64 != 56 {
        message.push(0);
    }
    message.extend(bit_length.to_be_bytes());
    let mut state: [u32; 8] = [
        0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab,
        0x5be0cd19,
    ];
    for block in message.chunks_exact(64) {
        let mut w = [0u32; 64];
        for (i, word) in block.chunks_exact(4).enumerate() {
            w[i] = u32::from_be_bytes(word.try_into().unwrap());
        }
        for i in 16..64 {
            let s0 = w[i - 15].rotate_right(7) ^ w[i - 15].rotate_right(18) ^ (w[i - 15] >> 3);
            let s1 = w[i - 2].rotate_right(17) ^ w[i - 2].rotate_right(19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16]
                .wrapping_add(s0)
                .wrapping_add(w[i - 7])
                .wrapping_add(s1);
        }
        let [mut a, mut b, mut c, mut d, mut e, mut f, mut g, mut h] = state;
        for i in 0..64 {
            let s1 = e.rotate_right(6) ^ e.rotate_right(11) ^ e.rotate_right(25);
            let choice = (e & f) ^ (!e & g);
            let t1 = h
                .wrapping_add(s1)
                .wrapping_add(choice)
                .wrapping_add(K[i])
                .wrapping_add(w[i]);
            let s0 = a.rotate_right(2) ^ a.rotate_right(13) ^ a.rotate_right(22);
            let majority = (a & b) ^ (a & c) ^ (b & c);
            let t2 = s0.wrapping_add(majority);
            h = g;
            g = f;
            f = e;
            e = d.wrapping_add(t1);
            d = c;
            c = b;
            b = a;
            a = t1.wrapping_add(t2);
        }
        for (slot, value) in state.iter_mut().zip([a, b, c, d, e, f, g, h]) {
            *slot = slot.wrapping_add(value);
        }
    }
    let mut digest = [0u8; 32];
    for (chunk, word) in digest.chunks_exact_mut(4).zip(state) {
        chunk.copy_from_slice(&word.to_be_bytes());
    }
    digest
}

/// RFC 2104 HMAC-SHA-256 over the concatenation of `parts`.
pub fn hmac_sha256(key: &[u8], parts: &[&[u8]]) -> [u8; 32] {
    let mut block = [0u8; 64];
    if key.len() > 64 {
        block[..32].copy_from_slice(&sha256(&[key]));
    } else {
        block[..key.len()].copy_from_slice(key);
    }
    let inner_pad: Vec<u8> = block.iter().map(|b| b ^ 0x36).collect();
    let outer_pad: Vec<u8> = block.iter().map(|b| b ^ 0x5c).collect();
    let mut inner_parts = vec![inner_pad.as_slice()];
    inner_parts.extend_from_slice(parts);
    let inner = sha256(&inner_parts);
    sha256(&[&outer_pad, &inner])
}

/// Writes a diagnostic line to stderr and, for the Windows/Linux desktop
/// runner, to a log file under the local application-data directory (stderr
/// is invisible for the `windows_subsystem = "windows"` runner). On Windows the
/// line also goes to `OutputDebugStringW` for DebugView/attached debuggers.
pub fn diagnostic(message: &str) {
    eprintln!("{message}");
    #[cfg(any(target_os = "windows", target_os = "linux"))]
    desktop_log::write(message);
}

#[cfg(any(target_os = "windows", target_os = "linux"))]
mod desktop_log {
    use std::{
        fs::{File, OpenOptions},
        io::Write,
        path::PathBuf,
        sync::{Mutex, OnceLock},
        time::{SystemTime, UNIX_EPOCH},
    };

    const MAX_BYTES: u64 = 1024 * 1024;

    pub fn directory() -> Option<PathBuf> {
        #[cfg(target_os = "windows")]
        {
            std::env::var_os("LOCALAPPDATA")
                .map(|base| PathBuf::from(base).join("DotNative").join("Logs"))
        }
        #[cfg(target_os = "linux")]
        {
            std::env::var_os("XDG_STATE_HOME")
                .filter(|value| !value.is_empty())
                .map(PathBuf::from)
                .or_else(|| {
                    std::env::var_os("HOME").map(|home| PathBuf::from(home).join(".local/state"))
                })
                .map(|base| base.join("dotnative").join("logs"))
        }
    }

    fn open() -> Option<File> {
        let directory = directory()?;
        std::fs::create_dir_all(&directory).ok()?;
        let path = directory.join("dotnative-desktop.log");
        // Bound the file: start over once it exceeds the limit.
        let truncate = std::fs::metadata(&path).is_ok_and(|m| m.len() > MAX_BYTES);
        let mut options = OpenOptions::new();
        options.create(true);
        if truncate {
            options.write(true).truncate(true);
        } else {
            options.append(true);
        }
        options.open(path).ok()
    }

    pub fn write(message: &str) {
        static FILE: OnceLock<Mutex<Option<File>>> = OnceLock::new();
        let seconds = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map_or(0, |d| d.as_secs());
        let line = format!("[{seconds} pid {}] {message}\n", std::process::id());
        if let Ok(mut file) = FILE.get_or_init(|| Mutex::new(open())).lock() {
            if let Some(file) = file.as_mut() {
                let _ = file.write_all(line.as_bytes());
            }
        }
        #[cfg(target_os = "windows")]
        {
            #[link(name = "kernel32")]
            extern "system" {
                fn OutputDebugStringW(text: *const u16);
            }
            let wide: Vec<u16> = line.encode_utf16().chain(Some(0)).collect();
            // SAFETY: `wide` is a live, NUL-terminated UTF-16 buffer that outlives the call.
            unsafe { OutputDebugStringW(wide.as_ptr()) };
        }
    }
}

#[cfg(any(target_os = "windows", target_os = "linux"))]
pub fn log_directory() -> Option<std::path::PathBuf> {
    desktop_log::directory()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn sha256_matches_fips_vectors() {
        assert_eq!(
            hex(&sha256(&[b""])),
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
        );
        assert_eq!(
            hex(&sha256(&[b"a", b"bc"])),
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        );
        assert_eq!(
            hex(&sha256(&[
                b"abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq"
            ])),
            "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1"
        );
    }

    #[test]
    fn hmac_matches_rfc4231() {
        // Test case 2.
        assert_eq!(
            hex(&hmac_sha256(
                b"Jefe",
                &[b"what do ya want ", b"for nothing?"]
            )),
            "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843"
        );
        // Test case 6: key longer than the block size.
        assert_eq!(
            hex(&hmac_sha256(
                &[0xaa; 131],
                &[b"Test Using Larger Than Block-Size Key - Hash Key First"]
            )),
            "60e431591ee0b67f0d8a26aacbf5b77f8e0bc6213728c5140546040f0ee37f54"
        );
    }

    #[test]
    fn tokens_require_128_bits_of_hex() {
        assert_eq!(parse_token(&"0a".repeat(16)).unwrap(), vec![10; 16]);
        assert_eq!(parse_token(&"FF".repeat(32)).unwrap(), vec![255; 32]);
        for bad in [
            "",
            "abc",
            &"0".repeat(30),
            &"zz".repeat(16),
            &"0".repeat(33),
        ] {
            assert!(parse_token(bad).is_err(), "{bad}");
        }
    }

    #[test]
    fn os_random_fills_buffers_and_compare_is_exact() {
        let (mut a, mut b) = ([0u8; 32], [0u8; 32]);
        os_random(&mut a).unwrap();
        os_random(&mut b).unwrap();
        assert_ne!(a, b);
        assert!(constant_time_eq(&a, &a));
        assert!(!constant_time_eq(&a, &b));
        assert!(!constant_time_eq(&a, &a[..31]));
    }
}
