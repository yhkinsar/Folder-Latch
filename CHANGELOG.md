# Changelog

All notable changes to this project are documented here.
Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) · Versioning: [SemVer](https://semver.org/).

## [Unreleased]

### Fixed
- After Windows cancelled a sign-out or shutdown (an app with unsaved work blocked it), the tray icon and status window stopped updating until FolderLatch was restarted.
- A close request from another program (a plain WM_CLOSE, as sent by close tools and older Task Managers) closed the status window for good while FolderLatch kept running in the tray; it now only hides the window, like the close button.
- An empty (`null`) folder entry in the settings file no longer crashes FolderLatch at start (it is ignored), and a damaged code is reported like a damaged settings file (Setup starts) instead of failing at the first Unlock….
- Setup no longer keeps the folders of a settings file whose code was removed: every folder is added again, and latched folders are refused.
- Setting the Windows clock back no longer postpones auto-lock.

### Changed
- Minimizing the status window hides the folder list, like closing it.
- Less work in the tray: the hidden status window is no longer refreshed every 5 seconds.

## [1.0.0] - 2026-12-02

First stable release: the v0.2 features with a new Windows 11 style interface.

### Changed
- Moving a window between monitors with different scaling is instant (system DPI mode). On a monitor whose scaling differs from the main one, text can look slightly soft.
- Unlocking no longer opens File Explorer; use the folder's Open button.
- When every folder is locked again, the window returns to the start screen without the folder list.
- New Windows 11 style look: padlock status card, one clear Unlock button, folder rows with icon actions, Settings as cards with toggle switches, rounded window corners and a themed tray menu.
- Light and dark mode follow the Windows app mode (checked when FolderLatch starts).
- New padlock icon for the exe, window and tray.
- Uses less memory while it sits in the tray: memory is handed back to Windows a few seconds after the window is hidden.

## [0.2.0] - 2026-12-02

### Added
- Up to 10 folders with one unlock code. Unlock… asks for the code, then lists the folders; unlock and open one at a time (with a single folder it opens directly).
- Lock all: Win+L, the lock shortcut, sign-out/shutdown, exit, start and `--lock` lock every folder, and keep going if one folder fails or its drive is missing.
- Remove folder in Settings: a locked folder is unlocked first. Removing the last folder forgets all settings, turns off Start with Windows and closes FolderLatch.

### Changed
- Without the code, the tray menu, tooltip, balloons and status window never show folder names, paths or counts.
- Auto-lock is counted per folder from when it was unlocked.
- First-run Setup ticks "Start with Windows" by default.
- Settings file format v2 (`Folders` list). v0.1 settings are upgraded automatically.

## [0.1.0] - 2026-12-02

### Added
- Lock/unlock one folder with a Deny-Everyone ACE plus Hidden + System attributes.
- Tray app with status window, unlock-code prompt and settings.
- Auto-lock after N minutes, on Windows lock, on sign-out/shutdown, on exit and on start.
- Lock shortcut key (Ctrl+Alt+L by default, changeable in Settings; warns when another app already uses it), Start with Windows, configurable tray name.
- PBKDF2-hashed unlock code with an increasing wrong-code delay.
- Path safety checks, `--lock` and `--tray` command-line options.
- Docs: design, recovery, manual test checklist, AGENTS.md for maintainers.
