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
    println!("cargo:rerun-if-changed=resources/version.rc");
    let out_dir = PathBuf::from(env::var("OUT_DIR").expect("OUT_DIR"));
    let res_path = out_dir.join("version.res");
    let rc_exe = find_rc_exe();
    let status = Command::new(&rc_exe)
        .args(["/nologo", "/c65001", "/fo"])
        .arg(&res_path)
        .arg(Path::new("resources/version.rc"))
        .status()
        .unwrap_or_else(|e| panic!("failed to run {}: {e}", rc_exe.display()));
    assert!(status.success(), "rc.exe failed with status: {status}");
    println!("cargo:rustc-link-arg-cdylib={}", res_path.display());
    if env::var("PROFILE").as_deref() == Ok("release") {
        println!("cargo:rustc-link-arg-cdylib=/OPT:REF");
        println!("cargo:rustc-link-arg-cdylib=/OPT:ICF");
    }
}
