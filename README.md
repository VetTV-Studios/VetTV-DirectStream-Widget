<div align="center">

<img src="docs/assets/icon128.png" alt="VetTV Direct Stream icon" width="128" height="128" />

# VetTV Direct Stream Widget

**One-click RTMP live streaming straight from Xbox Game Bar (`Win+G`) — no OBS needed. Stream to Twitch, YouTube, Facebook, Kick, Rumble, VetTV, or custom RTMP with auto-probed hardware encoding, Mixer v2 audio, auto-reconnect, and a pinned Live Chat Overlay.**

[![Microsoft Store](https://img.shields.io/badge/Microsoft%20Store-Get%20Free-0078d4?style=flat-square&logo=microsoft&logoColor=white)](https://apps.microsoft.com/detail/9nctp2gldjjc)
[![Release](https://img.shields.io/github/v/release/VetTV-Studios/VetTV-DirectStream-Widget?style=flat-square&color=00d9ff&label=release)](https://github.com/VetTV-Studios/VetTV-DirectStream-Widget/releases/latest)
[![Website](https://img.shields.io/badge/site-vettvstudios.com%2Fdirect--stream-ff2e9a?style=flat-square)](https://www.vettvstudios.com/direct-stream)
[![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-8b5cf6?style=flat-square)](INSTALL.md)
[![License](https://img.shields.io/github/license/VetTV-Studios/VetTV-DirectStream-Widget?style=flat-square)](LICENSE)

[**Get on Microsoft Store**](https://apps.microsoft.com/detail/9nctp2gldjjc) · [**Product Page (vettvstudios.com)**](https://www.vettvstudios.com/direct-stream) · [**Interactive Docs**](https://vettv-studios.github.io/VetTV-DirectStream-Widget/) · [**Latest Release**](https://github.com/VetTV-Studios/VetTV-DirectStream-Widget/releases/latest) · [**Install Guide**](INSTALL.md) · [**Privacy Policy**](https://vettv-studios.github.io/VetTV-DirectStream-Widget/PRIVACY.html)

</div>

---

## Highlights

- **One-Click Go Live (`Win+G`)** — Pin **Direct Stream** inside Xbox Game Bar, choose your platform and quality preset, and hit **START STREAMING** without alt-tabbing or managing OBS scenes.
- **Real Hardware Encoder Auto-Probing** — `Auto` mode runs a fast 1-frame hardware capability probe in priority order (**NVIDIA NVENC → Intel Quick Sync (QSV) → AMD AMF → libx264 CPU**), with automatic fallback to `libx264` if hardware initialization fails.
- **Six Built-In Platforms + Custom RTMP** — Presets for **Twitch**, **YouTube**, **Facebook**, **Kick**, **Rumble**, and **VetTV**, plus custom `rtmp://` / `rtmps://` URLs with `{stream_key}` / `{key}` placeholder support and isolated per-platform URL memory.
- **Ultrawide & 16:10 Safe Output** — Presets for `720p`, `1080p`, and `1440p` at `30` or `60 fps` with aspect-ratio-preserving scaling + black letterboxing and platform-required 2-second keyframes.
- **Mixer v2 Audio Blending** — Mixes desktop/game audio and your microphone into a single 160 kbps AAC track with per-source volume sliders (`amix normalize=0`), automatic DirectShow microphone discovery, and mic mute toggle.
- **Auto-Reconnect Backoff** — Automatically recovers dropped streams (`2s → 5s → 10s → 20s → 30s`, up to 5 attempts) when enabled in Settings, updating Game Bar status live and cancelling cleanly on Stop.
- **Pinned Live Chat Overlay** — A separately pinnable **Direct Stream Chat** widget follows your selected platform automatically, parses bare channel names or full Twitch/Kick/YouTube URLs, includes one-click Reload, and offers an external browser fallback.
- **Private & Clean by Design** — Stream keys are stored in **Windows Credential Vault** (never plaintext), secrets are redacted from all diagnostics, FFmpeg child processes are bound to a Win32 Job Object for guaranteed cleanup, and there are zero accounts, ads, or telemetry.

---

## Supported Platforms & Quality Presets

| Platform | Default Ingest | Chat Overlay Input |
|---|---|---|
| **VetTV** | `rtmp://ingest.vettv.com/live` | VetTV / VetTV Studios HTTPS URL |
| **Twitch** | `rtmp://live.twitch.tv/app` | Channel name, `@handle`, or `twitch.tv` URL |
| **YouTube** | `rtmp://a.rtmp.youtube.com/live2` | 11-char video ID or watch / live / `youtu.be` URL |
| **Facebook** | `rtmps://live-api-s.facebook.com:443/rtmp` | Facebook Live HTTPS URL |
| **Kick** | Per-channel ingest URL (saved per platform) | Channel slug (incl. hyphens) or `kick.com` URL |
| **Rumble** | Per-channel ingest URL (saved per platform) | Rumble live HTTPS URL |
| **Custom RTMP** | Any `rtmp://` or `rtmps://` URL (+ `{key}`) | Any HTTPS chat page URL |

| Preset | Resolution / FPS | Video Bitrate / Buffer | Keyframe |
|---|---|---|---|
| `720p30 - 3000k` | 1280×720 @ 30 | 3000k / 6000k | 2 s (60 frames) |
| `720p60 - 4500k` | 1280×720 @ 60 | 4500k / 9000k | 2 s (120 frames) |
| `1080p30 - 4500k` | 1920×1080 @ 30 | 4500k / 9000k | 2 s (60 frames) |
| **`1080p60 - 6000k`** *(default)* | 1920×1080 @ 60 | 6000k / 12000k | 2 s (120 frames) |
| `1440p30 - 7000k` | 2560×1440 @ 30 | 7000k / 14000k | 2 s (60 frames) |
| `1440p60 - 9000k` | 2560×1440 @ 60 | 9000k / 18000k | 2 s (120 frames) |

---

## Install

See [**INSTALL.md**](INSTALL.md) for complete setup and troubleshooting instructions.

1. **Microsoft Store (Recommended):** Install [**VetTV DirectStream**](https://apps.microsoft.com/detail/9nctp2gldjjc) (publisher: **Vet GamingTV**) free from the Microsoft Store. FFmpeg 7.1.1 is bundled inside the package — nothing else to install.
2. **GitHub Release:** Download the verified package and `SHA256SUMS.txt` from [**Releases**](https://github.com/VetTV-Studios/VetTV-DirectStream-Widget/releases/latest).
3. Press **`Win+G`**, open the Xbox Game Bar widget menu, and pin **Direct Stream** (plus **Direct Stream Chat** if you want floating chat).

---

## Architecture

```text
┌──────────────────────────────┐        AppService IPC        ┌───────────────────────────────┐
│  DirectStreamWidget (UWP)    │ ◄──── DirectStreamService ──►│  StreamerHost (.NET 8, x64)   │
│  • Widget1 + Settings + Chat │   Start/Stop/Ping + Logs     │  • 1-frame GPU encoder probe  │
│  • Windows PasswordVault     │                              │  • DirectShow mic discovery   │
│  • LocalSettings persistence │                              │  • Win32 Job Object cleanup   │
└──────────────────────────────┘                              │  • Exponential auto-reconnect │
                                                              └──────────────┬────────────────┘
                                                                             │ ArgumentList
                                                                             ▼
                                                              ┌───────────────────────────────┐
                                                              │  Bundled FFmpeg 7.1.1 (GPLv3) │
                                                              │  gdigrab + dshow amix → FLV   │
                                                              │  ──▶ RTMP / RTMPS Ingest      │
                                                              └───────────────────────────────┘
```

- **Widget UI (`DirectStreamWidget/`)** — Sandboxed UWP Xbox Game Bar app hosting three extensions (`com.vettv.directstream`, `com.vettv.directstream.chat`, `DirectStreamSettings`) and the in-process `DirectStreamService` relay.
- **Full-Trust Companion (`StreamerHost/`)** — Self-contained .NET 8 process launched via `FullTrustProcessLauncher` that probes hardware encoders, builds FFmpeg arguments in one place (`FfmpegArgs.cs`), binds FFmpeg to a `ChildProcessJob`, redacts secrets, and handles auto-reconnect.
- **Automated Tests (`StreamerHost.Tests/`)** — xUnit tests covering encoder resolution, AMF/NVENC/QSV/x264 CLI flags, letterboxing, audio mixing, URL validation, secret redaction, reconnect backoff, and chat overlay URL parsing.

---

## Build from Source

**Prerequisites:** Visual Studio with the **Universal Windows Platform development** workload, **Windows SDK 10.0.26100**, and the **.NET 8 SDK**.

```powershell
# 1. Fetch and SHA256-verify the pinned FFmpeg 7.1.1 binary
.\scripts\Get-BundledFfmpeg.ps1

# 2. Run automated unit tests
dotnet test StreamerHost.Tests\StreamerHost.Tests.csproj -c Release

# 3. Publish self-contained StreamerHost (win-x64)
dotnet publish StreamerHost\StreamerHost.csproj -c Release -r win-x64 --self-contained true

# 4. Open XboxGameBarDirectStreamWidget.sln, build Release | x64, Deploy DirectStreamWidget, then press Win+G
```

For Microsoft Store submission packaging, see [docs/store/SUBMISSION-CHECKLIST.md](docs/store/SUBMISSION-CHECKLIST.md) — you can build via **Azure Pipelines** (`azure-pipelines.yml`), **GitHub Actions** (`.github/workflows/store-package.yml`), or locally in one command with `.\scripts\Build-StorePackage.ps1`.

---

## Roadmap

- Live mid-stream volume slider updates (currently applied when the stream starts)
- Selectable microphone device picker & live peak-meter preview
- Native Windows Graphics Capture (WGC) option alongside `gdigrab` for HDR & exclusive-fullscreen games
- Optional WASAPI loopback audio capture (eliminating the `virtual-audio-capturer` dependency for game audio)

---

## Privacy & License

- **Privacy Policy:** [PRIVACY.md](PRIVACY.md) · [Web Version](https://vettv-studios.github.io/VetTV-DirectStream-Widget/PRIVACY.html)
- **Third-Party Notices:** [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) (FFmpeg 7.1.1 GPLv3 + Xbox Game Bar SDK)
- **Related Repositories:** [VetTV Studios Checkout](https://github.com/VetTV-Studios/vettv-studio-checkout) *(standalone Stripe storefront starter, previously in `studio-checkout/`)*
- **License:** [MIT](LICENSE) — Copyright &copy; 2026 VetTV Studios
