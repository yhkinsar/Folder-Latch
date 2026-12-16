# Changelog

All notable changes to this project are documented here.
Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) · Versioning: [SemVer](https://semver.org/).

## [Unreleased]

## [2.0.3] - 2026-12-16

Bug fix.

### Fixed
- After pressing Lock, the window could keep showing the folder as Unlocked for several seconds (on a slow drive with many recent shortcuts). While a lock is finishing, the folder now shows "Locking…"; the start screen appears only when every folder is fully locked. This applies to every way of locking (a folder's Lock button, Lock all in the window or the tray menu, the lock shortcut, Windows lock, auto-lock). If the folder list is open, it stays open until then. If a lock you pressed (a folder's Lock button, Lock all) fails partway, the list stays and shows the problem; after the lock shortcut, Windows lock or auto-lock it closes when the lock ends, and the problem shows after the code. The tray icon and tooltip show Locked only once the lock is done.

## [2.0.2] - 2026-12-04

Bug fixes and small changes.

### Fixed
- If FolderLatch was stopped (for example by a power cut) at the exact moment it made a folder's link, an empty folder was left at the folder's path. FolderLatch never removes or changes anything at a folder's path, also not an empty folder: the folder's files stay locked where they are, and after you enter your code the folder list says "An empty folder is now at this path. Delete it (it holds nothing), then lock again." Once it is deleted the folder reads Locked by itself. If something else is at a folder's path, its files are now always locked too (they could stay reachable by their storage path after such a stop).
- Unlocking a folder while something else was at its path removed its files' blocks before it noticed. It now checks the path first and changes nothing.
- A shortcut to a file that also has a second name elsewhere (a hard link) blocked that other name too, and unlocking could leave it blocked. Such files are now never blocked; unlocking also unblocks one that an earlier version blocked. If the file's names can't be read, unlocking reports it and tries again next time instead of keeping the block for ever.
- Lock all (in the folder list after the code) could be greyed out while a hidden folder still needed its lock finished. It is now available there until the lock is complete.
- A hidden folder became visible once FolderLatch had taken it over (its link was not hidden). The link now has the folder's own Hidden setting, and removing the folder in Settings puts it back hidden. Hidden set or cleared on the folder while it is unlocked is not kept: the next unlock shows the folder's own setting again.
- A settings file that could not be read for a moment (in use by another program, access denied) was treated as damaged: Setup started and saved over it. FolderLatch now says the file can't be read right now and ends without changing it; only a file that can't be understood counts as damaged.
- Recovery script: a list of blocked files whose last line was cut off no longer counts as damaged, and a folder whose list is damaged is now checked item by item also when it is unlocked or half-converted, so no block is left behind.
- Recovery script: a folder with an empty folder at its old path was skipped. As the script is run to put everything back, it now lists such a folder (with a note) before its one question, removes the empty folder (only if it is still empty right then) and puts the folder back. Anything else at the path is still left alone.
- Recovery script: a block an earlier version put on a file with a second name outside the folder (a hard link) was left on that file. It is now removed, as the app does.
- Recovery script: putting a folder back no longer clears the folder's own Hidden attribute.
- Recovery script: Hidden and System are cleared only when both are set (what FolderLatch 1.0 set); a folder's own System or Read-only attribute is kept.
- At start, a settings file that is busy for a moment is read again for about two seconds before FolderLatch says it can't be read. A leftover settings file of FolderLatch 1.0 that can't be deleted (or converted) right now no longer stops FolderLatch from starting.
- Adding an empty folder could be cut off (for example by a power cut) so that the folder stayed "not set up": it showed Unlocked and Lock all always said it could not lock it. FolderLatch now sets it up again (only its own empty storage folder is removed).
- A folder that shows Unlocked but was not set up any more (put back by hand) or whose storage this Windows account can't open did not lock automatically after the auto-lock time. Every folder that shows Unlocked now locks automatically.
- FolderLatch removes a link at a folder's path only after checking, right before, that it is its own link to that folder.
- Unlocking now keeps the list of blocked files (and tries again) when the names of a file with a second name can't be read, instead of forgetting the file's block.

### Changed
- Before you enter your code, the tray icon, its tooltip and menu, messages and the window show only Locked or Unlocked for your folders: a folder whose files are reachable at its path counts as Unlocked, any other as Locked; "Folders not found" is shown as before. Lock all is available there exactly when a folder shows Unlocked, and "Could not lock N folder(s)" counts only folders that still show Unlocked. Details, the warning colour and what to do show in the folder list after Unlock… and the code, and in Settings. Repairs still run in the background.
- The tray messages "FolderLatch could not update N folder(s) to its new lock yet…" and "FolderLatch could not finish updating a folder…" are gone. The affected folder's row in the folder list (after Unlock… and the code) says it: "Not updated to the new lock yet (FolderLatch tries again at the next start): …" or "Updating this folder did not finish; it stays locked and FolderLatch tries again at the next start: …".
- "Updating…" (the one-time update of a folder locked by FolderLatch 1.0) shows only on that folder's row after the code; the tooltip and the start screen just show Locked.
- **Recover folders…** is now offered after the code: in the folder list after Unlock…, and in Settings (no longer on the start screen). `docs/RECOVERY.md` section 3 says to click Unlock… and enter the old code first.
- A new copy of `FolderLatch.exe` in a folder you can write to now uses the settings in `%LOCALAPPDATA%\FolderLatch` if they are there, instead of starting Setup again. A settings file next to the exe still comes first.
- When the settings file can't be understood, Setup no longer saves over it: it is kept next to the new one as `folderlatch2.settings.damaged.json` (an older, different copy is kept too: the new one gets the next free name, `…damaged-2.json`). Removing the last folder in Settings deletes these copies (they hold your folder paths and an old code check), and the recovery script finds and removes them too, with a copy in TEMP.
- Recovery script and `docs/RECOVERY.md`: the help now says that, without administrator rights, a storage folder's block is lifted for a moment while it is read during the scan, and put back.
- `docs/DESIGN.md`: someone using the same Windows account who edits the settings file (for example to set a code they know) is out of scope, like `icacls`.

## [2.0.1] - 2026-12-03

Bug fixes only.

### Fixed
- `FolderLatch.exe --lock` run while FolderLatch is open now updates the tray icon and window at once, also for folders on drives FolderLatch does not watch (for example a removable drive). Before, they could show the old state until the next action.
- The code prompt no longer wakes up twice a second while it waits for the code; its countdown runs only during a wrong-code wait.
- A program that closes every window of FolderLatch (some close tools do) could leave it running without its lock shortcut, tray icon and Win+L / sign-out locking. FolderLatch now locks every folder and exits instead.
- The status window no longer re-lays itself out when nothing on it changed.
- A folder could not be unlocked or removed any more when a shortcut pointed to a file inside that belongs to another account (for example one created by an administrator). Such a file is now simply not blocked, and the folder unlocks.
- A folder locked by 1.0 that contains such a file or subfolder no longer stays "Updating…" and locked for ever.
- Adding a folder that belongs to another account (for example Administrators) is now refused with a message. Before, it was added, but locking could never hide it.
- If adding a folder failed after it had been moved into FolderLatch's storage (for example the link could not be created), FolderLatch forgot the folder and it stayed hidden. FolderLatch now keeps it and finishes adding it at the next start.
- Lock all, sign-out, shutdown and `FolderLatch.exe --lock` now hide every folder first and only then give a folder that is still waiting for its conversion from 1.0 the slow old lock. Before, a big such folder could delay hiding the others for minutes.
- An unlock that had already started waiting no longer runs right after a sign-out, shutdown or exit lock, and an unlock that waited for a conversion is cancelled by a lock that comes in just as the conversion ends.
- A folder could show "not found" for a moment while FolderLatch updated its records, which also restarted its auto-lock countdown.
- Removing a folder in Settings at a moment when its state could not be read forgot the folder while it stayed hidden. The removal now fails and the folder stays in the list.
- A lock waited up to 5 seconds for each busy storage folder in turn; it now waits at most 5 seconds in total (sign-out with folders in several places).
- A link next to a latched folder whose target can't be read made that folder show "not found".
- A file without any permission list could be left readable only by its owner after a lock and unlock.
- An unlock that could not finish cleaning up reported "Unlocked" and the folder then locked itself again. It now says to try again.
- Setting the Windows clock forward no longer ends the wait after wrong codes.
- Shortcuts to files in very deep folders (paths longer than 260 characters) are now blocked too on PCs without long-path support.
- Reading the folders' state and looking for shortcuts does a little less work.

## [2.0.0] - 2026-12-03

FolderLatch 2.0: a new lock that is fast for folders of any size. Going back to 1.0 is not supported.

### Added
- MIT License (`LICENSE`).
- **Last-resort recovery script** `tools/recovery/Recover-FolderLatch.ps1` (Windows PowerShell 5.1 or 7, one file, no app or settings needed): finds every folder FolderLatch has hidden (2.0 locked or unlocked, 1.0 locks, half-converted folders), lists them, asks once, puts them all back as normal folders and removes FolderLatch's settings (a copy goes to %TEMP%) and start-up entry. Folders whose old path is taken or unknown are left where they are and reported; other accounts' folders need "Run as administrator". See `docs/RECOVERY.md`. It first checks the places FolderLatch's settings name (seconds), then scans the folders (never files) of all drives at the same time: about 25 s for six drives on the test PC.
- **Recover folders** after reinstalling Windows (or from another Windows account): with the old settings file in place, folders FolderLatch can't open on this account show "Needs attention" and the window (and Settings) offer **Recover folders…**. It asks for the old code, finds each folder again from its storage (only an exact match of the folder's path is used), and keeps the lock state, code, shortcut and options. If the storage still belongs to the old account, Windows asks for administrator permission once for all drives; that step only makes this account the owner of FolderLatch's storage and of the blocked files, and cancelling it changes nothing. Without a reinstall (same account) no permission is asked. Storage owned by the Administrators group counts as this account's when the account has full administrator rights (the built-in Administrator, or UAC turned off). The result says how many folders were recovered, never which. This is the only time FolderLatch ever asks for administrator rights. `docs/RECOVERY.md` section 3 lists it first; the manual commands remain as a fallback.

### Changed
- The exe is no longer compressed: it grows from about 47 MB to about 102 MB, but starts faster (about 80 ms) and uses less memory while idle (about 12 MB instead of 52 MB).
- New lock. A locked folder is now gone from its place: Explorer, a typed path and the search box find nothing ("not found" instead of "Access denied").
- Locking and unlocking take a fraction of a second, also for very big folders (before: minutes for a folder with hundreds of thousands of files). A folder is hidden within about a millisecond, so Win+L, sign-out and shutdown always catch it.
- Adding a folder moves it into a hidden folder `.folderlatch-store` next to it and leaves a link in its place. An unlocked folder therefore shows a small link arrow. Adding fails with a message while a program or Explorer window uses something inside; nothing is moved then.
- Shortcuts, Recent files, Quick Access pins and jump-list entries that point into a locked folder are blocked one by one.
- Removing a folder in Settings moves it back as a normal folder. It is refused while something inside is open, while the folder is being updated, or while something else is at its path.
- Folders locked by 1.0 are converted automatically at the first start and stay hidden throughout. The window shows "Updating…" (minutes for a very big folder); the conversion continues after a restart. Unlocking such a folder waits for it.
- New settings file `folderlatch2.settings.json`; the old file is deleted after conversion. To go back to 1.0, lock all folders first and use `docs/RECOVERY.md`.
- New state "Needs attention": something else (for example a new folder) is now at a latched folder's path. Nothing is moved or deleted; rename that item and the folder reads Locked again.
- A folder put back by hand with `docs/RECOVERY.md` while FolderLatch still lists it shows "Needs attention" ("A normal folder again"). Removing it in Settings forgets it and deletes only FolderLatch's own leftovers (your files are not moved or changed); locking it sets it up again. A folder only partly put back is refused with a message and left as it is. Lock all is also available while a folder needs attention.
- If the unlocked folder's link is deleted (for example to the Recycle Bin), FolderLatch notices it at once and locks the folder again. Your files stay in the store.
- Only folders on a local NTFS drive can be latched. Folders synced by OneDrive or another cloud app, links and folders inside links are refused.
- No more 5-second refresh: FolderLatch updates when something changes and does nothing while idle.
- Minimizing the status window hides the folder list, like closing it.
- Lock, unlock and conversion run in the background; the window stays responsive.
- `docs/RECOVERY.md` is rewritten for the new lock (Windows PowerShell, works with spaces and non-English names).
- Check your backup: many backup and sync tools skip links, and the store is hidden, so a file backup of the folder's path may stop including it, also while unlocked.
- Known limit: someone who knows the store's real path and a file name can still open that file. FolderLatch remains a deterrent against casual browsing, not security.

### Fixed
- After Windows cancelled a sign-out or shutdown (an app with unsaved work blocked it), the tray icon and status window stopped updating until FolderLatch was restarted.
- A close request from another program (a plain WM_CLOSE, as sent by close tools and older Task Managers) closed the status window for good while FolderLatch kept running in the tray; it now only hides the window, like the close button.
- An empty (`null`) folder entry in the settings file no longer crashes FolderLatch at start (it is ignored), and a damaged code is reported like a damaged settings file (Setup starts) instead of failing at the first Unlock….
- Setup no longer keeps the folders of a settings file whose code was removed: every folder is added again, and latched folders are refused.
- Setting the Windows clock back no longer postpones auto-lock.
- Converting a 1.0-locked folder no longer fails for good when a subfolder of it was a Recent or Quick Access entry (the folder could then never be unlocked from the app).
- Settings → Save without any change no longer rewrites the settings file.
- Remove is refused at once for a folder whose conversion stopped with an error, instead of being accepted and then failing at Save.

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
