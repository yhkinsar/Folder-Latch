# Review after 2.0 → 2.0.1 (REVIEW-PLAN A, B, C, D, G, I)

Done 2026-12-03 on branch `claude/review-after-2.0` (from `main` after the v2.0.0 release), local only. Everything
remaining in `docs/REVIEW-PLAN.md` was treated as bug fixes for **2.0.1**, verified by automated checks only (owner's
decision: no manual test). Machine: the owner's PC (Windows 11 Pro build 26300, Chinese (Traditional), .NET SDK 10.0.404),
normal desktop use in parallel. Windows CPU time is counted in 15.6 ms steps.

**Load caveat.** The owner was playing a game during part of the earlier runs (the s15 measurements at about
13:30–13:45 and the `2.0.1-final*` runs); the PC's load was not recorded then, so start-up and latency numbers from those
runs may be disturbed. Counts that do not depend on timing (CPU ms of the app, context switches, memory, objects, writes)
are not affected. The final gate run (`2.0.1-gate`, 15:25–17:02) recorded the PC's CPU load every 30 s
(`functional-test-gate-load.csv`): 12 % on average during s1–s15 (max 29 %), 16 % during the 30 min idle (max 68 %),
18 % during the soak (max 62 %); the busiest other process averaged about 5 % of the whole CPU. Its s15 start-up numbers
match the earlier ones (tray ready 195–206 ms vs 187–201 ms; window 219–237 ms vs 222–237 ms), so those are not visibly
disturbed; the re-open latency is noisier than the earlier runs suggested (see D).

Tools: functional test scenario **s15** (new: start-up, open latency, memory after the trim, `--lock`, countdown,
close requests) and **s10** (idle / soak, now with per-thread CPU and context switches and a broadcast sniffer), both in
`tools/functest`; Debug build with the test seams on `E:\FolderLatch-Test` / `H:\FolderLatch-Test`. The Release exe was
only started without folders (it would scan the owner's real Recent otherwise).

Raw data in this folder:

| File | What |
|---|---|
| `functional-test.csv` | Functional-test rows: the release gate `2.0.1-gate` (one full run, every scenario but `s6big` and `tray`) and the earlier partial runs `2.0.1-final`, `2.0.1-final-rerun`, `2.0.1-final-rerun2` (their failures led to the test fixes in s2, s11 and Reset-TestEnv, and to the soak check below) |
| `functional-test-gate-load.csv` | The whole PC's CPU load and the busiest other process's share (no names) every 30 s during `2.0.1-gate` |
| `review-windows-gate.csv` | s15 measurements of the gate run (2.0.1, variant a) |
| `review-windows-a-before.csv` | s15 measurements, 2.0.0 code (before the fixes) |
| `review-windows-a.csv` | s15 measurements, 2.0.1 (status window hidden and reused, as shipped) |
| `review-windows-b.csv` | s15 measurements, measurement-only prototype (b): status window disposed when hidden, re-created when opened (a scratch copy of 2.0.1's `TrayContext.cs`, never committed: `_main` became a property that creates the `MainForm` and its event wiring on first access after a dispose, and the `VisibleChanged` handler posted `Dispose()` after `HideList()` / `ScheduleTrim()` when the window hid) |
| `functest-idle-locked.csv`, `functest-idle-unlocked.csv`, `functest-soak.csv` | s10 of run `2.0.1-final-rerun2`: idle 30 min all locked, idle 5 min one unlocked with auto-lock, soak 45 min |
| `functest-idle-threads.csv`, `functest-idle-broadcasts.csv` | the same run: which thread woke up in each 30 s interval; broadcasts a hidden window on the test desktop received |
| `functest-*-gate.csv` | the same five files from the gate run `2.0.1-gate` |
| `release-startup.csv` | The Release exe: start-up and idle without folders (A); `systemCpuPct` is the whole PC's CPU load at each sample |

## Findings: one table

Cost "before" is 2.0.0, "after" is 2.0.1. CS = context switches (wake-ups).

| Area | Trigger | Frequency | Cost before | Cost after | Fix or decision |
|---|---|---|---|---|---|
| `--lock` from a second process (B) | user runs `--lock` while the app runs | per run | Fixed drives: the parent watcher refreshed the tray and window after its 250 ms debounce (window 200–233 ms after `--lock` ended in the 2.0 runs of s2; hidden window: tray tooltip 239 ms, s15 before the fix). Parents without a watcher (removable drive, failed watcher): stale until the next event | The running copy re-reads every folder as soon as `--lock` ends: window 6–8 ms (s2), hidden window's tray tooltip 0 ms (s15), also where no watcher runs | **Fixed** (`b8557d8`): second named event `Local\FolderLatch.Refresh.*`, waited on by the thread pool's existing wait thread (no new thread, no polling). Check: s15 "--lock while the window is hidden" |
| Code prompt `_countdown` timer (C) | code prompt open | 500 ms, the whole time the prompt was open | UI thread 31 CS/s with the code box focused, 17 CS/s after a delay ended; CPU 0 ms / 20 s | 21 CS/s and 7.5 CS/s; CPU 0–16 ms / 20 s | **Fixed** (`6f311e6`): the timer runs only during a wrong-code delay. The rest of the wake-ups come from outside the app's code (the focused text box: caret, text services/IME on this Chinese system; not attributed further). s15 checks the countdown still counts and ends |
| Status window `UpdateView` / `FillRows` / `ResumeLayout(true)` (C) | every worker view while the window is visible (activation, watcher event, 15 s row timer) | per event | full re-layout each time, even when nothing changed | skipped when title, state, texts and rows are equal | **Fixed** (`8eb2a78`) |
| Tray `Text` / `Icon` / menu `Enabled` in `UpdateUi` (C) | every worker view | per event | WinForms setters return early when the value is equal (no `Shell_NotifyIcon` call) | same | Keep (already no-op when unchanged) |
| Close requests: `taskkill` without `/f` (A) | another program asks the app to close | rare | `taskkill /pid` (window hidden or open) reaches only the process's input-method windows (Touch Tooltip, UAC input indicator): the app keeps running with all its windows. **But** a `WM_CLOSE` posted to each hidden window (what a close-everything tool does) destroyed the hotkey, tray and SystemEvents windows while the process kept running with a folder unlocked: no shortcut, no tray icon, no Win+L / sign-out lock | `taskkill`: unchanged (app keeps running, windows intact). `WM_CLOSE` to the hidden windows: every folder locked, app ended | **Fixed** (`0fc1683`): the hotkey window keeps itself and the app exits like Exit (lock all). TESTING B29 updated. s15: 3 checks |
| One-shot memory-trim timer (C/D) | window hides; `--tray` start | once per hide, 5 s later | ≤ 47 ms CPU in the first 60 s after a hide (trim + thread-pool threads retiring); working set 25–54 MB open → 3–7 MB | same | **Keep** (decisions log). Still needed: disposing the window (b) does not remove the need (working set stays 16–21 MB in b without it being lower) |
| Auto-lock one-shot timer | a folder is unlocked and auto-lock is on | once per deadline | 0 while everything is locked | same | Keep (already event-driven, 2.0) |
| Row timer 15 s | folder list visible with an unlocked folder, auto-lock on | 4 / min, only while the window shows | a full re-layout per tick | layout only when the "Locks in N min" text changes (≤ 1 / min) | Keep (the user is looking at a countdown) |
| `ParentWatchers` debounce (250 ms one-shot) | a watcher event | per event | — | — | Keep |
| `ShellNotify` | after a lock/unlock that changed what Explorer shows | per change | — | — | Keep (already only on change) |
| `LatchIcons` / `Theme` caches | first use | once | 22 GDI / 14 USER objects in tray-only mode (fonts, 1 tray icon) | same | Keep (tray needs them; nothing grows) |
| Hover repaints (`ModernButton`, `ToggleSwitch`) | mouse enter / leave / down / up | user input only | — | — | Keep |
| `GetPreferredSize` (`ModernButton`) | layout | cached per text, font, DPI, minimum size | — | — | Keep |
| Background threads | — | — | Idle 30 min all locked: **0 ms CPU**, 0.19 CS/s for the whole process (s10, `rerun2`); gate run 31 ms, 0.30 CS/s, all of it in two device-change broadcast bursts and the 300 s thread (A) | same | Confirmed blocking without spinning: worker (`Monitor.Wait`), wait thread (show + refresh events), `.NET System Events` thread (message loop), hotkey window (UI thread), watchers (kernel I/O). See "Idle wake-ups" below |
| `StartupRegistration.IsEnabled` | Settings opens | per user open | one registry read (µs) | same | Keep (user action; `Set` already writes only on change) |
| Settings file / `GetState` reads | start, events, window/menu/Settings opens | per event | metadata + own-ACL reads, ~0.1 ms per folder | same | Keep (no reads while idle: 0 write ops and 0 ms CPU in 30 min) |
| Status window: hidden and reused vs dispose on close (D) | window closes | per close | see D | — | **Keep hidden and reused** (decisions log) |
| Code prompts, Settings (D) | user opens them | per open | already created on open and disposed on close | — | Keep. Open latency 52–64 ms (prompt), 1–9 ms more for Settings after the code (test settings: 1,000 PBKDF2 iterations) |
| Start-up (D) | launch | once | `--tray` → message loop running 187–201 ms; no arguments → window shown 222–237 ms; private 13 MB at tray-ready | same | Keep: nothing cheap and safe left (the status window object is built but gets no window handle until it is shown) |
| Idle CPU bursts seen once (~30–45 ms every ~5 min) (C) | — | — | not reproduced (0 ms in 30 min) | — | Explained below; no app code runs periodically |
| PBKDF2 600,000 iterations (G) | a code is entered | per attempt | 54–58 ms CPU per attempt (5 runs) | same | **Keep on purpose** (decisions log) |
| Minimizing hides the folder list (G, 8b12439) | window minimized | per minimize | — | — | **Keep** (privacy; decisions log), no code change |
| Kill during adopt (s11, found by the release gate) | power loss / kill while Setup or Settings adopts a folder | rare | a kill between `CreateDirectory` and writing the junction's reparse point (`Junction.Create`) leaves an **empty real folder** at the old path while the data sits in the store with its `.origin`: the folder shows "Needs attention: Something else is now at this path"; deleting the empty folder makes it Locked again. No data lost | same | **Not changed** (pre-existing in 2.0.0; changing `GetState` is a lock-design change). Recommendation for the owner: in 2.0.2, treat an *empty* folder at the path of a folder whose id folder holds data as an interrupted junction and remove it (toward Locked). Test tooling: `Reset-TestEnv` now removes such an empty folder before moving the id folder back |

## Idle wake-ups (C)

30 min idle, all locked, window closed (`functest-idle-locked.csv`, `-threads.csv`, `-broadcasts.csv`):

- CPU **0 ms** in 1,741 s; 332 context switches (0.19/s) for the whole process; nothing written (0 write operations).
- Private bytes 28.2 → 27.6 MB (Debug build; the creep of ~1.5 MB / 10 min seen in 1.0 with the 5 s refresh is gone and
  does not come back in 30 min); working set grows 10 → 17.4 MB in the first 6 min (pages touched again after the trim)
  and then stays flat; GDI 134, USER 79 flat; handles 1,068 → 1,011.
- Which threads woke up: the UI thread, the `.NET System Events` thread and one unnamed thread together at 582–589 s,
  exactly when a burst of `WM_DEVICECHANGE` (DBT_DEVNODES_CHANGED, wParam 7) broadcasts arrived (a device was
  added/removed somewhere on the PC); and every 300 s one short-lived unnamed thread (a few context switches, no
  measurable CPU, thread count +1 then −1). No app code runs on a schedule; the 300 s thread is not one of the app's
  threads (worker, wait thread, System Events and UI threads did not wake) and is most likely a native thread-pool
  thread of Windows or the runtime.
- **The ~30–45 ms bursts every ~5 min** of the first 2.0 functional test were not reproduced (0 ms in 30 min here, and
  0 ms in the later 2.0 rerun). Most likely explanation: broadcast bursts like the one above (or `WM_SETTINGCHANGE`,
  which makes WinForms refresh its system colours and fonts) arriving while that test ran, plus one-off work right after
  start (tiered JIT recompiling hot methods, thread-pool threads retiring). They are triggered by Windows events, not by
  a timer in the app.

## D: status window, hidden-and-reused (a) vs dispose-on-close (b)

Same driver (s15), same machine, back to back (a, b and a-before at about 13:30–13:45, see the load caveat; a again in
the gate run). Memory "after close + trim" is 8 s after closing (the trim runs at 5 s).

| | (a) hidden and reused (2.0.1) | (b) dispose on close (prototype) |
|---|---|---|
| Tray only, window never shown: private / WS / GDI / USER | 11.9 MB / 2.5 MB / 22 / 14 | 12.2 MB / 2.5 MB / 22 / 14 |
| First open (show event → visible and answering) | 40–41 ms | 40 ms |
| Re-open | **6–8 ms** (gate run: 6–21 ms) | **11–21 ms** |
| After close + trim: private | 17.2–24.6 MB | 18.5–21.7 MB |
| After close + trim: working set | 2.6–7.4 MB | 15.6–21.1 MB |
| After close + trim: GDI / USER | 73 / 73–74 | 70 / 60–61 |
| Window open: private / WS | 17.6–24.7 MB / 25–54 MB | 17.8–22.2 MB / 30–54 MB |

Decision: **keep (a)**; switching is not clearly worth it. (b) saves 13 USER and 3 GDI objects and no measurable private
memory (the managed heap does not shrink because the GC keeps its segments), and its working set after the trim was
higher in this prototype. Re-opening was 5–14 ms slower with (b) in the back-to-back runs, but (a) alone spread 6–21 ms in
the gate run, so the latency difference is within the noise of this PC: (b) is at best equal, never faster. Most GDI objects after the first open are fonts, icons, tooltips and the tray menu, which stay either way.
`TrayContext` already marshals through the UI `SynchronizationContext` captured at start (not through the form), so a
later switch would not need that change. The code prompts and Settings were already create-on-open / dispose-on-close.

## A: measurements on the final build

- **Idle 30 min** (Debug, all locked), two runs on the same code:
  - `2.0.1-final-rerun2`: see "Idle wake-ups": 0 ms CPU, 332 CS (0.19/s), PASS.
  - `2.0.1-gate`: **31 ms CPU, 524 CS (0.30/s), 0 writes**; private 28.7 → 28.0 MB, GDI 134 flat, USER 89 → 79. The
    wake-ups check (< 0.2/s) **failed**. Attribution (`functest-idle-*-gate.csv`): two `WM_DEVICECHANGE` bursts
    (DBT_DEVNODES_CHANGED, 5 broadcasts at 430 s, 11 at 1,398 s) woke the UI, `.NET System Events` and two unnamed
    threads for 155 and 361 CS (16 ms CPU in the first); the unnamed thread at 300 s took 36 CS and 16 ms. Outside those
    three intervals the process had about 8 CS in 30 min. So the app does no periodic work; the failure is Windows
    device-change broadcasts (more of them in this run than in the earlier one), which every windowed process receives.
    The check does not subtract them; left as is (see "Not verified").
  - Private bytes level off at once in both runs (no creep); the ~1.5 MB / 10 min creep of 1.0 is gone.
- **Soak 45 min** (Debug, 681–685 cycles of show, code, unlock all, every 3rd Settings, Lock all, close): handles,
  GDI and USER flat (+0.7 / 0 / +0.7 in `rerun2`, +3.3 / +1.0 / +0.3 in the gate), no cycle failed. Private bytes follow
  a GC saw-tooth: about 7 MB up over ~10 min of cycles, then back down at a full collection, four teeth per run.
  - The old check compared the first 3 with the last 3 samples and so depended on where in a tooth the run ended: it
    failed `rerun2` (+10.2 MB, ended at a peak; limit 10 MB) and would have passed the gate (+6.7 MB).
  - The check now compares the lowest and the highest sample of the last third with those of the middle third (limit
    +3 MB each; `S10Resources.cs`).
  - `rerun2`: floor 34.7 → 34.2 MB, peak 39.9 → 40.7 MB. Gate: floor 33.2 → 34.7 MB, peak 41.0 → 40.5 MB, PASS. Peaks
    stay at about 40–41 MB in both runs.
  - The gate's floors rose 33.2 → 34.2 → 34.6 → 35.2 MB tooth by tooth, while the `rerun2` floors did not. A slow creep
    of under 1 MB per 10 min of constant use can't be ruled out from two 45-minute runs. It does not show in idle.
- **Release exe (uncompressed, 2.0.1, `artifacts\publish`), no folders** (`release-startup.csv`): a copy in an empty
  scratch folder, so it opens first-run Setup (without folders it never reaches the tray, and it must not be given
  folders: it would scan the owner's Recent). Invisible desktop, launch → Setup window visible, 3 runs: **489 / 167 /
  170 ms** (the first run is the first start of a freshly copied 102 MB file; the packaging test of 2026-12-02 got
  219–255 ms to the status window for the same kind of exe, which builds more than Setup). CPU at that point 156–219 ms,
  private 13 MB. Then 10 min with Setup open and untouched: CPU 234 → 406 ms (**172 ms in 603 s**, 0.03 % of one core),
  about 9 context switches/s, private 14.6 → 16.1 MB flat after the first 36 s, handles 553 → 538, GDI 83, USER 96–98
  flat; nothing written (no settings file appeared). Setup has no timer; the wake-ups come from the focused text box
  (caret, text services/IME on this Chinese system), as with the code prompt in C. System CPU during the runs 6–24 %.
  The Release exe's tray idle can't be measured without folders; the Debug build's tray idle is 0 ms (above).
- **`taskkill /im` without `/f`**: see the table (close requests). TESTING B29 updated; the functional test covers it
  with `taskkill /pid` (never `/im`, which would also hit a copy the test did not start).

## Release gate: functional test totals

Run `2.0.1-gate`, 15:25–17:02: Debug build of the final code (the committed 2.0.1 app, the test-tool fixes of this
change) published by `Run-FuncTest.ps1`, `-Scenarios all` (s1–s15 and s6, i.e. every scenario except `s6big` and
`tray`), idle 30 min, soak 45 min. `./build.ps1` before it: 403 Core tests passed, Release exe published.

**217 checks: 213 PASS, 1 FAIL, 3 SKIP.**

| Scenario | PASS | FAIL | SKIP |
|---|---:|---:|---:|
| s1 setup | 37 | | |
| s2 lock / unlock | 33 | | |
| s3 shortcuts | 9 | | |
| s4 outside changes | 12 | | |
| s5 drives | 8 | | |
| s6 migration | 16 | | 3 |
| s7 remove | 17 | | |
| s8 privacy | 8 | | |
| s9 delete | 11 | | |
| s10 resources | 6 | 1 | |
| s11 kill | 4 | | |
| s12 put back | 10 | | |
| s13 Japanese | 21 | | |
| s14 recover | 12 | | |
| s15 review | 9 | | |

- FAIL: s10 "idle 30 min, all locked: wake-ups" 0.30/s against < 0.2/s, caused by Windows device-change broadcasts
  (see A). Not an app fault.
- SKIP (as in every run on the 50k test copy): three s6 checks that need the conversion still running after the code is
  entered. The conversion finished in 8 s; `s6big` (552k items, not run here) covers them.
- The HKCU Run value was absent after every scenario. The driver refuses any path outside the two test roots (`Env.Guard`), so G: was never used.

## Not verified

- The real tray icon, balloons and the real keyboard shortcut (scenario `tray` clicks on the owner's desktop: not run);
  the tray tooltip was checked through the Debug UI log only.
- A real removable drive for `--lock` (no watcher there): the signal path is exercised by s15 on fixed drives only.
- Real Win+L, sign-out, shutdown: simulated with window messages as before.
- The Release exe with folders (forbidden: it would scan the owner's Recent).
- Which component wakes the unnamed thread every 300 s (no ETW tracing without elevation).
- The s10 wake-ups check failed in the gate because of device-change broadcasts. It was not changed to leave out
  intervals with a broadcast, and not re-run.
- Start-up and latency numbers taken while the owner was gaming (no load record before the gate run); see the load
  caveat at the top.
- The Release exe's tray idle (it can't reach the tray without folders); only Setup idle and start-up were measured.

## Independent review

Two independent read-only reviews of 2.0.1 (bugs; optimisations, the latter estimated, not measured) were checked
against the code on 2026-12-03, each bug by a unit test that reproduces it where practical (the test failed before the
fix). Fixes are on this branch with a regression test in `tests/FolderLatch.Core.Tests` (no App test project exists:
App-only changes were checked by reasoning and the build; the functional suite runs separately). "Owner decision" items
change visible behaviour, publish settings, the lock design or the security model, and were not applied.

| Id | Finding | Verdict | Action |
|---|---|---|---|
| H1 | Recorded target the user can't WRITE_DAC: lock reports an error, unlock throws for ever although no deny was written | CONFIRMED (test) | Fixed `4352a80`: on access denied the target is re-opened read-only; no deny present → unchanged. A target that still has its deny keeps the unlock refused (test) |
| H2 | M2 / old-lock unlock: any object the walk can't update is fatal → folder stays Migrating and locked | CONFIRMED (test) | Fixed `c211c8d`: a failed object counts only if it still carries the old deny (explicit or inherited copy) or can't be read (test for both) |
| M1 | Adopt error after the rename (junction, final save) → entry removed, folder hidden and untracked; Setup same | CONFIRMED (code; Core contract test) | Fixed `1ba5366`: Settings and Setup drop the entry only when `Convert` set it back to NotAdopted; otherwise it stays Pending and finishes at the next start |
| M2 | Code can be replaced by pasting another CodeSalt/CodeHash into the settings file | CONFIRMED | Owner decision (security model): anyone using the shared account can edit the file, as they can run `icacls`. Recommendation: no code change; add a row to the threat model ("someone who edits the settings file" — out of scope, like `icacls`) |
| M3 | `LockNow` / `--lock` run the slow 1.0 lock inline before hiding v2 folders | CONFIRMED (test) | Fixed `136f5be`: `EntryLatch.LockEntries` runs old locks after `JunctionLatch.LockAll` |
| M4 | Settings in `%LOCALAPPDATA%` ignored when a new exe runs from a writable folder | CONFIRMED (code) | Owner decision. A fix (prefer an existing `%LOCALAPPDATA%` file over a writable exe folder) was written and tested, then withdrawn: a Debug test exe in the writable test folder would then pick up the owner's real settings file if one ever exists there (today none does), and `tools/testenv` (`Save-OldSettings.ps1`, `Reset-TestEnv.ps1`) mirror the current rule. Recommendation: apply in 2.0.2 together with a test-env guard (e.g. a Debug-only settings-folder override) |
| M5 | (a) Deferred unlock re-queued after save/publish: a lock in between doesn't drop it. (b) `LockNow` doesn't stop a dequeued unlock waiting for the gate; Exit lets it finish | CONFIRMED (code; Core test for the gate check) | Fixed `5ab383e`: (a) re-queued in the same locked step; (b) `LockNow` counts an epoch; `EntryLatch.Unlock` asks "still wanted?" once it holds the gate (also after exit starts) |
| L1 | Transient read error → Missing; Remove then drops a locked, hidden folder; spurious "Folder not found" | CONFIRMED (test) | Fixed `d78dd38`: `EntryLatch.Release` reads the state without hiding errors (Remove fails, entry kept). The spurious text mostly came from L2 |
| L2 | Record reader shares only Read; sharing violation during an append → L1; auto-lock countdown restarts on the flicker | CONFIRMED (test) | Fixed `d78dd38`: reader shares ReadWrite \| Delete (a torn last line is ignored as before). The countdown restart had this flicker as its cause |
| L3 | `CheckAdoptable` lacks a WRITE_DAC check: every lock fails open | CONFIRMED (test) | Fixed `4352a80`: refused with a message |
| L4 | `EnterOrProceed` waits 5 s per busy store (up to 50 s) | CONFIRMED (test: 804 ms for 2 × 400 ms) | Fixed `9784814`: one total budget. Running concurrently after the timeout is the documented "lock wins" rule (DESIGN) |
| L5 | `Junction.Create` not atomic: a kill between `CreateDirectoryW` and the reparse write leaves an empty folder → Conflict | ALREADY DOCUMENTED (this file, row "Kill during adopt") | Owner decision for 2.0.2 (GetState change = lock-design change). An error (not a kill) already removes the empty folder (`Junction.Create`'s catch) |
| L6 | Unreadable reparse point in the parent → `GetState` throws → Missing | CONFIRMED (test) | Fixed `621e75a`: not counted as ours; at the old path it reads Conflict |
| L7 | Hard-linked targets: the deny affects the outside name; unlock may skip it (final path outside) and leave it | CONFIRMED (code) | Won't fix in 2.0.1: rare; relaxing the inside-the-id-folder check would break the invariant "never write to a file ID outside the id folder". Recommendation: at lock, skip file targets with more than one hard link (as `OwnershipRepair` does), owner decision |
| L8 | NULL DACL: adding the deny shuts everyone out; identical pre-existing user deny removed at unlock | CONFIRMED (test) / NOT A BUG (second part) | Fixed `94555db` (explicit Allow Everyone full access kept). An identical user-made ACE can't be told apart without storing per-item state; removing it only gives back access: won't fix |
| L9 | Swallowed record delete at U4 → NeedsRepair → relocked right after "Unlocked" | CONFIRMED (test) | Fixed `eb77107`: the unlock fails with "try again"; L2's FileShare.Delete removes the usual cause |
| L10 | Wrong-code delay on the wall clock | CONFIRMED (test) | Fixed `0684601`: `TimeProvider.GetTimestamp` |
| L11 | Lock all disabled while a hidden NeedsRepair folder shows as Locked | CONFIRMED (code) | Owner decision (visible UI). Recommendation: enable Lock all when any folder's raw state is NeedsRepair (needs the raw state in `WorkerView`); the shortcut, Win+L and `--lock` still lock now |
| L12 | `LockNow` uses the last published settings: a folder being added isn't locked at sign-out | CONFIRMED (code) | Won't fix: the folder was a normal visible folder until that moment and adoption takes milliseconds; `SessionEnded`/exit lock again with the published list |
| L13 | Scanner opens link targets without the long-path prefix | CONFIRMED (code; not reproducible here: long paths are enabled on this PC) | Fixed `332ba02` (+ test) |
| L14 | Recovery script: strict UTF-8 marks a torn record damaged; sweep only for V2Locked | CONFIRMED (code) | Not applied: needs the recovery test harness on the shared test drives (separate run). Recommendation for 2.0.2: decode the record leniently (ids are ASCII) and sweep any v2 kind whose existing record is damaged |
| L15 | Recovery script lifts store denies while scanning, also under `-WhatIf` | ALREADY DOCUMENTED (`tools/recovery/README.md`, "lifts the store's Deny ... puts it back right after reading") | Owner decision (output/help text): the header and RECOVERY.md say "nothing is changed" before Y; recommend adding "(a store's block is lifted for a moment to read it)" |
| L16 | Elevated helper scope with an attacker-written record | CONFIRMED (needs admin consent) | Owner decision. Recommendation: keep; targets are bounded to the id folder and the helper only sets owners |
| L17 | Damaged settings overwritten by Setup without a backup | CONFIRMED (code: `LoadSettings` → null → `RunSetup` saves) | Owner decision (new file). Recommendation: rename the damaged file to `folderlatch2.settings.damaged.json` before Setup's first save |
| L18 | The junction doesn't carry the folder's own attributes (Hidden etc.) | CONFIRMED | Owner decision (visible). Recommendation: copy Hidden to the junction at A5/U3 |
| O1 | Scan buffers: 64 KB char array + copies per IDList; 512-char final-path buffer per call; serial scan | CONFIRMED | Buffers fixed `06553cd` (pools). Parallel scan: not done (deterministic order and cancellation would need new tests; scan is about 0.15 ms per link) |
| O2 | `GetState` repeated; DPAPI decrypt twice; whole record parsed; parent enumeration; GetSecurity size query | CONFIRMED | Decrypt once `c15ad6d`; one-call GetSecurity `06553cd`. Not done: tail-read of the record (format parse change), fewer `GetState` calls per job (worker restructuring) |
| O3 | First-chance exceptions on the normal path (Probe, missing record) | CONFIRMED | Fixed `c15ad6d` (GetFileAttributesW probe; other errors unchanged) |
| O4 | UI-thread probes at start-up; `ParentWatchers.Sync` probes unwatched parents on every refresh | CONFIRMED | Keep: event-driven, microseconds. Neutral tray at start-up: owner decision |
| O5 | Exit/sign-out call `LockNow` 2–3 times | CONFIRMED | Won't fix: a repeat on locked folders costs state reads only, and a later call is the safety net when Windows cancelled a sign-out |
| O6 | InvariantGlobalization / TieredPGO; source-generated JSON | — | Owner decision (publish settings). Source-generated JSON not done (settings are written rarely; byte-identical output would need its own test) |
| O7 | Recovery script: `CountItems` full walk; one thread per drive | CONFIRMED | Owner decision (output) / list only |
| O8 | Dead code | CONFIRMED | `LatchQueue.HasLock` removed `c15ad6d`. Test-only helpers (`FolderList.LockAll`, `LatchQueue.Snapshot`, `FolderMigration.HasPendingWork`/`CompleteMigration`, `SettingsStore` v1 writer) kept: tests and the v1 migration tests use them. Publish/PostView skip and theme init before `--lock`: not done (small, UI-visible timing) |

## Gate 2 (after independent review fixes)

Run `2.0.1-gate2`, 17:39–19:16 on 2026-12-03: Debug build of the branch after the 16 fix commits since `9777f5a` (head
`cab7f90`), published by `Run-FuncTest.ps1`, `-Scenarios all` (s1–s15 and s6, every scenario except `s6big` and `tray`),
idle 30 min, soak 45 min. `./build.ps1` before it: **420 Core tests passed**, Release exe published. The test environment
was reset before (all folders Unlocked, no stores on E:/H:) and the driver reset it between scenarios. The App-only fixes
(M1 adopt error keeps the entry Pending, M5 deferred unlock re-queued / `LockNow` epoch) have no unit tests; they are
exercised by s7 (remove), s6 (migration, including restart mid-conversion), s2 (lock, sign-out and exit simulation), s11
(kill during adopt/lock/unlock) and s15 (`WM_CLOSE` / taskkill lock-all).

**217 checks: 214 PASS, 0 FAIL, 3 SKIP.** (Gate 1: 213 PASS, 1 FAIL, 3 SKIP.)

| Scenario | PASS | FAIL | SKIP |
|---|---:|---:|---:|
| s1 setup | 37 | | |
| s2 lock / unlock | 33 | | |
| s3 shortcuts | 9 | | |
| s4 outside changes | 12 | | |
| s5 drives | 8 | | |
| s6 migration | 16 | | 3 |
| s7 remove | 17 | | |
| s8 privacy | 8 | | |
| s9 delete | 11 | | |
| s10 resources | 7 | | |
| s11 kill | 4 | | |
| s12 put back | 10 | | |
| s13 Japanese | 21 | | |
| s14 recover | 12 | | |
| s15 review | 9 | | |

- SKIP: the same three s6 checks as in every run on the 50k copy (conversion finished 8 s after the first start;
  `s6big` covers them).
- Idle 30 min, all locked: **16 ms CPU, 317 context switches in 1,741 s (0.182/s) PASS** (gate 1: 31 ms, 0.30/s FAIL),
  0 writes, private 29.6 → 26.1 MB, GDI 134 flat, USER 88 → 79. The 0.30/s failure of gate 1 did not repeat: this run had
  7 `WM_DEVICECHANGE` broadcasts (one at 476 s, a burst of 3 at 545 s and 3 at 548 s) against 16 in gate 1, which supports
  the earlier attribution to Windows device-change broadcasts, not to the app. Per-thread data:
  `functest-idle-threads-gate2.csv`, broadcasts: `functest-idle-broadcasts-gate2.csv`. The threshold was not changed.
  The 5-minute unlocked + auto-lock idle: 0 ms CPU, 18 context switches in 300 s.
- Soak 45 min, 682 cycles, 0 failed cycles: handles +0.7, GDI +0.0, USER +0.3; private floor 33.2 → 33.9 MB, peak
  40.1 → 41.2 MB (gate 1: floor 33.2 → 34.7, peak 41.0 → 40.5; peaks 40–41 MB as before). No sign of the slow creep
  seen in gate 1's floors (33.2 → 35.2 MB).
- s15 start-up / latency numbers: `review-windows-gate2.csv`. The HKCU Run value was absent after every scenario; no path
  outside the two test roots was used (G: untouched).
- Not verified: unchanged from "Not verified" above (real tray, real Win+L / sign-out, Release exe with folders,
  `s6big`); the PC's CPU load was not recorded during this run.
