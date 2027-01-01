# Third-Party Software & Dependency Notices

**JustDownIt** is licensed under the **Apache License, Version 2.0** (see [LICENSE](LICENSE) and [NOTICE](NOTICE)).

## 1. External Tools NOT Bundled in Releases

To respect upstream licenses and multimedia codec rules, **JustDownIt release packages do NOT bundle `yt-dlp` or `FFmpeg` binaries**. When a user explicitly requests them from **Settings → Engine & Customization** (or installs them on their system `PATH`), they are downloaded directly from official upstream releases and remain governed by their own licenses:

- **yt-dlp** (`https://github.com/yt-dlp/yt-dlp`) — The Unlicense (Public Domain)
- **FFmpeg** (`https://ffmpeg.org`) — LGPL v2.1+ / GPL v2+ depending on the upstream build configuration

## 2. Design Attribution

- **Prism Download Manager** (`https://github.com/FortoGraphy/prism-download-manager`) — MIT License, Copyright (c) 2026 Jan Sechovec and Prism contributors. Inspired the 2-pass target-size compression planner (`PlanShrink`) in `JustDownIt.Core.Media.MediaConverterService`.

## 3. .NET / NuGet Dependencies

JustDownIt uses the following open-source NuGet packages:

- **WPF-UI** & **WPF-UI.Tray** (MIT License) — Modern Fluent Design WPF controls & system tray integration
- **CommunityToolkit.Mvvm** & **CommunityToolkit.WinUI.Notifications** (MIT License) — MVVM helpers & Windows toast notifications
- **FluentFTP** (MIT License) — FTP / FTPS client library
- **MonoTorrent** (MIT License) — BitTorrent & Magnet protocol engine
- **SharpCompress** (MIT License) — Safe `.zip`, `.rar`, and `.7z` archive extraction
- **SSH.NET** (MIT License) — SFTP protocol support
- **Dapper** (Apache License 2.0) — Micro-ORM for SQLite persistence
- **Microsoft.Data.Sqlite** (MIT License) — Local SQLite WAL database driver
- **Serilog**, **Serilog.Extensions.Logging**, **Serilog.Sinks.File** (Apache License 2.0) — Structured daily rolling activity logs
- **Microsoft.Extensions.DependencyInjection**, **Microsoft.Extensions.Logging.Abstractions**, **Microsoft.Win32.SystemEvents**, **System.Security.Cryptography.ProtectedData** (MIT License) — .NET 8 runtime & Windows platform integration

## 4. Trademarks

All product names, browser names, operating system names, and visual references mentioned for compatibility or OS themes (e.g., Windows, macOS, Linux, Chrome, Edge, Firefox, Brave, Vivaldi, Discord, WhatsApp, etc.) are trademarks of their respective owners. JustDownIt is an independent open-source project and is not affiliated with, endorsed by, or sponsored by any of those entities.
