//! Standard-edition-only multi-account launch host. This crate is linked only by `pp-ffi`
//! (`petit_planet_core.dll`, Standard WinUI). Lite does not depend on it in any feature configuration.
// Opaque Win32 HANDLE pointers are validated by the kernel APIs and never dereferenced here.
#![allow(clippy::not_unsafe_ptr_arg_deref)]
pub mod launch;
pub mod settings;

pub use launch::{MultiLaunchHook, agent_log_path, resolve_agent_dll};
pub use settings::MultiSettings;
