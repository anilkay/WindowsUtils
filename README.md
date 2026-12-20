# WindowsUtils

A Windows Forms app (.NET 11) that bundles small, handy Windows utilities in a single window with sidebar navigation. Reusable logic (hashing, file scanning, formatting, logging) lives in the `WindowsUtils.Core` class library, usable from any .NET app.

The UI follows the Windows 11 look: it switches between light and dark with your Windows setting and uses your Windows accent color.

## Download

Get `WindowsUtils-<version>-win-x64.zip` (or `-win-arm64.zip` for ARM PCs such as Snapdragon laptops) from the [latest release](https://github.com/anilkay/WindowsUtils/releases/latest) (currently [v0.0.9](https://github.com/anilkay/WindowsUtils/releases/tag/v0.0.9)), unzip it and run `WindowsUtils.exe`. It is a self-contained single file, so no .NET install is needed.

New releases are built by GitHub Actions whenever a `v*` tag is pushed. To cut one, run `.\release.ps1 0.0.2` on an up-to-date, clean `main` (add `-WhatIf` to only run the checks).

## Screenshots

| Light | Dark |
| --- | --- |
| ![Largest Files, light theme](docs/screenshots/largest-files-light.png) | ![Largest Files, dark theme](docs/screenshots/largest-files-dark.png) |
| ![File Hash Calculator, light theme](docs/screenshots/file-hash-light.png) | ![Disk Info, dark theme](docs/screenshots/disk-info-dark.png) |

## Utilities

| Utility | What it does |
| --- | --- |
| **System Information** | OS, CPU, RAM usage, uptime, screen resolution, PowerShell versions, WSL2 |
| **Update History** | Windows Update history with KB numbers; failed installs highlighted with their error code |
| **Event Log Summary** | Recent critical/error/warning events in the System and Application logs, grouped by source with the latest message |
| **Disk Info** | All drives with total/free space; highlights drives under 10% free |
| **Disk Health** | Physical disk health status, SMART failure prediction and reliability counters (temperature, wear, power-on hours, uncorrected errors; counters need Administrator) |
| **Network Info** | Adapters, IPs, MAC addresses + built-in ping tool |
| **TCP Traceroute** | Trace the network path to a host over TCP, hop by hop (needs Administrator) |
| **Firewall Ports** | TCP/UDP ports opened by enabled inbound Windows Firewall rules |
| **Open Ports** | Listening TCP/UDP ports and active connections with the owning process, like `netstat -ano` |
| **File Locks** | Processes that have a selected file open (Windows Restart Manager), with PID, service and application name; read-only |
| **Hosts and DNS** | View and edit the Windows hosts file (backup before saving, needs Administrator), filter and flush the DNS client cache, and resolve host names |
| **File Hash Calculator** | MD5 / SHA-1 / SHA-256 / SHA-512 with hash verification |
| **Environment Variables** | Browse User / Machine / Process variables |
| **Battery and Power** | Charge, charging state, battery health (full vs design capacity), cycle count and the active power plan |
| **Installed Programs** | Installed programs with version, publisher, size and install date; sort by any column, filter by name |
| **Startup Programs** | Programs registered to start with Windows (registry Run keys) |
| **Local Users** | Local user accounts and their status; add or delete accounts (needs Administrator) |
| **Folder Size Analyzer** | Sizes of everything inside a folder, sorted largest first |
| **Largest Files** | Scans drives/folders for the top 100 largest files; open in Explorer or delete to Recycle Bin |
| **Temp Cleaner** | Sizes of temp, Windows Update download cache (needs Administrator; left out while an update restart is pending), browser/thumbnail cache, error report and crash dump folders; cleans the ones you tick after a confirmation (files older than 24 h only) |
| **Build Cleaner** | Finds `bin` and `obj` folders next to .NET project files under your repos (default `%USERPROFILE%\source\repos`); deletes the ones you tick after a confirmation |
| **Dev Cache Cleaner** | Sizes of developer package caches (NuGet, npm, pnpm, Yarn, pip, uv, Poetry, Cargo, Go, Gradle, Composer, Pub); cleans the ones you tick after a confirmation |
| **AI Chat** | Chat with an AI agent that can inspect this PC via read-only tools (needs an API key) |

## Language

The app is in English and Turkish. It follows the Windows display language by default; pick another one at the bottom of the sidebar (the app restarts to apply it). AI Chat tool output and the `wutils` CLI stay English.

## Requirements

- Windows
- [.NET 11 SDK](https://dotnet.microsoft.com/download) to build from source (not needed for the [release download](#download))

## Logging

The app logs with the standard `Microsoft.Extensions.Logging` (`ILogger` / `ILoggerFactory`) to a daily rolling file at `%AppData%\WindowsUtils\logs\windowsutils-yyyyMMdd.log`. Startup, shutdown, unhandled exceptions, AI Chat and the MCP server are logged. The minimum level defaults to `Information` and can be changed in `Program.ConfigureLogging()`. Log files older than 7 days are deleted automatically.

## Build & run

```powershell
dotnet build
dotnet run --project WindowsUtils
```

## CLI

A command-line interface (`wutils`) exposes the same read-only PC tools as a set of subcommands — handy for scripts and terminals.

```powershell
dotnet run --project WindowsUtils.Cli -- system
dotnet run --project WindowsUtils.Cli -- hash C:\path\to\file.iso SHA-256
dotnet run --project WindowsUtils.Cli -- largest C:\Temp 20
```

Run `wutils help` to list every command. All commands are read-only; nothing is changed.

## Single-file build

Both options produce one `WindowsUtils.exe` in `WindowsUtils\bin\Release\net11.0-windows\win-x64\publish\`. For ARM64 Windows, use `-r win-arm64` instead (the output folder changes to match).

### Option A: Self-contained (~50 MB, recommended)

Includes the .NET runtime, so the target machine needs **nothing** else installed.

```powershell
dotnet publish WindowsUtils -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true
```

### Option B: Framework-dependent (~0.2 MB)

Much smaller, but the target machine must already have the [.NET 11 runtime](https://dotnet.microsoft.com/download) installed.

```powershell
dotnet publish WindowsUtils -c Release -r win-x64 --self-contained=false `
    -p:PublishSingleFile=true
```

> **Note on trimming:** .NET trimming (`PublishTrimmed`) is currently **not supported** for Windows Forms apps; the SDK blocks it with `NETSDK1175`. This is why the self-contained build still bundles the full runtime.

## Project structure

```
WindowsUtils.Core/       # reusable class library (net11.0): hashing, scanning, logging
├── Hashing/FileHasher.cs # file hashing + verification
├── ByteFormatter.cs      # human-readable byte sizes
├── Logging/AppLog.cs     # process-wide logger accessor + %AppData%\WindowsUtils\logs path
├── Logging/FileLoggerProvider.cs # ILoggerProvider that writes a daily rolling log file
└── IO/FileScanner.cs     # top-N largest files, directory sizes
WindowsUtils.AI/         # AI chat logic (net11.0): agent session, PC tools, settings, credentials
├── ChatSession.cs        # agent creation, streaming, reasoning-effort handling
├── PcTools.cs            # read-only PC inspection tools for the agent
├── ChatSettingsStore.cs  # persisted endpoint/model settings
└── CredentialStore.cs    # API key in Windows Credential Manager
WindowsUtils.Cli/         # console CLI (net11.0, "wutils"): read-only tools as subcommands
└── Program.cs            # command table, help, arg parsing; wraps PcTools
WindowsUtils/            # WinForms app (net11.0-windows)
├── Program.cs            # entry point
├── MainForm.cs           # shell: sidebar navigation + content host
├── Theme.cs              # Windows 11 style colors, fonts, light/dark mode, accent color
└── Utilities/
    ├── UtilityControl.cs # base class with shared grid/format helpers
    └── *Control.cs       # one self-contained UserControl per utility
```

Adding a new utility = one new file in `Utilities/` + one line in `MainForm.Utilities`. See [AGENTS.md](AGENTS.md) for conventions and gotchas.

Error handling follows Railway Oriented Programming with [FluentResults](https://github.com/altmann/FluentResults): code that can fail in an expected way returns `Result`/`Result<T>`, steps are chained with `Bind`/`Map`, and only the UI, the AI tool layer (`PcTools.Run`) and the CLI turn the outcome into text. New code is written the same way; the rules are in [AGENTS.md](AGENTS.md#error-handling-railway-oriented-programming).
