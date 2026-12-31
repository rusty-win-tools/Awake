#[path = r"..\..\..\src"]
mod classic {
    pub mod platform;
    pub mod session;
}

pub use classic::{platform, session};
