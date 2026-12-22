//! The crate-wide error type.

#[derive(Debug)]
pub enum Error {
    Wire(&'static str),
    Tree(&'static str),
    Measurement(&'static str),
    /// `initialize` ran twice in one process (see `session::is_already_initialized`).
    AlreadyInitialized,
}
pub type Result<T> = std::result::Result<T, Error>;
impl std::fmt::Display for Error {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::AlreadyInitialized => f.write_str("session already initialized"),
            _ => write!(f, "{self:?}"),
        }
    }
}
impl std::error::Error for Error {}
