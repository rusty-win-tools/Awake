<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Awake: Keep your PC awake for just as long as you need"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Awake</h1>
<p align="center">
  <a href="https://github.com/rusty-win-tools/Awake/actions/workflows/windows.yml"><img src="https://github.com/rusty-win-tools/Awake/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI and release"></a>
  <a href="https://github.com/rusty-win-tools/Awake/actions/workflows/security.yml"><img src="https://github.com/rusty-win-tools/Awake/actions/workflows/security.yml/badge.svg?branch=main" alt="Repository security"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>
<p align="center"><a href="#windows-downloads">Install</a> &middot; <a href="#start-a-session">Start a session</a> &middot; <a href="#keyboard-shortcuts">Shortcuts</a> &middot; <a href="#privacy-and-limits">Privacy</a> &middot; <a href="#build-from-source">Build</a> &middot; <a href="https://github.com/rusty-win-tools/Awake/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Keep a Windows PC awake for a presentation, download or long-running job. Awake asks Windows to postpone **idle** sleep only when you start a session. It does not change power plans, send fake input, unlock the PC or install a service.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/Awake/releases/latest/download/Awake-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/Awake/releases/latest/download/Awake-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/Awake/releases/latest/download/Awake-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/Awake/releases/latest/download/Awake-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Awake** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the **entire ZIP** into a new folder and run `Awake.exe`. Keep `rusty-awake-engine.exe`, the runtime, resources and subfolders together.

Both formats contain the WinUI 3 app, its local Rust engine, .NET and the Windows App SDK.
`Awake.exe` alone is not a portable copy. To check the download in PowerShell, run
`Get-FileHash .\Awake-windows-x64.msi -Algorithm SHA256`, replacing the filename with your MSI or ZIP.
Compare the hash with the entry in [SHA256SUMS.txt](https://github.com/rusty-win-tools/Awake/releases/latest/download/SHA256SUMS.txt) from the same release.

Use Windows 10 or 11. If the app is already running, use its taskbar button.

## Start a session

1. Choose **PC only** to allow normal display sleep, or **PC + screen** to request that the display stay on as well.
2. Select **Timer** and a preset or enter 1–1440 whole minutes. **Until time** uses the next occurrence of a local 24-hour time (`HH:MM`); check the date in the preview. **No timer** runs until you stop, exit or meet a stop condition.
3. Optionally use **Choose app** to stop when one specific process exits. Filter by executable name or PID. If an app uses multiple processes, pick the one doing the work. Closing a window may leave that process running; a restart counts as an exit.
4. Choose a battery rule. By default the session stops at **20% or less on battery**, not while plugged in. You can change the threshold, require external power or turn the rule off. A rule also blocks or ends the session if Windows can't verify the status it needs.
5. Click **Start session**. The first stop condition wins. You can minimize Awake, change the screen request, or add 15 minutes to a timer up to 24 hours total. **Stop now** or closing Awake releases the request; it doesn't force the PC to sleep. **Recent** shows the last 20 completed sessions and why they ended.

## Keyboard shortcuts

| Shortcut in Awake | Action |
| --- | --- |
| Ctrl+Enter | Start on the Session page |
| Ctrl+. | Stop from any page |
| Ctrl+E | Extend a timer by 15 minutes |
| Ctrl+F / F5 | Search / refresh the process picker |
| Ctrl+B | Toggle the sidebar |

## Privacy and limits

Awake works offline. It reads Windows power status and, when you open the picker, checks accessible processes in your Windows session by name, PID and creation time. Protected processes may be unavailable. Selections and session history stay in memory. `%LOCALAPPDATA%\Rusty\Awake.WinUI` holds appearance preferences, optional update settings and results, and a single-instance lock. No account, telemetry or network access is required.

Awake uses the documented `PowerCreateRequest`, `PowerSetRequest` and `PowerClearRequest` APIs with a process-owned handle. An active request is not a guarantee: manual sleep, locking, screen savers, lid actions, critical battery, policy and Modern Standby restrictions still apply. While running, a worker checks battery and process conditions about once a second even when minimized. Timers use elapsed time; a clock adjustment can shorten but never extend an **Until time** session. A skipped daylight-saving time is rejected. The app never automatically starts or restores a session.

## App updates

**App updates > Check for updates** compares this copy with the latest stable release on GitHub.
Turn on **Check automatically** for daily checks while the app is open and an in-app notice for each new version.
Checks are optional and off by default. They request only this app's public release address, never upload
your files or install anything. Check preferences and results are saved locally.

## Worksets and offline guide

Open **Worksets** from the sidebar or press **Ctrl+Alt+J**. Search page names,
saved worksets and the built-in guide. Press Enter to open the first matching page.
Choose **Build**, add pages in the order you use them, rearrange the steps and
save a named workset. Reopen it under **Saved** and choose a step to go there.
Press **Ctrl+Alt+J** again to pick up at the next step. A step changes the view;
it never automatically runs a command. Up to 24 worksets are stored locally in
`worksets.txt` alongside appearance settings.

## WinUI 3 and local builds

The Windows downloads use WinUI 3 and a local Rust engine. Settings and
Worksets live in `%LOCALAPPDATA%\Rusty\Awake.WinUI`, separate from the classic app.

For a framework-dependent build, use the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyAwake.csproj -c Release -r win-x64 -p:Platform=x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `Awake.exe` in the build output. Keep `rusty-awake-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

For a self-contained build, run `.\release.ps1` from the repository root.
It checks the Rust engine, publishes the WinUI project and verifies the ZIP
under `dist`. The root Cargo project also contains the classic interface.
GitHub Actions builds x64 and ARM64, checks the installers against the ZIPs,
and publishes both formats and checksums only for the PR merge at the tip of `main`.

## Build from source

Use current stable Rust with the MSVC toolchain, Visual Studio C++ Build Tools and a Windows SDK (including `rc.exe`). Install the matching Rust target and MSVC libraries for a cross-build. From PowerShell at the repository root:

```powershell
cargo test --locked
.\release.ps1
# Or select the target explicitly:
.\release.ps1 -Architecture arm64
```

The tests simulate power requests, process exits, clock changes and battery events. They don't acquire a Windows power hold. Release output goes to `dist`.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 10 SDK:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks every installed file against the ZIP before writing
the MSI to `dist`.
