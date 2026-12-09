//! Icon-name resolution and one-time degradation warnings shared by the UIKit
//! and AppKit renderers (macOS includes this file with `#[path]`). Pure Rust:
//! the callers own the SF Symbol lookup itself.

use std::{collections::HashSet, sync::Mutex};

/// Placeholder shown when neither the alias table nor the raw name resolves.
pub(crate) const PLACEHOLDER_SYMBOL: &str = "questionmark.square.dashed";

/// Portable DSL icon names (Material/Fluent-style) mapped to SF Symbols.
/// Names are normalized first: lower case, `_`/space become `-`.
const ALIASES: &[(&str, &str)] = &[
    ("star", "star.fill"),
    ("check", "checkmark.circle.fill"),
    ("info", "info.circle"),
    ("star-outline", "star"),
    ("checkmark", "checkmark"),
    ("done", "checkmark"),
    ("home", "house"),
    ("search", "magnifyingglass"),
    ("settings", "gearshape"),
    ("gear", "gearshape"),
    ("person", "person"),
    ("user", "person"),
    ("account", "person.crop.circle"),
    ("profile", "person.crop.circle"),
    ("people", "person.2"),
    ("group", "person.2"),
    ("close", "xmark"),
    ("x", "xmark"),
    ("cancel", "xmark.circle"),
    ("add", "plus"),
    ("plus", "plus"),
    ("remove", "minus"),
    ("minus", "minus"),
    ("delete", "trash"),
    ("trash", "trash"),
    ("edit", "pencil"),
    ("pencil", "pencil"),
    ("share", "square.and.arrow.up"),
    ("menu", "line.3.horizontal"),
    ("more", "ellipsis"),
    ("more-horiz", "ellipsis"),
    ("more-vert", "ellipsis"),
    ("back", "chevron.left"),
    ("forward", "chevron.right"),
    ("chevron-left", "chevron.left"),
    ("chevron-right", "chevron.right"),
    ("chevron-up", "chevron.up"),
    ("chevron-down", "chevron.down"),
    ("expand", "chevron.down"),
    ("collapse", "chevron.up"),
    ("arrow-left", "arrow.left"),
    ("arrow-right", "arrow.right"),
    ("arrow-up", "arrow.up"),
    ("arrow-down", "arrow.down"),
    ("warning", "exclamationmark.triangle"),
    ("error", "xmark.octagon"),
    ("help", "questionmark.circle"),
    ("question", "questionmark.circle"),
    ("heart", "heart.fill"),
    ("favorite", "heart.fill"),
    ("favorite-outline", "heart"),
    ("bell", "bell"),
    ("notifications", "bell"),
    ("notification", "bell"),
    ("calendar", "calendar"),
    ("event", "calendar"),
    ("mail", "envelope"),
    ("email", "envelope"),
    ("phone", "phone"),
    ("call", "phone"),
    ("camera", "camera"),
    ("photo", "photo"),
    ("image", "photo"),
    ("lock", "lock"),
    ("unlock", "lock.open"),
    ("refresh", "arrow.clockwise"),
    ("reload", "arrow.clockwise"),
    ("sync", "arrow.triangle.2.circlepath"),
    ("download", "arrow.down.circle"),
    ("upload", "arrow.up.circle"),
    ("play", "play.fill"),
    ("pause", "pause.fill"),
    ("stop", "stop.fill"),
    ("cart", "cart"),
    ("shopping-cart", "cart"),
    ("location", "location"),
    ("place", "mappin.and.ellipse"),
    ("map", "map"),
    ("clock", "clock"),
    ("time", "clock"),
    ("history", "clock.arrow.circlepath"),
    ("filter", "line.3.horizontal.decrease"),
    ("sort", "arrow.up.arrow.down"),
    ("copy", "doc.on.doc"),
    ("link", "link"),
    ("globe", "globe"),
    ("web", "globe"),
    ("language", "globe"),
    ("eye", "eye"),
    ("visibility", "eye"),
    ("eye-off", "eye.slash"),
    ("visibility-off", "eye.slash"),
    ("folder", "folder"),
    ("file", "doc"),
    ("document", "doc"),
    ("cloud", "cloud"),
    ("send", "paperplane"),
    ("chat", "message"),
    ("message", "message"),
    ("list", "list.bullet"),
    ("grid", "square.grid.2x2"),
    ("bookmark", "bookmark"),
    ("tag", "tag"),
    ("flag", "flag"),
    ("logout", "rectangle.portrait.and.arrow.right"),
    ("login", "person.crop.circle.badge.checkmark"),
    ("power", "power"),
    ("wifi", "wifi"),
    ("bluetooth", "dot.radiowaves.left.and.right"),
    ("battery", "battery.100"),
    ("volume", "speaker.wave.2"),
    ("mute", "speaker.slash"),
    ("mic", "mic"),
    ("microphone", "mic"),
    ("video", "video"),
    ("music", "music.note"),
    ("sun", "sun.max"),
    ("light-mode", "sun.max"),
    ("moon", "moon"),
    ("dark-mode", "moon"),
];

/// Candidate SF Symbol names for a DSL icon name, best match first.
/// The raw name is always tried so SF Symbol names (`"cloud.rain"`) pass through.
pub(crate) fn candidates(name: &str) -> Vec<String> {
    let normalized: String = name
        .trim()
        .chars()
        .map(|c| match c {
            '_' | ' ' => '-',
            c => c.to_ascii_lowercase(),
        })
        .collect();
    let mut result = Vec::with_capacity(3);
    if let Some((_, symbol)) = ALIASES.iter().find(|(alias, _)| *alias == normalized) {
        result.push((*symbol).to_owned());
    }
    for raw in [name.trim().to_owned(), normalized] {
        if !raw.is_empty() && !result.contains(&raw) {
            result.push(raw);
        }
    }
    result
}

static WARNED: Mutex<Option<HashSet<String>>> = Mutex::new(None);

/// Print a degradation warning once per process and key. Returns whether it printed.
pub(crate) fn warn_once(key: &str, message: impl FnOnce() -> String) -> bool {
    let mut warned = WARNED.lock().unwrap_or_else(|poison| poison.into_inner());
    if !warned
        .get_or_insert_with(HashSet::new)
        .insert(key.to_owned())
    {
        return false;
    }
    eprintln!("DotNative warning: {}", message());
    true
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn known_icons_keep_their_historic_symbols() {
        assert_eq!(candidates("star")[0], "star.fill");
        assert_eq!(candidates("check")[0], "checkmark.circle.fill");
        assert_eq!(candidates("info")[0], "info.circle");
    }

    #[test]
    fn aliases_normalize_case_and_separators() {
        assert_eq!(candidates("Arrow_Left")[0], "arrow.left");
        assert_eq!(candidates("more vert")[0], "ellipsis");
        assert_eq!(candidates("HOME")[0], "house");
    }

    #[test]
    fn unknown_names_pass_through_as_symbol_names() {
        assert_eq!(candidates("cloud.rain"), vec!["cloud.rain".to_owned()]);
        assert_eq!(
            candidates("Cloud.Rain"),
            vec!["Cloud.Rain".to_owned(), "cloud.rain".to_owned()]
        );
        assert!(candidates("   ").is_empty());
    }

    #[test]
    fn warnings_print_once_per_key() {
        assert!(warn_once("test:sf-symbols-once", || "first".into()));
        assert!(!warn_once("test:sf-symbols-once", || "second".into()));
        assert!(warn_once("test:sf-symbols-other", || "other".into()));
    }
}
