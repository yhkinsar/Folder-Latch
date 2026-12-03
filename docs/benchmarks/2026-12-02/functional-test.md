# Automated functional test of FolderLatch v2 (real exe), 2026-12-02/03

Tool: `tools/functest` (`Run-FuncTest.ps1`, driver `FuncTest/`, see its README). Raw rows:
[`functional-test.csv`](functional-test.csv) (run, scenario, step, expected, actual, PASS/FAIL/SKIP, evidence, fixed-in).
Idle / soak samples: `functest-idle-locked.csv`, `functest-idle-unlocked.csv`, `functest-soak.csv`.

## Setup

- Branch `claude/lock-design`, local only. The exe under test is a **Debug** single-file publish of the branch (it carries
  the two test seams, `FOLDERLATCH_TEST_SCAN_SOURCES` and `FOLDERLATCH_TEST_UI_LOG`; both compiled out of Release),
  copied to `E:\FolderLatch-Test\app-v2\` by `Reset-TestEnv.ps1 -V2Exe`.
- Shared test environment (`tools/testenv`): `E:\FolderLatch-Test` (iSCSI HDD) with Private-Big (50,000 items),
  Private-Photos, Not-Latched; `H:\FolderLatch-Test` (SSD) with Private-Docs. Code `test1234`.
- Shortcut scan sources: only `E:\FolderLatch-Test\Shortcuts`, `H:\FolderLatch-Test\Shortcuts` and
  `E:\FolderLatch-Test\Recent-Test` (synthetic Recent-like links and jump lists made by the test). The owner's Recent,
  jump lists, Desktop and Start Menu were never read. No file was opened through the shell.
- The app ran on an invisible desktop (window messages, MSAA); scenario `tray` ran on the normal desktop (UI
  Automation, `SendInput`). Windows lock / sign-out were simulated on the app's own SystemEvents window; the real session
  was never locked or ended. Only FolderLatch processes started by the test were ever killed.
- `run1` = the first complete pass of each scenario with a working driver, against the app as it was then (rows taken
  from the development runs; driver bugs are not counted). `final` = the run after the fixes (all hidden scenarios 23:55-00:41, then `s6big`, `tray` on the visible desktop and a second `s10`). Rows labelled `final-1st` / `final-driverfix` are the superseded first final pass of s10 and a tray pass with a driver parsing bug; they are kept for honesty.

## Totals

| Scenario | run1 PASS / FAIL | final PASS / FAIL / SKIP | Notes |
|---|---|---|---|
| 1 Setup, refusals, adopt | 36 / 0 | 37 / 0 / 0 | +1 check (H: root "contains a listed folder") |
| 2 Lock / unlock, delays, `--lock`, auto-lock, session events, shortcut | 33 / 0 | 33 / 0 / 0 | |
| 3 Shortcut protection (23 targets, 22 source files) | 9 / 0 | 9 / 0 / 0 | |
| 4 Outside changes | 11 / 1 | 12 / 0 / 0 | run1 FAIL: change made while a repair was still running (owner item 1); the test now waits for the repair |
| 5 Two drives, missing folder | 8 / 0 | 8 / 0 / 0 | |
| 6 Migration, 50k | 9 / 2 | 16 / 0 / 3 | run1: **bug 1** (M2 never finished). final SKIP: at 50k the conversion ends after 8 s, before the "while converting" steps; covered at 552k |
| 6 Migration, 552k (`G:\1` size) | - | 21 / 0 / 0 | |
| 7 Remove, last folder, add / code / tray name | 14 / 0 | 17 / 0 / 0 | +3 checks |
| 8 Privacy without the code | 8 / 0 | 8 / 0 / 0 | |
| 9 Delete / move attempts on a locked store | 11 / 0 | 11 / 0 / 0 | |
| 10 Resources | 6 / 1 | 5 / 2 / 0 | run1 FAIL: **bug 2** (settings rewritten). Remaining FAILs are idle limits, see owner item 2 |
| 11 Kill during lock / unlock / adopt | 4 / 0 | 4 / 0 / 0 | final cuts the adopt at 6 observed moments (run1's fixed delays missed the window) |
| tray (visible desktop) | 4 / 1 | 5 / 0 / 0 | run1 FAIL was the driver: the Windows 11 tray's UIA name holds the previous tooltip in front of the current one |


## Bugs found and fixed

| # | Found in | Bug | Fix |
|---|---|---|---|
| 1 | s6 migration | **Migration M2 failed on every run when a subfolder of the v1-locked folder was a shortcut target** (Recent / Quick Access entry for a folder, as in the test environment's `folder Documents.lnk`). M2 denies the targets before the forced-propagation walk; a folder target denies List, so `TreeResetNamedSecurityInfo` could not list it: "2 item(s) inside could not be updated". The folder stayed `Migrating` forever and could never be unlocked from the app ("could not be updated yet, so it stays locked"). Very likely on the owner's `G:\1`. | `08dc9ba` — M2 lifts the deny of recorded folder targets for the walk and puts it back afterwards (new cut points `M2:open`, `M2:folders`; regression test + folder targets in the M2 cut tests). |
| 2 | s10 resources | Settings → Save without any change rewrote `folderlatch2.settings.json` (REVIEW-PLAN D: write only on real changes). | `9a90a7c` — `SettingsStoreV3.Save` skips the write when the bytes are equal (test). |
| 3 | s6 migration (after bug 1) | A folder still `Migrating` after a failed conversion showed as Locked in Settings: Remove asked "it will be unlocked and put back", then Save failed with "is being updated". | `26d7795` — Settings refuses Remove for a `Migrating` folder right away. |

Test infrastructure commits: `63f66d7` (Debug-only seams: scan-source list, tray text log), the `tools/functest`
commit, and a Core test for the cloud refusal with a real (provider-less) sync root.

## Measurements

| What | Result |
|---|---|
| Migration M2, Private-Big **552,000 items** (527,030 files, 24,984 folders) on E: | **44 s** for a full M2 run (the run after a kill at 2 s; 55 s from the first start). "Updating... 114,762 items" after 8 s. Caveat: the tree had just been created, so E:'s cache was warm; the v1.0 lock of the same tree took 46 s here vs ~3.5 min extrapolated cold (BENCHMARKS section 7). Expect up to ~3 min on a cold `G:\1`. |
| Migration M2, 50k | ~6 s (8 s from the first start incl. a kill + restart) |
| UI during M2 | WM_NULL answered in <= 1 ms throughout (5 s probe at 50k and 552k) |
| Full deny scan after M2 | 552,015 objects, 0 with a Deny Everyone entry (70 s); 50k: 50,015 objects, 0 |
| Lock all, hotkey, `--lock`, Win+L (simulated), 3 folders on E: + H: | well under 1 s each until locked on disk |
| Watcher reaction to outside changes | junction deleted -> locked again < 1 s; hand-made junction removed < 1 s (after the running repair ended); store deny removed with icacls -> back < 0.5 s; id-folder deny removed -> back by the next window show (documented blind spot; in practice it came back earlier) |
| Idle, all locked, window closed, 10 min (Debug build) | 78 ms CPU in 540 s after the 60 s settle (test limit 50 ms: FAIL), all of it in two bursts at ~300 s and ~600 s; 42 context switches (0.08/s); private 70.7 -> 70.2 MB, handles 1070 -> 1025, GDI 134, USER 79, threads 16-20; 0 writes. First final pass: 62 ms in 600 s incl. the settle (47 ms in the first 30 s after closing the window) |
| Idle, one unlocked + auto-lock 15 min, 5 min | 16 ms CPU, 76 context switches in 300 s (0.25/s, over the test limit of 0.2/s because one ~5-min burst fell in the window); private 71.7 -> 69.5 MB |
| Soak, 20 min (show, code, unlock all, every 3rd Settings, Lock all, close) | 300 cycles, 0 failures: handles +0.7, GDI +0, USER -0.3, private +8.9 MB (first 3 vs last 3 samples; first final pass +7.1 MB) - no handle/GDI/USER leak; private bytes drift a few MB (GC heap), limit 10 MB |
| Writes while idle | 0 write operations; settings file and app folder unchanged |
| Settings -> Save without a change | file not rewritten (after bug 2) |


## Not automated / not verified

- **Real jump lists and Recent written by Windows / Explorer**: only synthetic `.lnk`, custom and automatic jump lists in
  `Recent-Test` (and the testenv shortcuts) were scanned; the owner's Recent and jump lists were never read (by rule).
- **Real Win+L, sign-out, shutdown, a cancelled restart**: simulated by sending `WM_WTSSESSION_CHANGE`,
  `WM_QUERYENDSESSION` and `WM_ENDSESSION` to the app's SystemEvents window. The handlers ran and locked; Windows' own
  timing was not exercised.
- **Balloons as shown by Windows**: texts checked through the Debug-only log, not on screen. The tray icon, its tooltip and
  the tray menu (items, Exit) were checked for real on the visible desktop.
- **The hover tooltip itself**: UIA's name of the tray button read "FolderLatch (unlocked) FolderLatch (locked)" after a
  lock (previous + current, joined by a space). The app sets only the current text; check the hover tooltip by hand.
- **Cloud refusal with a real provider (OneDrive)**: a provider-less fake sync root is not a normal folder for the shell
  dialog, so the app refused it with the device-path message. The cloud check itself is covered by a new Core test with a
  really registered sync root.
- **Non-NTFS drive**: none available without elevation; the network path and subst-drive refusals were tested.
- **Emptying the Recycle Bin / restoring after the junction was recreated**: not done (the owner's bin). Recycling a locked
  store is refused (s9), so a locked folder never reaches the bin.
- **DPI / monitor moves, light/dark, keyboard focus, real mouse use**: manual (TESTING).
- **The Release exe**: built (`./build.ps1` green, 308 tests) and checked: neither `FOLDERLATCH_TEST_*` string is in the
  Release `FolderLatch.dll`. Not run with folders (it would scan the owner's Recent).

## For the owner (design level, not changed)

1. **Outside change during a running repair stays unrepaired until the next lock event.** If something changes a folder
   (e.g. a junction is recreated) while the worker is still repairing it, the "repair once until it changes" rule
   (`_repairTried`, cleared only when the folder reads Locked or Unlocked) sees NeedsRepair again and does not retry. The
   folder then shows as Unlocked (the junction exists) while its id folder is denied, until auto-lock, Lock all, Win+L or a
   restart repairs it. Needs a rule change (e.g. one more repair after a watcher event), so not changed.
2. **Idle wake-up about every 5 minutes.** All locked, window closed: 0 ms CPU and almost no context switches for minutes,
   then a burst of ~30-45 ms CPU about every 5 minutes (thread count 16 -> 20; working set +7 MB once). About 8.7 ms per
   minute on average (v1.0 with its 5 s poll: ~13 ms per minute). No FolderLatch timer is armed then; the source (likely the
   .NET runtime or a system broadcast) was not identified. The test's limits (< 50 ms per 10 min, < 0.2 wake-ups/s) are
   stricter than v1.0; decide whether to chase it.
3. **Ctrl+Alt+L is held by another app on this PC** (RegisterHotKey fails on the normal desktop too). Setup refuses Start
   ("Ctrl+Alt+L is already used by another app") until the shortcut is changed or switched off, and an existing settings
   file gets the red warning and a balloon. You will see this in the manual test.
4. **A crash in the middle of Setup** keeps only the folders already adopted (the others were never saved), and the app
   starts without saying that some folders were not added. Rare; files are never at risk (s11).
5. **Folder targets during M2 (bug 1 fix):** while the conversion walk runs, a subfolder that is a shortcut target can be
   listed by its exact store path (the same exposure as the id folder itself during the walk, already documented). Files
   keep their deny throughout.
6. **Counts without the code:** the balloon "FolderLatch could not update N folder(s) to its new lock yet..." shows a
   count, like the existing "Could not lock N folder(s)" (allowed by DESIGN: failure counts, no names).

## State of the environment after the run

- `./build.ps1` green (308 tests); the Release exe from `artifacts\publish\` is at `E:\FolderLatch-Test\app-v2\FolderLatch.exe`
  (same SHA-256), with no settings (Setup runs on the first start).
- `Reset-TestEnv.ps1` done: the environment is fresh and unlocked (Private-Big 50,000 items: 47,745 files / 2,269 folders,
  all counts match `testenv.json`), no store on either drive, `app-v1` has the v1.0 settings for the migration test.
- HKCU `Run\FolderLatch`: absent (as in the backup). The tests wrote it twice on purpose (Settings "Start with Windows" in
  s2 and s7); s7 checked that removing the last folder deletes it, and s2 exercised `Restore-RunKey.ps1` (value removed,
  verified). No FolderLatch is running. `subst X:` and the fake cloud sync root were removed.

## Rerun 2026-12-03

Run label `rerun-2026-12-03` in `functional-test.csv`. The run tested the code after the "folder put back by hand" fix
(`ef4a0ac`) and added two new scenarios: `s12` (folder put back by hand, TESTING J8) and `s13` (Japanese names). It used
the same rules as before: a Debug build with the test scan sources, the invisible desktop, Start with Windows off, and
the session never locked. Only processes the test started were killed.

| Scenario | PASS / FAIL / SKIP | Notes |
|---|---|---|
| 1 Setup, refusals, adopt | 37 / 0 / 0 | |
| 2 Lock / unlock, `--lock`, auto-lock, session events, shortcut | 33 / 0 / 0 | |
| 3 Shortcut protection | 9 / 0 / 0 | |
| 4 Outside changes | 12 / 0 / 0 | |
| 5 Two drives, missing folder | 8 / 0 / 0 | |
| 6 Migration, 50k | 16 / 0 / 3 | Same SKIPs as before: at 50k the conversion ends before the "while converting" steps |
| 7 Remove, last folder, add / code / tray name | 17 / 0 / 0 | |
| 8 Privacy without the code | 8 / 0 / 0 | |
| 9 Delete / move attempts | 11 / 0 / 0 | |
| 10 Resources | 7 / 0 / 0 | Idle 10 min all locked: **0 ms CPU**, 21 context switches in 540 s, 0 writes. One unlocked + auto-lock, 5 min: 0 ms, 49 switches. Soak 20 min, 301 cycles: handles +1, GDI/USER +0, private +9.4 MB, 0 failures. The ~5-minute bursts of the first run did not show up this time (owner item 2 stays open). |
| 11 Kill during lock / unlock / adopt | 4 / 0 / 0 | |
| **12 Folder put back by hand** (new) | 10 / 0 / 0 | Put back exactly as RECOVERY 2.3 A says → "Needs attention", no names. Lock all sets it up again and locks it (all files after unlock). Partly put back (one item moved) → conflict, Remove refused, nothing touched. A careless put-back (denies and record left) → Remove succeeds, 0 denies. Rest moved back, empty id folder left → Remove of every folder: the 4 recorded target denies were lifted, all files, no store, no settings. |
| **13 Japanese names** (new) | 21 / 0 / 0 | `プライベート 写真`: 265 files with kanji, hiragana, katakana, full-width letters and spaces, and a 240-character path (281 in the store). Checked: adopt; `<id>.origin` bytes (UTF-8, no BOM); settings path text and protected id; a Recent `.lnk` to `京都の写真.jpg`, to the folder `旅行 2026` and to the long-name file, plus custom and automatic jump lists. Lock all denies all 5 targets and writes 5 UTF-8 record lines. Unlock leaves 0 denies, and the row shows the name. Row lock, `--lock`, the lock shortcut after a restart (DPAPI id read back), and repair after deleting the junction all work. RECOVERY 2.1–2.5 run in **Windows PowerShell 5.1** (a UTF-8-with-BOM `.ps1` of the RECOVERY lines): the folder came back with all 265 files and 0 denies, `icacls` also handled the 281-character store path, and the store was removed. Then put back → Remove; v1.0 lock → migration (never visible) → unlock with all files and 0 denies; Remove while locked. |
| **Total** | **193 / 0 / 3** | |

- **Bugs:** found and fixed: Lock all was greyed out while a folder needed attention, so it could not set up a folder
  put back by hand again (found by `s12`, fixed in `ef4a0ac`). The Japanese-name tests (`s13` and 3 new Core tests in
  `JapaneseNameTests`) found **no bug**.
- **Rows kept for honesty:**
  - `rerun-2026-12-03-cut`: the first `s10` attempt, stopped after 1 row by the tool timeout of the session running the test.
  - `rerun-2026-12-03-aborted`: 17 PASS and 1 FAIL from the first `s13` attempt. Reset-TestEnv failed once right after
    the app exited, because the exe copy was refused for a moment. The driver now retries Reset once after 3 s; the next
    `s13` pass was clean.
- **Test environment:** it now has `E:\FolderLatch-Test\プライベート 写真`. Scenarios s1, s7 and s12 were run again
  with this folder present: 64 PASS, 0 FAIL (a separate check, not in the CSV).
- **Not run:**
  - `s6big` (552k): the M2 code is unchanged since the 552k pass.
  - `tray`: it clicks and types on the real desktop. The only tray change is that Lock all is enabled while a folder
    needs attention; s12 covers this through the window button.

## Rerun 2026-12-03: Recover folders (run `recover-2026-12-03`)

Scenarios that touch settings and state, after adding Recover folders (`NeedsRecovery`, `FolderRecovery`,
`OwnershipRepair`), on a Debug build:

| Scenario | PASS / FAIL / SKIP |
|---|---|
| 1 Setup | 37 / 0 / 0 |
| 2 Lock / unlock | 33 / 0 / 0 |
| 5 Two drives | 8 / 0 / 0 |
| 7 Remove | 17 / 0 / 0 |
| 12 Put back by hand | 10 / 0 / 0 |
| 13 Japanese names | 21 / 0 / 0 |
| **14 Recover folders, same account** (new) | 12 / 0 / 0 |
| **Total** | **138 / 0 / 0** |

s14: ids damaged three ways (altered DPAPI blob, no id, not DPAPI data) → "Needs attention" and Recover folders… with no
names; a wrong code changes nothing; an origin naming another path is never matched ("2 folder(s) recovered", 1 still
needs attention), then it is recovered once the origin is back; Big Locked, Photos Unlocked, Docs Locked afterwards with
the options unchanged; Big unlocks with all 47,745 files; no elevation was ever requested (Debug seam). The hidden
helper refused Everyone, Administrators, another file and an extra argument (exit 2) and, run non-elevated with the own
SID, exited 1 (can't list the denied store) with every ACL unchanged. The elevated path is tested only by the owner
(TESTING section R).
