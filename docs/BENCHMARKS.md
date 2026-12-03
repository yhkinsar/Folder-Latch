# Benchmarks and measurements

> **Banner:** the measurements in §1–6 are from the 1.0-era builds. §7–8 and [`benchmarks/`](benchmarks/) cover lock v2
> (2.0). The 5 s refresh these numbers mention was removed in 2.0.

Measurements from the 1.0.0 review (branch `claude/full-review`). The raw CSV files are in
[`benchmarks/`](benchmarks/), and the tools that produced them are in [`../tools/bench/`](../tools/bench/).

**Status (2026-12-02): the review was paused by the owner.** Every row below says whether it is complete, partial or
not started. Nothing here was measured on the owner's own folders.

## Machine and method

- **Machine:** the owner's PC, Windows 11 Pro 10.0.26300, Chinese (Traditional) display language, two monitors
  (125 % main, 100 % second), .NET SDK 10.0.404. Normal desktop use went on in parallel, so CPU numbers are only good
  to about ±15 ms per sample (Windows CPU-time granularity is 15.6 ms).
- **Builds measured:**
  - `v1.0.0`: `./build.ps1` on `origin/main` **305f05d** (tag v1.0.0); compressed single-file exe, 46.9 MB.
  - `review`: `dotnet publish` (Release, same csproj) on `claude/full-review` at **7f3b6b6** (fixes 1–9, before the docs
    commit); compressed 46.9 MB, and an uncompressed variant (`-p:EnableCompressionInSingleFile=false`), 102.2 MB.
- **Test copy:** the exe in a throw-away folder with its own `folderlatch.settings.json` (made like
  [`../tools/bench/New-BenchCopy.ps1`](../tools/bench/New-BenchCopy.ps1) does): 3 empty throw-away folders
  (`Alpha`, `Bravo`, `Charlie`) created in the session's temp scratch folder, code `test1234` hashed with **1,000**
  PBKDF2 iterations (fast prompts; the app reads the count from the file), auto-lock **1 min**, lock on start on,
  Win+L lock on, shortcut Ctrl+Shift+F11. The folders were unlocked again with `icacls /remove:d *S-1-1-0` and
  `attrib -s -h` at the end.
- **Runner:** `tools/bench/Harness` starts the test copy on a separate, invisible desktop (`CreateDesktop`
  "FLTestDesk"), so it never takes focus or shows windows on the owner's screen. It drives the UI with window messages
  (posted WM_LBUTTONDOWN/UP on buttons, WM_SETTEXT on the code box, BM_CLICK on message-box buttons, WM_SYSCOMMAND
  SC_CLOSE to close the status window) and samples the process every 30 s (idle) or after each cycle (soak):
  `GetGuiResources` GDI and USER objects, handle count, private bytes, working set, thread count and total CPU time.
- **Limits of this method:** the tray (`Shell_NotifyIcon`) doesn't exist on the hidden desktop, so the tray icon,
  balloons and tray menu were not exercised. Win+L can't be simulated without locking the owner's screen, so it wasn't.
  Context switches and wake-ups were **not** sampled yet.

## Results

### 1. Idle in the tray, v1.0.0, 10 min: **complete**

`FolderLatch.exe --tray`, all 3 folders locked, no interaction. Raw data:
[`benchmarks/2026-12-02/v1.0.0-idle-10min.csv`](benchmarks/2026-12-02/v1.0.0-idle-10min.csv).

| Time | GDI | USER | Handles | Private MB | Working set MB | Threads | CPU ms (total) |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 30 s | 33 | 21 | 358 | 60.0 | 27.8 | 13 | 437 |
| 120 s | 33 | 21 | 358 | 60.2 | 31.8 | 10 | 625 |
| 180 s | 33 | 21 | 352 | 60.3 | 33.2 | 7 | 703 |
| 300 s | 33 | 21 | 352 | 60.6 | 35.0 | 9 | 703 |
| 450 s | 33 | 22 | 356 | 61.2 | 36.6 | 8 | 796 |
| 600 s | 33 | 21 | 352 | 61.5 | 37.0 | 9 | 796 |

- **CPU:** 93 ms from 180 s to 600 s, so **~13 ms per minute** (~0.02 % of one core) once start-up and the memory trim
  are done. This is lower than the "0.2–0.3 %" noted at the 1.0.0 release.
- **Memory:** private bytes **crept by ~1.5 MB in 10 min** (60.0 → 61.5) and the working set grew from 27.8 to 37 MB after
  the trim at start. Whether this levels off is **not yet known**: it is most likely the GC's gen0 budget filling with
  objects allocated on the 5 s refresh (DirectorySecurity objects, lists, strings) until the next collection, but
  this needs a longer run.
- GDI, USER, handles and threads were flat.

### 2. Soak test, v1.0.0, 45 min: **complete**

Raw data: [`benchmarks/2026-12-02/v1.0.0-soak-45min.csv`](benchmarks/2026-12-02/v1.0.0-soak-45min.csv).
285 cycles, **0 failures**. Each cycle:

1. Show the status window (start a second copy, which signals the first).
2. Unlock… → type the code → OK; the folder list shows.
3. Click Unlock on every locked folder row.
4. Every 3rd cycle: Settings → code → Continue → remove one folder (Yes) → **Cancel** (rows rebuilt, nothing saved).
5. Every 2nd cycle: Lock all.
6. Close the window (hides it and the list).
7. Wait 0.6 s, or 7 s every 5th cycle (the memory trim runs), or 70 s every 10th cycle with folders left unlocked
   (auto-lock fires).

Totals: 95 Settings opens with a Remove, 142 Lock all, 29 auto-lock waits.

| After start-up (cycles 5–285) | Min | Max | At the end |
|---|---:|---:|---:|
| GDI objects | 91 | 109 | 91 |
| USER objects | 79 | 85 | 79 |
| Handles | 609 | 637 | 609 |
| Private MB | 59.7 | 73.1 | 61.8 |
| Threads | 13 | 22 | 14 |

- **No GDI, USER, handle, thread or private-memory leak:** every counter goes back to the same level after each
  cycle. The maxima are moments when Settings was open.
- CPU while being driven non-stop: 49.6 s in 46 min (expected, not idle).

### 3. Disk writes: **complete for what the soak covers**

- `folderlatch.settings.json` had the same SHA-256 and the same LastWriteTime after the idle run and the 45-min soak
  (95 Settings opens, all cancelled): **no writes without Save**.
- No other files appeared next to the exe. `%TEMP%\.net\` has no FolderLatch folder: the single-file exe extracts
  nothing to disk (no native libraries to extract).
- From reading the code: the settings file is written only by `SettingsStore.Save` (Setup "Start", Settings "Save")
  and deleted by `Delete` (last folder removed). The HKCU Run value is written only on those saves.
  `SettingsStore.CreateDefault` creates and deletes a probe file next to the exe **only when no settings file exists
  there yet** (first run). Not measured: whether Save rewrites the file and the Run value when nothing changed
  (it does, by reading the code; see the review plan).

### 4. Cost of the 5 s refresh's ACL reads: **complete (micro-benchmark)**

`Latch.GetState` on the 3 locked test folders, 300 rounds, from PowerShell 7.6 (.NET 10) loading
`FolderLatch.Core.dll`: **0.117 ms per round of 3 folders, ~0.04 ms per folder** (including PowerShell overhead).
At 12 ticks per minute that is < 5 ms per minute even with 10 folders. Very large folders don't change this:
`GetState` reads only the folder's own DACL, never its children.

### 5. Exe size: **complete**

| Build | Exe |
|---|---:|
| v1.0.0 / review, compressed (current) | 46.9 MB (49,226,056 bytes) |
| review, uncompressed | 102.2 MB |
| ReadyToRun variants | not built |

### 6. Idle in the tray, review build 7f3b6b6: **partial (3 min of a planned 30 min)**

Stopped when the owner paused the review. Raw data:
[`benchmarks/2026-12-02/review-7f3b6b6-idle-PARTIAL-3min.csv`](benchmarks/2026-12-02/review-7f3b6b6-idle-PARTIAL-3min.csv).

| Time | GDI | USER | Handles | Private MB | Working set MB | Threads | CPU ms |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 30 s | 30 | 20 | 354 | 52.0 | 13.9 | 13 | 296 |
| 120 s | 30 | 20 | 353 | 53.1 | 19.0 | 10 | 375 |
| 180 s | 30 | 20 | 349 | 53.1 | 20.9 | 7 | 390 |

At the same points v1.0.0 had 33 GDI, ~60 MB private and 28–33 MB working set. Too short to judge CPU or the creep;
the full run is still needed.

### 7. Lock at scale: per-file ACL lock vs junction-swap prototype: **complete**

Tool: [`../tools/bench/LockScale/`](../tools/bench/LockScale/) (prototype in `JunctionLatch.cs`). Raw data:
[`benchmarks/2026-12-02/lock-scale.csv`](benchmarks/2026-12-02/lock-scale.csv).
Synthetic trees `tree\Lxxx\Myy\fzz.txt` (50 folders per L, 21 empty files per folder; same files-per-folder ratio as
the owner's big folder), built fresh for each size and deleted afterwards. **H:** local SSD. **E:** Synology iSCSI LUN
on HDDs, the same kind of storage as G: (G: itself was not touched). Non-elevated, medium integrity, like the app.
Disk numbers are the volume's IOCTL_DISK_PERFORMANCE counters (other activity on the volume is included).

| Items | Drive | Per-file lock | Per-file unlock | Written per lock | Junction lock | Junction unlock | Junction adopt (once) |
|---:|---|---:|---:|---:|---:|---:|---:|
| 49,545 | H: SSD | 4.8–5.0 s | 4.9–5.4 s | ~230 MB | < 1 ms | < 1 ms | 17 ms |
| 149,736 | H: SSD | 24.7–25.7 s | 22.5–23.9 s | ~840 MB | < 1 ms | < 1 ms | 20 ms |
| 499,854 | H: SSD | 77 s | 82 s | 2.9 GB | 1 ms | < 1 ms | 49 ms |
| 49,545 | E: iSCSI HDD | 5.4–5.7 s | 5.7–6.7 s | ~180 MB | < 1 ms | < 1 ms | 10 ms |
| 149,736 | E: iSCSI HDD | 28–33 s | 25–27 s | ~770 MB | 1 ms | < 1 ms | 23 ms |
| 499,854 | E: iSCSI HDD | **193 s** | **159 s** | 2.9 GB | 1 ms | < 1 ms | 5.0 s |
| ~552,000 (G:\1, extrapolated) | iSCSI HDD | **~3.5 min** | **~3 min** | ~3.2 GB | ~1 ms | ~1 ms | seconds |

- Locking an already-locked folder takes 0.1–0.3 ms at every size (reads only the folder's own ACL).
- CPU is ~40 s per 500k lock on both drives; the rest of the E: time is waiting on the NAS.
- **Any** DACL write through .NET's `SetAccessControl` (SetNamedSecurityInfo) walks the whole tree, even for an ACE
  that is not inherited (500k: 78 s on H:, 193 s on E:). Only `SetFileSecurity` writes one folder.
- **Interrupted lock** (lock process killed at 10 % / 50 % of its run, as a shutdown would): the top folder's ACE is
  written **last**, so the folder reads **Unlocked**, is not Hidden, lists normally, and 34–80 % of the files have no
  deny while the rest do. Locking again fixes it completely. Inferred from the code (not run): `Latch.Unlock` on such a
  folder finds no ACE and writes nothing, so the files that did get the deny stay unreadable while the app shows
  Unlocked. This corrects REVIEW-PLAN E, which assumed a cut-off lock leaves the folder hidden and unlistable.

Junction swap, protection checks (all sizes): while locked the old path is gone (file and listing "not found"), the
store and the id folder can't be listed, **a file opens by its exact real path**, and subfolders of the real path list
if their path is known. Extra checks on a small tree:

- **Old shortcuts and Recent files are not blocked.** A shortcut made through the junction resolved, after the lock,
  to the real path in the store (NTFS object-ID link tracking) and the file opened. Recent-files entries are shortcuts.
- Apps that normalise paths learn the real path: `GetFinalPathNameByHandle` on a file opened through the junction
  returns the store path.
- Removing the junction while a file is open or an exe runs from inside works; both keep running.
- Renaming the real folder (adopting it, or giving it a new random id on each lock) fails if any file inside is open.

### 8. Junction swap + targeted shortcut deny ("option 1") prototype: **complete (prototype)**

Tool: [`../tools/bench/ShortcutLatch/`](../tools/bench/ShortcutLatch/) (`Latch1.cs`). Raw data:
[`benchmarks/2026-12-02/shortcut-latch.csv`](benchmarks/2026-12-02/shortcut-latch.csv) (timing rows and every
PASS/DIFF check). 49,545-item synthetic tree (same shape as section 7) on H: (SSD) and E: (iSCSI HDD), non-elevated.
Lock = scan shortcut sources -> append targets (file ID) to a write-ahead record in the store -> explicit non-inherited
Deny Everyone on each target (file: ReadData|Execute, folder: ReadData; NtSetSecurityObject on a handle opened by file
ID, i.e. what SetFileSecurity does, no tree walk) -> remove junction -> deny ReadData on the id folder. Unlock reverses it.
Shortcut sources were synthetic files in the bench root only (the owner's Recent/jump lists/Desktop/Start Menu were
not read).

Feasibility (H: and E:, both work, non-elevated):

- (a) `FSCTL_CREATE_OR_GET_OBJECT_ID` with a FILE_READ_ATTRIBUTES handle works; `OpenFileById(ObjectIdType)` with any
  directory on the volume as hint (bench root or volume root) opens the file/folder and `GetFinalPathNameByHandle`
  returns its path. Still works when the parent folder denies ReadData|Execute. `OpenFileById(ExtendedFileIdType)`
  with READ_CONTROL|WRITE_DAC can add and remove the deny under such a parent. **H: reports volume serial 0** (in
  FILE_ID_INFO and `fsutil`), so the record must key on the volume GUID, not the serial alone.
- (b) Links made through the junction by `IShellLink.SetPath` + `IPersistFile.Save` store the junction path (LinkInfo
  and IDList) and a 96-byte tracker block whose object ID equals the target's NTFS object ID (the shell creates it).
  A manual MS-SHLLINK parser and `IShellLinkW` + `IShellLinkDataList.CopyDataBlock(0xA0000003)` give the same object
  ID. Loading with STGM_READ and `Resolve(SLR_NO_UI|SLR_NOUPDATE)` leave the .lnk byte-identical.
- (c) automaticDestinations-ms: `StgOpenStorageEx(STGM_READ|STGM_SHARE_DENY_NONE)` fails with STG_E_INVALIDFLAG
  (0x800300FF); adding STGM_TRANSACTED works, also while another handle has the file open for writing with
  FileShare.Read. A file held with FileShare.None can't be read or copied (0x80070020): retry later.
  customDestinations-ms: links found by their header signature. Only SYNTHETIC jump-list files were tested.

Timings (ms; TOTAL is the whole lock/unlock; scan = reading N .lnk/jump-list files and opening each target by object ID):

| Drive | Targets | Scan | Deny ACEs | Junction | Id-folder deny | **Lock total** | Lock again (no-op) | **Unlock total** |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| H: SSD | 10 | 19 | 7.6 | 0.6 | 0.2 | **37** | 6 | **3.4** |
| H: SSD | 100 | 36 | 12.5 | 0.2 | 0.1 | **54** | 32 | **9.5** |
| H: SSD | 1,000 | 223 | 71 | 0.3 | 0.1 | **302** | 261 | **67** |
| E: iSCSI HDD | 10 | 23 | 7.1 | <1 | 0.2 | **40** | 9 | **3.6** |
| E: iSCSI HDD | 100 | 33 | 12.9 | <1 | 0.2 | **50** | 38 | **10** |
| E: iSCSI HDD | 1,000 | 312 | 78 | <1 | 0.1 | **394** | 298 | **68** |

Disk writes: inside the lock/unlock window only the record flush shows (0.02–0.3 MB, 3–8 ops); the ACE writes go to
the cache. Lock/unlock + 5 s settle: 10–100 targets 0.03–0.7 MB (5–30 ops), the same as the 5 s idle baseline
(0–0.4 MB); 1,000 targets ~9–13 MB (~1,500–2,000 ops), partly the still-flushing creation of the 1,000 test links
(idle baseline right before: 1.6–6.8 MB). Compare ~230 MB per lock for the per-file ACL lock at this size.

Protection checks (all PASS on both drives, every target count; 110 checks per drive):

- While locked: old path gone (not found); store and id folder can't be listed; for every shortcut kind the target
  Windows resolves (Resolve with link tracking) is denied: .lnk to a file, .lnk to a subfolder (listing denied), .lnk
  without tracker data (resolves to the old path: not found), .lnk whose path is stale after a rename (tracker only:
  resolves to the real path, denied), .lnk to the real store path (what apps that normalise paths record), a link inside
  a synthetic customDestinations-ms and inside a synthetic automaticDestinations-ms. Every recorded target is denied by
  its real path. Shortcut and jump-list files are byte-identical after scan + resolve.
- Known gap, as expected: a file with no shortcut opens by its exact real path; a subfolder lists by exact path.
- A file opened through the junction before the lock still reads and writes after it.
- After unlock: everything opens again, no FolderLatch ACE left on any shortcut target or the id folder, record deleted.

Shell delete of the junction while unlocked (IFileOperation, H: and E:): **the real files survive** (47,250/47,250).
With FOF_ALLOWUNDO|FOFX_RECYCLEONDELETE the junction itself is moved to `$RECYCLE.BIN\<SID>\$R...` and stays a junction
to the real folder (result 0x00270008, COPYENGINE_S_DONT_PROCESS_CHILDREN); without ALLOWUNDO only the link is removed.
On disk this then reads as "junction missing, no id-folder deny" (PartialHidden); the bench restored it by removing the
recycled junction and its `$I` file and recreating the junction. Emptying that item and restoring it (with and without a
name clash) are in section 8a.

Interrupted lock/unlock (child process exits after a step; then lock or unlock again in-process, then a final unlock):
all 14 cases PASS. Cut after scan: state Unlocked, nothing written. After record / after 3 of 10 ACEs: folder still
visible, state PartialVisible (junction + non-empty record). After junction removal (lock) or after the id-folder deny
removal / some ACE removals / record deletion (unlock): folder hidden, id folder listable, state PartialHidden. In every
case a second lock ends Locked with 10/10 targets denied and a second unlock ends Unlocked with 0/10, and the final
unlock left nothing behind.

Findings beyond the checks:

- Scan cost is ~0.2–0.3 ms per link; for the product's default sources (Recent can hold hundreds to thousands of
  entries) expect 0.1–1 s per lock, run on every lock (a re-lock rescans).
- The first prototype looked a tracker object ID up only on the store's own volume; with folders on several volumes that
  misses targets (fixed, section 8b). G: and network paths are refused before any open.
- The id-folder deny and a folder-target deny have the same mask (ReadData); the state check looks only at the id folder.

### 8a. Recycle Bin after the junction was deleted to the bin (while unlocked): **complete**

Tool: `ShortcutLatch recycle <root> 2200 <csv> --verbs` (`RecycleCheck.cs`, `ShellOps.cs`, `ShellVerb.cs`). Raw data:
[`benchmarks/2026-12-02/shortcut-latch-recycle-multi.csv`](benchmarks/2026-12-02/shortcut-latch-recycle-multi.csv). One
throw-away tree per case (2,202 items, 2,100 files), on H: and E:; identical results on both. Only the bin items the
run created were touched (each is recorded by path, must still be a junction to its own real folder); the whole bin is
never emptied, and the bin directory listing was identical before and after each run (no leftover, nothing removed).
The shell's bin folder is not enumerated (that would list every drive's bin); one item is addressed by its full `$R` path.

- **a. Emptying that one item**: `IFileOperation.DeleteItem($R)` without FOF_ALLOWUNDO (hr 0x00270008, 62 ms) removes only the
  link: 2,100/2,100 real files survive, id folder and store (with its deny) intact. The `$I` file is left behind by this
  call. The item's own "delete" context-menu verb (what Delete does in the bin) shows a "Delete Folder" confirmation (the
  bench answered Yes in its own process) and then removes `$R` and `$I`; files survive. SHEmptyRecycleBin was not used
  (forbidden), so "Empty Recycle Bin" itself is untested; both paths above are per-item.
- **b(i). Restore with no junction at the old path** (`MoveItem($R -> old path)` and the "undelete" verb): the junction
  is back, state Unlocked, the folder opens, 2,100 files visible. Both leave the `$I` file behind (even 3 s later).
- **b(ii). Restore after FolderLatch recreated the junction (name clash)**:
  - plain `MoveItem` (NOCONFIRMATION, no rename flag): fails, hr 0x80270028, aborted; `$R` and `$I` stay in the bin;
    nothing changes.
  - `MoveItem` + FOF_RENAMEONCOLLISION: a second junction `tree - Copy` (localised: `tree - 複製`) to the same real folder
    appears next to the first, `$R` is gone, `$I` left behind. Files intact. FolderLatch's state (which looks only at the
    old path) stays Unlocked, so this extra visible junction is not noticed by it.
  - "undelete" verb with UI suppressed (CMIC_MASK_FLAG_NO_UI): returns success, `$R` disappears, the recreated junction
    is kept (same creation time), no second folder, nothing lost. What Explorer's interactive Restore asks in this case is
    unverified (no UI was driven).
  - In no variant was any real file lost, overwritten or merged.
- **c. State and repair**: after the delete to the bin the app sees PartialHidden (no junction, no id deny, no record).
  A normal Unlock repairs it (junction recreated, Unlocked, folder opens); a normal Lock from there ends Locked. Restoring
  the bin item while the folder is Locked brings the junction back on top of the id-folder deny: Inconsistent (listing
  denied; a file by exact path still opens, the known gap); either Lock or Unlock repairs it.

### 8b. Several folders on different drives locked together: **complete (prototype)**

Tool: `ShortcutLatch multi <hRoot> <eRoot> 3300 <csv>` (`MultiLock.cs`, `LatchSet.cs`, `Latch1.ScanMulti`, `Volumes.cs`). Same
CSV. Folders A and B on H: sharing one store, C on E: (iSCSI HDD), 3,303 items each; 45 shortcuts (12 file links, a
folder link, a link to the real store path, a stale-path link found only by its tracker, per folder) in one source dir.
Volumes are told apart by volume GUID path (`GetVolumePathName` + `GetVolumeNameForVolumeMountPoint`); the serial is 0 on H:.

- **Fix**: the scan used one hint handle, so object IDs were looked up on one volume only. `ScanMulti` reads each source
  file once, tries each tracker object ID on every involved volume (one hint per volume) and assigns the hit to the folder
  whose real path contains it. Control (old behaviour, lookup on the first volume only): E: found 14/15 targets, 0 via
  object ID (misses the stale-path link); per-volume lookup: 15/15/15, all via object ID.
- **Verified per folder (3 cycles, 107 PASS, 0 DIFF)**: old path gone, store and id folder not listable, scan found all 15
  targets, every shortcut's resolved target denied (15/15), every recorded target denied by its real path; after unlock all
  open again, no FolderLatch ACE on any target or id folder, record removed, shortcut files byte-identical.
- **Missing folders**: the list also held an unused drive letter, a deleted parent folder and a folder on G: (path string only,
  never opened). "Lock all" skipped exactly these three with a reason, locked the other three, created nothing at the skipped paths.
- Timings, 3-folder set (ms; second and third cycle in brackets): scan alone 18 (15, 14); **lock all 85 (33, 34)** =
  availability checks 5 (4, 6) + scan 17 (14, 15) + record/denies/junction/id-deny 63 (15, 14); lock all again (no-op,
  rescans) 27 (20, 23); **unlock all 16 (11, 10)**.

### 8c. Can someone at the PC delete or lose a LOCKED folder's files? **complete**

Tool: `ShortcutLatch deletetest <hRoot> <eRoot> <csv>` (`DeleteTest.cs`, `ShellVerbFs.cs`; reuses `ShellOp`, `ShellVerb`, `RecycleCheck`). Raw data:
[`benchmarks/2026-12-02/delete-test.csv`](benchmarks/2026-12-02/delete-test.csv) (one row per drive x target x action, with the
exact result codes, state and recovery text). A fresh throw-away tree of 2,202 items (2,100 files, 102 folders) per scenario, on H: (SSD) and E:
(iSCSI HDD), run as the same non-elevated user that locked it. Targets: **T1Store** = option 1's store `.latch-store` (always
denied ReadData), **T1Id** = the locked id folder inside it (option 1 locked: junction gone, id folder denied ReadData),
**T2** = today's lock (`Latch.Lock`: inherited Deny Everyone ReadData|ExecuteFile + Hidden/System) on the folder itself, and
**T0** = the same tree **not locked** (control: shows each action really deletes or moves when nothing blocks it).

Files are counted by **exact path** (the listing is denied), so a partial delete is visible precisely. "Recoverable" = the
owner's unlock (FolderLatch's own `Latch.Unlock` / `Latch1.Unlock`, or the RECOVERY steps `attrib -s -h` +
`icacls /remove:d *S-1-1-0` when the folder was moved) makes the listing work and shows the same file count. Only bin items this run created
were touched (found by their `$I` file naming our path); the whole bin was never emptied or enumerated through the shell; the
user's bin directory on that volume was identical before and after **every** scenario (104 of 104 pass). Dialogs of this process were
auto-answered (first = Yes, later = Cancel); none appeared.

Outcome per action (identical on H: and E:; "2100/2100" = files left of 2,100, folders 102/102, lock still in place, still denying, recoverable, unless stated):

| Action | T0 control (unlocked) | T1Store / T1Id (option 1) | T2 (today's lock) |
|---|---|---|---|
| a. Recycle, `IFileOperation` (FOF_ALLOWUNDO) | into the bin, 2100/2100 | **refused** 0x80070091 (directory not empty), aborted; 2100/2100 | same, 2100/2100 |
| a. Recycle, context-menu "delete" verb | into the bin | call returns 0, **nothing happens**, no dialog; 2100/2100 | same |
| b. Permanent delete (Shift+Delete, no ALLOWUNDO) | all gone (0/2100) | **refused** 0x00270003, aborted; 2100/2100 | same |
| c. `cmd /c rd /s /q` | all gone | exit 145 (dir not empty); 2100/2100 | same |
| c. PowerShell `Remove-Item -Recurse -Force` | all gone | exit 1, access denied; 2100/2100 | same |
| d. Recycle, then permanently delete the `$R` / bin "delete" verb | all gone | **n/a, never reached the bin** (step a refused) | n/a |
| d. Recycle, then restore (`MoveItem`, "undelete" verb) | back, 2100/2100 | n/a | n/a |
| e. Same-volume shell move (rename) to another folder | moved, 2100/2100 | **succeeds** (0x00270008); 2100/2100, lock moves with it (see below) | **succeeds**; 2100/2100, lock moves with it |
| e. Cross-volume shell move (H: <-> E:) | moved | **refused** 0x80270021, aborted; source untouched, nothing created at the destination | same |

Findings:

- **No action loses a file, for either design.** Every delete path (shell to bin, shell permanent, verb, `rd`, `Remove-Item`) is
  stopped because the folder cannot be listed (the shell reports "directory not empty", the command line "access denied"):
  there are no partial deletions (files 2100/2100 and folders 102/102 after every refused action, on both drives). The bin
  never receives a locked folder, so "Empty Recycle Bin" cannot lose one (the d rows are n/a; with T0 the same d and restore steps work, so
  the harness can see them). Nothing was left half-copied by the cross-volume move.
- **A same-volume move/cut-paste is the one thing that works, for both designs.** The folder (T2) or the store / id folder (option 1) is
  renamed into another folder with all files and the lock intact (still denied, still hidden). The owner can recover with the
  RECOVERY steps on the new path (2100/2100 listed after unlock). The app no longer finds it: for T2 `GetState(old path)` says
  Missing; for option 1 the old path is gone and the prototype's state probe throws because the id folder is missing (the product must handle that).
  For option 1 moving the store moves every id folder in it (all locked folders on that volume) at once.
- Option 1 and today's lock behave the same in every row. One difference exists only by exact path: someone who already knows an
  exact path can delete there. **f.** `File.Delete` of one exact file path succeeds on T1Store, T1Id and T2 (2099/2100).
  **g.** `rd /s /q <exact subfolder path>` (half the tree, 1,050 files) **succeeds on option 1** (1,050/2,100 left, id folder still locked)
  because only the id folder itself denies listing and its subfolders list; on T2 it fails (2100/2100) because every subfolder inherits the deny.
  This is the known "a file opens by its exact real path" gap (section 7/8) extended to deleting; the path is learned from Recent, a
  shortcut or an app that normalises paths.
- Unlocked option 1 is an ordinary folder: deleting a file through the junction path deleted the real file (2099/2100, both drives), as expected.
- H: and E: gave identical results for every action (same codes, same counts).

Not tested: Explorer's interactive Delete key / drag to the bin (UI not driven; the same `IFileOperation` and verb were called);
"Empty Recycle Bin" itself (forbidden, and nothing reached the bin); deleting from a second Windows account or as administrator
(takeown); a locked folder with files open; third-party tools (Everything, 7-Zip, Total Commander) which may enumerate differently;
what the shell does on a volume with the bin disabled or a size limit; a locked option-1 folder with per-file shortcut targets
(none were created here, so no per-file denies were present); the cross-volume move of a folder that is small enough to be copied by another method.

### 8d. A real program (VS Code) installed inside an option-1 folder, then locked: **Case A complete; Case B not run**

Tool: `tools/bench/ShortcutLatch/Test-InstalledApp.ps1` (+ read-only helpers `lnkinfo`, `procpath`, `finalpath`, `probe`, `acecheck` in `AppTest.cs`;
adopt/lock/unlock/cleanup are the prototype's own). Raw data: [`benchmarks/2026-12-02/installed-app-caseA.csv`](benchmarks/2026-12-02/installed-app-caseA.csv)
(one row per check) and [`installed-app-caseA-notes.txt`](benchmarks/2026-12-02/installed-app-caseA-notes.txt) (transcript). Throw-away root on
`E:\flbench-lockscale` (iSCSI), non-elevated. Program: VS Code 1.149.0 **user** installer from Microsoft (Authenticode valid, Microsoft Corporation),
Inno Setup silent, tasks `!runcode !associatewithfiles !addcontextmenufiles !addcontextmenufolders !addtopath desktopicon`; Code always started with
`--user-data-dir`/`--extensions-dir` in a scratch folder. **Case A**: the empty folder was adopted first (store + junction `tree`), the installer was given
`/DIR=...\tree\VSCode`.

**Key answer: no registration recorded the real store path.** Everything the installer wrote holds the junction path
(`E:\...\tree\VSCode\...`), because the installer was handed the junction path and does not normalise it:

| Written by the installer | Value |
|---|---|
| HKCU Uninstall `{771FD6B0-...}_is1`: `InstallLocation`, `Inno Setup: App Path`, `DisplayIcon`, `UninstallString`, `QuietUninstallString` | junction path (`...\tree\VSCode\`, `...\Code.exe`, `...\unins000.exe`) |
| HKCU App Paths `code.exe` (Default) | junction path `...\VSCode\Code.exe` |
| HKCU Classes `VSCodeSourceFile` (`shell\open\command`, DefaultIcon) and `Applications\Code.exe` | junction path |
| Start Menu `Visual Studio Code.lnk` and Desktop `Visual Studio Code.lnk` | LinkInfo, IDList and shell path = junction path; 96-byte tracker block; object ID `a3cebcd9-...` = the real `Code.exe`'s own NTFS object ID (equal to the one read from the file) |
| Run / RegisteredApplications / environment `Path` | nothing written |
| `GetFinalPathNameByHandle` of the running `Code.exe` (launched via the junction path) | the real store path `...\.latch-store\<id>\VSCode\Code.exe`; but the process image path (`QueryFullProcessImageName`) shows the junction path |

The installer puts most of the program in one versioned subfolder (`VSCode\fd90a6deb0\...`; about 3,800 items in all, 7 entries at the top of `VSCode`) and `Code.exe`, `unins000.exe` and `bin\` at the top.
Both shortcuts point to the same file, so the scan found **1 target** (`Code.exe`, via object ID; 2 links, 0.1 s for lock incl. process start).

Case A results (identical expectations written first; "locked" = state Locked: junction gone, id folder denied, `Code.exe` denied by file ID):

| Action | Locked | After unlock |
|---|---|---|
| Running Code (started from the shortcut target) for 30 s after the lock | **kept running**, responsive, same 9 child processes at every 5 s sample; its main.log has no error from the lock (one unrelated Node deprecation warning). It was not made to need a new file (see "not tested") | closed by the script |
| Launch the shortcut's resolved target (junction path) | **fails**, Win32 error 2 (file not found: the junction is gone) | launches |
| Launch the uninstall entry's `DisplayIcon` (junction path) | fails, error 2 | launches |
| Open the uninstall entry's `UninstallString` path (`unins000.exe`, opened only) | not found | opens |
| Launch `Code.exe` by its REAL store path | **fails, error 5 (access denied)**: `Code.exe` is a shortcut target, so it carries the per-file deny | launches |
| Open `unins000.exe`, `bin\code.cmd` by real store path | **opens** (not a shortcut target: known gap) | opens |
| Run `rg.exe --version` (inside `VSCode\fd90a6deb0\...`) by real store path | **runs** | runs |
| List `...\tree\VSCode` (junction path) | not found | lists 7 entries |
| List the real `...\.latch-store\<id>\VSCode` by exact path | lists 7 entries (known gap: only the id folder itself is denied) | lists |
| Code started normally again for 8 s | n/a | runs, 10 child processes |

- Unlock: state Unlocked, junction back, 0 of 3,825 entries under the real folder carry a Deny Everyone ACE; both shortcut files byte-identical before the lock,
  after the lock and after unlock.
- Practical meaning: the app's own launch routes (Start Menu, Desktop, App Paths, Open-with, uninstall entry) all go through the junction, so they stop with
  "file not found" while locked; the real store path is not recorded anywhere, so the gap (exact path) only matters to someone who knows it. `Code.exe` is
  denied by file ID and so is the one file that cannot be launched even by exact real path; everything else in the folder still opens or runs by exact path.
  The uninstaller (`unins000.exe`) is runnable by real path while locked, but its registered path is not found; uninstalling is done after unlocking.
- Uninstall (`unins000.exe /VERYSILENT`, after unlock): exit 0, uninstall entry, Start Menu and Desktop shortcut, App Paths, `VSCodeSourceFile`, the
  Explorer-context-menu package and all files gone; prototype cleanup removed the root.

**Things the installer and the running program did that were outside the approved scope (found after the run):**

1. The installer registers the Windows 11 Explorer context-menu package (`Add-AppxPackage`, `Microsoft.VisualStudioCode`) even with both context-menu
   tasks off (installer log: `addcontextmenufiles=false ... shouldUseWindows11ContextMenu=true`). The uninstaller removed it (no `Microsoft.VisualStudioCode`
   package afterwards).
2. Running Code created, outside the scratch folder, `HKCU\Software\Classes\vscode` (the `vscode://` URL protocol handler, command =
   `"<junction path>\Code.exe" --open-url -- "%1"`) and `%USERPROFILE%\.vscode` (`argv.json`, `cli`, `agent-plugins`; `--extensions-dir` does not move these).
   The uninstaller does **not** remove either; they were left in place, not deleted by the test (registry and that folder are outside the approved scope).
   The protocol key now points to a deleted file.

For a product this means: an installer that registers the junction path (all ordinary installers will) keeps working through the junction, so FolderLatch
needs no special handling of uninstall entries, App Paths or Start Menu links; the targeted deny on the shortcut target (here `Code.exe`) is what additionally
blocks the exact real path for that one file.

Not tested / open: Case B (install into a plain folder, then adopt; adopting while Code runs from it) was **not run** because of the unrequested context-menu
package and runtime registrations above; the script supports `-Case B`. Whether the running instance breaks when it needs a new file (opening a new window
spawns `Code.exe --type=renderer`, which the deny on `Code.exe` would block) was not exercised: no UI was driven and no launch was possible while locked.
VS Code's own updater (`inno_updater`, versioned subfolder swap) was not run. Other installers (MSI, per-machine, elevated) not tested.

### Not started

- Soak test of the review build.
- ~~Idle and start-up of the uncompressed exe; start-up timing of compressed vs uncompressed vs ReadyToRun.~~ Done: [`benchmarks/2026-12-02/packaging.md`](benchmarks/2026-12-02/packaging.md).
- Context switches / wake-ups per minute while idle.

- Open latency of the status window and Settings, hidden-and-reused vs created on demand.

## Recovery script, whole PC (2026-12-03)

Six drives (~1.12 M folders), no `-Path`, Windows PowerShell 5.1: scan 596 s with the old sequential scan (cold cache)
vs ~22–27 s with the folder-only parallel scan (warm cache; slowest drive H:). Same-cache comparison per drive: the new
listing is 1.4–1.8 times faster with identical findings. Five test folders put back and verified (hashes, no Deny ACE,
no store). Details: [`benchmarks/2026-12-03/recovery-script-run.md`](benchmarks/2026-12-03/recovery-script-run.md).

## Other findings from the harness

- **WM_CLOSE bug (fixed in the review):** posting a plain `WM_CLOSE` to the status window (close reason
  TaskManagerClosing) closed and disposed it while the app kept running in the tray. The window never came back:
  the second-instance "show" request was ignored, and `SendMessageTimeout` to the old handle failed. This is why the
  harness closes the window with `WM_SYSCOMMAND SC_CLOSE` (what the X button sends).

## Measurements from the v0.2 → v1.0 build session (2026-12-02)

Owner's PC: Windows 11 (build 26300, Chinese Traditional), two monitors (DISPLAY1 2560×1440 at 125 %, DISPLAY2 at 100 %).
Throw-away test folders only. Scripts: `tools/bench/Measure-IdleUsage.ps1`, `Measure-MonitorSwitch.ps1`,
`Capture-Windows.ps1`, `Capture-Setup.ps1`.

### Idle in the tray (`--tray`, 20 s warm-up, then 60 s)

| Build | CPU per 60 s | Private | Working set | Threads | Handles | Exe |
|---|---|---|---|---|---|---|
| v0.2.0 release | 141 ms (≈0.23 % of one core) | 60.6 MB | 132.0 MB | 10 | 365 | 46.9 MB |
| v1.0 UI, before tuning | 203 ms | 61.5 MB | 133.3 MB | 10 | 370 | 46.9 MB |
| v1.0 UI + trim + no concurrent GC (shipped) | 172–203 ms | 60.4 MB | 33.6 MB | 10 | 373 | 46.9 MB |
| same, **uncompressed** single file | 188 ms | **20.8 MB** | 33.6 MB | 10 | 371 | **102.2 MB** |

Most idle CPU is the 5 s `Refresh` timer (`Latch.GetState` reads every folder's ACL). Most private memory with
compression on is the decompressed bundle. Decision so far: keep it compressed and revisit in the review.

### Moving a window between monitors with different scaling

WM_NULL round trip after `SetWindowPos`, average of 6 moves:

| DPI mode | Settings window | Status window |
|---|---|---|
| PerMonitorV2 (v1.0 before release) | 424 ms | 82 ms |
| + cached text measuring | 409 ms | — |
| + whole-tree SuspendLayout | 410 ms | 86 ms |
| + classic Segoe UI instead of the variable font | 401 ms | — |
| + WM_SETREDRAW off during rescale | 396 ms | — |
| **SystemAware (shipped in v1.0)** | **3 ms** | **3 ms** |

Form-level `OnDpiChanged` alone took ~130 ms for 56 controls; the rest went to child windows' own DPI messages.
Creating a font: "Segoe UI Variable Text" 0.50 ms, "Segoe UI" 0.02 ms (not the bottleneck).

### Lock mechanism smoke tests

- `--lock` on a v0.1-format settings file: migrated and locked (ACE `Everyone:(OI)(CI)(DENY)(RD,X)`, Hidden+System).
- Two folders plus one missing: both locked and unreadable, missing skipped, exit code 0.
- Without the code, UI Automation found no folder names or paths in the status window.
