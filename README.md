# Wiwimessage

A lightweight, zero-dependency Windows 11 desktop widget and tray app that streams real-time messages from any [ntfy](https://ntfy.sh/) server and displays them right on your desktop wallpaper.

## Features

- **Always-visible desktop card**: Borderless, translucent rounded card pinned behind normal windows (hidden from Taskbar and `Alt+Tab`, never steals focus on click), draggable and lockable with multi-DPI screen-bounds clamping.
- **Real-time `ntfy` streaming**: Subscribes to `/json?since=latest` with optional Bearer token authentication, a 90-second keepalive watchdog, and automatic reconnect on network changes or wake from sleep.
- **Windows notifications & notifications-only mode**: Fires native Windows notifications whenever a new message arrives, with an option to hide the desktop widget completely and run as a tray-only notifier.
- **Deep customization**:
  - Quick color presets (*Frosted Dark*, *Frosted Light*, *Rose*, *Matcha*, *Ocean*, *Lavender*) plus custom Background, Text, and Border color pickers (`#RRGGBB` or Windows color dialog).
  - Full theme-matched Settings window (including Windows 11 colored title bar and custom themed dropdowns).
  - Adjustable opacity, corner radius, card width, card padding, border/drop-shadow toggles, font family (system fonts), font size, weight, italic, and text alignment.
  - Individual visibility toggles for the connection dot, widget title, lock badge, and timestamp (with a one-click **Message Only** mode).
- **Secure local config**: Settings are stored in `%AppData%\Wiwimessage\config.json` with your Bearer token encrypted per-user at rest via Windows DPAPI.
- **Optional Start with Windows**: Toggleable directly from Settings or the system tray menu.

## Requirements

- Windows 10/11
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) (to build from source)

## Build & Run

```powershell
dotnet build WiwiWidget/WiwiWidget.csproj -c Release
```

Launch the compiled executable at:

```text
WiwiWidget\bin\Release\net9.0-windows\Wiwimessage.exe
```

On first launch, **Settings** opens automatically so you can enter your `ntfy` Server URL (defaults to `https://ntfy.sh`), Topic, and optional Access Token, then click **Test Connection** and **Save**.

- **Left-click** the system tray icon to open **Settings**.
- **Right-click** the system tray icon for quick actions (**Settings**, **Refresh**, **Copy Last Message**, **Show Desktop Widget**, **Mute Notifications**, **Lock Position**, **Reset Position**, **Quit**).

## Publish a Single-File `.exe` (for GitHub Releases)

To package **Wiwimessage** as a single standalone `.exe` (requires .NET 9 Desktop Runtime on the target machine):

```powershell
dotnet publish WiwiWidget/WiwiWidget.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

For a fully self-contained single-file `.exe` (no .NET runtime required on the target machine):

```powershell
dotnet publish WiwiWidget/WiwiWidget.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

The standalone executable will be output to `WiwiWidget\bin\Release\net9.0-windows\win-x64\publish\Wiwimessage.exe`.

## License

MIT — see [LICENSE](LICENSE).
