// In `windows-sys`, opaque OS handle types (`HANDLE`, `HWND`) are `*mut c_void` aliases
// that are validated by the Windows kernel/USER subsystem and never dereferenced in user space.
#![allow(clippy::not_unsafe_ptr_arg_deref)]

pub mod config_store;
pub mod crypto;
pub mod discovery;
pub mod display;
pub mod engine;
pub mod fps_agent;
#[cfg(feature = "hud")]
pub mod hud_client;
#[cfg(feature = "hud")]
pub mod hud_store;
pub mod launch_files;
pub mod lifetime;
pub mod logger;
pub mod module_query;
pub mod probe;
pub mod util;
pub mod visibility;
