<#
.SYNOPSIS
  Builds, tests and packages NativeWrite for Windows (x64 and/or ARM64).
.EXAMPLE
  ./build.ps1                     # test + publish + installer for x64 and arm64
  ./build.ps1 -Arch x64 -SkipInstaller
.NOTES
  Requires: .NET 10 SDK, Windows 10 SDK (via Visual Studio 2022 "Windows application development"
  workload or Build Tools), Inno Setup 6 (iscc.exe on PATH or default install location) for installers.
#>
param(
    [ValidateSet("x64", "arm64", "all")] [string] $Arch = "all",
    [string] $Configuration = "Release",
    [string] $Version = "0.1.0",
    [switch] $SkipTests,
    [switch] $SkipInstaller,
    [switch] $AotCapture
)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$archs = if ($Arch -eq "all") { @("x64", "arm64") } else { @($Arch) }

function Build-NwDeck([string] $triple) {
    # Integrated presentation engine: Rust cdylib over DeckCraft (see docs/DECKCRAFT.md).
    if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) { throw "Rust (cargo) is required to build native/nwdeck — install from https://rustup.rs" }
    rustup target add $triple | Out-Null
    cargo build --release --locked --manifest-path "$root/native/nwdeck/Cargo.toml" --target $triple
    if ($LASTEXITCODE) { throw "nwdeck build failed ($triple)" }
}
$hostTriple = if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64") { "aarch64-pc-windows-msvc" } else { "x86_64-pc-windows-msvc" }

if (-not $SkipTests) {
    Build-NwDeck $hostTriple
    Copy-Item "$root/native/nwdeck/target/$hostTriple/release/nwdeck.dll" "$root/native/nwdeck/target/release/nwdeck.dll" -Force -ErrorAction SilentlyContinue
    if (-not (Test-Path "$root/native/nwdeck/target/release")) { New-Item -ItemType Directory "$root/native/nwdeck/target/release" | Out-Null; Copy-Item "$root/native/nwdeck/target/$hostTriple/release/nwdeck.dll" "$root/native/nwdeck/target/release/" }
    dotnet test "$root/tests/NativeWrite.Tests/NativeWrite.Tests.csproj" -c $Configuration
    if ($LASTEXITCODE) { throw "Tests failed" }
}

foreach ($a in $archs) {
    $out = "$root/artifacts/publish/$a"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    $platform = if ($a -eq "arm64") { "ARM64" } else { "x64" }
    $triple = if ($a -eq "arm64") { "aarch64-pc-windows-msvc" } else { "x86_64-pc-windows-msvc" }
    Build-NwDeck $triple

    dotnet publish "$root/src/NativeWrite.App/NativeWrite.App.csproj" -c $Configuration -r "win-$a" -p:Platform=$platform `
        --self-contained -p:Version=$Version -o $out
    if ($LASTEXITCODE) { throw "App publish failed ($a)" }

    # The companion publishes into the same folder and shares the identical .NET runtime files.
    $capArgs = @("publish", "$root/src/NativeWrite.Capture/NativeWrite.Capture.csproj", "-c", $Configuration, "-r", "win-$a",
                 "--self-contained", "-p:Version=$Version", "-o", $out)
    if ($AotCapture) { $capArgs += "-p:NwAot=true" }
    dotnet @capArgs
    if ($LASTEXITCODE) { throw "Capture publish failed ($a)" }
    # Belt and braces: the engine DLL must ship next to NativeWrite.exe.
    Copy-Item "$root/native/nwdeck/target/$triple/release/nwdeck.dll" $out -Force

    if (-not $SkipInstaller) {
        $iscc = (Get-Command iscc.exe -ErrorAction SilentlyContinue)?.Source
        if (-not $iscc) { $iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" }
        if (Test-Path $iscc) {
            & $iscc "/DArch=$a" "/DSourceDir=$out" "/DAppVersion=$Version" "$root/installer/NativeWrite.iss"
            if ($LASTEXITCODE) { throw "Installer build failed ($a)" }
        } else {
            Write-Warning "Inno Setup not found; skipping installer. Portable build is in $out"
        }
    }
}
Write-Host "Done. Installers: $root/installer/Output" -ForegroundColor Green
