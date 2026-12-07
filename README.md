<div align="center">

<img src="imgs/logo.png" alt="SoundWeaver Logo" width="130" height="130" />

# SoundWeaver

**By Lord Sattu**

**A sleek, keyless, cross-platform music streaming and offline player with real-time 3D spatial audio &amp; DSP effects, built with .NET 11 and Avalonia UI 12 for Windows &amp; Android.**

[![Version](https://img.shields.io/badge/Version-1.0.1-9366FF)](https://github.com/Lord-Sattu/SoundWeaver/releases)
[![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia%20UI-12.2-7B42BC?logo=avalonia&logoColor=white)](https://avaloniaui.net/)
[![LibVLC](https://img.shields.io/badge/Audio%20Engine-LibVLC%203.x%20%7C%20MediaCodec-E55302?logo=vlc&logoColor=white)](https://www.videolan.org/vlc/)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20Android-0078D4)](https://github.com/Lord-Sattu/SoundWeaver/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

</div>

---

## 🌟 Overview

**SoundWeaver** (By **Lord Sattu**) delivers an ad-free, keyless music streaming and offline listening experience with zero accounts, zero API keys, and zero subscriptions required. Powered by a modular plugin architecture and a real-time stereo DSP pipeline running identically on Windows and Android, SoundWeaver pairs live music catalog discovery with studio-grade 3D spatial positioning, reverb, speed/pitch shaping, and multi-band equalization.

Available from [GitHub Releases](https://github.com/Lord-Sattu/SoundWeaver/releases) (`https://github.com/Lord-Sattu/SoundWeaver`):
- **Windows Desktop Installer**: `SoundWeaver-Installer-1.0.1.exe` (~55.5 MiB LZMA2 compressed, ReadyToRun self-contained)
- **Android Package**: `SoundWeaver.apk` (adaptive launcher icon with **Circle**, **Square**, and **Rounded Square** presets)

---

## 🖥️ Windows Desktop Showcase

### 1. Home Dashboard & Adaptive Ambient Miniplayer
Stream curated mixes, recently played albums, and regional trending charts paired with a thumbnail-driven adaptive ambient bottom player bar and an **About Developer** page.

<div align="center">
  <img src="imgs/Screenshot%202026-12-04%20230717.png" alt="SoundWeaver Desktop Home Dashboard" width="900" />
</div>

---

### 2. YouTube-Style Adaptive Ambient Now Playing & Live Lyrics
Whole-page adaptive ambient color extraction and Gaussian-blurred artwork bleed synchronized across the viewport with live `LRCLIB` synced lyrics, `Ambient On/Off` toggle, real-time Audio Studio FX drawer, preloaded buffer progress bar, and per-song **Up Next Queue** synchronization.

<div align="center">
  <img src="imgs/Screenshot%202026-12-04%20230820.png" alt="SoundWeaver Desktop Now Playing Ambient Mode" width="900" />
</div>

---

### 3. Universal Multi-Source Search
Instant search across curated online catalogs and local tracks with source tags (`JioSaavn`, etc.), quick playback, and adaptive ambient miniplayer controls.

<div align="center">
  <img src="imgs/Screenshot%202026-12-04%20230957.png" alt="SoundWeaver Desktop Universal Search" width="900" />
</div>

---

### 4. Offline Downloads & Local Music Library
Unified downloads view (`OFFLINE` badges, `Play Offline`) stored in a shared `Music/SoundWeaver` folder, plus local folder scanning (`MP3`, `FLAC`, `M4A`, `Opus`, `OGG`, `WAV`).

<div align="center">
  <img src="imgs/Screenshot%202026-12-04%20231015.png" alt="SoundWeaver Desktop Offline Downloads" width="900" />
</div>

<div align="center">
  <img src="imgs/Screenshot%202026-12-04%20231037.png" alt="SoundWeaver Desktop Local Music Library" width="900" />
</div>

---

## 📱 Android App Showcase

<div align="center">
  <table>
    <tr>
      <td align="center" width="50%">
        <strong>Home Dashboard (Light Theme)</strong><br/><br/>
        <img src="imgs/Screenshot%202026-12-03%20221138.png" alt="Android Home Dashboard" width="280" />
      </td>
      <td align="center" width="50%">
        <strong>Universal Search &amp; Source Tags</strong><br/><br/>
        <img src="imgs/Screenshot%202026-12-03%20221811.png" alt="Android Search Results" width="280" />
      </td>
    </tr>
    <tr>
      <td align="center" width="50%">
        <strong>Full-Bleed Canvas Art Now Playing</strong><br/><br/>
        <img src="imgs/Screenshot%202026-12-03%20221627.png" alt="Android Canvas Mode Now Playing" width="280" />
      </td>
      <td align="center" width="50%">
        <strong>Live Lyrics Focus</strong><br/><br/>
        <img src="imgs/Screenshot%202026-12-03%20221701.png" alt="Android Live Lyrics Focus" width="280" />
      </td>
    </tr>
  </table>
</div>

---

## ✨ Features

- **Real-Time 3D Spatial Audio (dearVR-Inspired Stage)**:
  - Interactive Light, Dark & Accent-aware 2D/3D acoustic positioning radar (`X/Z` Top, `X/Y` Front, `Z/Y` Side) with smooth Woodworth ITD, ILD head-shadowing, elevation pinna cues, and live `X / Y / Z` coordinate readouts.
  - Integrated **3D Room Reverb** & early spatial reflections coupled with `Distance` (`0.5m–12.0m`), `Occlusion`, `Clarity`, and `Reflections`, plus presets (`Center`, `Stage Front`, `Behind`, `Overhead`, `Left`, `Right`) and **8D Orbit** auto-panning.
- **Real-Time Studio Audio FX & Equalizer**:
  - **Playback Speed (`0.50x–2.00x`)** with **Preserve Original Pitch** toggle and one-tap **Slowed + Reverb**.
  - **Studio Reverb (`Room`, `Hall`, `Plate`, `Cathedral`)** with adjustable Mix, Room Size, and Warmth running smoothly with zero audio stutter on both Desktop & Android.
  - **5-Band Audio Equalizer & Bass Boost** with curated presets (`Flat`, `Bass Boost`, `Pop`, `Rock`, `Lo-Fi`, `Vocal`, `Electronic`, `Classical`).
- **Modern Touch & Theme-Adaptive Player UI**:
  - Pixel-aligned **YouTube-style preloaded buffer bar** alongside smooth seek scrubbing (`Desktop` & `Android`).
  - Full Light & Dark theme compatibility (including Canvas scrims, Effects cards, 3D radar, and touch-sized sliders/buttons).
  - Swipe-based mobile Now Playing tab transitions (**Player ↔ Lyrics ↔ Up Next ↔ Effects**).
- **Keyless Online Streaming & Dynamic Up Next**: Stream high-quality tracks without logins or API keys, backed by automatic **Up Next** queue synchronization and pre-fetching.
- **Desktop Adaptive Ambient Mode**: Real-time whole-page and bottom-miniplayer ambient color adaptation extracted directly from track artwork.
- **Synced Karaoke Lyrics**: Time-synced lyrics powered by LRCLIB with smooth auto-scroll and tap-to-seek.
- **Offline Download Manager & Local Library**: Save audio directly to shared storage (`Music/SoundWeaver`) and scan local `.mp3`, `.flac`, `.m4a`, `.aac`, `.ogg`, `.opus`, `.wav`, and `.wma` libraries.
- **Developer Profile & Branding**: Dedicated **About Developer** page (`Lord Sattu`, [`https://github.com/Lord-Sattu/SoundWeaver`](https://github.com/Lord-Sattu/SoundWeaver)) with Light/Dark theme presets and adaptive launcher icons.
- **SQLite Persistence**: Library, liked tracks, playlists, playback history, and FX/app preferences stored in `soundweaver.db`.

---

## 📦 Build & Automated Releases

- **Windows Desktop Installer (< 100 MB)**: Audio-only pruned LibVLC + ReadyToRun self-contained publish compressed with Inno Setup `lzma2/ultra64` (`SoundWeaver-Installer-1.0.1.exe`, ~55.5 MiB).
- **GitHub Actions CI/CD**: Every push to `master` / `main` (or `v*` tag push) runs unit tests (`dotnet test`), builds & packages **`SoundWeaver-Installer-1.0.1.exe`** and **`SoundWeaver.apk`**, and publishes them to **[GitHub Releases](https://github.com/Lord-Sattu/SoundWeaver/releases)**.
