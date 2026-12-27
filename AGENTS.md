# WindowsUtils

A Windows Forms app (.NET 11, `net11.0-windows`) that bundles small Windows utilities in one window with sidebar navigation.

## Build & run

```powershell
dotnet build                        # from repo root (solution dir)
dotnet run --project WindowsUtils   # run the app
```

NuGet packages live in `WindowsUtils.AI` (Microsoft Agent Framework: `Microsoft.Agents.AI`, `Microsoft.Agents.AI.OpenAI` + `OpenAI` + `Microsoft.Extensions.AI`; MCP server: `ModelContextProtocol.AspNetCore` + the `Microsoft.AspNetCore.App` framework reference). `WindowsUtils.Core` depends only on `FluentResults` (for `Result`/`Result<T>`, see "Error handling: Railway Oriented Programming"); every project gets FluentResults through Core (`ILogger` comes with the .NET 11 shared framework, so there is no `Microsoft.Extensions.Logging.Abstractions` reference; adding it back gives NU1510). The WinForms app references `Microsoft.Extensions.Logging` (for `LoggerFactory`).

**Runtime async** (.NET 11) is on for every project via `<Features>$(Features);runtime-async=on</Features>` in the root `Directory.Build.props`: async methods compile to runtime-async methods instead of state machines (async iterators and `async void` handlers/lambdas still get one). Delete that line to go back to the old behaviour.

## Structure

```
WindowsUtils.slnx
WindowsUtils.Core/       # class library (net11.0, no WinForms): reusable logic
├── Hashing/FileHasher.cs # file hashing (MD5/SHA-1/SHA-256/SHA-384/SHA-512) + verify; returns Result<T>
├── ByteFormatter.cs      # human-readable byte sizes
├── IO/FileScanner.cs     # safe file scanning: top-N largest files, folder contents, directory sizes
├── IO/DuplicateFinder.cs # duplicate files: group by size, then prefix hash, then SHA-256
├── IO/RecycleBin.cs      # send to Recycle Bin via shell, asks before permanent delete
├── IO/SafeCleanup.cs     # shared hardened deletion engine for fixed safe folders (root validation rejects protected/user-data folders and their parents, handle-based delete, optional read-only clear); used by TempCleaner and DevCacheCleaner
├── IO/TempCleaner.cs     # temp/cache cleanup over a fixed list of safe folders (incl. Windows Update download cache): measure, then delete files older than 24 h; Clean returns Result and deletes by handle
├── IO/DevCacheCleaner.cs # developer package cache folders (NuGet, npm, pnpm, Yarn, pip, uv, Poetry, Cargo, Go, Gradle, Composer, Pub); env overrides only when the folder name looks like that cache, else the default folder; measure and delete all cache files safely; returns Result
├── IO/BuildArtifactCleaner.cs # .NET bin/obj output folders next to project files: scan, then safe permanent delete (skips reparse points); Clean returns Result
├── IO/FileLocks.cs       # processes that have a file open via the Restart Manager (RmStartSession/RmRegisterResources/RmGetList); raw-byte parsing; returns Result
├── Net/NetworkInfo.cs    # network adapters + ping
├── Net/TcpTraceroute.cs  # TCP traceroute: TTL-stepped SYN probes + ICMP hop mapping (needs admin)
├── Net/FirewallRules.cs  # enabled inbound allow rules with TCP/UDP ports via HNetCfg.FwPolicy2 COM (read-only)
├── Net/OpenPorts.cs      # TCP/UDP listeners + connections with owning PID (iphlpapi GetExtendedTcp/UdpTable, IPv4+IPv6, read as raw bytes); returns Result
├── Net/SchannelProtocols.cs # SSL 3.0/TLS 1.0-1.3 client+server state from SCHANNEL\Protocols registry keys, else the OS-build default (read-only); returns Result
├── Net/TlsProbe.cs      # TLS handshake with host:port (SslStream, OS protocol defaults, no revocation check): version, cipher suite, certificate + chain; host validated, returns Result
├── Net/HostsFile.cs     # Windows hosts file: read and parse entries, save after a timestamped backup (needs Administrator); returns Result
├── Net/DnsTools.cs      # DNS client cache via WMI (MSFT_DNSClientCache), DnsFlushResolverCache and a resolve test through the OS resolver; returns Result
├── Logging/FileLoggerProvider.cs # ILoggerProvider writing to a daily rolling file under %AppData%\WindowsUtils\logs
├── Logging/AppLog.cs     # process-wide logger factory accessor (AppLog.Logger<T>()) + log directory
├── SystemInfo/InstalledPrograms.cs # installed programs from the Uninstall keys (HKLM 64/32-bit + HKCU), read-only
├── SystemInfo/StartupPrograms.cs # registry Run/RunOnce entries (read-only)
├── SystemInfo/LocalUsers.cs # local user accounts via netapi32 NetUserEnum (read-only)
├── SystemInfo/UserManagement.cs # create/delete local users via netapi32 (needs admin), as a Result railway with rollback; UI-only, not exposed to AI Chat
├── SystemInfo/RuntimeInstallation.cs # shared record + probe helpers (PATH search, link resolution, version sort) for the runtime detectors
├── SystemInfo/JavaDetector.cs # installed Java: JAVA_HOME, vendor registry keys, PATH; reads the "release" file
├── SystemInfo/PythonDetector.cs # installed Python: PATH (skips WindowsApps aliases), PEP 514 registry keys, Python install manager (%LOCALAPPDATA%\Python), pyenv-win
├── SystemInfo/NodeDetector.cs # installed Node.js: PATH, installer registry key, nvm-windows, Volta, fnm
├── SystemInfo/PowerShellDetector.cs # installed Windows PowerShell 5.1 (engine registry key) and PowerShell 7+ (PATH, Microsoft Store package registration, %ProgramFiles%\PowerShell)
├── SystemInfo/WslDetector.cs # WSL status from HKCU\...\Lxss: default version, distro names/versions, WSL2 kernel/package presence
├── SystemInfo/PowerReport.cs # battery (GetSystemPowerStatus + WMI root\wmi capacity/health/cycles) and active power plan (powrprof), read-only
├── SystemInfo/Wmi.cs     # read-only WQL query helper over the WbemScripting COM object (no System.Management package)
├── SystemInfo/WindowsUpdateHistory.cs # Windows Update history via Microsoft.Update.Session COM (QueryHistory); returns Result
├── SystemInfo/EventLogSummary.cs # System + Application critical/error/warning events grouped by source via wevtapi (EvtQuery/EvtRender XML/EvtFormatMessage); returns Result
├── SystemInfo/DiskHealth.cs # physical disk health: MSFT_PhysicalDisk + MSFT_StorageReliabilityCounter (Storage WMI) + SMART FailurePredictStatus; counters need admin; returns Result
├── SystemInfo/WindowsFeatures.cs # optional Windows features (Telnet, IIS, SMB1, Hyper-V, WSL, ...) via WMI COM, read-only
└── SystemInfo/NetFrameworkDetector.cs # installed .NET Framework: NDP\v4\Full Release DWORD (4.5-4.8.1) + legacy v3.5/v3.0/v2.0/v1.1 keys
WindowsUtils.AI/         # class library (net11.0, no WinForms): AI chat logic
├── ChatSession.cs        # agent creation, session, streaming, reasoning-effort retry
├── ChatSessionCache.cs   # reuses the chat session for unchanged options; resets the conversation
├── PcTools.cs            # tool registration, chat client and shared Result/path/output helpers
├── PcTools.System.cs     # system information, runtimes, processes, installed software, updates, events and disk health
├── PcTools.FileSystem.cs # drive/file scans, cleanup measurements, file locks, text reads and hashes
├── PcTools.Network.cs    # adapters, ping/traceroute, firewall/ports, hosts/DNS and TLS tools
├── PcTools.Environment.cs # read-only user/machine environment variable tools
├── ChatSettingsStore.cs  # endpoint/model persistence (%AppData%\WindowsUtils\chat.json); returns Result
├── CredentialStore.cs    # API key in Windows Credential Manager (advapi32), one entry per endpoint host; Save/Delete return Result
├── McpServerHost.cs      # local MCP server (streamable HTTP, loopback): agent as tool + PcTools as MCP tools
├── ReasoningEffortChatClient.cs # injects reasoning_effort into requests
└── ResponseTimeoutChatClient.cs # fails a model call with TimeoutException when the endpoint goes silent
WindowsUtils.Cli/         # console CLI (net11.0, assembly "wutils"), references AI: read-only tools as subcommands
└── Program.cs            # command table, help, arg parsing; wraps the public PcTools methods
WindowsUtils/            # WinForms app (net11.0-windows), references Core
├── Program.cs            # entry point, launches MainForm
├── MainForm.cs           # shell: owner-drawn sidebar nav + page header + content panel
├── Theme.cs              # Windows 11 style colors/fonts, light/dark, accent, button/grid styling
├── Localization/
│   ├── L.cs              # L.T(text) / L.F(format, args) / L.V(coreValue): UI text lookup, the English text is the key
│   ├── LanguageSettings.cs # saved UI language (%AppData%\WindowsUtils\settings.json), applied at startup; returns Result
│   ├── Strings.resx      # neutral (English), intentionally empty
│   └── Strings.tr.resx   # Turkish translations
└── Utilities/
    ├── UtilityControl.cs # abstract base for all utility screens (shared helpers)
    └── *Control.cs       # one self-contained UserControl per utility
```

Current utilities: System Information, Update History, Event Log Summary, Disk Info, Disk Health, Network Info, TCP Traceroute, Firewall Ports, Open Ports, File Locks, TLS Settings, Hosts and DNS, File Hash Calculator, Environment Variables, Battery and Power, Installed Programs, Startup Programs, Local Users, Folder Size Analyzer, Largest Files, Duplicate Files, Temp Cleaner, Build Cleaner, Dev Cache Cleaner, AI Chat. (Process Manager existed but was removed — do not re-add unless asked.)

## Conventions

- **UI is built in code, not Designer files.** Each utility is a single self-contained `.cs` file — no `.Designer.cs`, no `.resx`.
- **Navigation**: `MainForm.Utilities` is a `(string Name, string Icon, string Description, Func<UserControl> Factory)[]` tuple array (`Icon` is a Segoe Fluent Icons glyph such as `"\uE770"`; `Description` is shown under the page title). Controls are created lazily on first navigation, styled with `Theme.Apply`, and cached (state survives tab switches).
- **Theming**: `Theme.cs` holds the Windows 11 style palette (light/dark follows Windows via `Application.SetColorMode(SystemColorMode.System)`, accent from the Windows accent color) and fonts. Use `Theme.*` colors instead of `SystemColors`/named colors; mark a screen's main action button with `.AsAccent()`. Buttons are owner-painted by `Theme.Apply`, grids by `CreateGrid()`.
- **Docking order**: WinForms docks controls in reverse z-order. Add the `Dock=Fill` control **first**, then `Top`/`Bottom` panels, so panels dock correctly.
- **P/Invoke must be arm64-safe**: use `IntPtr`/`int`/`uint` parameters and avoid `[StructLayout]` structs whose size or packing could differ between x64 and arm64. Read native tables as bytes at documented offsets (`OpenPorts`) or ask for XML/strings (`EventLogSummary`). Prefer COM/WMI (`Wmi.Query`) when Windows offers it.
- **Reusable logic goes to Core**: UI-agnostic code (hashing, formatting, scanning) lives in `WindowsUtils.Core` (`net11.0`, no WinForms references) so console apps/services can reuse it. The WinForms project holds UI only.
- **AI logic goes to WindowsUtils.AI**: agent setup, session/streaming, tools, settings and credential storage live there. `ChatControl` is a thin UI shell that only calls `ChatSession` / `ChatSettingsStore` / `CredentialStore`.
- **Every screen is also an AI tool**: whatever a utility screen can show must also be available to AI Chat as a tool in `PcTools` (registered in `PcTools.CreateTools()`). Tools call the same Core logic as the screen, are read-only (no delete, write or registry changes; destructive actions stay in the UI behind a confirmation), pass model-chosen paths through `ResolveDirectory` / `ToLocalPath`, and cap their output. Long scans take a `CancellationToken` parameter (AIFunctionFactory binds it and hides it from the model).
- **Tools that return private data need the user's permission**: tools that return file contents or environment variable values (`ReadTextFile`, `GetEnvironmentVariable`) are registered as `new ApprovalRequiredAIFunction(...)`. `ChatSession.StreamResponseAsync` stops before running them and asks its `approveToolCall` callback (`ChatControl` shows a Yes/No box, default No, naming the file or variable and the endpoint host); without a callback they are declined. Listing tools (names, sizes) run without asking.
- **MCP server**: `PcTools.CreateTools()` is the single tool list (function + `NeedsApproval`/`OpenWorld` flags) used by both the chat agent and `McpServerHost` (started/stopped by a button on the AI Chat screen). The MCP path keeps the same approval rule via a gate that asks the `approveToolCall` callback (declines without one) and exposes the agent itself as `ask_windows_utils_agent` (`ChatSession.StreamResponseAsync` with one-shot sessions). It binds loopback only (`http://localhost:5199/mcp`, no silent port fallback), requires a per-start bearer token (`McpServerHost.Token`, shown with a ready `mcp.json` snippet — reconfigure clients after each restart), rejects browser requests whose `Host`/`Origin` is not the server's own loopback origin (403, DNS-rebinding guard), uses the streamable HTTP transport, and needs the ASP.NET Core runtime (comes with the SDK; machines with only the Desktop Runtime can't start the app). Tools are annotated `ReadOnly` + non-`Destructive`; the network tools and the agent are `OpenWorld`.

## Localization (Turkish + English)

- **Every user-visible UI string goes through `L`** (`WindowsUtils/Localization/L.cs`): `L.T("Refresh")` for plain text, `L.F("{0} programs, {1} reported size.", count, size)` instead of `$"..."` interpolation (keep whole sentences in one format string so word order can change), and `L.V(value)` for English values that come from Core (states, health, operation names; stored as `value:<English>` entries). The key is the English text, so a missing translation just shows English.
- **Add the Turkish text** to `Localization/Strings.tr.resx` for each new key (keep `{0}`/`{1:N0}` placeholders), then run `pwsh tools/Check-Translations.ps1`; it lists keys without a translation. Resource names are case-insensitive: two keys that differ only in case break the build with MSB3568.
- **Language**: `LanguageSettings.Apply()` (in `Program.Main`) sets `CultureInfo.DefaultThreadCurrentUICulture` from the picker at the bottom of the sidebar, or leaves the Windows display language. Only the UI culture changes; dates and numbers keep the Windows regional format. A change asks to restart the app.
- **Not translated on purpose**: AI Chat tool output (`PcTools`), the MCP server, the `wutils` CLI, Core `Result` error messages and log messages stay English: the model reads tool text, scripts parse CLI output, and logs are for us.

## Error handling: Railway Oriented Programming

**All new and changed code follows Railway Oriented Programming with [FluentResults](https://github.com/altmann/FluentResults)** (`Result`, `Result<T>`). Every step either stays on the success track or switches to the failure track; steps are chained with `Bind` (next step can fail) and `Map` (next step cannot fail), and the caller looks at the outcome once, at the end.

- **Expected failures are results, not exceptions.** Validation, "not found", access denied, a locked file, a Win32/netapi error code: return `Result.Fail("message")` (the message is shown to the user or model as-is, so word it for them). When the failure comes from a caught exception, keep it: `Result.Fail(new ExceptionalError(ex.Message, ex))`. Catch only the exceptions you expect (`IOException`, `UnauthorizedAccessException`, ...); bugs stay exceptions.
- **Cancellation is not a failure.** `OperationCanceledException` always propagates; never turn it into a `Result`.
- **Absence is a value, not a failure.** "Nothing saved yet" is `Result.Ok<T?>(null)` (`ChatSettingsStore.Load`) or a plain `null`/empty list; best-effort probes (runtime detectors, `Wmi.Query`, `FileScanner` with its `ScanError` list) keep their shape.
- **One exit per boundary.** UI code checks `result.IsFailed` and shows `result.Errors[0].Message`; `PcTools.Run`/`RunAsync` render a tool's `Result<string>` (an `ExceptionalError` reads `Error: ...`, other errors keep their exact wording) and catch any leftover exception; the CLI's `Respond` prints the text or writes the error to stderr with exit code 2.
- **Keep messages stable.** Converting existing code to a railway must not change the text the user, the model or a CLI script sees.
- **Not everywhere.** Pure computation, formatting and UI layout code stay plain; a `Result` there only adds noise.

## Adding a new utility

1. Create `Utilities/MyToolControl.cs : UtilityControl`, build UI in the constructor.
2. Add one line to `MainForm.Utilities`: `("My Tool", "\uE90F", "One-line description.", () => new MyToolControl()),`
3. Expose the same capability to AI Chat: add a read-only `[Description]` method to `PcTools` and one line in `PcTools.CreateTools()` (set `NeedsApproval` if it returns file contents, secrets or similar private data). Chat and the MCP server both pick it up automatically; also add a `wutils` subcommand for it in `WindowsUtils.Cli/Program.cs`. Write the method as a railway: `=> Run(() => RequireDirectory(dir).Bind(...).Map(Format))`; no `try`/`catch` of its own.
4. If the Core logic can fail in an expected way, give it a `Result`/`Result<T>` return (see below).

## Gotchas (learned the hard way)

- **DataGridView + deferred binding**: column auto-generation only happens once the control is parented to a form (gets a `BindingContext`). Since utility controls are constructed *before* being added to the content panel, never read `grid.Columns["X"]` in a constructor with auto-generated columns — it returns null (NRE). Instead set `AutoGenerateColumns = false` and add columns explicitly via `AddBoundColumn(...)` (sets `DataPropertyName`).
- **Unbound grids** (rows added manually) throw on header-click sorting — call `MakeUnsortable(grid)` after adding columns.
- **AIFunctionFactory marshals results to `JsonElement` by default** (Microsoft.Extensions.AI 10.x). Over MCP the SDK then serializes that JsonElement a second time, so text arrives quoted with `\n` escapes (`"line1\nline2"`) instead of plain text. Create agent/MCP functions via `PcTools.CreateFunction(...)`, which passes results through unchanged.
- **FluentResults `Bind` with an `async` lambda is ambiguous** (`Task` and `ValueTask` overloads both match, CS0121). Bind to a non-async lambda that calls an `async Task<Result<T>>` method instead (`RequireHost(host).Bind(h => PingAsync(h, ...))` in `PcTools`).
- **`Result` can clash with a member name**: a `Form` with a `Result` property (`AddUserWizardForm`) hides the FluentResults type; write `FluentResults.Result.Fail(...)` there.
- **Shared helpers**: UI grid helpers live in `UtilityControl` (`CreateGrid()`, `AddBoundColumn()`, `MakeUnsortable()`, `ReloadRows()`, `BuildTextFilter()`); reusable logic lives in Core (`ByteFormatter`, `FileHasher`, `FileScanner`). `UtilityControl.FormatBytes()` just delegates to Core.

## Patterns in use

- Long-running work (scanning, hashing, ping): hashing/scanning implementations live in Core with `CancellationToken` support; UI wraps them in `Task.Run` + `CancellationTokenSource` (cancel previous run before starting a new one) and reports via `Progress<T>`. Never block the UI thread.
- File enumeration: `EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = System | ReparsePoint }` — avoids access-denied crashes, junction loops, and OneDrive placeholder downloads.
- Top-N file selection: `PriorityQueue<T, long>` min-heap capped at N (constant memory).
- File deletion: `RecycleBin.SendToRecycleBin(path, owner)` (Core) after a Yes/No confirmation. It passes `FOF_WANTNUKEWARNING`, so files that cannot be recycled (too large, network/USB drive) prompt before permanent deletion; it returns false if the user keeps the file. Do **not** use `Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(..., UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin)`: it silently deletes such files permanently.
- Bulk deletion in folders other users can write to (Temp Cleaner, which may run elevated): never delete by path after a scan. A folder in the path can be swapped for a junction between the scan and the delete, turning an elevated run into "delete any file". `TempCleaner.DeleteIfOld` shows the pattern: open with `FILE_FLAG_OPEN_REPARSE_POINT`, check `GetFinalPathNameByHandle` is still inside the root, check the age on that handle, then delete through it (`SetFileInformationByHandle` + `FileDispositionInfo`).
- AI tool paths are untrusted (the model picks them): pass them through `PcTools.ToLocalPath` / `ResolveDirectory` before any file-system call. Only paths on known-local drives are allowed: UNC and device paths would make Windows send NTLM credentials to arbitrary hosts, and mapped network drives are rejected by the root's drive type (a subst drive reports itself as Fixed and cannot be told apart).
- Registry access: read-only, wrapped in try/catch (access denied is expected).
- Open file in Explorer: `Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{path}\"")` — always the full path, so a planted `explorer.exe` next to the app's exe cannot be started instead.

## Testing

No test project. Verify with `dotnet build` (must be 0 warnings/0 errors) and a manual launch of the app, navigating to the changed screen.
