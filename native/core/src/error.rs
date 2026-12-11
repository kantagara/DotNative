//! The crate-wide error type.

#[derive(Debug)]
pub enum Error {
    Wire(&'static str),
    Tree(&'static str),
    Measurement(&'static str),
    Layout(taffy::TaffyError),
    /// `initialize` ran twice in one process. Not returned yet: `initialize`
    /// still returns the old `Tree` value until the Android adapter (P11)
    /// switches to `session::is_already_initialized`.
    AlreadyInitialized,
}
pub type Result<T> = std::result::Result<T, Error>;
impl From<taffy::TaffyError> for Error {
    fn from(e: taffy::TaffyError) -> Self {
        Self::Layout(e)
    }
}
impl std::fmt::Display for Error {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::AlreadyInitialized => f.write_str("session already initialized"),
            _ => write!(f, "{self:?}"),
        }
    }
}
impl std::error::Error for Error {}
