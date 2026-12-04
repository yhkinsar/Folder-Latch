# FolderLatch

A small Windows 11 tray app that **hides and blocks your private folders** (up to 10) on a shared PC where everyone
uses the same Windows account — and lets you unlock it with your own code to use it normally
(including running `.exe` files inside it).

> ⚠️ **FolderLatch is a deterrent, not security.** It stops casual browsing. It does **not** encrypt
> anything, and a tech-savvy person using the same Windows account can undo it with built-in tools.
> That is by design — your data can never be lost to a forgotten code. See [docs/DESIGN.md](docs/DESIGN.md).

## What it does

| State | What other people see |
|---|---|
| 🔒 **Locked** | The folder is moved into a hidden `.folderlatch-store` next to it and **disappears from its path**: File Explorer, a typed path and search find nothing. Old shortcuts, Recent files and jump-list entries that point into it are blocked one by one. Programs already running from the folder keep working. |
| 🔓 **Unlocked** | The folder is back at its path as a **junction** (a link, shown with a link arrow) to the store. Files open and programs run directly. |

Before the code, the tray icon and the window show only Locked or Unlocked. If something else is now at a folder's path, or a folder was changed from outside, the folder list (after Unlock… and the code) shows **Needs attention** and what to do.

**Locks automatically:** after *N* minutes unlocked · when Windows is locked (Win+L) · on sign-out/shutdown ·
when FolderLatch exits or starts · with a **shortcut key** from any app (Ctrl+Alt+L by default, changeable in Settings).

**Unlocking needs your unlock code** (not your Windows PIN). Wrong codes trigger an increasing delay.

## Requirements

- Windows 10/11 x64
- A folder on a **local NTFS drive**. Folders synced by OneDrive or another cloud app, network folders, links (and
  folders inside links), a drive mounted in a folder, and drive roots or system folders are refused.
- Nothing else to install: `FolderLatch.exe` is **self-contained** (the .NET runtime is bundled, about 102 MB)

**Backups:** many backup and sync tools skip junctions, and the store is hidden, so a file-level backup of the folder's
path may stop including it (also while unlocked). Check your backup.

## Quick start

1. Download `FolderLatch.exe` from GitHub Releases (or build it, see below).
2. Put `FolderLatch.exe` somewhere **outside** the folder you want to latch — ideally on a non-system drive
   (e.g. `D:\Tools\FolderLatch\`) so the settings survive a Windows reinstall.
3. Run it. First run opens **Setup**: add a folder and choose an unlock code (one code for all folders). Add more folders later in **Settings**.
4. Use the tray icon or window: **Unlock…** → enter code → unlock the folder you want (with one folder it unlocks directly), then **Open** it. **Lock all** or the shortcut key (default Ctrl+Alt+L) locks every folder.
5. To stop latching a folder, remove it in **Settings** — a locked folder is unlocked first. Removing the last folder makes FolderLatch forget its settings.

Without your code, the tray icon and window show only *locked* / *unlocked* — never which folders are latched.

### Command line

| Argument | Effect |
|---|---|
| *(none)* | Start in the tray and show the window |
| `--tray` | Start in the tray only (used by "Start with Windows") |
| `--lock` | Lock all configured folders and exit (for scripts/shortcuts) |

### Where settings live

`folderlatch2.settings.json` next to `FolderLatch.exe` (portable). If that folder isn't writable, or a settings file
already exists in `%LOCALAPPDATA%\FolderLatch\` (and none next to the exe), it is kept there. The file holds the folder paths, each folder's id (protected with Windows DPAPI for your
account), the options and a **hash** of your code — never the code.

## What's new in 2.0

- Lock and unlock take well under a second, also for folders with hundreds of thousands of files.
- A new **Needs attention** state in the folder list (after the code), for a folder that was changed from outside.
- **Recover folders…** after a Windows reinstall (see Recovery).
- Backup tools may skip junctions and the hidden store (see Requirements).
- Going back to 1.0 is not supported. Details: [CHANGELOG.md](CHANGELOG.md).

## Recovery

Lost the settings file, forgot the code, or reinstalled Windows? → [docs/RECOVERY.md](docs/RECOVERY.md)

- **Recover folders…** (the folder list after Unlock…, and Settings): after a Windows reinstall or from another Windows account. It asks
  for the old code and shows one admin prompt, the only time the app ever asks for administrator rights.
- **Last resort:** `tools/recovery/Recover-FolderLatch.ps1` puts every hidden folder back and removes FolderLatch's
  settings, without the app or the code (see [docs/RECOVERY.md](docs/RECOVERY.md)).

## Build

```powershell
winget install Microsoft.DotNet.SDK.10
./build.ps1                   # tests + self-contained artifacts\publish\FolderLatch.exe
```

## Contributing / maintaining

Start with [AGENTS.md](AGENTS.md) — rules, architecture and the definition of done for humans and AI tools.
Changes are listed in [CHANGELOG.md](CHANGELOG.md).

## License

FolderLatch is released under the [MIT License](LICENSE).
