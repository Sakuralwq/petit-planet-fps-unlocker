#![cfg_attr(not(feature = "std"), no_std)]
#![forbid(unsafe_code)]

extern crate alloc;

pub mod cmdline;
pub mod config;
pub mod hud_proto;
pub mod occlusion;
pub mod pe;
pub mod redact;
pub mod state;
pub mod trust;

pub const PRODUCT_VERSION: &str = env!("CARGO_PKG_VERSION");
pub const PRODUCT_FILE_VERSION: &str = concat!(env!("CARGO_PKG_VERSION"), ".0");
pub const PRODUCT_NAME_MAIN: &str = "PetitPlanetFpsUnlocker";
pub const PRODUCT_NAME_LITE: &str = "PetitPlanetFpsUnlocker Lite";
pub const DEFAULT_GAME_EXE_NAME: &str = "PetitPlanet.exe";
pub const EXPECTED_UNITY_DLL_NAME: &str = "UnityPlayer.dll";
pub const PRESET_FPS_VALUES: [i32; 6] = [60, 90, 120, 240, 360, 480];
