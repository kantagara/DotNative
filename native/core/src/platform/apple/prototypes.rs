//! Detached measurement prototypes kept configured per measured content.
//! Taffy asks several questions about every text leaf; configuring the
//! prototype (font lookup, attributed string, label properties) costs far more
//! than answering one, so a prototype stays configured for the content the
//! engine names (`Measure::measure_content`) until it is needed for another.
use objc2::rc::Retained;

/// Prototypes kept per view class; a row of a list has a few dozen labels.
const LIMIT: usize = 64;

pub(crate) struct Prototypes<V> {
    /// Least recently used first. Content 0 marks the one prototype whose
    /// configuration nothing relies on.
    entries: Vec<(u64, Retained<V>)>,
}

impl<V> Default for Prototypes<V> {
    fn default() -> Self {
        Self {
            entries: Vec::new(),
        }
    }
}

impl<V> Prototypes<V> {
    /// A prototype configured for `content`. `configure` runs unless one
    /// already is; a zero `content` names nothing and always configures.
    /// `make` creates a prototype while fewer than the limit exist; after that
    /// the least recently used one is configured again.
    pub(crate) fn configured(
        &mut self,
        content: u64,
        make: impl FnOnce() -> Retained<V>,
        configure: impl FnOnce(&V),
    ) -> &V {
        let found = self.entries.iter().position(|(key, _)| *key == content);
        let entry = match found {
            Some(index) => {
                let entry = self.entries.remove(index);
                if content == 0 {
                    configure(&entry.1);
                }
                entry
            }
            None => {
                let view = if self.entries.len() < LIMIT {
                    make()
                } else {
                    self.entries.remove(0).1
                };
                configure(&view);
                (content, view)
            }
        };
        self.entries.push(entry);
        &self.entries[self.entries.len() - 1].1
    }
}

#[cfg(all(test, target_os = "macos"))]
mod tests {
    use super::{Prototypes, LIMIT};
    use objc2::rc::Retained;
    use objc2_foundation::NSObject;
    use std::cell::Cell;

    #[test]
    fn a_prototype_is_configured_once_per_content_and_recycled_when_full() {
        let (made, configured) = (Cell::new(0), Cell::new(0));
        let mut prototypes = Prototypes::<NSObject>::default();
        let mut ask = |content: u64| -> Retained<NSObject> {
            let view = prototypes.configured(
                content,
                || {
                    made.set(made.get() + 1);
                    NSObject::new()
                },
                |_| configured.set(configured.get() + 1),
            );
            // SAFETY: `view` is a live NSObject owned by the pool.
            unsafe { Retained::retain(std::ptr::from_ref(view).cast_mut()) }.expect("live view")
        };
        let first = ask(1);
        let second = ask(2);
        assert_ne!(first, second);
        // Further questions about a content find its prototype configured.
        assert_eq!(ask(1), first);
        assert_eq!(ask(2), second);
        assert_eq!((made.get(), configured.get()), (2, 2));
        // Zero names nothing: configured every time, never found again.
        assert_eq!(ask(0), ask(0));
        assert_eq!((made.get(), configured.get()), (3, 4));
        // Past the limit the least recently used prototype is configured for
        // the new content; no further views are made.
        for content in 3..3 + LIMIT as u64 {
            ask(content);
        }
        assert_eq!(made.get(), LIMIT);
        let before = configured.get();
        ask(2 + LIMIT as u64);
        assert_eq!(configured.get(), before);
        ask(1);
        assert_eq!(configured.get(), before + 1);
        assert_eq!(made.get(), LIMIT);
    }
}
