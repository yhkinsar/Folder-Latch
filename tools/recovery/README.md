# tools/recovery — last-resort recovery script

`Recover-FolderLatch.ps1` finds every folder FolderLatch has hidden and puts it back as a normal folder, without the
app, without the settings file and without the unlock code. Use it when everything else fails: the app is gone, the
settings are lost, Windows was reinstalled, or a folder was mid-conversion from 1.0. Plain-language instructions for the
owner are at the top of `docs/RECOVERY.md`.

It is one self-contained file (UTF-8 with BOM, inline C# through `Add-Type`, no FolderLatch DLLs) and runs in Windows
PowerShell 5.1 and PowerShell 7. Copy it anywhere, for example to a USB stick.

```powershell
powershell -ExecutionPolicy Bypass -File .\Recover-FolderLatch.ps1                 # all local fixed NTFS drives
powershell -ExecutionPolicy Bypass -File .\Recover-FolderLatch.ps1 -Path 'D:\'     # only D:
powershell -ExecutionPolicy Bypass -File .\Recover-FolderLatch.ps1 -WhatIf         # list and show, change nothing
```

Parameters: `-Path` (folders or drives to scan; default every local fixed NTFS drive), `-AppFolder` (the folder of
`FolderLatch.exe` if its settings are kept there; `%LOCALAPPDATA%\FolderLatch` and the folder of the "start with Windows"
entry are always checked), `-Force` (run although FolderLatch.exe runs), `-WhatIf`.

## What it does

1. **Refuses** while `FolderLatch.exe` runs (`-Force` overrides).
2. **Quick check** (seconds): reads every FolderLatch settings file it can find (`%LOCALAPPDATA%\FolderLatch`, each
   `-AppFolder`, the folder of the "start with Windows" entry's exe; `folderlatch2.settings.json`, `folderlatch.settings.json`,
   their `.tmp`, and the copies the app keeps of a damaged one, `folderlatch2.settings.damaged.json`, `-2`, … and
   `folderlatch.settings.damaged.json`) and, for each folder listed there, checks `<parent>\.folderlatch-store` and a 1.0 lock on the folder
   itself; it also checks `.folderlatch-store` in each drive's root. Only places inside the scanned folders count; a
   settings file that can't be read is skipped. It prints `Quick check (...): N storage folder(s), M 1.0 lock(s).`
3. **Full scan** (always, so nothing the settings don't know about is missed): one worker thread per drive, all drives
   at the same time, so the total time is that of the slowest drive. Each worker lists **folders only**
   (`FindFirstFileExW`, `FindExInfoBasic`, directories only, `FIND_FIRST_EX_LARGE_FETCH`; files are never listed or
   counted), never follows links (junctions and symbolic links are skipped) and never goes into a store or a 1.0-locked
   folder. A folder's permissions are read only if it is Hidden or System, or can't be listed (a 1.0 lock denies listing
   to everyone, the owner included); as administrator (backup privilege can list a 1.0-locked folder) every folder's
   permissions are read, as before. A folder that can't be listed is retried with backup semantics before it is reported.
   One progress bar per drive shows the folder being scanned; each drive's time and folder count are printed. Item
   counts in the report are computed afterwards, only for the folders found. The scans find:
   - **v2 stores** `.folderlatch-store`. Without administrator rights it lifts the store's Deny Everyone ReadData to
     list it and puts it back right after reading (the store is unchanged afterwards; the script's help, its scanning
     line and RECOVERY.md say so, also for `-WhatIf`); as administrator it lists and
     reads with backup privilege and changes nothing. For each id folder it reads `<id>.origin` (strict: UTF-8, one line,
     a full path next to the store, no `.`/`..`) and `<id>.denies` (lenient since 2.0.2: file ids and keywords are ASCII,
     so a path line torn inside a multi-byte character does not make the whole record damaged). A 2.0 folder of any kind
     (locked, unlocked, mid-conversion) whose record exists but is damaged, and a locked one without a record, gets a sweep
     of every item inside before the record is deleted.
   - **v1.0 locks**: a folder whose DACL holds exactly the ACE `Latch.cs` writes — explicit Deny Everyone,
     mask `ReadData|ExecuteFile` (0x21), flags exactly `ContainerInherit|ObjectInherit`. Any other deny is ignored.
   - **mid-conversion** folders: an id folder that still carries the 1.0 ACE (M1 done), a 1.0-locked folder that already
     has an `.origin` in its parent's store (cut off before the move), and (at restore time) an id folder whose items
     still carry inherited copies of the 1.0 ACE (M2 cut off).
   - Folders it can't list are reported as "couldn't check" and never touched.
4. **Reports**: original path, kind (v2 locked / v2 unlocked link / 1.0 lock / mid-conversion / leftovers only), item
   count where readable, "needs administrator", and problems. Then it asks **once**: "Put all N folders back? [Y/N]".
5. **Puts back**, one folder at a time, in this order (the same rules as the app's unlock and release, docs/RECOVERY.md):
   - **v2**: check the old path again (nothing, FolderLatch's junction to this id folder, or an EMPTY real folder that
     was listed as such before the question; anything else: skip) → lift each recorded target deny, opened by file ID,
     only if the item is still inside the id folder (2.0.2: or, for a hard-linked file, if one of its names is inside it:
     2.0.0/2.0.1 denied such files, and the ID may open under the outside name) → lift the store
     deny → (mid-conversion) remove the 1.0 ACE with forced propagation (TreeResetNamedSecurityInfo, keeping explicit
     ACEs) → lift the id folder deny; clear Hidden/System only together (a 1.0 lock set them; the folder's own Hidden
     stays, 2.0.2) → if the record is missing or damaged while locked, walk the
     folder and remove the exact v2 deny from every item (folders before they are listed) → remove FolderLatch's
     junctions to this id folder (at the old path and extra ones in the same parent), or the listed EMPTY folder at the
     old path after checking again that it is still empty (`RemoveDirectory`, never recursive) → same-volume rename of the id
     folder to the old path (`MoveFileEx` without replace or copy: never overwrites) → delete `<id>.origin` and
     `<id>.denies`. If the rename fails (something open inside) the junction is put back and the folder is reported.
   - An EMPTY folder at the old path while the id folder holds the data (a junction cut off between `CreateDirectoryW`
     and the reparse write) is listed with a note before the question; the app itself never removes it, but this script
     is run on purpose to put everything back.
   - An EMPTY folder at the old path while the id folder holds the data (a junction cut off between `CreateDirectoryW`
     and the reparse write) is listed with a note before the question; the app itself never removes it, but this script
     is run on purpose to put everything back.
   - **v1.0**: remove the 1.0 ACE with forced propagation (progress shown; minutes for a big folder) and clear
     Hidden/System.
   - **Leftovers** (folder already back at its path): lift the recorded target denies under the folder, remove the v2
     folder deny, delete an *empty* id folder, the `.origin` and `.denies`.
   - Finally each store is removed if it is empty; otherwise its deny is put back.
6. **Un-sets-up FolderLatch** when nothing was left behind: copies each settings file (`folderlatch2.settings.json`,
   `folderlatch.settings.json`, their `.tmp`, the kept damaged copies) to `%TEMP%\FolderLatch-settings-backup-<time>\` with `where-from.txt`,
   deletes them, deletes an empty `%LOCALAPPDATA%\FolderLatch`, and removes the HKCU Run value `FolderLatch`. If
   something was left behind the settings are kept (the app's "Recover folders" may still help). If nothing hidden is
   found but settings exist, it asks whether to remove them.
7. **Summary and log**: the log (`FolderLatch-recovery-<time>.log`, UTF-8) is written next to the script, or to `%TEMP%`
   if that folder is not writable. It contains the paths (the owner's own machine and run).

Never: guess a path (missing, damaged or duplicate origin, or an origin that is not next to its store: the folder is
left where it is and the report says where), delete or overwrite user data (only FolderLatch's own `.origin`, `.denies`,
empty id folders, empty stores and FolderLatch-shaped ACEs are removed), follow a link, or touch a folder that is not
FolderLatch's.

Exit codes: 0 done (or nothing found), 1 something found but not (all) put back, 2 refused (FolderLatch runs, bad
`-Path`), 3 some folders need administrator.

## Another Windows account owns the folders (after a reinstall)

Without administrator rights the report says "needs administrator" and the summary says to run it again
**as administrator** (exit code 3). As administrator it enables SeBackup/SeRestore/SeTakeOwnership and sets the owner
to the account running the script — only of the store, each id folder, each recorded target (opened by file ID, not a
link, inside the id folder, files with one name only) and, for a 1.0 lock, the locked folder itself. It never takes
ownership recursively. Run it from the account that should own the files; if a different administrator account is used,
that account becomes the owner of those few items. Items inside a 1.0-locked folder that belong to the old account
and can't be updated are reported with a pointer to docs/RECOVERY.md section 4 (manual `takeown /r`).

**This path is owner-tested only** (docs/TESTING.md section S): tests and agents never elevate.

## Tests

`Test-RecoverFolderLatch.ps1` (needs PowerShell 7 for the runner; it runs the recovery script in both
`powershell.exe` 5.1 and `pwsh.exe` 7):

```powershell
# once: create the throw-away roots with their marker file
New-Item -ItemType Directory E:\flbench-recover, H:\flbench-recover; New-Item E:\flbench-recover\.folderlatch-bench, H:\flbench-recover\.folderlatch-bench
pwsh -File tools/recovery/Test-RecoverFolderLatch.ps1            # both shells
```

- Builds real states with the Debug Core through `TestHarness/` (a console project outside `FolderLatch.slnx` and
  `build.ps1`; its fake shortcut scanner never reads Recent files or jump lists).
- Runs the recovery script **only with `-Path`** on case folders inside the two roots, with a fake settings folder
  (`-TestSettingsFolder`, `-AppFolder`), `-TestSkipRunKey` (the registry is never read or changed) and TEMP redirected.
- Cases: several v2 locked and unlocked folders on E: and H: with spaces, `&`, Japanese and Chinese names, file and folder
  targets; settings removed with a backup; a second run finds and changes nothing; an old path of 250 characters (files
  inside longer than 260); a 1.0 lock; mid-conversion (M1 done, and cut off before the move); an occupied old path
  (refused, nothing changed, then put back once freed); an EMPTY folder at the old path of a locked and of an unlocked
  folder (listed, removed, put back; a not-empty one next to them untouched; 2.0.2); a hard-linked target whose ID opens
  under its outside name, recorded and denied as 2.0.0/2.0.1 did, in a folder with its own Hidden attribute (the deny is
  lifted, Hidden kept; 2.0.2); kept damaged settings copies removed with a backup (2.0.2); the listed empty folder getting a file before the put-back or being in use (left alone, put back on the next run; 2.0.2); a folder with its own System and Read-only attributes (kept; 2.0.2); a missing origin (left where it is, never guessed; put back
  once the origin is there); a damaged deny record (every item checked, all target denies gone), also on a folder with a link at its path (2.0.2);
  a record whose last line is torn inside a multi-byte character (read, not "damaged"; 2.0.2); a duplicate origin;
  the quick check (a settings file naming a v2 folder and a 1.0 folder in scope and a locked folder outside `-Path`, plus
  a damaged settings file: both found once, the outside folder left locked, the time per drive reported);
  `-WhatIf` and answer N change nothing. After every recovery: same file list and SHA-256 hashes, no Deny Everyone ACE
  on any item, no store, no link, Hidden/System cleared (except the folder's own Hidden).
- Not covered (no elevation in tests): the administrator path and folders owned by another or deleted account; the
  all-drive default scan (run by hand on the test PC, `docs/benchmarks/2026-12-03/recovery-script-run.md`); a 1.0
  conversion cut off half-way through the permission walk (M2).
