# Contributing to AudioForge

Thank you for your interest in contributing to **AudioForge**!

## Repository Layout

- `windows/` — Single-file Windows desktop app (C# / WPF compiled directly with Windows built-in `.NET Framework 4.8` `csc.exe`).
- `android/` — Native Android app (Kotlin / Jetpack Compose + bundled offline FFmpeg).
- `docs/` — App icon and screenshots used in documentation.

## Windows Development Rules

Because `windows/build.ps1` compiles directly with `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` (which implements **C# 5.0**) so anyone on Windows 10/11 can build without installing Visual Studio or .NET SDKs, please keep `windows/src/*.cs` compatible with **C# 5.0**:
- Use `string.Format(...)` or `+` instead of `$"..."` string interpolation.
- Use explicit `if (x != null)` checks instead of `?.` or `??=`.
- Pre-declare `out` variables before calling `TryParse(..., out x)`.
- Initialize default property values in constructors rather than auto-property initializers.
- Use classic `using (...) { ... }` blocks rather than `using var`.

### Building & Testing Windows Locally

```powershell
cd windows
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Ensure the build ends with `ALL CHECKS PASSED!` (all 9 self-tests + GUI launch smoke test + zero orphaned FFmpeg processes).

## Android Development

Requires JDK 17 and Android SDK (API 34).

```bash
cd android
./gradlew :app:testDebugUnitTest
./gradlew :app:assembleRelease -PabiFilter=arm64-v8a
```

To sign Android release builds locally with your own keystore, create a gitignored `android/keystore.properties` file with `storeFile`, `storePassword`, `keyAlias`, and `keyPassword` (or set `SIGNING_STORE_FILE`, `SIGNING_STORE_PASSWORD`, `SIGNING_KEY_ALIAS`, `SIGNING_KEY_PASSWORD`). Never commit keystores or passwords.

## Pull Requests
1. Keep changes focused and well-tested on both affected platforms.
2. Do not commit compiled binaries (`*.exe`, `*.apk`, `*.zip`, `*.jks`) or local paths.
3. Verify CI passes both `windows-build` and `android-build` jobs.
