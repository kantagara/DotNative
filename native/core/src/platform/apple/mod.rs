//! Code shared by the UIKit (iOS) and AppKit (macOS) renderers. Nothing in here
//! imports from `platform::ios` or `platform::macos` except the decoded-image
//! hook used by the background layer.
pub(crate) mod background;
pub(crate) mod box_layers;
pub(crate) mod fonts;
pub(crate) mod gestures;
pub(crate) mod gradient;
pub(crate) mod image_cache;
pub(crate) mod kit;
pub(crate) mod locale;
pub(crate) mod prototypes;
pub(crate) mod sf_symbols;
pub(crate) mod swipe;
pub(crate) mod text;
pub(crate) mod transaction;
pub(crate) mod visual;
