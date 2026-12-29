# Security Policy

## Supported Versions

| Version | Supported |
| --- | --- |
| `1.0.x` | Yes |

## Privacy & Offline Architecture

- **Android (`AudioForge.apk`):** Declares **zero `INTERNET` and `ACCESS_NETWORK_STATE` permissions** in `android/app/src/main/AndroidManifest.xml` (`tools:node="remove"`), enforced continuously in CI via `aapt2 dump permissions`. All probing, cover-art resizing, audio filtering, and encoding run strictly on-device.
- **Windows (`AudioForge.exe`):** Unpacks its embedded offline FFmpeg binary locally into `%LOCALAPPDATA%\AudioForge\tools\ffmpeg.exe` on first launch and makes zero outbound network requests during operation.
- **Checksum Verification:** Always verify downloaded release binaries against [`SHA256SUMS.txt`](https://github.com/cyphare/audioforge/releases/latest) published on GitHub Releases.

## Reporting a Vulnerability

If you discover a security vulnerability (for example, unsafe path handling, argument injection, or unsafe file overwrite behavior), please **do not** open a public issue with exploit details.

Instead, report it privately via **GitHub Security Advisories** (`Security` tab → `Report a vulnerability` on this repository). Please include reproduction steps, affected platform (Windows or Android), and app version.
