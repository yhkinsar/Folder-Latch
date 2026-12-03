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
| 🔒 **Locked** | The folder is invisible in File Explorer (Hidden + System). Opening it by path, or opening a file inside it, gives **Access denied**. Programs inside can't start. |
| 🔓 **Unlocked** | Normal folder. Files open and programs run directly. |

**Locks automatically:** after *N* minutes unlocked · when Windows is locked (Win+L) · on sign-out/shutdown ·
when FolderLatch exits or starts · with a **shortcut key** from any app (Ctrl+Alt+L by default, changeable in Settings).

**Unlocking needs your unlock code** (not your Windows PIN). Wrong codes trigger an increasing delay.

## Requirements

- Windows 10/11 x64, NTFS drive
- Nothing else: `FolderLatch.exe` is **self-contained** (the .NET runtime is bundled, ~60–70 MB)

## Quick start

1. Build (see below) or download `FolderLatch.exe` from the GitHub Actions artifacts.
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

`folderlatch.settings.json` next to `FolderLatch.exe` (portable). If that folder isn't writable:
`%LOCALAPPDATA%\FolderLatch\`. The file holds the folder paths, options and a **hash** of your code — never the code.

## Recovery

Lost the settings file, forgot the code, or reinstalled Windows? → [docs/RECOVERY.md](docs/RECOVERY.md)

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
