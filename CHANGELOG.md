# Changelog

All notable changes to **VetTV Direct Stream Widget** are documented in this file.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed
- Extracted the Node/Stripe storefront starter (`studio-checkout/`) into its own standalone repository at [VetTV-Studios/vettv-studio-checkout](https://github.com/VetTV-Studios/vettv-studio-checkout) (with full git history preserved) to keep this repository focused on the Windows Xbox Game Bar widget and eliminate Node Dependabot alerts here.
- Removed the legacy unreleased `v1.2.0` git tag so tags and releases align cleanly with `v1.0.0`.

## [1.1.0] - Unreleased

Includes everything from 1.0.4, which was not released on its own.

### Added
- **Built-in game audio** - `StreamerHost` now captures whatever Windows is playing through WASAPI loopback, so game sound no longer needs the `virtual-audio-capturer` driver. It follows the default output device if it changes mid-stream.

### Changed
- Game and microphone audio are captured on one clock, mixed in `StreamerHost` and sent to FFmpeg as a single track lined up with the first video frame, replacing FFmpeg's DirectShow inputs. The microphone is now the Windows default input device.
- Stream audio is 48 kHz instead of 44.1 kHz.

### Fixed
- **Streaming host left running** - Closing the Direct Stream widget now stops the stream and exits `StreamerHost.exe`, and the host also exits if the widget process ends unexpectedly. Previously it kept running, and a live broadcast could have continued with no way to stop it from the widget. Hiding Game Bar does not stop a stream.
- **Silent first stream** - Finding microphones no longer touches cameras. Previously the first stream after installing triggered a camera permission prompt and went live without audio if it was not answered within 15 seconds.
- **Microphone permission** - Going live now waits for the Windows microphone prompt. If access is declined, the stream starts without the mic and the log says why, instead of failing with an RTMP error.
- **Stale Store package version** - `Build-StorePackage.ps1` starts from a clean packaging folder, and `Test-StorePackage.ps1` rejects a package whose version does not match the manifest.

## [1.0.3] - Unreleased

### Fixed
- **Store build crashed on launch** - The Microsoft Store install of 1.0.2 shipped the widget as uncompiled IL, so it crashed (`0xe06d7363`) as soon as Game Bar opened it. The Store only runs its .NET Native compile on mixed UWP + desktop .NET packages made by a Windows Application Packaging Project, so packaging moved to the new `DirectStreamPackage.wapproj`.
- **Console window on launch** - Opening the widget no longer pops up a `StreamerHost.exe` terminal window; closing it would have ended the host.

### Changed
- `Package.appxmanifest`, `Assets` and `GameBar` moved to `DirectStreamPackage`; `DirectStreamWidget` keeps a build-only stub manifest.
- Local and CI builds share `scripts\Test-StorePackage.ps1`, which also checks that the widget is .NET Native compiled.

## [1.0.0] - 2026-12-16

First official public release of **VetTV Direct Stream Widget** for Xbox Game Bar (`Win+G`).

### Added
- **Real Hardware Encoder Auto-Probing** — `Auto` encoder mode now runs a fast 1-frame hardware capability probe in priority order (`NVIDIA NVENC` → `Intel QSV` → `AMD AMF` → `libx264` CPU) instead of blindly choosing NVENC whenever FFmpeg lists it as compiled in, with automatic runtime fallback to `libx264` if hardware initialization fails.
- **Auto-Reconnect with Exponential Backoff** — Implemented full mid-stream auto-reconnect (`2s → 5s → 10s → 20s → 30s`, up to 5 attempts) controlled by the Settings toggle, with live `Reconnecting...` status indicator and instant cancellation on Stop.
- **Per-Platform URL & Control Persistence** — Saves and restores quality, encoder, audio toggles, mixer v2 Game/Mic volume levels, and separate custom RTMP URLs for Kick, Rumble, and Custom RTMP.
- **Smarter Chat Overlay Parser** — `Direct Stream Chat` now accepts full Twitch/Kick channel URLs (and `@handles`), supports hyphenated Kick channel names, allows `vettvstudios.com` alongside `vettv.com`, and adds a one-click Reload button.
- **Automated Unit Test Suite (`StreamerHost.Tests`)** — Added xUnit tests verifying encoder resolution, AMF/NVENC/QSV/x264 FFmpeg argument generation, aspect-ratio-safe letterboxing, secret redaction, URL validation, reconnect backoff, and chat overlay URL parsing.
- **Modernized Xbox Game Bar UI** — Card-based VetTV neon dark UI (`#0B0418`, `#00D9FF`, `#FF2E9A`) with scrollable controls (never clips on compact windows), pinned Start/Stop action button with live state colors, `Clear` + `Copy log` buttons, and `NavigationCacheMode="Required"` so opening Settings preserves active stream state.
- **Modern GitHub Pages Website & Interactive Simulator** — Launched `https://vettv-studios.github.io/VetTV-DirectStream-Widget/` with an interactive Xbox Game Bar + Chat Overlay simulator, platform/encoder matrix, install guides, and styled Privacy Policy (`/PRIVACY.html` & `/privacy/`).
- **Automated Store Build & GitHub Release Pipeline** — CI now runs `StreamerHost.Tests`, verifies Store manifest identity, bundles SHA256-verified FFmpeg 7.1.1, verifies `ffmpeg.exe` inside the `.msixupload`, generates `SHA256SUMS.txt`, and publishes GitHub Releases automatically on `v*` tags.

### Fixed
- **AMD AMF Encoding Crash** — Fixed `FfmpegArgs` passing unsupported `-preset balanced` to `h264_amf`; now emits `-quality balanced -usage ultralowlatency`.
- **FFmpeg Stdout Deadlock** — Disabled unread `RedirectStandardOutput` pipe on FFmpeg child processes so long streams can never deadlock.
- **Ultrawide / 16:10 Distortion** — Switched video scaling to aspect-ratio-preserving `force_original_aspect_ratio=decrease` + black letterboxing pad.
- **Argument Escaping** — Switched `StreamerHost` process launch to native `ProcessStartInfo.ArgumentList` for safe audio device names and special characters.
- **Stale Ingest URL Leak** — Switching from Twitch/YouTube/VetTV to Kick or Rumble no longer leaves the previous platform's ingest URL in the RTMP field.
- **Dead Settings Controls** — Wired `PreferredFps` and `AutoReconnect` from `SettingsWidget` into `Widget1` and `StreamerHost`, and fixed `SettingsWidget` Back navigation using `Frame.GoBack()`.
- **Double-Start Race** — Disabled the Start/Stop button while connecting or stopping.
- **Webhook Security (`studio-checkout`)** — Required `STRIPE_WEBHOOK_SECRET` in production mode and added security headers (`nosniff`, `X-Frame-Options`, `Referrer-Policy`).
- **GitHub Homepage Link** — Fixed repository homepage URL pointing to `vettv-handheld-news` instead of `VetTV-DirectStream-Widget`.
