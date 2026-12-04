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

## 📸 Screenshots & Showcase

### 1. Home Dashboard & Dynamic Discovery
Stream curated mixes, real-time charts, and genre/language recommendations with pull-to-refresh discovery and zero startup lag.

<div align="center">
  <img src="imgs/Screenshot%202026-11-29%20135319.png" alt="Home Dashboard" width="900" />
</div>

---

### 2. YouTube-Style Adaptive Ambient Mode & Synced Lyrics
On Windows Desktop, **Now Playing** and the bottom miniplayer adapt across the entire viewport to each track's artwork palette and blurred glow—paired with live word-for-word synced lyrics (`LRCLIB`) and dynamic per-track **Up Next** synchronization. On Android, Now Playing features **Full-Bleed Canvas Art** and **Live Lyrics Focus**.

<div align="center">
  <img src="imgs/Screenshot%202026-11-29%20135413.png" alt="Now Playing & Synced Lyrics" width="900" />
</div>

---

### 3. Universal Search Engine
Lightning-fast multi-source search across curated online catalogs and local files with source tags and instant playback.

<div align="center">
  <img src="imgs/universal%20search.png" alt="Universal Search" width="900" />
</div>

---

### 4. Offline Downloads & Library Manager
Download any song in high quality for offline listening into a shared `Music/SoundWeaver` folder with active progress tracking, album art, and offline playback.

<div align="center">
  <img src="imgs/Screenshot%202026-11-29%20135558.png" alt="Offline Downloads & Library" width="900" />
</div>

---

### 5. Adaptive Themes & Launcher Icon Presets
Switch between System, Dark, and Light modes plus **Adaptive**, **Circle**, **Square**, and **Rounded Square** icon presets directly from Settings.

<div align="center">
  <img src="imgs/Screenshot%202026-11-29%20101050.png" alt="Light Theme Interface" width="900" />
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
