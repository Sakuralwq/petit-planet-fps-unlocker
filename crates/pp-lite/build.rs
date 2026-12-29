use std::env;
use std::path::{Path, PathBuf};
use std::process::Command;

fn find_rc_exe() -> PathBuf {
    if let Ok(path) = env::var("RC") {
        let p = PathBuf::from(path);
        if p.is_file() {
            return p;
        }
    }
    if let Ok(sdk_dir) = env::var("WindowsSdkDir")
        && let Ok(sdk_ver) = env::var("WindowsSDKVersion")
    {
        let trimmed = sdk_ver.trim_end_matches('\\');
        let p = PathBuf::from(&sdk_dir)
            .join("bin")
            .join(trimmed)
            .join("x64")
            .join("rc.exe");
        if p.is_file() {
            return p;
        }
    }
    let kits_bin = Path::new(r"C:\Program Files (x86)\Windows Kits\10\bin");
    if let Ok(entries) = std::fs::read_dir(kits_bin) {
        let mut versions: Vec<PathBuf> = entries
            .flatten()
            .map(|e| e.path())
            .filter(|p| p.is_dir())
            .collect();
        versions.sort();
        for dir in versions.into_iter().rev() {
            let candidate = dir.join("x64").join("rc.exe");
            if candidate.is_file() {
                return candidate;
            }
        }
    }
    PathBuf::from("rc.exe")
}

fn main() {
    println!("cargo:rerun-if-changed=resources/lite.rc");
    println!("cargo:rerun-if-changed=resources/lite.manifest");
    println!("cargo:rerun-if-changed=../../src/WinUI/Assets/Farm.ico");

    println!("cargo:rerun-if-changed=../../LICENSE");
    println!("cargo:rerun-if-changed=../../licenses/windows-rs-MIT.txt");
    println!("cargo:rerun-if-changed=../../licenses/rust-MIT.txt");

    let out_dir = PathBuf::from(env::var("OUT_DIR").expect("OUT_DIR"));
    let res_path = out_dir.join("lite.res");
    let rc_path = Path::new("resources/lite.rc");
    let rc_exe = find_rc_exe();

    let status = Command::new(&rc_exe)
        .args(["/nologo", "/c65001", "/fo"])
        .arg(&res_path)
        .arg(rc_path)
        .status()
        .unwrap_or_else(|e| panic!("failed to run {}: {e}", rc_exe.display()));
    assert!(status.success(), "rc.exe failed with exit status: {status}");

    println!("cargo:rustc-link-arg-bins={}", res_path.display());

    // Delay-load cold-start-unused OS-inbox DLLs strictly for release builds
    // (`PROFILE=release`, including `--profile release-lite` which inherits `release`),
    // so debug `cargo test` harnesses incur zero LNK4199 warnings.
    // `SetDefaultDllDirectories(APP_DIR | SYSTEM32)` in `main()` restricts runtime delay loads.
    // (`psapi.dll` and `dwmapi.dll` are only used once a game session is attached/monitored.)
    if env::var("PROFILE").as_deref() == Ok("release") {
        for arg in [
            "delayimp.lib",
            "/DELAYLOAD:comdlg32.dll",
            "/DELAYLOAD:wintrust.dll",
            "/DELAYLOAD:crypt32.dll",
            "/DELAYLOAD:version.dll",
            "/DELAYLOAD:psapi.dll",
            "/DELAYLOAD:dwmapi.dll",
        ] {
            println!("cargo:rustc-link-arg-bin=PetitPlanetFpsUnlocker-Lite={arg}");
        }
    }
}
