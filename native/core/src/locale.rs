//! Locale handoff. Platforms report the current formatting locale, the user's
//! preferred UI languages and the system layout direction; the managed side
//! receives one `LocaleChanged` (56) event with node ID 0 per actual change.
use crate::events::kinds::EVENT_LOCALE_CHANGED;
use std::cell::RefCell;

const MAX_TAGS: usize = 16;
const MAX_TAG: usize = 85;

thread_local! { static LAST: RefCell<Option<(String, u8)>> = const { RefCell::new(None) }; }

/// Normalizes a platform identifier (`sr_Latn_RS`, `en-US@calendar=gregorian`,
/// `de_DE.UTF-8`) to a BCP-47 tag. Returns None for invalid or empty input.
pub(crate) fn normalize(tag: &str) -> Option<String> {
    let tag = tag.split(['@', '.']).next()?.trim().replace('_', "-");
    let valid = !tag.is_empty()
        && tag.len() <= MAX_TAG
        && tag.split('-').all(|part| {
            (1..=8).contains(&part.len()) && part.bytes().all(|b| b.is_ascii_alphanumeric())
        });
    if !valid || tag.eq_ignore_ascii_case("C") || tag.eq_ignore_ascii_case("POSIX") {
        return None;
    }
    Some(tag)
}

/// Right-to-left scripts, or languages whose default script is right-to-left.
pub(crate) fn is_rtl_language(tag: &str) -> bool {
    let mut parts = tag.split('-');
    let language = parts.next().unwrap_or_default().to_ascii_lowercase();
    for part in parts {
        if part.len() == 4 && part.bytes().all(|b| b.is_ascii_alphabetic()) {
            return matches!(
                part.to_ascii_lowercase().as_str(),
                "arab" | "hebr" | "thaa" | "syrc" | "nkoo" | "adlm" | "rohg"
            );
        }
    }
    matches!(
        language.as_str(),
        "ar" | "he" | "iw" | "fa" | "ur" | "ps" | "yi" | "dv" | "ckb" | "sd" | "ug" | "syr"
    )
}

/// Encodes and emits a locale report when it differs from the previous one.
/// Invalid tags are dropped; without a valid locale nothing is emitted.
/// `rtl` None derives the direction from the first preferred language.
pub(crate) fn publish<'a>(
    locale: &str,
    preferred: impl IntoIterator<Item = &'a str>,
    rtl: Option<bool>,
) -> bool {
    let Some(text) = encode(locale, preferred) else {
        return false;
    };
    let direction = match rtl {
        Some(true) => 2,
        Some(false) => 1,
        None => {
            if is_rtl_language(text.lines().nth(1).unwrap_or(&text)) {
                2
            } else {
                1
            }
        }
    };
    let changed = LAST.with(|last| {
        let mut last = last.borrow_mut();
        if last
            .as_ref()
            .is_some_and(|(t, d)| *t == text && *d == direction)
        {
            return false;
        }
        *last = Some((text.clone(), direction));
        true
    });
    if changed {
        crate::events::emit(0, EVENT_LOCALE_CHANGED, direction as f32, text);
    }
    changed
}

fn encode<'a>(locale: &str, preferred: impl IntoIterator<Item = &'a str>) -> Option<String> {
    let mut tags = vec![normalize(locale)?];
    for tag in preferred.into_iter().filter_map(normalize) {
        if tags.len() > MAX_TAGS {
            break;
        }
        if !tags[1..].contains(&tag) {
            tags.push(tag);
        }
    }
    if tags.len() == 1 {
        let first = tags[0].clone();
        tags.push(first);
    }
    Some(tags.join("\n"))
}

/// Forgets the last report so the next platform report is always delivered
/// (for example after the managed application restarted on Android).
#[cfg(any(test, target_os = "android"))]
pub(crate) fn reset() {
    LAST.with(|last| *last.borrow_mut() = None);
}

/// Runner/host handoff for platforms without a built-in observer (desktop
/// preview, custom hosts). `text` is the newline-separated tag list described
/// above (first line: formatting locale); direction is 0 auto, 1 LTR, 2 RTL.
/// Returns 0 when accepted (including unchanged reports) and -1 when invalid.
/// # Safety
/// Called on the UI thread. text points to length readable bytes for this call.
#[no_mangle]
pub unsafe extern "C" fn dotnative_report_locale(
    text: *const u8,
    length: usize,
    direction: i32,
) -> i32 {
    if crate::bind_thread().is_err() || length == 0 || !(0..=2).contains(&direction) {
        return -1;
    }
    // SAFETY: `dotnative_report_locale`'s contract says `text` is readable for `length` bytes during
    //         the call; `borrow_bytes` rejects null and lengths above 4096 first, and the slice is only
    //         read within this call.
    let Some(bytes) = (unsafe { crate::ffi::borrow_bytes(text, length, 4096) }) else {
        return -1;
    };
    let Ok(value) = std::str::from_utf8(bytes) else {
        return -1;
    };
    let mut lines = value.lines();
    let locale = lines.next().unwrap_or_default();
    if normalize(locale).is_none() {
        return -1;
    }
    let rtl = match direction {
        1 => Some(false),
        2 => Some(true),
        _ => None,
    };
    publish(locale, lines, rtl);
    0
}

/// Copies the most recent report as `[direction u8][UTF-8 tag list]` for the
/// managed host's first render. Returns the required length, or 0 when no
/// platform has reported yet. Nothing is written if capacity is insufficient.
/// # Safety
/// UI thread. buffer points to capacity writable bytes for this call.
#[no_mangle]
pub unsafe extern "C" fn dotnative_current_locale(buffer: *mut u8, capacity: usize) -> usize {
    if crate::bind_thread().is_err() {
        return 0;
    }
    LAST.with(|last| {
        let last = last.borrow();
        let Some((text, direction)) = last.as_ref() else {
            return 0;
        };
        let mut report = Vec::with_capacity(text.len() + 1);
        report.push(*direction);
        report.extend_from_slice(text.as_bytes());
        // SAFETY: `dotnative_current_locale`'s contract says a non-null `buffer` is writable for `capacity`
        //         bytes; `write_out` copies only when `capacity` covers the report and never for null.
        unsafe { crate::ffi::write_out(buffer, capacity, &report) }
    })
}

/// POSIX environment locale (`LC_ALL`, `LC_MESSAGES`, `LANG`) plus GNU
/// `LANGUAGE` priorities, used by desktop Linux and tests.
#[cfg(any(test, all(feature = "desktop", target_os = "linux")))]
pub(crate) fn publish_from_environment(get: impl Fn(&str) -> Option<String>) -> bool {
    let locale = ["LC_ALL", "LC_MESSAGES", "LANG"]
        .iter()
        .filter_map(|k| get(k))
        .find(|v| normalize(v).is_some());
    let Some(locale) = locale else {
        return false;
    };
    let languages = get("LANGUAGE").unwrap_or_default();
    let mut preferred: Vec<&str> = languages.split(':').collect();
    preferred.push(&locale);
    publish(&locale, preferred, None)
}

#[cfg(test)]
#[allow(
    clippy::unwrap_used,
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss
)]
mod tests {
    use super::*;
    #[test]
    fn normalizes_platform_identifiers() {
        assert_eq!(normalize("sr_Latn_RS").as_deref(), Some("sr-Latn-RS"));
        assert_eq!(normalize("de_DE.UTF-8").as_deref(), Some("de-DE"));
        assert_eq!(
            normalize("en_US@calendar=gregorian").as_deref(),
            Some("en-US")
        );
        assert_eq!(normalize("C"), None);
        assert_eq!(normalize(""), None);
        assert_eq!(normalize("bad tag"), None);
        assert_eq!(normalize("x-toolongsegment"), None);
        assert!(is_rtl_language("ar-EG"));
        assert!(is_rtl_language("he"));
        assert!(is_rtl_language("pa-Arab-PK"));
        assert!(!is_rtl_language("sr-Cyrl-RS"));
        assert!(!is_rtl_language("az-Latn"));
    }

    #[test]
    fn off_thread_reports_are_rejected_and_queue_nothing() {
        crate::events::clear_for_test();
        reset();
        assert!(publish("fr-FR", ["fr"], None));
        crate::events::clear_for_test();
        let foreign = crate::ForeignThread::enter();
        let text = b"de-DE\nde";
        assert_eq!(
            // SAFETY: `text` is a live array and `text.len()` its length; the call is rejected on a foreign thread.
            unsafe { dotnative_report_locale(text.as_ptr(), text.len(), 0) },
            -1
        );
        let mut buffer = [0u8; 32];
        assert_eq!(
            // SAFETY: `buffer` is a live 32-byte array, the capacity passed.
            unsafe { dotnative_current_locale(buffer.as_mut_ptr(), buffer.len()) },
            0
        );
        assert!(crate::events::take_for_test().is_none());
        LAST.with(|last| assert_eq!(last.borrow().as_ref().unwrap().0, "fr-FR\nfr"));
        drop(foreign);
        reset();
    }

    #[test]
    fn report_locale_rejects_oversized_and_dangling_input() {
        let dangling = std::ptr::NonNull::<u8>::dangling().as_ptr();
        // SAFETY: Length 0 returns before the pointer is read, so the dangling pointer is never dereferenced.
        assert_eq!(unsafe { dotnative_report_locale(dangling, 0, 0) }, -1);
        // SAFETY: 4097 exceeds the 4096-byte cap and is rejected before the pointer is read.
        assert_eq!(unsafe { dotnative_report_locale(dangling, 4097, 0) }, -1);
    }

    #[test]
    fn reports_are_deduplicated_and_encoded_as_events() {
        crate::events::clear_for_test();
        reset();
        assert!(publish("ar_EG", ["ar-EG", "en-US", "ar-EG"], None));
        assert!(!publish("ar_EG", ["ar-EG", "en-US"], None));
        assert_eq!(
            crate::events::take_for_test(),
            Some((0, EVENT_LOCALE_CHANGED, 2., "ar-EG\nar-EG\nen-US".into()))
        );
        assert!(publish("sr_Latn_RS", Vec::<&str>::new(), Some(false)));
        assert_eq!(
            crate::events::take_for_test(),
            Some((0, EVENT_LOCALE_CHANGED, 1., "sr-Latn-RS\nsr-Latn-RS".into()))
        );
        assert!(!publish("C", ["en"], None));
        let text = b"he-IL\nhe\nen";
        assert_eq!(
            // SAFETY: `text` is a live array and `text.len()` its length.
            unsafe { dotnative_report_locale(text.as_ptr(), text.len(), 0) },
            0
        );
        assert_eq!(
            crate::events::take_for_test(),
            Some((0, EVENT_LOCALE_CHANGED, 2., "he-IL\nhe\nen".into()))
        );
        for (bytes, direction) in [(&b"he"[..], 3), (&b"\xff"[..], 0), (&b"bad tag"[..], 0)] {
            assert_eq!(
                // SAFETY: `bytes` is a live slice and `bytes.len()` its length.
                unsafe { dotnative_report_locale(bytes.as_ptr(), bytes.len(), direction) },
                -1
            );
        }
        assert_eq!(
            // SAFETY: A null pointer is rejected by `borrow_bytes` before any read.
            unsafe { dotnative_report_locale(std::ptr::null(), 2, 0) },
            -1
        );
        assert!(publish_from_environment(|k| match k {
            "LANG" => Some("fr_FR.UTF-8".into()),
            "LANGUAGE" => Some("fr:de".into()),
            _ => None,
        }));
        assert_eq!(
            crate::events::take_for_test(),
            Some((0, EVENT_LOCALE_CHANGED, 1., "fr-FR\nfr\nde\nfr-FR".into()))
        );
        assert!(crate::events::take_for_test().is_none());
        let mut small = [0u8; 4];
        assert_eq!(
            // SAFETY: `small` is a live 4-byte array, the capacity passed; the report does not fit.
            unsafe { dotnative_current_locale(small.as_mut_ptr(), small.len()) },
            18
        );
        assert_eq!(small, [0; 4]);
        let mut buffer = [0u8; 18];
        assert_eq!(
            // SAFETY: `buffer` is a live 18-byte array, the capacity passed.
            unsafe { dotnative_current_locale(buffer.as_mut_ptr(), buffer.len()) },
            18
        );
        assert_eq!(&buffer, b"\x01fr-FR\nfr\nde\nfr-FR");
        reset();
        assert_eq!(
            // SAFETY: `buffer` is a live 18-byte array, the capacity passed.
            unsafe { dotnative_current_locale(buffer.as_mut_ptr(), buffer.len()) },
            0
        );
    }
}
