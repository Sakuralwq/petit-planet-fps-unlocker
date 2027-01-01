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

    $tests = & cargo test --workspace --locked --no-fail-fast
    $tests
    if ($LASTEXITCODE -or !($tests -match '^test result: ok\. [1-9][0-9]* passed')) { throw "cargo test failed or no tests ran ($LASTEXITCODE)" }
} finally {
    Pop-Location
}
