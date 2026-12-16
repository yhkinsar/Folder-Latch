# FolderLatch 2.0: full manual test

This is the owner's final test before release. It covers **every feature**. Automated tests cover part of it; the
"Auto" column says how much. **Partly** or **No** means the automated run cannot fully check it, so look carefully.
Do the sections in order. One sitting is about 3 to 4 hours. Items marked *(optional)* can be skipped.

Short words used here:

| Word | Meaning |
|---|---|
| latched / locked | The folder is hidden and blocked by FolderLatch. |
| unlocked | The folder is normal again. In 2.0 it shows a small **link arrow** on its icon. |
| store | A hidden folder `.folderlatch-store` next to a latched folder. The real data lives inside it. |
| junction | A link at the old path that points to the real folder. It exists only while unlocked. |
| Auto | Does the automated run also cover this item? Yes / Partly / No. |

## What changed in 2.0

| Before (1.0) | Now (2.0) | What you will notice |
|---|---|---|
| Locked folder: hidden, "Access denied" when you type the path | Locked folder: **not found** at all | The folder simply vanishes. No "Access denied" message. |
| Lock and unlock took minutes for a big folder | Lock and unlock take a fraction of a second | Also when Windows shuts down. |
| Unlocked folder looks normal | Unlocked folder shows a **link arrow** | This is normal: it is a junction now. |
| Add a folder: nothing moved | Add a folder: it is **moved** into the hidden store and a link is left | Programs with the folder open stop this. A message tells you. |
| Remove a folder: unlocked in place | Remove a folder: it is **moved back** | Refused while something inside is open. |
| (nothing) | **Updating…** (after the code) | Shown on the folder's row while a folder locked by 1.0 is converted; before the code it simply shows Locked. Takes minutes for a big folder. It stays hidden meanwhile. |
| (nothing) | **Needs attention** (after the code) | In the folder list after Unlock…, when something else (for example a new folder, also an empty one) is at a latched folder's path. Before the code the folder simply shows Locked. Move or rename that item (an empty one can be deleted) and the folder reads Locked again; FolderLatch never removes it. A deleted link is repaired by itself. |
| Window refreshed every 5 s | Updates when something changes | Nothing runs while idle. |
| Settings file `folderlatch.settings.json` | `folderlatch2.settings.json` | The old file is deleted after conversion. Going back to 1.0 is not supported. |
| Shortcuts, Recent files: "Access denied" | Same files are blocked | Shortcuts and Recent entries that point into the folder are blocked one by one. |
| After a Windows reinstall: `takeown` / `icacls` by hand | **Recover folders…** | With the old settings file and code, FolderLatch finds the folders again; it asks for administrator permission once if the storage belongs to the old account (section R). |

Known limit (not a bug): a person who knows the real store path and a file name can still open that file. FolderLatch
is a deterrent against casual browsing, not security. Nothing is encrypted.

## Before you start

**Never use `G:\1` or any real folder.** Everything below uses the test environment. Do not add `G:\1` to the test copy.

1. **Exit your own FolderLatch** (tray icon, then Exit). Only one FolderLatch can run per Windows session. The test
   scripts refuse to run while any `FolderLatch.exe` runs.
2. Open PowerShell 7 in the repo folder. Run:
   ```powershell
   ./tools/testenv/Reset-TestEnv.ps1
   ./tools/testenv/Get-TestEnvState.ps1
   ```
   If the environment does not exist yet, run `./tools/testenv/New-TestEnv.ps1` first.
3. Where things are:

| What | Where |
|---|---|
| Test folders | `E:\FolderLatch-Test\Private-Big`, `E:\FolderLatch-Test\Private-Photos`, `H:\FolderLatch-Test\Private-Docs` |
| Control folder (never latched) | `E:\FolderLatch-Test\Not-Latched` |
| Ready-made shortcuts | `<root>\Shortcuts\*.lnk` (in each root) |
| **FolderLatch 2.0 exe** | `E:\FolderLatch-Test\app-v2\FolderLatch.exe` (no settings = Setup runs) |
| FolderLatch 1.0 exe (for section H) | `E:\FolderLatch-Test\app-v1\FolderLatch.exe` |
| **Test code** | `test1234` (for the 1.0 copy and for the 2.0 copy; choose it in Setup) |
| Settings of the 2.0 copy | `E:\FolderLatch-Test\app-v2\folderlatch2.settings.json` |

4. Use the **Release exe** (from `artifacts\publish`, copied by Reset) for the whole test. Only the Release exe scans
   the real Recent files and jump lists.
5. `Get-TestEnvState.ps1` is your eyes: it shows what each folder is on disk (`Unlocked` junction, `Absent+store`
   locked, `Locked-v1`) and the Status. Run it whenever a step says "check state". It never lists a locked folder.
6. **Put things back** at any time, and at the end:

| Goal | Command |
|---|---|
| Back to a fresh start (after each section that says so) | `./tools/testenv/Reset-TestEnv.ps1` (exit FolderLatch first) |
| Delete the whole test environment | `./tools/testenv/Remove-TestEnv.ps1` (add `-CleanRecent` to clear Recent entries) |
| Restore your own "Start with Windows" entry | `./tools/testenv/Restore-RunKey.ps1` |

7. Switch "Start with Windows" **off** in the test copy before you finish. Restore-RunKey is the safety net.
8. **Ctrl+Alt+L is already taken by another app on this PC.** Setup and Settings refuse Start/Save while the lock
   shortcut is Ctrl+Alt+L ("Ctrl+Alt+L is already used by another app (or reserved by Windows). Click the shortcut box
   and press a different combination."). In A7 choose another shortcut (this checklist uses **Ctrl+Shift+F9**) or
   switch "Lock-all shortcut" off. A settings file that already has Ctrl+Alt+L (the 1.0 settings in H) gets a red
   warning in the window and a balloon instead.
9. Write Pass or Fail (and a note) in the last column. Take a screenshot of anything odd.

---

## A. Setup and first run

Start: `Reset-TestEnv.ps1`, then start `E:\FolderLatch-Test\app-v2\FolderLatch.exe`.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| A1 | Start the exe with no settings file. | The window "Set up FolderLatch" opens. "Start with Windows" is ticked. Text says it does not encrypt and points to RECOVERY. | Partly | |
| A2 | Press **Start** with no folder. | Refused: "Add the folder you want to latch." | Yes | |
| A3 | Add `Private-Big`. Type code `abc` and `abc` (3 characters). Start. | Refused: "The unlock code must be at least 4 characters." | Yes | |
| A4 | Type two different codes. Start. | Refused: "The two codes don't match." | Yes | |
| A5 | Try to add `C:\`, `C:\Windows`, `C:\Users`, your Desktop, the folder of the exe (`app-v2`). | Each is refused with a clear message (drive, system or app folder). | Yes | |
| A6 | Try to add a network path if you have one *(optional)*. | Refused: network paths not supported. | Partly | |
| A7 | Add `Private-Big`, `Private-Photos`, `H:\FolderLatch-Test\Private-Docs`. Code `test1234` twice. Leave the shortcut at Ctrl+Alt+L. Start. Then click the shortcut box, press **Ctrl+Shift+F9**, Start. | First Start: refused, "Ctrl+Alt+L is already used by another app (or reserved by Windows). ..." (taken on this PC). Second Start: Setup closes. The tray icon appears. The three folders are not shown to anyone yet. | Partly | |
| A8 | Check state (`Get-TestEnvState.ps1`). | Three folders are **Unlocked** and shown as junctions. `Status` is Adopted. `.folderlatch-store` exists on E: and H:. | Yes | |
| A9 | In Explorer, open `E:\FolderLatch-Test\` and look at `Private-Big`. | It still opens and shows all files. Its icon has a **link arrow**. | Partly | |
| A10 | Open `Readme-Private.txt` and run `Tools\timeout.exe` from `Private-Big`. | The file opens. The exe runs. | Partly | |
| A11 | Check `reg query HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v FolderLatch`. | Points to the test copy. | Yes | |
| A12 | Setup refuses a folder that is already latched when the settings are lost: exit, `Reset-TestEnv.ps1`, then lock a folder the old way (`Lock-TestEnvV1.ps1`), start v2 **without** copying settings, try to add it in Setup. | Refused (already latched elsewhere). Then `Reset-TestEnv.ps1`. | Yes | |
| A13 | Exit and start again. | No Setup. The tray icon appears. | Partly | |

---

## B. Lock and unlock, every way

Start: A is done, three folders unlocked, app running. Tip: before each test, press Open in the window and look at it.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| B1 | Double-click the tray icon. | The window opens. It shows "Unlocked" and no folder names. | Partly | |
| B2 | Press **Lock all**. | The window says "Locked". Explorer: all three folders are **gone**. Tray icon changes to locked. No balloon (only the lock shortcut shows "All folders locked.", B16). | Partly | |
| B3 | Check state. | Three folders `Absent+store`. | Yes | |
| B4 | Press **Unlock…**, type a wrong code. | "Wrong code." No list. | Yes | |
| B5 | Type 3 more wrong codes. | A wait message "Too many wrong codes". The wait grows with more failures. | Yes | |
| B6 | Type `test1234`. | The window lists "Your folders": 3 rows, all "Locked". Explorer does **not** open. | Partly | |
| B7 | Press **Unlock** on `Private-Photos` only. | Row may show "Unlocking…" for a moment, then "Unlocked" or "Locks in N min". Only that folder is back in Explorer. The other two stay hidden. | Partly | |
| B8 | Press **Open** on that row. | File Explorer opens that folder. Files are all there. | Partly | |
| B9 | Press the row's **Lock** button. | That folder disappears. The row shows "Locking…" until the lock is done (usually too short to see), then the list closes and the start screen shows "Locked" (it was the last unlocked one). | Partly | |
| B10 | Unlock all three (Unlock one by one). Press **Hide list**. | The list hides. Window shows only the overall state. | Partly | |
| B11 | Single folder case: Settings, remove two folders (see F), leaving one. Unlock… + code. *(optional, can be done in F)* | With one folder, Unlock… unlocks it directly. The list shows. Explorer does not open. | Partly | |
| B12 | Unlock a folder. Tray menu, right-click: **Lock all**. | Same as B2. (Lock all is greyed out in the menu and the window while every folder is locked.) The menu has only: Open FolderLatch, Unlock…, Lock all, Settings…, Exit. | No | |
| B13 | Tray menu: **Unlock…** with code. | Same as B6. | No | |
| B14 | Tray menu: **Settings…**. | Asks for the code first ("Continue"). Then Settings opens. Cancel it. | No | |
| B15 | Unlock `Private-Big`. Double-click a ready-made shortcut from `Shortcuts` (any file shortcut). Lock all. Double-click it again. | First time: opens. After lock: the shortcut does not open the file (not found or blocked). | Partly | |
| B16 | Unlock a folder. Press the lock shortcut from A7 (**Ctrl+Shift+F9**) while another app (Notepad) is in front. | All folders lock. Balloon "All folders locked." | No | |
| B17 | Unlock a folder. Press **Win+L**, then sign in again. | Folders are locked when you return. | No | |
| B18 | Settings: set Auto-lock to **1** minute. Unlock `Private-Docs`, wait 30 s, unlock `Private-Photos`. | After ~1 min Docs locks first (balloon "A folder was locked automatically."), Photos ~30 s later. The row text shows "Locks in N min". | Partly | |
| B19 | Settings: Auto-lock 0. Unlock a folder, wait 3 min. | Stays unlocked. Window text says "Auto-lock is off." | Partly | |
| B20 | Turn on "Lock all when FolderLatch starts". Unlock a folder, Exit from tray menu. | Exit locks all folders (check state). | Partly | |
| B21 | Start the app again. | Folders are still locked. If you unlocked something and the app was killed (Task Manager End task, "Details" tab, `FolderLatch.exe`), the start locks it. | Partly | |
| B22 | Run `E:\FolderLatch-Test\app-v2\FolderLatch.exe --lock` from a prompt while the app runs, with something unlocked (window open, then again with it closed). | Everything locks, the command ends. App keeps running. The tray icon (and the window if open) shows Locked within a second, without touching the app (2.0.1). | Yes | |
| B23 | Start a second copy of the exe. | The first window comes forward. No second tray icon. | Yes | |
| B24 | **Sign out** with a folder unlocked, sign in again. | Folders locked. | No | |
| B25 | **Restart** Windows with a folder unlocked (also `Private-Big`). | After restart: all locked. The app starts in the tray (if Start with Windows is on). | No | |
| B26 | **Shut down** with `Private-Big` unlocked, then power on. | All locked. | No | |
| B27 | Cancelled shutdown: open Notepad with unsaved text. Unlock a folder. Restart. On "apps are preventing restart" press **Cancel**. | Folders are locked (they were locked at the warning). FolderLatch still works: unlock again, tray icon changes, auto-lock still fires. | No | |
| B28 | Close the window with the X. | Window hides. Tray icon stays. Double-click tray reopens it. | Partly | |
| B29 | Unlock a folder. `taskkill /im FolderLatch.exe` (no `/f`), once with the window open and once with it closed. | On this Windows build taskkill reaches only the process's input-method windows: FolderLatch keeps running, the window stays as it was, tray icon, lock shortcut and Win+L locking still work. If a close tool closes FolderLatch's hidden windows (2.0.1): every folder locks and FolderLatch exits (tray icon gone). It must never keep running without its tray icon. | Yes | |
| B30 | Lock a folder while an Explorer window is open on it. | The Explorer window leaves the folder (goes to a parent) or shows nothing. No crash. | No | |
| B31 | **Hover the mouse** over the tray icon after a lock and after an unlock, and read the tooltip. | `FolderLatch (locked)` / `FolderLatch (unlocked)` (tray name first). Only the current state, no names or counts. The automated run could not read the real hover tooltip (UI Automation showed the previous and the current text joined), so check it by hand. | No | |
| B32 | Unlock all three. With the folder list open, press **Lock all** in the window (best with `Private-Big` on E: right after a long unlocked session, when a lock takes a few seconds). | The list stays open; the rows show "Locking…" (buttons greyed out) until the lock is done, then the list closes and the start screen shows "Locked". The start screen, tray icon and tooltip never show "Locked" while a row still shows "Locking…". | No | |
| B33 | Repeat B32 with the tray menu **Lock all**, the lock shortcut and (Lock all when Windows is locked on) **Win+L**, each time with the folder list open. | Same as B32: "Locking…" on the rows, then the start screen "Locked" (after Win+L, check when you return). | No | |
| B34 | Lock that fails partway (do after G3): with a real folder at `Private-Big`'s path (as in G3), unlock `Private-Docs`, open the list and press **Lock all** in the window. Unlock `Private-Docs` again, open the list and press the lock shortcut. Undo G3 as in G4 afterwards. | Window Lock all: the list stays open and the `Private-Big` row shows the problem ("Something else is now at this path…"). Lock shortcut: the list closes when the job ends and the start screen shows the honest state (never "Locked" while a row showed "Locking…"); the problem shows again after Unlock… and the code. | No | |

---

## C. What a family member sees while locked

Start: run `Reset-TestEnv.ps1`, set up again with the 3 folders (A7), then do some things that make Recent entries:
unlock all, open `Readme-Private.txt`, a photo in `Photos\holiday.jpg`, `Documents\notes.txt` and run `Tools\timeout.exe`
from Explorer. Pin `Private-Big` to **Quick Access** (right-click, Pin). Right-click a file's app in the taskbar
to confirm it is in a jump list. Then Lock all.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| C1 | Explorer: open `E:\FolderLatch-Test\`. | `Private-Big` and `Private-Photos` are not there. `Not-Latched` is. | Partly | |
| C2 | Explorer: Options, show hidden files and **un**tick "Hide protected operating system files". | You see `.folderlatch-store`. Opening it: access denied. The latched folders are still not there. | No | |
| C3 | Type `E:\FolderLatch-Test\Private-Big` in the address bar. | "Windows can't find ...". Not "Access denied". | Partly | |
| C4 | Command Prompt: `dir E:\FolderLatch-Test\Private-Big`. | "File Not Found" / "path not found". | Yes | |
| C5 | Double-click `Shortcuts\*.lnk` (files and the subfolder shortcut). | Shortcuts to the files you opened above: not opened (target unavailable or access denied). Note: the `Shortcuts` folder itself is **not** one of the places FolderLatch scans (Recent, jump lists, Desktop, Start Menu). A shortcut there to a file you never opened gets no block; if Windows' link tracking finds the file in the store, it opens (known gap, not verified before). Write down which shortcuts opened. | Partly | |
| C6 | Explorer: Home / Quick Access: click the pinned `Private-Big`. | Not opened. | No | |
| C7 | Explorer: Home, Recent files: click `Readme-Private.txt` and the others. | Not opened. | No | |
| C8 | Right-click the Explorer taskbar icon (jump list): click the recent file. | Not opened. | No | |
| C9 | Right-click the app taskbar icon (Notepad, Photos) jump list: click a recent file from the latched folders. | Not opened. | No | |
| C10 | Put a shortcut to a file on the Desktop *before* locking: repeat once with a new shortcut (unlock, create it, Lock all, click it). | The Desktop shortcut does not open the file. | No | |
| C11 | Same with a shortcut in the Start menu (Start menu folder under your user). *(optional)* | Does not open. | No | |
| C12 | Windows search (Start or Explorer search box): type `Readme-Private`, `holiday`, `notes`. | Not found. (Items indexed earlier may still show for a while. If shown, they must not open. Write a note.) | No | |
| C13 | Windows search in Explorer for `*.txt` from `E:\FolderLatch-Test\`. | No hit from the locked folders. | No | |
| C14 | Try to delete or move `.folderlatch-store` (Explorer, with hidden files shown). | Not possible or blocked (access denied). Nothing is lost. If it somehow was moved, put it back. | No | |
| C15 | Try to create a new folder named like a locked folder (`E:\FolderLatch-Test\Private-Big`) in Explorer. | It can be created (the name is free). Note this: after the code the app shows "needs attention" for it later (see G3); before the code it stays Locked. Then delete the new folder. | Partly | |
| C16 | Recycle Bin: look inside after Lock all. | Nothing from the latched folders. | No | |
| C17 | Unlock `Private-Photos` only. In Explorer, delete the folder `Private-Photos` (the link) with Delete. Look in the Recycle Bin. | It goes to the Recycle Bin as a link. Within a second FolderLatch notices it and locks `Private-Photos` again by itself (window/tray: Locked; no "Needs attention"). Do not empty the bin yet (next item). | No | |
| C18 | Now press **Empty Recycle Bin** (it holds only test items). Then unlock `Private-Photos` (it was locked again in C17), run `Get-TestEnvState.ps1 -Full`. | After Empty: all 300 files are still there when you unlock (`Get-TestEnvState.ps1 -Full` shows counts as expected). Deleting the link must **not** delete the files. If files are lost: stop and report. | Partly | |
| C19 | After C18: Lock all, check state. | All three `Absent+store`. Nothing in the Recycle Bin from the latched folders. | Partly | |
| C20 | Open Explorer on `E:\FolderLatch-Test\Not-Latched` the whole time. | It always opens normally. | Yes | |

---

## D. Programs inside the folder

Start: `Private-Big` unlocked.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| D1 | Run `Tools\timeout.exe 120` (from `cmd`, in `Private-Big\Tools`). Keep it running. Lock all. | Lock works. The program keeps running to the end. | Partly | |
| D2 | While locked: try to start `Tools\timeout.exe` by typing the old path. | Not found. | Partly | |
| D3 | Open `Documents\notes.txt` in Notepad. Keep it open. Lock all. | Lock works. Notepad keeps the text. Saving from Notepad still works *(or gives an error; write a note)*. | No | |
| D4 | Unlock again. Is the file in Notepad still the same file? Edit and save. | Saved. File is updated. | No | |
| D5 | Set the current folder of a `cmd` window inside `Private-Big\Documents`. Press Lock all, then Unlock. | Lock and unlock work. | Partly | |
| D6 | With that same `cmd` window still inside the folder, go to Settings and **remove** `Private-Big` (see F5). | Refused with a "Close programs ..." message while the window is open. After you leave the folder in `cmd`, it works. | Partly | |
| D7 | A file open (Notepad) when you try to **add** a folder (new setup with `Private-Docs` and a file open). *(optional)* | Add fails with "Close programs and File Explorer windows using this folder, then try again." Nothing is moved. | Partly | |
| D8 | Photo viewer: open `Photos\holiday.jpg`, lock, try to open the same photo again from the viewer's history. | Not found / blocked. | No | |

---

## E. Several folders, two drives, missing drive

Start: all three unlocked. `Private-Docs` is on H:, the others on E:.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| E1 | Lock all. Check state. | E: and H: stores exist. All three locked. | Yes | |
| E2 | Unlock only `Private-Docs` (H:). | Only that one is back. | Partly | |
| E3 | Win+L with folders on both drives. Sign in. | All locked. | No | |
| E4 | Disconnect the E: drive *(optional; if you cannot, skip E4 to E6)*. Open the window and press Lock all. | H: folders lock. E: rows show "Not found. Is the drive connected?" The overall state shows "Folders not found" if nothing else is locked. Tray tooltip says "not found". | No | |
| E5 | Reconnect E:. Open the window. | Rows show Locked again (state refreshes). | No | |
| E6 | With E: disconnected, open Settings and remove an E: folder. | Warning about RECOVERY.md. It is removed without changes. | No | |
| E7 | Lock all with 3 folders: how long does it take (`Private-Big` with 50,000 items)? | Well under 1 second. No window freeze. | Partly | |
| E8 | With three unlocked, press Lock all then immediately Unlock… in the tray. | No errors. Everything works. (Lock wins over unlock.) | Partly | |

---

## F. Settings: add, remove, change

Start: `Reset-TestEnv.ps1`, Setup with the 3 folders, app running, all unlocked.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| F1 | Open Settings (asks for the code). Try adding `E:\FolderLatch-Test\Private-Big` again. | "This folder is already in the list." | Yes | |
| F2 | Add a folder **inside** `Private-Big` (for example `Private-Big\Documents`). | "This folder is inside a folder that is already latched (...)." | Yes | |
| F3 | Add `E:\FolderLatch-Test` (it contains latched folders). | "This folder contains a folder that is already latched (...). Remove that one first." | Yes | |
| F4 | Add a folder that does not exist: type it in the folder dialog's "Make New Folder" then delete it before OK; or skip *(optional)*. | "That folder doesn't exist." | Partly | |
| F5 | Add folders `E:\FolderLatch-Test\Not-Latched`, then create more small test folders until you have 10. Try to add an 11th. | "FolderLatch can latch at most 10 folders." Clean up: remove the extra folders again. | Partly | |
| F6 | Add a folder that sits in a link (create a junction yourself: `mklink /J E:\FolderLatch-Test\link E:\FolderLatch-Test\Not-Latched`, then add `link`). | "This folder is a link (or inside one). Choose the real folder." Delete the junction (`rmdir`). | Partly | |
| F7 | Add a folder on a non-NTFS or network drive *(optional)*. | "Only folders on a local NTFS drive can be latched." | No | |
| F8 | Add a folder inside OneDrive *(optional)*. | "This folder is synced by OneDrive or another cloud app and can't be latched." | No | |
| F9 | Add `E:\FolderLatch-Test\Not-Latched` correctly. Save. | It is moved into the store and a link is left. Row "Unlocked". | Partly | |
| F10 | Add a folder that something else latched (do `Lock-TestEnvV1.ps1` first on a folder not in the list; this needs a separate Reset first) *(optional)*. | Refused (already latched). | Yes | |
| F11 | Add a folder that has **a file open** (open a file inside with Notepad). Save. | Refused with "Close programs and File Explorer windows using this folder, then try again." Nothing changed. | Partly | |
| F12 | Remove `Not-Latched` while **unlocked**. Confirm. Save. | Moved back. It is a normal folder again (no link arrow). The row is gone. | Partly | |
| F13 | Lock all, then remove `Private-Photos` (locked). Confirm text: "When you save, it will be unlocked and put back as a normal folder." Save. | It is a normal, visible folder again. All 300 files are present. | Partly | |
| F14 | Remove a folder, then press **Cancel** in Settings. | Nothing changes. The folder is still latched. | Partly | |
| F15 | Remove a folder while something inside is **open** (Notepad file). Save. | Refused (message about folders that could not be removed); the folder stays in the list. After closing Notepad, remove works. | Partly | |
| F16 | Remove a folder and re-add it in the same dialog before saving. | No error; unchanged. | Partly | |
| F17 | Change the code: type a new code twice, Save. Lock all. Unlock with the old code. Then with the new code. | Old code is refused. New code unlocks. | Yes | |
| F18 | Change only the tray name (e.g. "My Latch"). Save. | Tooltip and window title change. | Partly | |
| F19 | Turn "Start with Windows" off and on. | `reg query` shows the Run entry removed and added. | Yes | |
| F20 | Change the shortcut: click the shortcut box, press Ctrl+Shift+F10, Save. Lock with the new one. Press the old one (Ctrl+Shift+F9). | New shortcut locks. Old one does nothing. | Partly | |
| F21 | Choose **Ctrl+Alt+L** (taken by another app on this PC). Save. | Refused: "Ctrl+Alt+L is already used by another app (or reserved by Windows). Click the shortcut box and press a different combination." | Partly | |
| F22 | A settings file that already has Ctrl+Alt+L: seen in H2 (the 1.0 settings). Check it there. | Balloon "Ctrl+Alt+L is already used by another app, so the lock shortcut doesn't work. Choose a different one in Settings." and a red line in the window: "The lock shortcut Ctrl+Alt+L is used by another app, so it doesn't work. ..." | No | |
| F23 | Switch off "Lock all when Windows is locked", Win+L, return. | The unlocked folder is still unlocked. Switch it on again. | No | |
| F24 | Remove **every** folder. Continue. | Message: "You removed every folder. ... forgets all settings ... turns off Start with Windows and closes." After OK all folders are normal and visible. The settings file is deleted. The app closes. The Run entry is gone. | Partly | |
| F25 | Start the exe again. | Setup runs. | Yes | |
| F26 | Settings window: tab through all fields; the page only scrolls up and down, not sideways. Margins left and right look equal. | OK | No | |
| F27 | Note the time of `E:\FolderLatch-Test\app-v2\folderlatch2.settings.json` (`(Get-Item ...).LastWriteTime`). Open Settings, change nothing, Save. Check the time again. | Unchanged: Save without a change writes nothing (fixed after the functional test). | Yes | |

---

## G. Changes from outside and "needs attention"

Start: `Reset-TestEnv.ps1`, set up with the 3 folders.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
"Needs attention" appears only **after the code** (the folder list after Unlock…, Settings), when **something else** is
at a latched folder's path (Conflict), or when a folder was put back by hand (J8). Before the code (tray icon, tooltip,
tray menu, balloons, the window's start screen) every folder shows only **Locked** or **Unlocked**: no red icon, no
"needs attention", no warning (2.0.2). Changes FolderLatch can repair itself (a deleted link, a removed block) are
repaired at once toward **Locked**; the window shows the folder as Locked (hidden) or Unlocked (link still there)
meanwhile. FolderLatch never removes or changes anything at a folder's path, not even an empty folder. Before the
code Lock all is enabled exactly when some folder shows Unlocked; after the code also while some folder needs attention
or a folder shown as Locked still needs a repair.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| G1 | Unlock all. In Explorer, delete the `Private-Photos` link (Delete key). | Within a second the `Private-Photos` row reads **Locked** (FolderLatch locked it again by itself). The folder is not in Explorer. The other two stay unlocked. No "Needs attention". | Partly | |
| G2 | Unlock `Private-Photos` again. | It comes back with all files. (The link in the Recycle Bin is only a link; delete it from the bin or leave it.) | Partly | |
| G3 | Lock all. In Explorer create a normal folder named `Private-Big` at the old path and put a file in it. | Before the code: the tray icon, tooltip and window stay **Locked** (no red icon, no "needs attention"); Lock all stays greyed out. After Unlock… and the code, the row reads "Something else is now at this path. Move or rename it, then lock again." in the warning colour. Nothing was moved or deleted. | Partly | |
| G4 | Rename the new folder (e.g. to `Private-Big-new`). | Within a second the state is **Locked** again by itself (Lock all is not needed and is greyed out again once everything is locked). Delete the new folder when done. | Partly | |
| G5 | Repeat G3. Remove `Private-Big` in Settings while it needs attention. Then undo G3 as in G4. | Refused at once: "Something else is now at the path of “Private-Big” while FolderLatch's storage still holds this folder. Move or rename it, then try again. If you were putting the folder back by hand, finish that first (docs/RECOVERY.md)." | Partly | |
| G6 | Unlock a folder. In a prompt, remove its link: `rmdir E:\FolderLatch-Test\Private-Photos` (removes only the link). | Same as G1: locked again by itself within a second. | Partly | |
| G7 | Unlock a folder. Create a second link to the store folder (if you know the id; skip if not) *(optional)*. | The extra link is removed at the next lock. | No | |
| G8 | Locked folder, the **drive** disconnected: state "Not found" (E4). | Not "needs attention". | No | |
| G9 | Keep the window open (after the code) while you do G1 or G3. | It updates by itself in about a second (no 5 s wait). | Partly | |
| G10 | Something FolderLatch can't repair: unlock `Private-Docs`, repeat G3 (a real folder at `Private-Big`). Press Lock all. Watch Task Manager for a minute. Then undo G3 as in G4. | `Private-Docs` locks. No message (the folder at `Private-Big` shows Locked before the code; its data stays locked). After the code its row still says "Something else is now at this path", with no endless retries: CPU stays near 0 (L). | Partly | |
| G11 | Lock all. In Explorer create an **empty** folder named `Private-Big` at the old path (nothing in it). Wait a minute, open the window, then Unlock… with the code. Then delete the empty folder. | Before the code everything shows **Locked**. The empty folder is still there (never removed by FolderLatch). After the code the row reads "An empty folder is now at this path. Delete it (it holds nothing), then lock again." After deleting it the row reads **Locked** by itself. | Partly | |

---

## H. Migration from FolderLatch 1.0

Start: exit FolderLatch. Run:

```powershell
./tools/testenv/Reset-TestEnv.ps1
```

Then, **before** the next command, open `E:\FolderLatch-Test\Private-Big\Documents` in Explorer and pin it to Quick
Access (right-click, Pin to Quick Access), then close Explorer. This makes a subfolder a shortcut target, which made
the conversion fail on every run before the fix (functional-test bug 1). Then:

```powershell
./tools/testenv/Lock-TestEnvV1.ps1
./tools/testenv/Get-TestEnvState.ps1       # three folders: Locked-v1
```

The 1.0 settings use Ctrl+Alt+L, which is taken on this PC: expect the red shortcut warning and a balloon in H2
(see "Before you start", item 8).

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| H1 | In Explorer: the three folders are hidden and "Access denied" by typed path (the old way). | Matches 1.0. | Partly | |
| H2 | Copy the old settings: `Copy-Item E:\FolderLatch-Test\app-v1\folderlatch.settings.json E:\FolderLatch-Test\app-v2\`. Start `app-v2\FolderLatch.exe`. | No Setup. The tray icon appears. | Partly | |
| H3 | Check state right away, several times. | Status **Migrating** (or Adopted when finished). The folders stay hidden the whole time. | Yes | |
| H4 | Open the window (while still working). | Overall state "Locked". Tray tooltip: "locked" (nothing about updating before the code). After the code, rows show "Updating…" (maybe "Updating… N items"). No names before the code. | Partly | |
| H5 | During Updating…, press Unlock on a migrating folder. | Row shows "Updating… · unlocks when done". It unlocks when the update ends. | Partly | |
| H6 | During Updating…, press Lock all. | Skips that folder. No error. | Partly | |
| H7 | During Updating…, try Remove of that folder in Settings. | Refused at once: "“Private-Big” is being updated. Remove it again when the update has finished." (The same refusal now also comes for a folder whose update stopped with an error; before the fix Remove was accepted and Save then failed.) | Partly | |
| H7a | During Updating… of `Private-Big`, click its `Documents` pin in Quick Access. | **Known, accepted window:** the subfolder may open until the update ends (the walk must be able to list it; same exposure as the folder itself during the update). Write down what happens. At 50,000 items the update takes only a few seconds; H14 (552,000) gives time. After H9 it must **not** open. | No | |
| H8 | **Restart in the middle:** while a folder is Updating…, exit FolderLatch (tray Exit) or restart Windows. Start again. | Folders still hidden. The update starts again by itself and finishes. | Partly | |
| H9 | Wait for it to finish. Check state. Click the `Documents` pin in Quick Access. | `folderlatch.settings.json` gone from `app-v2`, `folderlatch2.settings.json` present. All three **Absent+store**, Status **Adopted** (also `Private-Big` with its pinned subfolder: the update finishes). The pin does not open. | Yes | |
| H10 | Unlock all with the code. Check files with `Get-TestEnvState.ps1 -Full`. | Counts match the manifest. All files readable. No old deny entries left. | Yes | |
| H11 | Lock all, Unlock all again. | Works, fast. | Yes | |
| H12 | A folder that was **unlocked** (not v1-locked) when v2 started. Do: Reset, copy settings only (no Lock-TestEnvV1), start v2. | Folders are adopted when you first lock (or at start). Link arrow shows. Lock all works. | Partly | |
| H13 | 1.0 still running at the same time: start 1.0 then v2 *(optional)*. | Only one runs (the second shows the first). | Partly | |
| H14 | The big run *(optional)*: `./tools/testenv/Reset-TestEnv.ps1`, then `New-TestEnv.ps1 -BigItems 552000` in a fresh environment, `Lock-TestEnvV1.ps1`, copy settings, start v2. | Expected time: see `functional-test.md`. The folder stays hidden. The window stays responsive. Check CPU and disk in Task Manager (not frozen). | Partly | |
| H15 | After migration, exit and start v2 again. | No second update. Folders stay Adopted. | Yes | |

Finish: `./tools/testenv/Reset-TestEnv.ps1`.

---

## I. Privacy: what a person without the code sees

Start: Reset, Setup with 3 folders, Lock all. Use the app only with the mouse as someone who does not know the code.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| I1 | Tray menu. | Only: Open FolderLatch, Unlock…, Lock all, Settings…, Exit. No folder names. | No | |
| I2 | Hover over the tray icon in each state: all locked, one unlocked, drive missing, something at a path (G3), updating (H4). | Only the tray name and "locked", "unlocked" or "not found" (never ", updating…"); G3 and H4 read "locked". Never "needs attention". No names, paths or counts. | No | |
| I3 | Open the window without the code (also during G3 and R14). | Only "Locked" or "Unlocked" (or "Folders not found") and the buttons; never "Needs attention", a red icon or Recover folders…. No names, paths, counts. The text says "Enter your code to see your folders." | Partly | |
| I4 | Read every balloon: lock all, auto-lock, errors. | "All folders locked.", "A folder was locked automatically.", errors with counts of failures only ("Could not lock N folder(s)..."). No names. Never a message about updating or converting folders (2.0.2: a folder that could not be updated says so on its row after the code). | No | |
| I5 | Press Lock all while one folder is open (the error balloon/message). | The message says how many failed, not which. | Partly | |
| I6 | Settings and the Unlock prompt: before the code, no folder is shown. | Right. | Partly | |
| I7 | After Unlock… + code: list is shown. Then **close the window / minimize it**. Reopen. | The list is hidden again. | Partly | |
| I8 | After code: press Lock all. Reopen. | List is hidden. | Partly | |
| I9 | After code: press the lock shortcut. Reopen. | List is hidden. | No | |
| I10 | After code: Win+L, sign in, look at the window. | List is hidden. | No | |
| I11 | After code, wait for the list to stay; how long? | It stays until one of the above. (Not on a timer.) | Partly | |
| I12 | Open `E:\FolderLatch-Test\app-v2\folderlatch2.settings.json` in Notepad. | Paths are plain text (this is expected). The folder ids are **not** readable (an encoded block). | Yes | |
| I13 | Exit, edit the settings: remove the `CodeHash` value. Start. | Setup opens with an empty list. Adding a folder that is latched is refused. Restore with `Reset-TestEnv.ps1`. | Yes | |
| I14 | Exit, damage `CodeSalt` (e.g. `"!!"`). Start. Then add one folder in Setup and Start. | Message "The settings file can't be read ..." (it names `folderlatch2.settings.damaged.json`) then Setup. After Setup's Start, `app-v2` holds `folderlatch2.settings.damaged.json` with the damaged `CodeSalt` next to the new settings file (2.0.2). `Reset-TestEnv.ps1`. | Yes | |
| I15 | Delete the settings file while folders are locked. Start. | Setup runs; adding a locked folder is refused (the old path does not exist; the store folder is recognised). `Reset-TestEnv.ps1`. | Yes | |

---

## J. Recovery without the app

This is the safety net. Do it on the test folders, as the same Windows account. Exit FolderLatch first. Follow
`docs/RECOVERY.md` exactly, in **Windows PowerShell** (not as administrator). The store for the E: folders is
`E:\FolderLatch-Test\.folderlatch-store`. If a step does not work or does not match RECOVERY, mark Fail and write what
happened.

Start: `Reset-TestEnv.ps1`, set up with 3 folders (code test1234), open a few files from `Private-Photos` and
`Private-Big` in Explorer (so they get per-file blocks), Lock all, exit the app.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| J1 | RECOVERY 2.1: `$store = 'E:\FolderLatch-Test\.folderlatch-store'`, `icacls $store /remove:d '*S-1-1-0'`, then the `Get-ChildItem ... '*.origin'` line. | `Successfully processed 1 files`. One line per latched folder on E:: the id, then the old path (`E:\FolderLatch-Test\Private-Big`, `...\Private-Photos`). | Partly | |
| J2 | `Get-ChildItem -LiteralPath $store -Force` | An `<id>` folder, `<id>.origin` and `<id>.denies` for each latched folder on E:. | Partly | |
| J3 | RECOVERY 2.2 for `Private-Photos`: set `$id`, `$old`, `$folder`, then `icacls $folder /remove:d '*S-1-1-0'`. | Success. | Partly | |
| J4 | The `Get-Content ... "$folder.denies" ... icacls ...` line. | One success line per listed file (the files you opened). No "cannot find" errors. | Partly | |
| J5 | RECOVERY 2.3 **A** for `Private-Photos` (the three lines), then 2.4. | The folder is back at `E:\FolderLatch-Test\Private-Photos`, normal (no link arrow), all 300 files present, no `(DENY)` line in `icacls $old`. | Partly | |
| J6 | RECOVERY 2.2 + 2.3 **B** for `Private-Big`. | The folder is reachable again with a link arrow. | Partly | |
| J7 | Start FolderLatch (settings still there). Look at `Private-Big`. Lock all, then unlock it with the code. | `Private-Big` shows **Unlocked** (also after the code: no "Needs attention"); Lock all locks it; unlock works, all files present. | Partly | |
| J8 | Look at `Private-Photos` in FolderLatch (put back with option A in J5). Then Settings, Remove `Private-Photos`, Save. | Before the code window and tray show **Unlocked** (the folder is reachable at its path); after the code the row reads "A normal folder again (put back by hand). Lock to set it up again, or remove it in Settings." (Lock all is enabled.) Remove asks "… is already a normal folder again. When you save, FolderLatch forgets it and removes only its own leftovers; your files are not changed." Save works without a message: `Private-Photos` stays a normal folder with all 300 files, no `(DENY)` in `icacls`, and `Get-ChildItem -LiteralPath $store -Force` shows no `.origin`/`.denies` for its id. Exit FolderLatch. *(Optional, before Remove: Lock all instead sets it up again and locks it; unlock shows all files.)* | Partly | |
| J9 | FolderLatch locked `Private-Big` again when it exited (J8). Put it back for good: RECOVERY 2.1, 2.2 and 2.3 **A** for `Private-Big`, then 2.5 on the E: store. | `Private-Big` is a normal folder with all files. The store is gone. | Partly | |
| J10 | Fallback (RECOVERY 2.2, the `/t` line) on `Private-Docs` (H:): `Reset-TestEnv.ps1`, set up, Lock all, exit; `$store = 'H:\FolderLatch-Test\.folderlatch-store'`, 2.1, then `$folder = "$store\<id>"` and `icacls $folder /remove:d '*S-1-1-0' /t /c /q`, then 2.3 A, 2.4 and 2.5. | Works. All files back and readable. The H: store is gone. | No | |
| J11 | Right after J10, RECOVERY 5: exit FolderLatch, delete `E:\FolderLatch-Test\app-v2\folderlatch2.settings.json`, start FolderLatch. In Setup add `H:\FolderLatch-Test\Private-Docs`, then `E:\FolderLatch-Test\Not-Latched`. Cancel Setup. | Setup runs. `Private-Docs` (its store was removed in J10) can be added. `Not-Latched` is refused: "This folder is already latched, and FolderLatch can't take over a latched folder without its settings. ..." (the E: store is still there; intended). | Partly | |
| J12 | Old way (1.0 style): `Reset-TestEnv.ps1`, `Lock-TestEnvV1.ps1`; then RECOVERY 4 on each folder (`$old = '...'`, `attrib -s -h $old`, `icacls $old /remove:d '*S-1-1-0'`). | Each folder visible and all files readable (`Get-TestEnvState.ps1 -Full`). | Partly | |
| J13 | Time `icacls $folder /remove:d '*S-1-1-0'` on `Private-Big` (50,000 items) in J6 or J12. | Write the time in Notes. | No | |
| J14 | *(optional)* Section 3.2 (other account / reinstall by hand, `takeown` as administrator). | Only read this; section R tests the app's Recover folders (3.1). | No | |

Finish: `Reset-TestEnv.ps1`.

---

## JP. Japanese names

The test folder `E:\FolderLatch-Test\プライベート 写真` (265 files) has kanji, hiragana, katakana, full-width letters and
full-width spaces in its names, for example `写真 アルバム\旅行 2026\京都の写真.jpg`, `ひらがな の てがみ`,
`ＦＵＬＬ　ＷＩＤＴＨ　フォルダ`, and one file in `長い名前 長長長…` whose full path is 240 characters (about 280 once
it is inside the store). Automated scenario `s13` covers the same steps.

Start: `Reset-TestEnv.ps1`.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| JP1 | Start FolderLatch. Setup: add `E:\FolderLatch-Test\プライベート 写真` and `Private-Photos`, code test1234, Start. Enter the code. | Both added. The row shows **プライベート 写真** correctly (no `?` or boxes). The folder shows a link arrow in Explorer and opens. | Yes | |
| JP2 | In Explorer open `写真 アルバム\旅行 2026` and double-click `京都の写真.jpg` (Photos app); open `ひらがな の てがみ\てがみ 01.txt` in Notepad; open the file in `長い名前 長長長…` in Notepad. Close them all. | They open. (Recent, Quick Access and jump lists now point into the folder.) | No | |
| JP3 | Lock all. Try Quick Access, Recent (Win+R `shell:recent`) and the Notepad / Photos jump lists for the items of JP2. | `プライベート 写真` is gone from `E:\FolderLatch-Test`. Each Recent / jump-list item fails (not found or access denied). Tray tooltip and messages show no folder name. | Partly | |
| JP4 | Unlock `プライベート 写真` with the code. Open the items of JP2 again, also the long-name file. | Everything opens, including the long-name file. | Partly | |
| JP5 | Lock it with the row's lock button, unlock; lock with the tray menu Lock all, unlock; lock with the lock shortcut (if enabled), unlock. | Each way locks and unlocks it. | Partly | |
| JP6 | While unlocked, delete its link in Explorer (Delete key). | Within a second it reads **Locked** by itself; nothing is lost (unlock: all files). | Yes | |
| JP7 | Exit FolderLatch and start it again; enter the code. | The row still shows the Japanese name; Unlock works (settings and the saved storage id were read back). | Yes | |
| JP8 | Lock all, exit. In **Windows PowerShell** (5.1, not PowerShell 7) do RECOVERY 2.1, 2.2, 2.3 A, 2.4 and 2.5 for it: `$store = 'E:\FolderLatch-Test\.folderlatch-store'`, the id from the 2.1 listing, `$old = 'E:\FolderLatch-Test\プライベート 写真'`. Paste each line. | The 2.1 listing shows the Japanese path (`icacls` messages may look garbled: only the display). The folder is back with all 265 files, no `(DENY)` in `icacls $old`, the long-name file opens. The store is gone (if `Private-Photos` is still latched on E:, 2.5 says "not empty": fine). | Yes | |
| JP9 | Start FolderLatch. | `プライベート 写真` shows **Unlocked** before the code and **Needs attention** ("A normal folder again") in the list after the code. Remove it in Settings: no message, the folder stays as it is. | Yes | |
| JP10 | Migration: exit FolderLatch, `Reset-TestEnv.ps1`, `Lock-TestEnvV1.ps1 -WithJapanese`, copy `app-v1\folderlatch.settings.json` to `app-v2\`, start `app-v2\FolderLatch.exe`. | `プライベート 写真` is converted with the others ("Updating…"), never visible meanwhile. Afterwards it unlocks with all files. | Yes | |
| JP11 | Remove `プライベート 写真` in Settings while it is locked. | It is moved back as a normal folder with all files. | Yes | |

Finish: `Reset-TestEnv.ps1`.

---

## R. Recover after reinstall (second Windows account)

This simulates reinstalling Windows without a spare PC: a second local account sets the folders up and is then
deleted, so its files and FolderLatch's storage belong to a Windows account that no longer exists, exactly as after a
reinstall. Your own account then gets the folders back with **Recover folders**. This is the only part of FolderLatch
that asks for administrator permission. Automated scenario `s14` covers the same-account part (no administrator step);
the administrator step and the second account are tested only here. Allow about 45 minutes.

You need: administrator rights on this PC (you approve one Windows prompt), PowerShell 7 in both accounts.

**Start (your own account):** exit FolderLatch. In PowerShell 7 in the repo folder:
`./tools/testenv/Reset-TestEnv.ps1`, then `./tools/testenv/Get-TestEnvState.ps1`: all five folders **Unlocked**, no
store. Note the repo folder path; you need it in the other account.

Where the settings are: the test copy keeps its settings **next to the exe**,
`E:\FolderLatch-Test\app-v2\folderlatch2.settings.json`, because that folder is writable for every account (otherwise it
would be `%LOCALAPPDATA%\FolderLatch\folderlatch2.settings.json`; since 2.0.2 also when a settings file already exists
there: `Reset-TestEnv.ps1` warns about one). Both accounts therefore use the same file; the helper
script keeps a safety copy in `E:\FolderLatch-Test\old-settings`.

### R-a. Make the old account

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| R1 | Settings → Accounts → **Other users** → **Add account** → "I don't have this person's sign-in information" → "Add a user without a Microsoft account". User name **FLOld**, a password you will remember, the security questions. Leave it a standard user (administrator also works). | FLOld is listed under Other users. | No | |
| R2 | Start → your account picture → **Switch user** (or sign out) → sign in as **FLOld**. Wait for the first-sign-in setup to finish. | The FLOld desktop. | No | |

### R-b. In the old account (FLOld)

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| R3 | Open **PowerShell 7** (Start, type `pwsh`). `cd` to the repo folder you noted (for example `cd 'H:\Projects\Folder-Latch'`). Run `./tools/testenv/Save-OldSettings.ps1 -OwnCopies`. *(FolderLatch can only lock folders the account owns, and the test folders were made by your account. This copies each test folder as FLOld, checks the counts, and replaces the original with the copy. A few minutes for Private-Big.)* | One line per folder: "Private-Big: now this account's own (47745 files, 2269 folders)", the same for Private-Photos, Private-Docs and プライベート 写真. No red error. If FLOld can't open the repo folder: in your own account copy the `tools\testenv` folder to `E:\FolderLatch-Test\testenv-copy` and run `E:\FolderLatch-Test\testenv-copy\Save-OldSettings.ps1 -OwnCopies` instead (the same for the other script lines below). | No | |
| R4 | Start `E:\FolderLatch-Test\app-v2\FolderLatch.exe`. Setup: add `E:\FolderLatch-Test\Private-Big`, `E:\FolderLatch-Test\Private-Photos`, `H:\FolderLatch-Test\Private-Docs` and `E:\FolderLatch-Test\プライベート 写真`. Code **test1234** (both boxes). Lock after **20** minutes. Lock-all shortcut: click the box and press **Ctrl+Shift+F9**. Switch **Start with Windows off**. Start. | All four added; each shows a link arrow in Explorer. Write down the options you chose (20 min, Ctrl+Shift+F9) for R17. | No | |
| R5 | In Explorer open and close: `Private-Photos\Trip\img-0001.jpg` (Photos), `Private-Big\Documents\notes.txt` (Notepad), a `.txt` file in `H:\FolderLatch-Test\Private-Docs` (Notepad), `プライベート 写真\メモ.txt` (Notepad). | They open. (FLOld's Recent list now points into the folders, so the lock blocks those files one by one.) | No | |
| R6 | In FolderLatch: **Lock all**. Then Unlock… with test1234 and unlock only **Private-Photos**. | Private-Big, Private-Docs and プライベート 写真 Locked (gone from Explorer); Private-Photos Unlocked. | No | |
| R7 | End FolderLatch **without** letting it lock: Ctrl+Shift+Esc (Task Manager) → **Details** → `FolderLatch.exe` → right-click → **End task** → End process. *(Exit would lock every folder; a reinstall can happen with a folder unlocked.)* | The tray icon is gone. | No | |
| R8 | In PowerShell 7: `./tools/testenv/Get-TestEnvState.ps1` | Private-Big, Private-Docs, プライベート 写真: `Absent+store`; Private-Photos: `Junction`; Status `Adopted, id saved` for all four. | No | |
| R9 | `./tools/testenv/Save-OldSettings.ps1 -Save -WithRecent` | "Saved E:\FolderLatch-Test\app-v2\folderlatch2.settings.json -> E:\FolderLatch-Test\old-settings\folderlatch2.settings.json" and "Copied N Recent shortcut(s) …" with N of 4 or more. | No | |
| R10 | Sign out of FLOld (Start → account picture → Sign out). | — | No | |

### R-c. "Reinstall": delete the old account

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| R11 | Sign in to **your own** account. Settings → Accounts → Other users → **FLOld** → **Remove** → **Delete account and data**. | FLOld is gone. Its files on E: and H: now belong to a Windows account that no longer exists (like after a reinstall). | No | |
| R12 | Exit your own FolderLatch if it runs. PowerShell 7 in the repo folder: `./tools/testenv/Get-TestEnvState.ps1`, then `(Get-Acl -LiteralPath 'E:\FolderLatch-Test\.folderlatch-store').Owner` and the same for `'H:\FolderLatch-Test\.folderlatch-store'`. | Same states as R8. Each owner is a bare number like `S-1-5-21-…-1005` (the deleted account), not your name. | No | |

### R-d. Recover in your own account

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| R13 | `./tools/testenv/Save-OldSettings.ps1 -Restore` | "The saved settings are already in place: …" (same file) or "Restored … -> E:\FolderLatch-Test\app-v2\folderlatch2.settings.json". If it backed up another settings file, note it (R22 puts it back). | No | |
| R14 | Start `E:\FolderLatch-Test\app-v2\FolderLatch.exe`. Look at the window and hover the tray icon. | Window: **Locked**, "Enter your code to see your folders.", no Recover folders… button. Tray tooltip "FolderLatch (locked)", locked padlock. No folder name, path or count anywhere. No administrator prompt. | Partly | |
| R15 | Unlock… with test1234. | All four rows: "This Windows account can't open its storage (after reinstalling Windows?). Use Recover folders." No Lock/Unlock buttons on them. A **Recover folders…** button shows under the list (and in Settings). Keep the list open for R16–R18 (if it closes, Unlock… with test1234 again). | Partly | |
| R16 | **Wrong code:** Recover folders… → type `wrong123` → Continue. Then Cancel. | "Wrong code." No administrator prompt, nothing changes (R12 still true). | Partly | |
| R17 | **Cancel the Windows prompt:** Recover folders… → test1234 → Continue. Read the message, click **OK**. When Windows asks "Do you want to allow this app to make changes…?" click **No**. | A message first: "The storage of some folders belongs to another Windows account … needs administrator permission once …". After No: "Recovery was cancelled. Nothing was changed." All four rows still need attention; R12 owners unchanged. (Clicking **Cancel** on the first message gives the same "cancelled" message without any prompt.) | No | |
| R18 | **Recover:** Recover folders… → test1234 → Continue → OK → Windows prompt **Yes**. | Exactly **one** Windows prompt, although the folders are on two drives (E: and H:). It names `FolderLatch.exe` with an unknown publisher (yellow): normal, the exe is not signed. Then "4 folder(s) recovered." with no "could not be recovered" line. The Recover folders… button is gone. Rows: Private-Big, Private-Docs, プライベート 写真 **Locked**; Private-Photos **Unlocked** ("Locks in … min"). No balloon or tooltip names a folder. | No | |
| R19 | PowerShell 7: `./tools/testenv/Get-TestEnvState.ps1 -Full` and the two `Get-Acl … .Owner` lines of R12. | States as in R8; Private-Photos counts match. Both stores now belong to **your** account. | No | |
| R20 | Unlock Private-Big, Private-Docs and プライベート 写真 (code test1234). Open a few files in each, also `Private-Big\Tools\timeout.exe` from a command prompt. Run `./tools/testenv/Get-TestEnvState.ps1 -Full`. | Every folder opens with all its files; `-Full` counts match the expected numbers for all five folders. | No | |
| R21 | **Lock all.** Then open `E:\FolderLatch-Test\old-settings\recent` and double-click each shortcut (FLOld's old Recent entries). | Nothing opens: each says not found, access denied, or the file can't be opened. | No | |
| R22 | Old code and shortcut still work: unlock Private-Photos with **test1234**, press **Ctrl+Shift+F9**. Open Settings (test1234). | Ctrl+Shift+F9 locks it ("All folders locked."). Settings shows Lock after **20** minutes, shortcut **Ctrl+Shift+F9**, Start with Windows off, as set in R4. Cancel Settings. | Partly | |
| R23 | Exit FolderLatch and start it again. | Everything Locked; after the code no "Needs attention" and no Recover folders… button. | Partly | |

### R-e. Clean up

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| R24 | Exit FolderLatch. `./tools/testenv/Reset-TestEnv.ps1`, then `./tools/testenv/Get-TestEnvState.ps1`. | Reset finishes without "Access denied" warnings (the recovery gave the storage back to you). All five folders **Unlocked**, no store. | No | |
| R25 | `./tools/testenv/Save-OldSettings.ps1 -Clean` | `E:\FolderLatch-Test\old-settings` deleted; a settings file backed up in R13 is put back where it was. | No | |
| R26 | `reg query HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v FolderLatch` | Same as before the test (FLOld's own Run entry was deleted with the account). | No | |

Notes: files the old account copied in R3 keep the deleted account as owner; you can still read, change and delete them
(normal permissions of the test roots), and `Reset-TestEnv.ps1` / `Remove-TestEnv.ps1` work. If R24 reports
"Access denied" because the recovery was not done, do the recovery (R18) first, or RECOVERY.md 3.2 as administrator.

Finish: `Reset-TestEnv.ps1`.

---

## S. Recovery script

The last-resort script `tools/recovery/Recover-FolderLatch.ps1` (docs/RECOVERY.md, top section; details in
`tools/recovery/README.md`) puts every hidden folder back and removes FolderLatch's settings. The automated test
`tools/recovery/Test-RecoverFolderLatch.ps1` covers the same-account cases in both shells on throw-away folders; this
section runs it on the test environment, and as administrator after an account was deleted. Allow 30 minutes (plus R1–R12
for S11–S14).

**Always give `-Path` with the two test roots.** Without `-Path` the script scans every drive, including `G:`, and would
put your real folders back. The test runs also use the test-only switches `-TestSettingsFolder` (an empty folder instead
of your real `%LOCALAPPDATA%\FolderLatch`) and `-TestSkipRunKey` (your real "start with Windows" entry is not touched),
and `-AppFolder` for the test copy's settings. Set this once in each PowerShell window (repo folder):

```powershell
$rec = (Resolve-Path ./tools/recovery/Recover-FolderLatch.ps1).Path
$t = @('-Path', 'E:\FolderLatch-Test,H:\FolderLatch-Test', '-AppFolder', 'E:\FolderLatch-Test\app-v2', '-TestSettingsFolder', 'E:\FolderLatch-Test\s-settings', '-TestSkipRunKey')
```

Each run below is `powershell -ExecutionPolicy Bypass -File $rec @t` (Windows PowerShell 5.1) unless it says `pwsh`.
The script writes its log next to itself (`tools\recovery\FolderLatch-recovery-*.log`, ignored by git) and a settings
backup in `%TEMP%\FolderLatch-settings-backup-*`.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| S1 | Exit FolderLatch. `Reset-TestEnv.ps1`. Start `app-v2\FolderLatch.exe`, Setup: Private-Big, Private-Photos, Private-Docs, code test1234, Start with Windows **off**. Open a file in each folder (Notepad / Photos) and close it. **Lock all**, then unlock only Private-Photos. | Private-Big and Private-Docs Locked, Private-Photos Unlocked. | No | |
| S2 | With FolderLatch still running, run the script. | "FolderLatch is running. Exit it first …". Nothing changed. | Partly | |
| S3 | End FolderLatch with Task Manager (as R7, so Private-Photos stays unlocked). `Get-TestEnvState.ps1`. | Private-Big, Private-Docs `Absent+store`; Private-Photos `Junction`. | No | |
| S4 | Run the script with `-WhatIf` added. | Lists 3 folders: two "FolderLatch 2.0, locked (hidden)", Private-Photos "unlocked (a link at its path)" with its item count. Lines "-WhatIf: would put back: …". `Get-TestEnvState.ps1` unchanged; settings file in app-v2 still there. | Yes | |
| S5 | Run the script; answer **N**. | "Nothing was changed." `Get-TestEnvState.ps1` unchanged. | Yes | |
| S6 | Run the script; answer **Y**. | One question "Put all 3 folder(s) back?". Each folder "done (N item(s))". Summary: Put back 3, settings removed, "A copy of the settings is in: …\FolderLatch-settings-backup-…". Exit code 0 (`$LASTEXITCODE`). | Yes | |
| S7 | `Get-TestEnvState.ps1 -Full`. `icacls` on a file you opened in S1. Open a few files. `Test-Path E:\FolderLatch-Test\app-v2\folderlatch2.settings.json`. Look in the backup folder. | All folders normal folders (no junction, no store), counts match. No `(DENY)` line. Files open. `False`. The backup holds the settings file and `where-from.txt`. | Yes | |
| S8 | Run the script again (`pwsh -File $rec @t -TestAnswer N` also works). | "No folders hidden by FolderLatch were found." No question. Nothing changes. | Yes | |
| S9 | **1.0 locks:** `Reset-TestEnv.ps1`, `Lock-TestEnvV1.ps1`, then run the script with `pwsh` and answer Y. | Folders listed as "FolderLatch 1.0 lock"; "Removing the 1.0 block …" with a progress bar (minutes for Private-Big). All back, visible, no `(DENY)`, counts match (`-Full`). | Yes | |
| S10 | **Start-up entry** *(optional)*: `Reset-TestEnv.ps1`; in app-v2 Setup switch Start with Windows **on**; Lock all; Exit. Run `powershell -ExecutionPolicy Bypass -File $rec -Path 'E:\FolderLatch-Test,H:\FolderLatch-Test' -TestSettingsFolder E:\FolderLatch-Test\s-settings` (no `-TestSkipRunKey`, no `-AppFolder`), answer Y. Then `reg query HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v FolderLatch`, then `./tools/testenv/Restore-RunKey.ps1`. | Folders back; app-v2's settings removed (found through the start-up entry); `reg query` finds no FolderLatch value. Restore-RunKey puts your own entry back. | Partly | |
| S11 | **Another account (as after a reinstall):** do R1–R12 of section R (FLOld sets up and locks, then is deleted). Do **not** do R13–R23. | As R12: stores owned by `S-1-5-21-…` (the deleted account). | No | |
| S12 | Run the script normally (not as administrator). | Under "Will NOT be changed" each storage folder (`E:\FolderLatch-Test\.folderlatch-store`, `H:\…`) is listed as belonging to another (or a deleted) Windows account (the folder names inside can't be read yet); summary "N folder(s) belong to another (or a deleted) Windows account. Run this script again as administrator". Exit code 3. Nothing changed (R12 still true). | No | |
| S13 | Start → `PowerShell` → right-click **Windows PowerShell** → **Run as administrator**. `cd` to the repo folder, set `$rec` and `$t` again, run the script, answer Y. | "Running as administrator". All four folders listed (including プライベート 写真), then put back. Summary: Put back 4. | No | |
| S14 | In your normal account: `Get-TestEnvState.ps1 -Full`; `(Get-Acl E:\FolderLatch-Test\Private-Big).Owner`; open files from each folder, also the files FLOld opened in R5. | All normal folders, counts match, no store. Private-Big's owner is now **you**; files inside may still show the deleted account as owner (only what FolderLatch blocked was changed) but open normally. Then R24–R26 to clean up. | No | |

Finish: `Reset-TestEnv.ps1`; delete `E:\FolderLatch-Test\s-settings` and the `FolderLatch-settings-backup-*` folders in
`%TEMP%` if you like.

---

## K. Look and feel

Start: app running with 3 folders.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| K1 | Windows Settings: Colours, app mode **Light**. Restart FolderLatch. Open window, Settings, code prompt, tray menu. | All use light colours. Text readable. | No | |
| K2 | App mode **Dark**. Restart FolderLatch. Same windows. | All dark. No white flashes or unreadable text. | No | |
| K3 | Set app mode back as you like. | — | No | |
| K4 | Display scaling 100 %, 125 %, 150 % (Windows Settings, Display). Open window and Settings at each. | Nothing cut off. Buttons and text sharp enough. | No | |
| K5 | Two monitors: one at 125 %, one at 100 %. Move the window and Settings between them. | No freeze. Window stays fully visible. Text may be slightly soft on the other monitor (accepted). | No | |
| K6 | Keyboard only: Tab through the window (Unlock…, Lock all, Settings), the code prompt, and Settings. | Tab reaches every button and switch. A focus ring is visible. Enter or Space activates. Esc closes dialogs. | No | |
| K7 | Accelerator keys: Alt+U (Unlock), Alt+A (Lock all), Alt+S (Settings), Alt+H (Hide list) in the window. | They work. | No | |
| K8 | Screen reader (Narrator, Win+Ctrl+Enter) *(optional)*. | The status header reads "Locked/Unlocked. ...". Each row reads "<name>, <status>". Buttons have names: "Open in File Explorer", "Lock this folder", "Unlock", "Remove from FolderLatch". Fields: "Unlock code", "Confirm code", "Tray name", "Auto-lock minutes". | No | |
| K9 | Busy texts: with `Private-Big` unlocked, Lock it; look at the row. | "Locking…" while it runs (usually too short to see). "Unlocking…" similar. Buttons are disabled while busy. | Partly | |
| K10 | Tray icon: locked vs unlocked vs not found. | Different icons (padlock closed/open, grey when not found); never a red icon. Visible in light and dark taskbar. | No | |
| K11 | Exe icon in Explorer, taskbar icon, window icon. | New padlock icon in all. | No | |
| K12 | Tray menu looks right with the theme; hover colours. | OK | No | |
| K13 | Text of window note: "FolderLatch hides folders and blocks casual access. It doesn't encrypt anything." | Present. The words "secure", "encrypted", "protected" are not used for FolderLatch anywhere. | Partly | |
| K14 | Window in the same place after reopening; does not appear outside the screen. | OK | No | |

---

## L. Resource sanity

Open Task Manager (Ctrl+Shift+Esc), Details tab, find `FolderLatch.exe`. Add columns CPU, Working set, Handles.

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| L1 | Everything locked, window hidden. Watch the CPU for 2 minutes. | CPU **0** most of the time. No periodic spikes (no 5 s poll). | Partly | |
| L2 | Same with one folder unlocked and auto-lock **off**. | CPU 0. | Partly | |
| L3 | One folder unlocked, auto-lock on (e.g. 10 minutes). | CPU 0 (one timer only). | Partly | |
| L4 | Memory (working set) with the window hidden for a minute. | About 20 to 50 MB. Write the number in Notes. | Partly | |
| L5 | Open and close the window 20 times; Lock/Unlock 20 times. Check memory and Handles again. | Memory returns to about the same. Handles do not climb. | Partly | |
| L6 | Disk: Resource Monitor, Disk tab, filter `FolderLatch.exe`, while idle. | No writes while idle. | Partly | |
| L7 | After Windows sign-in with Start with Windows on: start-up time of the app. | Tray icon appears within a few seconds. Does not slow the sign-in. | No | |
| L8 | Lock/unlock the `Private-Big` (50,000 items): any CPU spike? | Short (a fraction of a second). | Partly | |

---

## M. Clean-up

| ID | Steps | Expected | Auto | Pass/Fail/Notes |
|---|---|---|---|---|
| M1 | Exit FolderLatch. In Settings, switch off "Start with Windows" first if you can. | — | No | |
| M2 | `./tools/testenv/Reset-TestEnv.ps1`, then `Get-TestEnvState.ps1`. | All folders unlocked, no junction, no store, no Deny. | Yes | |
| M3 | `./tools/testenv/Remove-TestEnv.ps1 -CleanRecent` | Test roots deleted. Recent `.lnk` of the test folders removed. | Yes | |
| M4 | Unpin `Private-Big` and `Private-Big\Documents` from Quick Access if still there. Clear jump-list entries you made (right-click taskbar items, "Remove from this list"). | Clean. | No | |
| M5 | `reg query HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v FolderLatch` | Same as before the test (your real entry restored, or none). If different: `./tools/testenv/Restore-RunKey.ps1`. | Yes | |
| M6 | Start your own FolderLatch again. | Works. Your real folders (`G:\1`) were never touched. | No | |
| M7 | Windows light/dark and scaling put back as you like them. | — | No | |

---

## Summary to write down

| Question | Answer |
|---|---|
| Items passed / failed / skipped | |
| Any data lost? (must be none) | |
| Any folder name shown without the code? (must be none) | |
| Biggest problem | |
| Ready to release? | |
