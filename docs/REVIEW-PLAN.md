# Review plan: optimisation and bug review after 1.0.0

**Status 2026-12-03 (2.0.1): everything below is done or decided.** The last open items (A, B leftover, C, D, G, I) were
finished as bug fixes for 2.0.1 on branch `claude/review-after-2.0`, verified by automated checks only (owner's decision).
Results, numbers and the one findings table: [`benchmarks/2026-12-03/review-after-2.0.md`](benchmarks/2026-12-03/review-after-2.0.md).

Status on 2026-12-03: the work continues on branch `claude/lock-design` (local, not pushed, no PR), which carries
FolderLatch **2.0** (lock v2; see `NEXT-STEPS.md`). Items below that only made sense for the 1.0 per-file lock are marked
superseded or done. Measurements: [`BENCHMARKS.md`](BENCHMARKS.md) and [`benchmarks/`](benchmarks/). Tools:
[`../tools/bench/`](../tools/bench/).

## Done so far

Each fix is its own commit. Verification: these fixes were made on `claude/full-review` (1.0 code). On `claude/lock-design` all 399 Core tests pass (`dotnet test`, 2026-12-03); the automated functional test of the real exe is in `benchmarks/2026-12-02/functional-test.md`. The app was
checked with the bench harness where noted. The owner's manual test of lock v2 passed; the per-fix notes below are as of the review.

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

### A. Finish the measurements already started — done in 2.0.1

Done: idle 30 min and soak 45 min on the final build, the uncompressed Release exe's start-up and idle (without folders),
and `taskkill` without `/f` (it reaches only the input-method windows; a `WM_CLOSE` to the hidden windows now locks all
and exits, `0fc1683`; TESTING B29 updated). ToolTip sharing skipped. Idle: no creep. Soak: handles / GDI / USER flat,
private bytes a GC saw-tooth peaking at 40–41 MB (the soak check now compares floors and peaks, not first vs last
samples). Start-up numbers taken while the owner was gaming are flagged there. See
`benchmarks/2026-12-03/review-after-2.0.md` A.

Original items:

- Review build: idle 30 min (does the private-bytes creep of ~1.5 MB / 10 min level off?) and soak 45 min.
- Uncompressed exe: idle 10 min; start-up time compressed vs uncompressed (harness `startup`, 3 runs each).
- Check what `taskkill /im FolderLatch.exe` (no `/f`) does to the hidden top-level windows (hotkey window, SystemEvents
  window, parking window): if it destroys them, the shortcut or Win+L locking could silently stop. Then keep or drop
  the TESTING item that uses it.
- Optional: one shared ToolTip per form instead of one per icon button (USER-object churn, not a leak). Probably skip.

### B. Event-driven state instead of the 5 s poll — done in 2.0

Done: the 5 s refresh is gone. Parent folder watchers, a one-shot auto-lock timer and the latch worker replace it; see
`DESIGN.md` ("Multiple folders, threads and events") and `LOCK-V2-DESIGN.md` §9. Idle: 0 ms CPU in 10 min with everything
locked (functional test s10).

Leftover, done in 2.0.1 (`b8557d8`): the watchers did see `--lock` on fixed drives (after their 250 ms debounce); parents
without a watcher (removable drives, a failed watcher) did not. `--lock` now signals the running copy through a second
named event, and it re-reads every folder at once (functional test s15).

### C. Audit everything else that runs without the user acting (owner) — done in 2.0.1

Done: every timer, repeated call, background thread and repeated read is in the findings table of
`benchmarks/2026-12-03/review-after-2.0.md`. Fixed: the code prompt's countdown runs only during a wrong-code delay
(`6f311e6`); the status window skips layout when nothing changed (`8eb2a78`). Idle 30 min all locked: 0 ms CPU,
0.19 context switches/s, nothing written (gate run: 31 ms, 0.30/s, all of it during Windows device-change broadcasts). The earlier ~30–45 ms bursts were not reproduced; explained there.

Original items:

> "also add to review any other similar action costing CPU."

Goal: idle in the tray with everything locked, the process does **no periodic work at all**. For each item: trigger,
how often, cost (CPU, context switches, wake-ups per minute idle), fix.

- **Timers:** TrayContext refresh (B); one-shot memory-trim timer; `CodePromptForm` `_countdown` timer (500 ms; still
  started in the constructor and running the whole time the prompt is open; run it only while a wrong-code delay is active); any others.
- **Repeated work:** `UpdateUi` re-setting tray text/icon/window texts when nothing changed; `MainForm.UpdateView` /
  `FillRows` re-setting rows and `ResumeLayout(true)` when visible; `ShellNotify` calls; `LatchIcons`/`Theme` lookups;
  owner-drawn controls repainting (hover invalidation, anti-aliased paths); `GetPreferredSize` measuring.
- **Background threads:** `SingleInstance` wait handle, `SystemEvents` hidden window, hotkey window. Confirm they
  block without spinning.
- **Repeated disk/registry reads:** `StartupRegistration.IsEnabled` (on every Settings open), settings reads,
  `GetState` ACL reads.

### D. Same principle for memory, disk, start-up and UI (owner) — done in 2.0.1

Done: (a) hidden-and-reused vs (b) dispose-on-close measured for the status window; (a) kept (b saves 13 USER / 3 GDI
objects, no private memory, and re-opens no faster: 11–21 ms vs 6–21 ms). Prompts and Settings were already create-on-open. Trim timer
kept. Start-up measured (tray ready ~190–200 ms, window ~225–235 ms); nothing cheap left to trim. UI re-layout only on
change (`8eb2a78`). Numbers and decisions: `benchmarks/2026-12-03/review-after-2.0.md` D and the DESIGN decisions log.

Original items:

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
- **No-op lock/unlock:** done by design in v2. Locking a Locked folder only reads its state (no scan, no write); see `DESIGN.md` (Lock).
- **Start-up:** least work at launch (lazy window, theme and fonts, no full refresh before it's needed). Measure
  launch-to-tray time and start-up memory.
- **UI:** repaint and re-lay-out only when something visible changed.

### E. Big folders — superseded by lock v2

Lock takes 0.4 s or less in v2 (`LatchWorker` runs it off the UI thread), whatever the folder size; the shutdown-block
and partial-lock repair ideas are not needed. The one-time conversion of a big 1.0-locked folder is covered by functional
scenario `s6big` (552k items). Never test on `G:\1`. See `LOCK-V2-DESIGN.md` §9.

### F. Packaging: compression × ReadyToRun

Done 2026-12-03. Measured (`benchmarks/2026-12-02/packaging.md`); the owner chose uncompressed without ReadyToRun
(`EnableCompressionInSingleFile` false, `PublishReadyToRun` false in `FolderLatch.App.csproj`).

### G. Keep on purpose (record in the DESIGN decisions log) — done

Recorded in the DESIGN decisions log (2026-12-03): PBKDF2 600,000 iterations (54–58 ms per attempt measured) and
"minimizing hides the folder list" (8b12439, privacy, no code change).


- **PBKDF2 at 600,000 iterations** (~0.3–0.5 s CPU per attempt) is intentional to slow code guessing. Don't optimise it
  away.
- (The 5 s refresh no longer exists in 2.0; its cost was ~0.04 ms per folder.)

### H. Out of scope / optional

- Invariant globalization / `UseSystemResourceKeys`: out of scope.
- Rebuilding Settings with far fewer native controls so per-monitor DPI could come back (DESIGN DPI row): only if the
  owner asks.

### I. Finish — done for 2.0.1

DESIGN decisions-log rows with numbers, TESTING B22/B29, CHANGELOG `[Unreleased]` (2.0.1), version 2.0.1, `./build.ps1`
green (403 tests), full functional suite as the release gate (run `2.0.1-gate`: 213 PASS, 1 FAIL, 3 SKIP; the FAIL is the
idle wake-ups check, caused by Windows device-change broadcasts; no manual test by the owner's decision). See the review file.


- DESIGN decisions-log rows with the numbers; AGENTS.md principle; CHANGELOG `[Unreleased]`; TESTING items.
- `./build.ps1` green.
- Report to the owner: findings table (issue, evidence/measurement, fix or recommendation), before/after numbers
  against the baseline, and what couldn't be verified.
- The owner tests by hand before anything is pushed; push or PR only when they say so.
