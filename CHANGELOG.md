# Changelog

All notable changes to **AudioForge** are documented in this file.

## [1.0.0] — 2026-12-29

### Added
- **Windows Standalone Desktop App (`AudioForge.exe`)**:
  - Single-file self-contained Windows 10/11 x64 executable built with `.NET Framework 4.8` `csc.exe` and Dark Studio WPF UI with embedded offline FFmpeg (`libmp3lame`, `libopus`, `aac`, `libvorbis`).
  - Virtualized 10,000+ file queue with recursive folder tree drag-and-drop, filter tabs (`All`, `MP3`, `Other Audio`, `Video→Aud`, `Done`, `Skipped`, `Failed`), and live search.
  - All 4 **MediaForge-style Target Modes**: Target Percentage (`10%–95%`), Per-File Max Size (`KB`/`MB`) with one-click Platform Quick-Targets (`Discord 10MB`, `WhatsApp 16MB`, `Email 25MB`, `Voice 2MB`, `Tiny 500KB`), Total Batch Size Budget (`MB`/`GB`) with dynamic rolling slack redistribution, and Quality / Bitrate Presets (`Studio 256k` down to `Ultra 24k Mono`).
  - **Multi-Target Simultaneous Fan-Out** to export multiple target profiles into organized per-target subfolders in one batch run, plus `+ Add Current Target`.
  - **Smart ID3 Metadata & Album Art Shrink** (`Smart Shrink`, `Keep Original`, `Strip All`) that preserves ID3 text tags while auto-resizing oversized cover images and subtracting cover size from the bitrate budget.
  - **Manual Encoding Overrides & Smart Low-Bitrate Adaptation**: CBR/VBR/Auto rate control, custom kbps, sample rate and channel overrides, automatic Mono + sample-rate stepping under `<56 kbps`, Opus/Vorbis codec safety guards, Overshoot Retry Loop, and Anti-Inflation Guard.
  - **Optional Audio Cleanup & A/B Sample Preview**: Leading/trailing silence trimming, EBU R128 loudness normalization (`-16 LUFS`), and interactive waveform **Before / After A/B Audio Sample Preview** with timestamp-synced switching.
  - Safe output modes (Mirrored Folder Tree, Next to Originals, Recycle Bin Replace), instant `NtSuspendProcess` Pause/Resume, `.audioforge-resume.tsv` crash-safe resume journal, and 9-part `--selftest` automated verification suite.
- **Android Native Mobile App (`AudioForge.apk` & `AudioForge-arm64.apk`)**:
  - Kotlin + Jetpack Compose Material 3 Dark Studio app with full feature parity across all 4 target modes, Platform Quick-Targets, Multi-Target Simultaneous Fan-Out, Smart Cover Art Shrink, Anti-Inflation Guard, and synchronized A/B Audio Preview modal bottom sheet.
  - 100% offline with `INTERNET` and `ACCESS_NETWORK_STATE` permissions explicitly removed (`tools:node="remove"`), bundled offline FFmpeg (`youtubedl-android:ffmpeg`), SAF recursive folder import, incoming Share intent support, `Downloads/AudioForge/` publishing, and one-tap Share / Share All.
  - 9-test JVM JUnit 4 suite covering bitrate math, cover budget subtraction, codec constraints, rolling batch budget allocation, fan-out routing, and anti-inflation guards.
