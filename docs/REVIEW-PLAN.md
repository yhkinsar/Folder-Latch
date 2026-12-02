# Review plan: optimisation and bug review after 1.0.0

Status on 2026-12-02: **paused by the owner**, to continue in a new session that also rethinks the lock design.
Branch `claude/full-review`, cut from `origin/main` 305f05d (v1.0.0). Not pushed, no PR.
Measurements so far: [`BENCHMARKS.md`](BENCHMARKS.md). Tools: [`../tools/bench/`](../tools/bench/).

## Done so far

Each fix is its own commit. Verification: all 114 Core tests pass (Debug build; 109 before, 5 added). The app was
checked with the bench harness where noted. **None of these has been checked by hand by the owner yet, and
`./build.ps1` has not been run on the branch tip.**

| Commit | What it fixes | How it was verified |
|---|---|---|
| a6e3467 Keep working after a cancelled sign-out or shutdown | `SessionEnding` set the "exiting" flag, so after Windows cancelled a shutdown (an app with unsaved work blocked it) the tray icon, status window and balloons stopped updating until restart. Now `SessionEnding` locks all and keeps running; only `SessionEnded`/exit mark the app as exiting. | Code review; builds. Not yet tested with a real cancelled restart (TESTING item added). |
| d0a1f98 Hide the status window on End task instead of closing it | A plain WM_CLOSE (close reason TaskManagerClosing) closed and disposed the status window while the app stayed in the tray; it never came back and Unlock… would throw ObjectDisposedException. Now hidden like the X button. | Reproduced with the harness on v1.0.0 (window destroyed, second-instance "show" ignored). Fix not yet re-run with the harness. |
| 90b4aaf Don't lay out the hidden status window every 5 seconds | The 5 s refresh rebuilt and laid out the hidden window every tick. Now only the tray updates while hidden; the window is brought up to date just before it shows; the rows are still removed as soon as the list hides. | Builds; partial idle run (BENCHMARKS §6). Full idle and soak still to run. |
| 8b12439 Hide the folder list when the status window is minimized | Privacy: a minimized window with the list open could be restored from the taskbar by anyone, who could then unlock folders without the code. **Behaviour change, owner to confirm.** | Code review; builds. |
| a99bf2e MemoryTrim: use the current-process pseudo-handle | `Process.GetCurrentProcess()` was never disposed. | Code review; builds. |
| 569273c Treat damaged settings entries safely | `"Folders": [null]` crashed start-up (NullReferenceException); a damaged code salt/hash only failed at the first Unlock… (unhandled FormatException). Null entries are dropped; an unreadable code is reported like a damaged file (Setup). | 5 new Core tests (`SettingsMigrationTests`). |
| 76fc254 Setup no longer takes over folders from an unfinished settings file | Deleting only `CodeHash` from the settings file opened Setup with the latched folders already listed, so a new code could be set for them without the "don't adopt a latched folder" check. Setup now starts with an empty list. | Code review; builds. TESTING item added. |
| a92e124 Dispose the Process returned when opening a folder | `Process.Start(explorer)` returned a Process whose handle was only released by the finalizer. | Code review; builds. |
| 7f3b6b6 Count auto-lock time with a monotonic clock | Auto-lock used `DateTime.UtcNow`, so setting the clock back postponed it. Now `Environment.TickCount64` (also counts during sleep). | Code review; builds. Not yet re-run with the harness's auto-lock waits. |
| 3780b0d Docs | CHANGELOG `[Unreleased]`, DESIGN (refresh, auto-lock clock, sign-out, Setup, privacy), TESTING items. | Reviewed. Wording about Task Manager is cautious: not verified that today's Task Manager sends WM_CLOSE. |
| 9fa96ac, 61528b2, this file | BENCHMARKS.md + raw CSVs, tools/bench, this plan. | Harness compiles; scripts parse. The cleaned harness has **not been run** (same logic as the one used, plus the marker check and renamed modes). |

## Principle for everything below (owner)

> "these actually is part of optimization. same concept to the other part too."

**FolderLatch does, holds and writes nothing unless the user acts or an event requires it.** It's a default, not a
dogma: where an event-driven design adds real complexity or risk for little gain, a rare cheap timer (e.g. once a
minute) is acceptable. Record each such exception with its measured cost in the DESIGN decisions log. Write the
principle into AGENTS.md (Conventions) as a default with documented exceptions.

Report every area in one table: **trigger, frequency, measured cost, fix**.

## Remaining work

### A. Finish the measurements already started

- Review build: idle 30 min (does the private-bytes creep of ~1.5 MB / 10 min level off?) and soak 45 min.
- Uncompressed exe: idle 10 min; start-up time compressed vs uncompressed (harness `startup`, 3 runs each).
- Check what `taskkill /im FolderLatch.exe` (no `/f`) does to the hidden top-level windows (hotkey window, SystemEvents
  window, parking window): if it destroys them, the shortcut or Win+L locking could silently stop. Then keep or drop
  the TESTING item that uses it.
- Optional: one shared ToolTip per form instead of one per icon button (USER-object churn, not a leak). Probably skip.

### B. Event-driven state instead of the 5 s poll (owner)

> "do we really need to keep tracking lock or not? it should be simple lock and unlock. is that really necessary to keep or time schedule to use CPU resources?"

- **Auto-lock:** a one-shot timer for the earliest per-folder deadline, only while a folder is unlocked and auto-lock > 0.
  No timer at all when everything is locked or auto-lock is off.
- **State/UI:** update after the app's own lock/unlock. Re-read `Latch.GetState` only when the status window is
  shown or activated, the tray menu opens, Settings opens, and after resume or session unlock.
  Nothing runs while idle and locked.
- **Keep:** Win+L, the shortcut, sign-out and exit locking; returning to the start screen when the last unlocked
  folder is locked.
- **External changes must still be caught (security; owner-approved refinement 1).** Today the 5 s refresh notices a
  folder unlocked from outside (icacls/attrib) and auto-lock re-locks it. Replace with a `FileSystemWatcher` on
  each latched folder's **parent**, `NotifyFilter = Security | Attributes | DirectoryName`, filtered to the folder
  name (covers ACL and attribute changes, rename, delete). On an event, re-read only that folder (debounce ~250 ms) and
  start its auto-lock deadline when it turns unlocked. Events arrive on thread-pool threads: marshal to the UI.
  Handle `Error`/buffer overflow and removable drives (re-create on error and when the window/menu opens; a watcher
  can't be created on a missing drive, so retry on open or device events). Dispose watchers on folder removal and exit.
  Verify with icacls from outside: tray updates and auto-lock re-locks. Measure that the watchers add no idle CPU.
- Consider letting `--lock` from a second process signal the running copy (the single-instance event) so its tray
  icon updates.
- Remaining trade-off for DESIGN: changes the watcher can't see show when the window or menu next opens.
- Measure before/after: idle CPU and wake-ups (context switches) with everything locked, and with one folder
  unlocked and auto-lock on. Update TESTING and the DESIGN decisions log.
- Note: the soak's 70 s auto-lock wait still works with deadline timers.

Measured so far: `GetState` costs ~0.04 ms per folder (BENCHMARKS §4); v1.0.0 idle CPU ~13 ms/min (§1). The gain is
mainly no wake-ups and no allocations while idle, not raw CPU.

### C. Audit everything else that runs without the user acting (owner)

> "also add to review any other similar action costing CPU."

Goal: idle in the tray with everything locked, the process does **no periodic work at all**. For each item: trigger,
how often, cost (CPU, context switches, wake-ups per minute idle), fix.

- **Timers:** TrayContext refresh (B); one-shot memory-trim timer; `CodePromptForm` 500 ms countdown (run it only
  while a wrong-code delay is active, not the whole time the prompt is open); any others.
- **Repeated work:** `UpdateUi` re-setting tray text/icon/window texts when nothing changed; `MainForm.UpdateView` /
  `FillRows` re-setting rows and `ResumeLayout(true)` when visible; `ShellNotify` calls; `LatchIcons`/`Theme` lookups;
  owner-drawn controls repainting (hover invalidation, anti-aliased paths); `GetPreferredSize` measuring.
- **Background threads:** `SingleInstance` wait handle, `SystemEvents` hidden window, hotkey window. Confirm they
  block without spinning.
- **Repeated disk/registry reads:** `StartupRegistration.IsEnabled` (on every Settings open), settings reads,
  `GetState` ACL reads.

### D. Same principle for memory, disk, start-up and UI (owner)

- **Memory:** hold nothing that isn't needed in the tray. Check whether the status window, folder rows, Settings and
  the prompts can be created on demand and disposed when closed, instead of kept hidden. **Measure before deciding
  (owner-approved refinement 2):** open latency of the status window and Settings, and idle private bytes, working
  set and GDI/USER objects after the trim, for (a) hidden-and-reused (today) and (b) create on open / dispose on
  close. Switch only if the saving is clearly worth it (the owner noticed lag before). Report the numbers either way.
  Check what the `Theme`, `LatchIcons` and font caches keep alive, and whether the trim timer is still needed once
  windows are disposed. Caution: `TrayContext` uses `_main` to marshal calls from other threads (`BeginInvoke`);
  a disposed-on-close window needs another target (e.g. the UI `SynchronizationContext` captured at start, or the
  hotkey `NativeWindow`).
- **Disk:** write settings only when they actually change (compare before saving); no logs, temp files or registry
  writes unless the user changes something. `StartupRegistration.Set` should write only when the value differs (today
  every Save rewrites the Run value and the settings file). **Done on `claude/lock-design`:** `StartupRegistration.Set`
  compares first, and `SettingsStoreV3.Save` skips the write when the bytes are equal (`9a90a7c`, found by the
  functional test, `docs/benchmarks/2026-12-02/functional-test.md`).
- **No-op lock/unlock (owner-approved item 4):** `Latch.Lock` skips the ACL write when the rule exists but always sets
  `Attributes |= Hidden | System`; `Latch.Unlock` always clears them. Write attributes only when they differ, so Win+L,
  Lock all, lock on start and `--lock` touch nothing on disk for folders already in the target state. Return a
  "changed" bool and call `ShellNotify.FolderChanged` only on a change. Core tests: locking a locked folder leaves its
  attributes, ACL and LastWriteTime/ChangeTime unchanged. Keep the lock invariants in AGENTS.md intact.
- **Start-up:** least work at launch (lazy window, theme and fonts, no full refresh before it's needed). Measure
  launch-to-tray time and start-up memory.
- **UI:** repaint and re-lay-out only when something visible changed.

### E. Big folders (owner-approved item 5)

**The owner's real latched folder `G:\1`: 1.45 TB, 527,427 files in 25,013 folders (~552k items), and growing.
It is off-limits: never test, lock, unlock or even read the ACLs of `G:\1` or anything else of the owner's.** Use only
throw-away synthetic trees, and say in the report how they were made.

Locking or unlocking propagates the inherited ACE to every file and folder (`SetNamedSecurityInfo`), which can take
seconds to minutes for big trees, and today it blocks the UI thread.

- **Scale:** measure lock and unlock on synthetic trees of ~50k, ~150k and ~500k items (empty files are fine; a drive
  with space; clean up afterwards). Report time and disk I/O and extrapolate to ~552k. If 500k is impractical,
  measure the trend and say so.
- **No-op path:** locking an already-locked big tree must take only milliseconds (reads only the folder's own ACL and
  attributes, never its children). Verify on the big tree.
- **Off the UI thread:** run interactive lock, unlock and Lock all in the background with a visible
  "Locking… / Unlocking…" state (that folder's buttons disabled, no double runs), then update on completion. Keep the
  tray and window responsive. Prevent overlapping runs on the same folder; **lock wins** (e.g. Win+L arriving while an
  unlock is still propagating).
- **Sign-out and shutdown safety:** a lock interrupted mid-propagation leaves some deep files without the inherited
  deny (the folder is hidden and can't be listed, but those files open by exact path). Use
  `ShutdownBlockReasonCreate` / `ShutdownBlockReasonDestroy` on the main window ("FolderLatch is locking folders…") and
  `SetProcessShutdownParameters` so FolderLatch is asked early. Keep the session-ending lock running until it is done,
  and release the block only afterwards. Check how WM_QUERYENDSESSION/WM_ENDSESSION are handled (SystemEvents' window
  vs the form) so Windows actually waits. Sign-out, shutdown and exit locking stay synchronous.
- **Repair a partial lock:** after a crash or power loss mid-propagation, the next start or the next lock must finish
  it. Detect a partially applied lock (the folder has the ACE, a sample of children lacks the inherited deny) with a
  cheap check rather than a full scan, and re-apply. Write the trade-off and residual risk into DESIGN and RECOVERY.
- **Defaults:** recommend whether auto-lock and Win+L defaults should differ for very large folders, based on the
  measured cost per lock/unlock.

### F. Packaging: compression × ReadyToRun (owner-approved item 6)

Measure start-up (launch → tray ready, launch → window shown), idle memory and exe size for `PublishReadyToRun`
on/off × `EnableCompressionInSingleFile` on/off. Known so far: compressed 46.9 MB / ~60 MB idle private;
uncompressed 102.2 MB / ~21 MB private (from the 1.0.0 session, to re-measure). Recommend a combination with the
numbers; **don't change the publish settings without the owner's OK.**

### G. Keep on purpose (record in the DESIGN decisions log)

- **PBKDF2 at 600,000 iterations** (~0.3–0.5 s CPU per attempt) is intentional to slow code guessing. Don't optimise it
  away.
- **5 s `GetState` cost** is tiny (~0.04 ms per folder); the reason to replace the poll is wake-ups and the principle,
  not CPU.

### H. Out of scope / optional

- Invariant globalization / `UseSystemResourceKeys`: out of scope.
- Rebuilding Settings with far fewer native controls so per-monitor DPI could come back (DESIGN DPI row): only if the
  owner asks.

### I. Finish

- DESIGN decisions-log rows with the numbers; AGENTS.md principle; CHANGELOG `[Unreleased]`; TESTING items.
- `./build.ps1` green.
- Report to the owner: findings table (issue, evidence/measurement, fix or recommendation), before/after numbers
  against the baseline, and what couldn't be verified.
- The owner tests by hand before anything is pushed; push or PR only when they say so.
