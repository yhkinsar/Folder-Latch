# Manual test checklist

Automated tests (`./build.ps1`) cover Core. Check these by hand for UI changes. Use a **dummy folder**.

## Setup and settings
- [ ] First run (no settings file) opens Setup; OK is refused without folder + matching codes (≥ 4 chars)
- [ ] Choosing `C:\`, `C:\Windows`, `C:\Users`, Desktop, or the app's own folder is refused
- [ ] Settings asks for the current code once a code exists
- [ ] Changing the code works; the old code no longer unlocks
- [ ] Switching folders is refused while the current folder is locked
- [ ] Delete the settings file while the folder is locked → Setup refuses that folder

## Lock / unlock
- [ ] Lock: folder disappears from Explorer; typing the path gives Access denied; a file inside can't be opened
- [ ] Unlock with the right code: folder reappears and opens; an `.exe` inside runs
- [ ] 3 wrong codes → delay message; delay grows on further failures
- [ ] Lock while a program from the folder is running: lock succeeds, program keeps running

## Automatic locking
- [ ] Auto-lock after N minutes (set 1 minute to test)
- [ ] Win+L locks the folder (when enabled)
- [ ] The lock shortcut (default Ctrl+Alt+L) locks from another app (when enabled)
- [ ] Settings: click the shortcut box, press a new combination (e.g. Ctrl+Shift+F9) → OK → the new shortcut locks, the old one does nothing
- [ ] Settings refuses a shortcut another app already uses
- [ ] If the shortcut is taken at start, a tray message appears and the window shows a red warning
- [ ] Exit from tray locks the folder
- [ ] "Lock when FolderLatch starts" locks an unlocked folder on start
- [ ] Sign out / restart → folder is locked afterwards

## App behaviour
- [ ] Closing the window keeps the tray icon; double-click tray reopens it
- [ ] Starting a second copy brings the first window forward instead of a second tray icon
- [ ] "Start with Windows" adds/removes `HKCU\...\Run\FolderLatch`; starts hidden in tray
- [ ] `FolderLatch.exe --lock` locks and exits
- [ ] Tray name setting changes the tooltip and window title
- [ ] Looks right at 100 % and 150 % display scaling
