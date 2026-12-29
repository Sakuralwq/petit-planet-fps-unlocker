$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    & cargo fmt --all -- --check
    if ($LASTEXITCODE) { throw "cargo fmt check failed ($LASTEXITCODE)" }

    & cargo clippy --workspace --all-targets -- -D warnings
    if ($LASTEXITCODE) { throw "cargo clippy failed ($LASTEXITCODE)" }

    & cargo check -p pp-core --no-default-features --locked
    if ($LASTEXITCODE) { throw "pp-core no_std check failed ($LASTEXITCODE)" }

    & cargo test --workspace --locked
    if ($LASTEXITCODE) { throw "cargo test failed ($LASTEXITCODE)" }
} finally {
    Pop-Location
}
