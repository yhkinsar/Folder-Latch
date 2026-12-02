# Manual test checklist

Automated tests (`./build.ps1`) cover Core. Check these by hand for UI changes. Use **dummy folders**
(at least two, ideally one on another drive).

## Setup and settings
- [ ] First run (no settings file) opens Setup with "Start with Windows" ticked; OK is refused without a folder + matching codes (≥ 4 chars)
- [ ] Adding `C:\`, `C:\Windows`, `C:\Users`, Desktop, or the app's own folder is refused
- [ ] Settings asks for the current code once a code exists
- [ ] Changing the code works; the old code no longer unlocks
- [ ] Delete the settings file while a folder is locked → Setup refuses that folder
- [ ] Add a second and third folder in Settings; adding the same folder again, a folder inside one in the list, or a folder containing one is refused
- [ ] An 11th folder is refused
- [ ] Adding a folder that something else latched (no settings for it) is refused
- [ ] Remove a **locked** folder → confirm → OK: it becomes a normal, visible folder and is gone from the list
- [ ] Remove an unlocked folder → it is unchanged on disk and gone from the list
- [ ] Remove a folder whose drive is unplugged → warning about RECOVERY.md; it is removed
- [ ] Remove → Cancel in Settings: nothing changes
- [ ] Remove the **last** folder → warning → OK: folder unlocked, settings file deleted, Start with Windows entry removed, app closes; next start opens Setup
- [ ] A v0.1 settings file (single `FolderPath`) still works after upgrading; after the next save it has `Folders` and no `FolderPath`

## Privacy (without the code)
- [ ] Tray menu shows only Open / Unlock… / Lock all / Settings… / Exit — no folder names
- [ ] Tray tooltip shows only the tray name and locked / unlocked / not found — no names or counts
- [ ] Status window shows only Locked / Unlocked and buttons — no names, paths or counts
- [ ] Balloons ("All folders locked.", "A folder was locked automatically.", lock errors) never name a folder
- [ ] After Unlock… and the code, the window lists the folders; closing or minimizing the window, Lock all, the shortcut or Win+L hides the list again
- [ ] Remove `CodeHash` from the settings file (app not running), start → Setup opens with an empty folder list; adding a latched folder is refused
- [ ] Damage `CodeSalt` in the settings file (e.g. `"!!"`), start → "settings file can't be read" message, then Setup

## Lock / unlock
- [ ] Lock: folder disappears from Explorer; typing the path gives Access denied; a file inside can't be opened
- [ ] With one folder: Unlock… + code unlocks it directly and does **not** open File Explorer; Open does
- [ ] Lock the last unlocked folder (its Lock button, auto-lock, or Win+L off and `icacls` from outside) → the list closes and the start screen shows
- [ ] Every window has the same margin on the left and right; Settings only scrolls up and down, never sideways
- [ ] With several: Unlock… + code shows the list; Unlock on one folder opens only that one, the others stay locked
- [ ] Lock on one folder in the list locks only that one
- [ ] An `.exe` inside an unlocked folder runs
- [ ] 3 wrong codes → delay message; delay grows on further failures
- [ ] Lock while a program from the folder is running: lock succeeds, program keeps running

## Automatic locking
- [ ] Auto-lock after N minutes (set 1 minute), counted per folder: unlock A, wait 30 s, unlock B → A locks first
- [ ] Win+L locks all folders (when enabled)
- [ ] The lock shortcut (default Ctrl+Alt+L) locks all folders from another app (when enabled)
- [ ] Settings: click the shortcut box, press a new combination (e.g. Ctrl+Shift+F9) → OK → the new shortcut locks, the old one does nothing
- [ ] Settings refuses a shortcut another app already uses
- [ ] If the shortcut is taken at start, a tray message appears and the window shows a red warning
- [ ] Exit from tray locks all folders
- [ ] "Lock all folders when FolderLatch starts" locks unlocked folders on start
- [ ] Sign out / restart → all folders are locked afterwards
- [ ] Cancelled restart: open Notepad with unsaved text, unlock a folder, Restart → Cancel on the "apps are preventing restart" screen → folders are locked, and FolderLatch keeps working (unlock again; the tray icon changes; auto-lock still fires)
- [ ] A plain WM_CLOSE to the open status window (e.g. `taskkill /im FolderLatch.exe` without `/f`) → the window hides, FolderLatch keeps running; double-click the tray icon brings it back
- [ ] With one folder's drive unplugged, Lock all still locks the others; that folder shows "Not found" in the list

## App behaviour
- [ ] Closing the window keeps the tray icon; double-click tray reopens it
- [ ] Starting a second copy brings the first window forward instead of a second tray icon
- [ ] "Start with Windows" adds/removes `HKCU\...\Run\FolderLatch`; starts hidden in tray
- [ ] `FolderLatch.exe --lock` locks all folders and exits
- [ ] Tray name setting changes the tooltip and window title
- [ ] Looks right at 100 %, 125 % and 150 % display scaling, and after moving the window to a monitor with different scaling
- [ ] Light and dark: switch Windows "Choose your app mode", restart FolderLatch → windows, toggles, cards and tray menu use the new colours (or start it with `FOLDERLATCH_THEME=dark` / `light`)
- [ ] Keyboard: Tab reaches every button and switch, focus ring is visible, Enter/Space activate, Esc closes dialogs
- [ ] Exe, taskbar, window and tray show the new padlock icon; tray icon changes between locked and unlocked
