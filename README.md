# Account Switcher Widget

A lightweight, pure-black matte Windows desktop widget for switching multiple accounts across **ChatGPT Classic**, **ChatGPT App (Codex)**, and **Google Antigravity** — pinned cleanly above your desktop wallpaper so it survives `Win+D` and stays out of your taskbar and `Alt+Tab`.

<p align="center">
  <img src="docs/screenshots/widget-full.png" alt="Account Switcher Widget — Pure-black matte claymorphism UI" width="440" />
</p>

---

## Features

- **3 Apps, One Widget**
  - **ChatGPT Classic** (MSIX desktop app profile swap)
  - **ChatGPT App / Codex** (Folder swap or optional side-by-side launch via `CODEX_ELECTRON_USER_DATA_PATH` + `CODEX_HOME`)
  - **Google Antigravity** (AppData profile + `~/.gemini` state + DPAPI-protected Windows Credential Manager swap, with an automatic guard that blocks switching while an `agy` CLI job is running)
- **Pure-Black Matte Claymorphism UI**
  - `#000000` OLED background with subtle matte bevels — zero glow, zero gradients, zero blur or drop shadows
  - Pinned just above the Windows desktop (`Progman`/`WorkerW`), below normal windows — survives `Win+D`, hidden from taskbar and `Alt+Tab`
  - **Compact 2-Column Mini-Cards Mode** for minimal footprint, plus `Ctrl+Alt+S` global **Quick-Peek**
- **Live Account Detection & Local Usage Bars**
  - Auto-detects the currently signed-in account and flags unrecognized accounts with a 1-click **Add & Save** banner
  - Displays flat **5h & 7d usage bars** and local reset times directly on each account card
- **Quota Cooldowns, Tags & Notes**
  - Mark accounts on **5h**, **24h**, or **7d** cooldowns with live countdown pills
  - Organize accounts with custom tags and notes
- **Conversation Viewer & Markdown Export**
  - Browse and export full-context conversations to clean Markdown from local Codex JSONL sessions and Antigravity SQLite stores
  - Built-in importer for official ChatGPT data export `.zip` / `conversations.json` archives
- **Encrypted `.acsw` Backups**
  - Export and restore account configurations and snapshots in a password-encrypted `.acsw` archive (AES-256-GCM + PBKDF2)
- **Optional Lock-Screen Status Wallpaper (Default OFF)**
  - Quietly renders your active account **display names only** (never raw email addresses) and 5h/7d usage bars onto a pure-black matte PNG and applies it via the non-admin WinRT `LockScreen.SetImageFileAsync` API
  - Automatically throttled (max once every 2 minutes), backs up your existing lock screen image before first apply, and restores it when turned off
- **Safety First**
  - Automatic pre-switch backup (keeps the last 5 backups) and atomic rollback if any file copy fails
  - Safe close-then-swap workflow with confirmation prompts

<p align="center">
  <img src="docs/screenshots/lockscreen-status.png" alt="Optional Lock-Screen Status Wallpaper preview" width="680" />
</p>

---

## Quick Start

### Option 1: Download the App (Recommended, No Install Needed)
The Release build is a **self-contained, single-file** `AccountSwitcher.exe` for Windows 10/11 x64. You do **not** need to install .NET.

1. **Download** `AccountSwitcher.exe` from the [**Releases**](https://github.com/hardikguptaofficialgit/account-switcher-widget/releases/latest) page. (Prefer a zip? `AccountSwitcher-win-x64.zip` contains the same single `AccountSwitcher.exe` plus this README and the license.)
2. **Run** `AccountSwitcher.exe` by double-clicking it. It can live in any folder.
3. **Set up your accounts:** the widget auto-detects the account you are currently signed in to. Sign in to each account in its app, then click **Save current** (or **+ Add** on the new-account banner) once per account to save its snapshot. After that, switching is 1 click.

**Windows SmartScreen:** the `.exe` is an unsigned open-source build, so Windows may show "Windows protected your PC" on first launch. Click **More info**, then **Run anyway**. You can also verify the download against `SHA256SUMS.txt` on the Releases page, or build from source.

**Handy options:** right-click the tray icon for **Start with Windows**, **Lock-screen status wallpaper**, and **Reset position**. Press `Ctrl+Alt+S` to quick-peek the widget over your open windows.

### Troubleshooting
- **Nothing appears?** Check the system tray (the icon may be under the `^` arrow) and left-click it, or press `Ctrl+Alt+S`. If the widget is off-screen, use tray -> **Reset position**.
- **"Windows protected your PC"?** See the SmartScreen note above.
- **Only one copy runs at a time.** Launching it again just brings the running widget to the front.
- **First launch is a little slower** because the single-file build unpacks itself once; later launches are fast.
- **Requirements:** Windows 10 version 19041 or newer (or Windows 11), x64.

### Option 2: Build from Source
Requirements: Windows 10/11 (19041+) and [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).

```powershell
git clone https://github.com/hardikguptaofficialgit/account-switcher-widget.git
cd account-switcher-widget

# Build & run all unit tests
dotnet build -c Release
dotnet test -c Release

# Publish a self-contained single-file .exe (no .NET runtime needed to run it)
dotnet publish src/ChatGPTSwitcher.App/ChatGPTSwitcher.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish-single
.\publish-single\AccountSwitcher.exe
```

---

## Shortcuts & System Tray

| Action | Trigger |
| --- | --- |
| Quick-Peek widget over current windows | `Ctrl + Alt + S` |
| Show / reveal widget | Left-click system tray icon |
| Toggle Compact Mini-Cards | Header compact icon |
| Lock / unlock drag position | Header lock icon or Tray menu |
| Toggle Lock-Screen Status Wallpaper | Header monitor-lock icon or Tray menu (default OFF) |
| Reset widget position (multi-DPI safe) | Tray menu -> **Reset position** |
| Start with Windows (`HKCU\...\Run`) | Tray menu -> **Start with Windows** |

---

## Privacy & Security

- **100% Local, Zero Telemetry:** No analytics, no external network calls, and no cloud sync. Everything stays in `%LOCALAPPDATA%\ChatGPTSwitcher\`.
- **Windows DPAPI Credentials:** Saved Antigravity credentials are encrypted with your Windows user DPAPI key (`DataProtectionScope.CurrentUser`).
- **Lock-Screen Privacy:** The optional lock-screen wallpaper renderer strips any `@domain` / email patterns and displays **account labels only**.
- **Encrypted Backups:** `.acsw` exports use AES-256-GCM with PBKDF2-SHA256 key derivation.

---

## Project Structure

```text
src/
  ChatGPTSwitcher.Core/   # Switch engine, profile store, live detection, usage providers, Markdown export, lock-screen renderer, DPAPI & encrypted backups
  ChatGPTSwitcher.App/    # .NET 10 WPF desktop widget, Win32 desktop pinning, tray service, WinRT lock-screen applier
tests/
  ChatGPTSwitcher.Core.Tests/   # 57 xUnit tests (isolated temp sandboxes & fakes)
  ChatGPTSwitcher.App.Tests/    # 16 xUnit ViewModel & UI command tests
```

---

## License

[MIT](LICENSE) © 2026 Hardik Gupta
