<div align="center">

<img src="imgs/logo.png" alt="TantiTunes Logo" width="130" height="130" />

# TantiTunes

**A sleek, keyless, cross-platform music streaming and offline player built with .NET 11 and Avalonia UI 12 for Windows & Android.**

[![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia%20UI-12.2-7B42BC?logo=avalonia&logoColor=white)](https://avaloniaui.net/)
[![LibVLC](https://img.shields.io/badge/Audio%20Engine-LibVLC%203.x-E55302?logo=vlc&logoColor=white)](https://www.videolan.org/vlc/)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20Android-0078D4)](https://github.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

</div>

---

## 🌟 Overview

**TantiTunes** delivers a Spotify-inspired, ad-free music listening experience with zero accounts, zero API keys, and zero subscriptions required. Powered by a decoupled plugin architecture inspired by Spotube, TantiTunes aggregates open metadata catalogs with high-bitrate audio stream resolvers and hardware-accelerated playback.

Available as a native Windows desktop app (`TantiTunes.exe`) with embedded app icon, and as a signed Android package (`TantiTunes.apk`).

---

## 📸 Screenshots & Showcase

### 1. Home Dashboard & Dynamic Discovery
Stream curated mixes, browse trending music, access quick picks, and resume recently played tracks with zero startup lag.

<div align="center">
  <img src="imgs/Screenshot%202026-11-29%20135319.png" alt="Home Dashboard" width="900" />
</div>

---

### 2. Immersive Player & Spotify-Style Synced Lyrics
Enjoy an expansive fullscreen Now Playing view featuring realtime Gaussian acrylic blur, album art, stream format badges (OPUS 142+ kbps), and live word-for-word synced lyrics with tap-to-seek and auto-scrolling.

<div align="center">
  <img src="imgs/Screenshot%202026-11-29%20135413.png" alt="Now Playing & Synced Lyrics" width="900" />
</div>

---

### 3. Universal Search Engine
Lightning-fast multi-engine search across global online catalogs and local files with instant filters for All Sources, Online Catalog, and Local & Offline files.

<div align="center">
  <img src="imgs/universal%20search.png" alt="Universal Search" width="900" />
</div>

---

### 4. Offline Downloads & Library Manager
Download any song in high quality for offline listening. The built-in download manager handles concurrent queues, automatic ID3 tagging, and offline playback without an internet connection.

<div align="center">
  <img src="imgs/Screenshot%202026-11-29%20135558.png" alt="Offline Downloads & Library" width="900" />
</div>

---

### 5. Adaptive Glassmorphic Themes (Dark & Light)
Effortlessly toggle between Spotify Dark mode and clean Light mode with frosted glass and translucent acrylic styling.

<div align="center">
  <img src="imgs/Screenshot%202026-11-29%20101050.png" alt="Light Theme Interface" width="900" />
</div>

---

## ✨ Features

- **Keyless Online Streaming**: Stream high-quality tracks instantly without logging in, authenticating, or paying a subscription.
- **Synced Karaoke Lyrics**: Real-time karaoke lyrics powered by LRCLIB. Tap any lyric line to jump playback directly to that timestamp.
- **Offline Download Manager**: Save high-bitrate Opus / AAC / MP3 audio directly to your device with album art and ID3 metadata intact.
- **Local Music Player**: Scan local folders for `.mp3`, `.flac`, `.m4a`, `.aac`, `.ogg`, `.opus`, `.wav`, and `.wma` with embedded cover art.
- **Hardware-Accelerated Audio**: Powered by VideoLAN LibVLC for low-latency, glitch-free, gapless playback.
- **Touch & Gesture Compatible**: Full support for touch screens, swipe gestures, and responsive layouts across tablets, 2-in-1 laptops, and phones.
- **Audio Stream Switching**: Select between multiple audio source options (Opus 142 kbps, High, Medium, Piped, YouTube).
- **SQLite Database**: Persistent library, liked songs, playback history, and user settings stored locally in SQLite (`tantitunes.db`).
- **Native Desktop Branding**: Clean custom titlebar with embedded executable icon (`icon.ico`) for Windows taskbar and Alt+Tab.
- **Ahead-of-Time (AOT) Optimized APK**: Android APK bundled with ReadyToRun (R2R) native code and trimmed BCL assemblies for instant startup.


