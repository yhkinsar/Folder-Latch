# Automated functional test (real exe)

`FuncTest/` drives the **real FolderLatch.exe** (a Debug build) on the shared test environment (`tools/testenv`:
`E:\FolderLatch-Test`, `H:\FolderLatch-Test`) and records every check in a CSV (run, scenario, step, expected, actual,
PASS/FAIL, evidence, fixed-in). Results of the full run: `docs/benchmarks/2026-12-02/functional-test.md` + `.csv`.
Not part of `FolderLatch.slnx`, `build.ps1` or CI.

```powershell
./tools/testenv/New-TestEnv.ps1                         # once (the environment must exist)
./tools/functest/Run-FuncTest.ps1 -Run run1             # all scenarios, appends to docs/benchmarks/2026-12-02/functional-test.csv
./tools/functest/Run-FuncTest.ps1 -Run dev -Scenarios s2,s4 -Csv $env:TEMP\dev.csv
./tools/functest/Run-FuncTest.ps1 -Run run1 -Scenarios s6big   # migration at 552,000 items (rebuilds the environment, ~1 h)
./tools/functest/Run-FuncTest.ps1 -Run run1 -Scenarios tray -Visible   # real tray icon, menu, keyboard (takes over the screen)
```

`$env:FUNCTEST_IDLE_MIN` / `$env:FUNCTEST_SOAK_MIN` change the idle (10) and soak (20) minutes of scenario 10.
`$env:FUNCTEST_OUT_DIR` is where s10 and s15 write their CSV files (default `docs/benchmarks/2026-12-02`);
`$env:FUNCTEST_VARIANT` labels s15's `review-windows-<variant>.csv`; `$env:FUNCTEST_V2EXE` (set by `Run-FuncTest.ps1`) is
the exe `Reset-TestEnv.ps1` copies to `app-v2`; `$env:FUNCTEST_S15_ONLY=taskkill` runs only the close checks of s15.

## How it works

- `Run-FuncTest.ps1` publishes a **Debug** single-file exe to `%TEMP%\folderlatch-functest\dbg` and passes it to
  `Reset-TestEnv.ps1 -V2Exe`, which copies it to `E:\FolderLatch-Test\app-v2\`. Debug builds have four test seams that
  the Release exe does not contain:
  - `FOLDERLATCH_TEST_SCAN_SOURCES=<dir>[;<dir>...]` (`AppScanner`): the shortcut scan reads only these folders. The
    driver always sets it to both roots' `Shortcuts` folders and `E:\FolderLatch-Test\Recent-Test` (synthetic
    Recent-like links and jump lists), so a test never reads the owner's Recent, jump lists, Desktop or Start Menu.
  - `FOLDERLATCH_TEST_SETTINGS_DIR=<dir>` (`AppPaths`, 2.0.2): the settings file is read and written only in that folder.
    The driver always sets it to `E:\FolderLatch-Test\app-v2`, so the test copy never picks up a settings file in
    `%LOCALAPPDATA%\FolderLatch` (since 2.0.2 an existing file there wins over a writable exe folder without settings).
  - `FOLDERLATCH_TEST_UI_LOG=<file>` (`TestUiLog`): every tray tooltip and balloon text, and the tray icon's state when it changes (2.0.2), is appended to
    `E:\FolderLatch-Test\functest-ui.log` (the tray does not exist on the hidden desktop).
  - `FOLDERLATCH_TEST_ELEVATION_LOG=<file>` (`ElevatedRecovery`, scenario s14): an elevation request of Recover folders
    is appended to `E:\FolderLatch-Test\functest-elevation.log` instead of calling `runas`, and treated like a cancelled
    prompt. The test never elevates.
- The app runs on an **invisible desktop** (`FLFuncTestDesk`); the driver reads windows with `WM_GETTEXT` and MSAA
  names, clicks with posted mouse messages, and types into the folder dialog's edit box. `-Visible` (scenario `tray`)
  uses the normal desktop, UI Automation for the real notification-area icon, and `SendInput` for the shortcut.
- Windows session events are simulated by sending `WM_WTSSESSION_CHANGE`, `WM_QUERYENDSESSION` and `WM_ENDSESSION` to
  the app's own SystemEvents window (`.NET-BroadcastEventWindow.*`); the real session is never locked or ended.
- Disk checks use plain .NET (junction target, Deny Everyone entries, listability, counts), not FolderLatch.Core.

## Safety

- Never drive G:, never a folder outside the two test roots (`Env.Guard`).
- A FolderLatch this tool did not start stops the run; only processes it started are ever killed.
- After every scenario the HKCU Run value must be absent (the testenv backup says it did not exist); if a run wrote it,
  `Restore-RunKey.ps1` restores it and the scenario records a FAIL.
- Scenario 1 temporarily maps `X:` with `subst` (removed afterwards) and registers a fake cloud sync root on a test
  folder with `CfRegisterSyncRoot` (unregistered afterwards).
- Scenario 9 tries to delete or move a LOCKED store; if anything ever reached the Recycle Bin it is moved back.

## Scenarios

| Id | What |
|---|---|
| s1 | Setup: refusals (junction, inside a junction, subst drive, network path, fake cloud root, drive root, app folder, store inside, inside a store, v1-locked, next to a foreign store, missing, duplicate, nested), validation, adopt on Start |
| s2 | Lock / unlock in the window, wrong-code delays, busy text, `--lock`, auto-lock per folder, Windows lock and sign-out (simulated), lock on start, shortcut taken / free, Run value + `Restore-RunKey.ps1` |
| s3 | Shortcut protection: tracked links, stale renamed link, folder links, real-path link, synthetic custom + automatic jump lists |
| s4 | Outside changes: junction deleted / recreated, real folder at the path (Conflict: Locked before the code, the fix after it; nothing touched), store / id deny removed, store moved |
| s5 | Two drives; a folder whose parent is renamed away (Missing), comes back |
| s6 / s6big | Migration from v1.0 (50k / 552k items): never visible, Updating…, restart mid-way, unlock waits, no old deny left |
| s7 | Remove in Settings (release, open file, conflict; an empty folder at a path is left alone and shows Locked before the code), remove the last folder |
| s8 | Privacy without the code in every state; before the code only Locked/Unlocked/not found (header, tooltip, tray icon state from the Debug UI log), also with a folder or an EMPTY folder at a locked path (left alone; after the code the row says to delete it) |
| s9 | Delete / move attempts on a locked store and id folder |
| s10 | Idle CPU / wake-ups / memory / writes, soak (handles, GDI, USER first vs last samples; private bytes floor and peak of the last third vs the middle third, because of the GC saw-tooth), settings not rewritten; per-thread CPU and context switches per 30 s (`functest-idle-threads.csv`) and the broadcasts a hidden window on the test desktop gets (`functest-idle-broadcasts.csv`) |
| s11 | Kill during lock, unlock and adopt; restart repairs (an empty folder left by a cut-off junction is never removed by FolderLatch: the test checks the data is locked, deletes it like the owner, then expects Locked) |
| s12 | A folder put back by hand (RECOVERY 2.3 A, TESTING J8): Unlocked before the code, needs attention after it, Lock all sets it up again, Remove forgets it (record left, denies still on), partly put back refused, remove every folder |
| s13 | Japanese names (`プライベート 写真`: kanji, kana, full-width, a 240-character path): adopt, `<id>.origin` and settings round-trip, Recent link + jump lists, Lock all / row / `--lock` / shortcut, repair, RECOVERY in Windows PowerShell 5.1, put back + Remove, migration from v1.0, Remove |
| s14 | Recover folders, same account (TESTING R is the reinstall case): ids in the settings damaged / missing / not DPAPI data → before the code only Locked/Unlocked and no Recover button, after the code the rows say so and Recover folders… is offered; Recover asks for the code (a wrong one changes nothing), never requests elevation (recorded by the Debug seam `FOLDERLATCH_TEST_ELEVATION_LOG` instead of runas), an origin that names another path is left unmatched, every folder back in its state with the options unchanged; the hidden `--recover-ownership` helper refuses a foreign SID or file and, non-elevated, changes nothing |
| s15 | Review after 2.0 (`docs/benchmarks/2026-12-03/review-after-2.0.md`): start-up (`--tray` until the UI thread pumps, no arguments until the window shows), open latency of the status window, code prompt and Settings, memory / GDI / USER after the trim (`review-windows-<variant>.csv`); `--lock` from a second process refreshes the hidden copy's tray; the wrong-code countdown counts and ends; `taskkill /pid` without `/f` (window hidden and open) never leaves the app without its windows; a `WM_CLOSE` to each hidden app window locks all and ends the app |
| tray | Visible desktop: real tray icon tooltip and menu, real keyboard shortcut, Exit |
