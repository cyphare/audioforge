<div align="center">
  <img src="docs/assets/audioforge-icon.png" alt="AudioForge Icon" width="96" height="96" />
  <h1>AudioForge</h1>
  <p><strong>100% offline batch MP3 &amp; multi-format audio compressor for Windows and Android — MediaForge-style target budgets, platform caps, multi-target fan-out, smart cover shrinking, and synchronized A/B preview.</strong></p>

  <p>
    <a href="https://github.com/cyphare/audioforge/releases/latest">
      <img src="https://img.shields.io/github/v/release/cyphare/audioforge?style=flat-square&color=0ea5e9&label=Release" alt="Latest Release" />
    </a>
    <a href="https://github.com/cyphare/audioforge/actions/workflows/ci.yml">
      <img src="https://img.shields.io/github/actions/workflow/status/cyphare/audioforge/ci.yml?style=flat-square&label=CI" alt="CI Status" />
    </a>
    <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20%7C%20Android%208%2B-0284c7?style=flat-square" alt="Platform" />
    <img src="https://img.shields.io/badge/Privacy-100%25%20Offline-10b981?style=flat-square" alt="100% Offline" />
    <a href="LICENSE">
      <img src="https://img.shields.io/badge/License-GPLv3-64748b?style=flat-square" alt="GPLv3 License" />
    </a>
  </p>

  <p>
    <a href="#download"><strong>Download (.exe &amp; .apk)</strong></a> &nbsp;&middot;&nbsp;
    <a href="#features">Features</a> &nbsp;&middot;&nbsp;
    <a href="#compression-target-modes">Target Modes</a> &nbsp;&middot;&nbsp;
    <a href="#architecture">Architecture</a> &nbsp;&middot;&nbsp;
    <a href="#build-from-source">Build from Source</a>
  </p>
</div>

---

<p align="center">
  <img src="docs/screenshots/studio-main.png" alt="AudioForge Dark Studio Main Window" width="880" />
</p>

<p align="center">
  <em>Dark Studio Desktop UI — virtualized batch queue, platform quick-target caps, multi-target simultaneous fan-out, manual bitrate/channel overrides, and real-time space savings.</em>
</p>

<p align="center">
  <img src="docs/screenshots/ab-preview.png" alt="AudioForge A/B Audio Sample Preview Dialog" width="760" />
</p>

<p align="center">
  <em>Synchronized A/B Audio Sample Preview — audition Original (A) vs. Compressed (B) mid-clip in sync with dual waveforms and projected batch savings before processing large queues.</em>
</p>

---

## Why AudioForge?

Shrinking hundreds of MP3s, lossless WAV/FLAC masters, lecture recordings, or video soundtracks down to strict file-size caps usually fails because oversized 3–5 MB embedded album covers blow past byte budgets, naive stereo low-bitrate encodes sound watery, or you have to run separate passes for music vs. voice versions.

**AudioForge** solves all of this **100% locally** on both **Windows** (single portable `.exe`, zero installers) and **Android** (native Jetpack Compose `.apk` with **zero `INTERNET` permission** in its manifest).

| Capability | AudioForge | Online Compressors | Generic Converters |
| :--- | :---: | :---: | :---: |
| **Privacy & Scale** | **100% offline, zero uploads, 10,000+ file queue** | File caps & cloud uploads | Often freezes on large trees |
| **4 Target Modes + Platform Caps** | **Target %, Max File Size (Discord/WhatsApp/Email), Total Batch Budget, Presets** | Single bitrate slider | Manual kbps math per file |
| **Multi-Target Simultaneous Fan-Out** | **Export 192k MP3 + 32k Mono + 24k Opus in 1 pass** | Not supported | Re-run batch per target |
| **Smart Cover Art Budget Math** | **Auto-shrinks 1–5 MB PNG covers & subtracts bytes before bitrate math** | Often strips all ID3 tags | Overshoots target caps |
| **Smart Low-Bitrate & Anti-Inflation** | **Auto-Mono `<56k`, Opus/Vorbis guards, overshoot retry, never inflates** | Watery stereo artifacts | Can make small MP3s larger |
| **Synchronized A/B Audio Preview** | **Switch Original (A) ↔ Compressed (B) mid-phrase before full batch** | Download & inspect manually | Blind batch runs |

---

## Download

Grab the latest pre-built binaries from [**GitHub Releases (`v1.0.0`)**](https://github.com/cyphare/audioforge/releases/tag/v1.0.0):

| Platform | File | Size | Notes |
| :--- | :--- | :---: | :--- |
| **Windows 10 / 11 (x64)** | [`AudioForge-v1.0.0-windows-x64.exe`](https://github.com/cyphare/audioforge/releases/download/v1.0.0/AudioForge-v1.0.0-windows-x64.exe) | ~65.5 MB | Single self-contained portable executable with embedded FFmpeg (`libmp3lame`, `libopus`, `aac`, `libvorbis`). Unpacks offline on first launch. |
| **Android (Recommended — Modern Phones)** | [`AudioForge-v1.0.0-android-arm64.apk`](https://github.com/cyphare/audioforge/releases/download/v1.0.0/AudioForge-v1.0.0-android-arm64.apk) | ~45.3 MB | Slim `arm64-v8a` APK for Android 8.0+ (API 26+), V1/V2/V3 signed, **zero `INTERNET` permission**. |
| **Android (Universal — All ABIs)** | [`AudioForge-v1.0.0-android-universal.apk`](https://github.com/cyphare/audioforge/releases/download/v1.0.0/AudioForge-v1.0.0-android-universal.apk) | ~144.2 MB | Universal APK covering `arm64-v8a`, `armeabi-v7a`, `x86_64`, and `x86`. **Zero `INTERNET` permission**. |
| **Checksums** | [`SHA256SUMS.txt`](https://github.com/cyphare/audioforge/releases/download/v1.0.0/SHA256SUMS.txt) | — | SHA-256 verification hashes for all release binaries. |

> **Windows SmartScreen Note:** Because `AudioForge-v1.0.0-windows-x64.exe` is an unsigned open-source portable binary, Windows Defender SmartScreen may prompt on first run. Click **More info → Run anyway**, verify against `SHA256SUMS.txt`, or compile it yourself in seconds with `windows/build.ps1`.

---

## Features

### 1. Universal Audio & Video Inputs → 4 Output Codecs
- **Accepted Inputs:** `MP3`, `WAV`, `FLAC`, `M4A`, `AAC`, `OGG`, `OPUS`, `WMA`, `AIFF`, `ALAC`, `AMR`, `APE`, `WV`, `MKA`, `AC3`, `DTS`, `MP2` — plus direct audio extraction & compression from `MP4`, `MKV`, `MOV`, `AVI`, `WebM`, `WMV`, `FLV`, `TS`, `M4V`, `3GP`, and `VOB`.
- **Output Formats:**
  - **MP3 (`.mp3`, default)** via `libmp3lame` (downward-snapped CBR, exact-budget ABR, or VBR `-q:a`)
  - **Opus (`.opus`)** via `libopus` with automatic valid sample-rate mapping (`8/12/16/24/48 kHz`)
  - **AAC / M4A (`.m4a`)** via `aac` with `-movflags +faststart`
  - **OGG Vorbis (`.ogg`)** via `libvorbis` with automatic low-bitrate mono/sample-rate safety guards

### 2. Compression Target Modes {#compression-target-modes}
- **Target Percentage (`10%–95%`)** — Compresses each track to a target percentage of its original file size.
- **Per-File Max Size (`KB`/`MB`) + Platform Quick-Targets** — Cap each track with custom limits or one-click safe platform caps:
  - **Discord 10MB** (`9.8 MB`), **WhatsApp 16MB** (`15.5 MB`), **Email 25MB** (`24.5 MB`), **Voice Note 2MB**, and **Tiny 500KB**.
- **Total Batch Size Budget (`MB`/`GB`)** — Fit an entire queue or nested folder tree into a single total size cap using proportional byte allocation with rolling slack redistribution (`ClaimBudget` / `ReconcileActual`).
- **Quality / Bitrate Presets** — `Studio High (256k / V0)`, `High Music (192k / V2)`, `Balanced (128k / V5)`, `Compact (64k)`, `Voice / Podcast (32k Mono)`, and `Ultra-Compact Voice (24k Mono)`.

### 3. Multi-Target Simultaneous Fan-Out
- Toggle **Multi-Target Fan-Out** to export multiple target profiles per input file in a single run (e.g., `Music_192k_MP3`, `Voice_32k_Mono_MP3`, `UltraVoice_24k_Opus`, `Discord_10MB_MP3`), or add any custom configuration with **+ Add Current Target**.
- Automatically organizes outputs into clean per-profile subfolders (`<OutputRoot>\<Profile>\...` on Windows; `Downloads/AudioForge/<Profile>/...` on Android).

### 4. Smart Cover Art Shrink, Low-Bitrate Intelligence & Cleanup
- **ID3 Tags & Embedded Album Art (`Smart Shrink` / `Keep Original` / `Strip All`):** Preserves ID3v2.3 text tags (Title, Artist, Album, Track) while resizing oversized embedded album art into compact JPEGs and subtracting cover bytes from the audio bitrate budget before encoding.
- **Smart Low-Bitrate Adaptation:** Automatically downmixes to **Mono** and steps down sample rate (`32 / 22.05 / 16 kHz`) when a tight byte cap forces bitrates below `56 kbps` (`<28 kbps` for Opus), eliminating watery stereo phase artifacts.
- **Overshoot Correction Loop & Anti-Inflation Guard:** Automatically retries byte-capped encodes if container overhead pushes output over target, and skips/preserves already-compact matching MP3s so outputs never grow larger than originals.
- **Optional Audio Cleanup Filters:** Leading & trailing dead-silence trimming (`silenceremove`, with RAM-safe long-file guard for tracks `>15 min`) and broadcast **EBU R128 Loudness Normalization (`-16 LUFS`)**.
- **Synchronized A/B Audio Sample Preview:** Audition a 20-second representative clip (or full short track) switching seamlessly between **Original (A)** and **Compressed (B)** at the same playback timestamp, with projected full-batch output size & ETA.

---

## Architecture

```mermaid
flowchart LR
    subgraph Input["Input & Discovery"]
        IN["Files / Nested Folders / Share Intent\n(MP3, WAV, FLAC, M4A, Video→Audio)"]
        PROBE["FFmpeg Stream Probe\n(Duration, Codec, Hz, Channels, Cover Art, ID3)"]
    end

    subgraph Planner["Multi-Target Planning Engine"]
        MODES["Target Resolver\n(% / Max Size / Platform Cap / Batch Budget / Preset)"]
        FAN["Multi-Target Fan-Out\n(1..N Target Profiles)"]
        COV["Smart Cover Art Budgeter\n(Resize Oversized Art → Subtract Bytes)"]
        PLAN["Codec-Aware Bitrate Planner\n(LAME Snap, Opus Hz, Vorbis Guard, Auto-Mono <56k)"]
    end

    subgraph Engine["Offline FFmpeg Execution"]
        ENC["Parallel Workers + Audio Filters\n(Trim Silence, Loudnorm -16 LUFS)"]
        GUARD["Overshoot Retry Loop\n+ Anti-Inflation Guard"]
        AB["Synchronized A/B Audio Preview\n(Position-Synced A ↔ B Audition)"]
    end

    subgraph Output["Safe Atomic Output"]
        WIN["Windows: Mirrored Tree / Next to Originals /\nRecycle Bin Replace + Crash-Safe Resume"]
        AND["Android: Downloads/AudioForge/<Profile>/\nor Custom SAF Folder + Share All"]
    end

    IN --> PROBE --> MODES --> FAN --> COV --> PLAN
    PLAN --> ENC --> GUARD --> WIN
    GUARD --> AND
    PLAN -.-> AB
```

---

## Platform Comparison

| Feature | Windows (`AudioForge.exe`) | Android (`AudioForge.apk`) |
| --- | :---: | :---: |
| Single standalone offline binary (bundled FFmpeg) | Yes (~65.5 MB `.exe`) | Yes (~45.3 MB `arm64` `.apk`) |
| Zero `INTERNET` permission | Offline-only runtime | Enforced in Manifest + CI (`aapt2`) |
| All 4 Target Modes + 5 Platform Quick-Targets | Yes | Yes |
| Multi-Target Simultaneous Fan-Out + custom profiles | Yes | Yes |
| MP3, Opus, M4A/AAC, OGG Vorbis output | Yes | Yes |
| Smart Cover Art Shrink + ID3 tag preservation | Yes | Yes |
| Smart Low-Bitrate Auto-Mono & Anti-Inflation Guard | Yes | Yes |
| Silence Trim & EBU R128 Loudness Normalization | Yes | Yes |
| Synchronized A/B Audio Sample Preview | Yes (dual waveforms) | Yes (bottom sheet player) |
| Folder Tree Import & Batch Output | Drag & Drop + Mirrored Tree / Recycle Bin / Resume Journal | SAF Folder Picker + Share-In + `Downloads/AudioForge/` + Share All |
| Minimum OS | Windows 10 / 11 (x64) | Android 8.0+ (API 26) |

---

## Build From Source

### Windows (`windows/`)
No Visual Studio or .NET SDK installation is required — Windows 10 and 11 include `.NET Framework 4.8` (`csc.exe`) and WPF out of the box:

```powershell
git clone https://github.com/cyphare/audioforge.git
cd audioforge\windows
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

`build.ps1` downloads the official portable Windows x64 FFmpeg GPL build (or reuses a local cache), embeds it into `AudioForge.exe`, runs the **9-part standalone verification suite** (`AudioForge.exe --selftest`), runs the GUI launch smoke test, and checks for zero orphaned `ffmpeg.exe` processes.

### Android (`android/`)
Requires JDK 17 and Android SDK (API 34):

```bash
cd audioforge/android
./gradlew :app:testDebugUnitTest
./gradlew :app:assembleRelease -PabiFilter=arm64-v8a
```

### Verify Release Checksums

```powershell
# Windows (PowerShell)
Get-FileHash .\AudioForge-v1.0.0-windows-x64.exe -Algorithm SHA256
```

```bash
# Linux / macOS
sha256sum -c SHA256SUMS.txt --ignore-missing
```

---

## Contributing & Third-Party Notices

- See [CONTRIBUTING.md](CONTRIBUTING.md) for C# 5.0 and Android build guidelines.
- See [SECURITY.md](SECURITY.md) for privacy guarantees and vulnerability reporting.
- See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for bundled open-source attributions.

## License

Distributed under the [GNU General Public License v3.0](LICENSE). Copyright © 2026 Arnold ([@cyphare](https://github.com/cyphare)).
