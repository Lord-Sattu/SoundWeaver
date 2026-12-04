<div align="center">

<img src="imgs/logo.png" alt="SoundWeaver Logo" width="130" height="130" />

# SoundWeaver

**By Lord Sattu**

**A sleek, keyless, cross-platform music streaming and offline player built with .NET 11 and Avalonia UI 12 for Windows & Android.**

[![Version](https://img.shields.io/badge/Version-1.0.1-9366FF)](https://github.com/fluxx-wave/Tantify/releases)
[![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia%20UI-12.2-7B42BC?logo=avalonia&logoColor=white)](https://avaloniaui.net/)
[![LibVLC](https://img.shields.io/badge/Audio%20Engine-LibVLC%203.x-E55302?logo=vlc&logoColor=white)](https://www.videolan.org/vlc/)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20Android-0078D4)](https://github.com/fluxx-wave/Tantify/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

</div>

---

## 🌟 Overview

**SoundWeaver** (By **Lord Sattu**) delivers an ad-free, keyless music streaming and offline listening experience with zero accounts, zero API keys, and zero subscriptions required. Powered by a decoupled plugin architecture, SoundWeaver aggregates live music discovery catalogs with high-bitrate audio stream resolvers and hardware-accelerated playback.

Available from [GitHub Releases](https://github.com/fluxx-wave/Tantify/releases) as:
- **Windows Desktop Installer**: `SoundWeaver-Installer-1.0.1.exe` (and portable `SoundWeaver.exe`)
- **Android Package**: `SoundWeaver.apk` (adaptive launcher icon with **Circle**, **Square**, and **Rounded Square** presets)

---

## 🖥️ Windows Desktop Showcase

### 1. Home Dashboard & Adaptive Ambient Miniplayer
Stream curated mixes, recently played albums, and regional trending charts paired with a thumbnail-driven adaptive ambient bottom player bar.

<div align="center">
  <img src="imgs/Screenshot%202026-12-04%20230717.png" alt="SoundWeaver Desktop Home Dashboard" width="900" />
</div>

---

### 2. YouTube-Style Adaptive Ambient Now Playing & Live Lyrics
Whole-page adaptive ambient color extraction and Gaussian-blurred artwork bleed synchronized across the viewport with live `LRCLIB` synced lyrics, `Ambient On/Off` toggle, and per-song **Up Next Queue** synchronization.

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
        <strong>Universal Search & Source Tags</strong><br/><br/>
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

- **Keyless Online Streaming**: Stream high-quality tracks instantly without logging in, authenticating, or paying a subscription.
- **Desktop Adaptive Ambient Mode**: Real-time whole-page and bottom-miniplayer ambient color adaptation extracted directly from track thumbnails.
- **Dynamic Up Next Queue**: Automatically refreshes and synchronizes **Up Next** recommendations based on the currently playing song.
- **Synced Karaoke Lyrics**: Time-synced lyrics powered by LRCLIB with smooth auto-scroll and tap-to-seek.
- **Offline Download Manager**: Save AAC / M4A / Opus audio directly into shared device music storage (`Music/SoundWeaver`) with unified progress and offline discovery.
- **Local Music Player**: Scan local folders for `.mp3`, `.flac`, `.m4a`, `.aac`, `.ogg`, `.opus`, `.wav`, and `.wma` with length & size filters.
- **Adaptive Branding & Presets**: Adaptive Android launcher icon + selectable **Circle**, **Square**, and **Rounded Square** presets across Desktop & Android.
- **SQLite Persistence**: Local library, liked songs (`Favourite` playlist), playlists, playback history, and preferences stored in `soundweaver.db` (with automatic migration from older versions).

---

## 📦 Automated Releases

Every push to `master` / `main` (or `v*` tag push) runs GitHub Actions to:
1. Run the `.NET 11` test suite (`dotnet test`).
2. Publish the self-contained Windows Desktop app and compile **`SoundWeaver-Installer-1.0.1.exe`** (by **Lord Sattu**).
3. Publish the Android **`SoundWeaver.apk`**.
4. Upload both installers directly under **[GitHub Releases](https://github.com/fluxx-wave/Tantify/releases)**.
