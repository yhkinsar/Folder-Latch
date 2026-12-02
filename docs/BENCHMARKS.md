# Benchmarks and measurements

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

### Not started

- Soak test of the review build.
- Idle and start-up of the uncompressed exe; start-up timing (launch → window, launch → tray) of compressed vs
  uncompressed vs ReadyToRun.
- Context switches / wake-ups per minute while idle.

- Open latency of the status window and Settings, hidden-and-reused vs created on demand.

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
