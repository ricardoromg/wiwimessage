<div align="center">
  <img src="WiwiWidget/Assets/logo.png" alt="Wiwimessage logo" width="112" />
  <h1>Wiwimessage</h1>
  <p>A lightweight, zero-dependency Windows desktop widget and tray notifier that streams real-time messages from any <a href="https://ntfy.sh/">ntfy</a> server right onto your desktop wallpaper.</p>

  <p>
    <a href="https://github.com/ricardoromg/wiwimessage/releases/latest">
      <img src="https://img.shields.io/github/v/release/ricardoromg/wiwimessage?style=for-the-badge&label=Download%20Latest%20Release&color=2563EB" alt="Download Latest Release" />
    </a>
    <img src="https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4?style=for-the-badge&logo=windows&logoColor=white" alt="Windows 10 / 11" />
    <a href="LICENSE">
      <img src="https://img.shields.io/badge/License-MIT-22C55E?style=for-the-badge" alt="MIT License" />
    </a>
  </p>
</div>

> [!TIP]
> **Ready to try it?** Grab `Wiwimessage-standalone.exe` (or `Wiwimessage-lite.exe` if you already have the .NET 9 Desktop Runtime) from the **[Latest Release](https://github.com/ricardoromg/wiwimessage/releases/latest)** — no installation required.

---

## Features

- **Always-visible desktop widget** — Borderless, translucent rounded widget pinned behind normal windows (hidden from the Taskbar and `Alt+Tab`, never steals focus on click), draggable and lockable with multi-DPI screen-bounds clamping.
- **Real-time `ntfy` streaming** — Subscribes to `/json?since=latest` with optional Bearer token authentication, a 90-second keepalive watchdog, and automatic reconnect on network changes or wake from sleep.
- **Flexible display modes** — Use both the desktop widget and Windows notifications, run **widget-only** (mute notifications), or run **notifications-only** (hide the desktop widget completely and keep it in the system tray).
- **Deep visual customization** —
  - 6 quick color presets (*Frosted Dark*, *Frosted Light*, *Rose*, *Matcha*, *Ocean*, *Lavender*) plus custom Background, Text, and Border color pickers (`#RRGGBB` or Windows color dialog).
  - Live preview rendered directly over your **actual Windows desktop wallpaper**.
  - Theme-matched Settings panel, Windows 11 colored title bar, themed dropdowns, and modern rounded tray menu.
  - Adjustable opacity, corner radius, widget width, widget padding, border/drop-shadow toggles, system font family, font size, weight, italic, and text alignment.
  - Individual visibility toggles for the connection dot, widget title, lock badge, and timestamp — plus a one-click **Message Only** mode.
- **Secure local configuration** — Stored in `%AppData%\Wiwimessage\config.json` with your Bearer token encrypted per-user at rest via Windows DPAPI.
- **Optional Start with Windows** — Toggleable in **Settings → Notifications & Behavior**.

---

## Quick Start

1. Download `Wiwimessage-standalone.exe` (recommended) or `Wiwimessage-lite.exe` from the [Latest Release](https://github.com/ricardoromg/wiwimessage/releases/latest) and run it.
2. On first launch, **Settings** opens automatically:
   - Enter your `ntfy` **Server URL** (defaults to `https://ntfy.sh`), **Topic**, and optional **Access Token**.
   - Click **Test Connection** to verify, customize the look in **Appearance** and **Text & Layout**, and click **Save**.
3. Drag the widget anywhere on your desktop, then lock it in place when you're happy with the position.

### Controls

- **Left-click** the system tray icon to open **Settings**.
- **Right-click** the system tray icon for quick actions (**Settings**, **Refresh Now**, **Copy Last Message**, **Show Desktop Widget**, **Mute Notifications**, **Lock Position**, **Reset Position**, **Quit**).
- **Right-click** the desktop widget for the same quick actions.

---

## Build from Source

### Requirements

- Windows 10 or 11
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)

### Local Commit-Stamped Build (Recommended for Testing)

Run `.\build.ps1` from the repository root to create a single-file `builds\Wiwimessage-<commit>.exe` stamped with the current version and 7-character Git commit hash (without overwriting previous builds):

```powershell
.\build.ps1
```

### Build

```powershell
dotnet build WiwiWidget/WiwiWidget.csproj -c Release
```

The compiled executable is output to `WiwiWidget\bin\Release\net9.0-windows10.0.19041.0\Wiwimessage.exe`.

### Publish a Single-File `.exe`

Framework-dependent (smaller build, requires .NET 9 Desktop Runtime):

```powershell
dotnet publish WiwiWidget/WiwiWidget.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

Self-contained (no .NET runtime required on the target PC):

```powershell
dotnet publish WiwiWidget/WiwiWidget.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

Output path: `WiwiWidget\bin\Release\net9.0-windows10.0.19041.0\win-x64\publish\Wiwimessage.exe`.

---

> [!NOTE]
> **AI Notice:** This project was built with AI assistance. It is tested and actively used, and provided as-is — feel free to inspect the code, open issues, or submit PRs!

## License

MIT — see [LICENSE](LICENSE).
