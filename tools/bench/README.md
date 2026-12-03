# Bench tools

Tools for measuring FolderLatch: leaks, idle CPU and memory, start-up and disk writes. Results go in
[`docs/BENCHMARKS.md`](../../docs/BENCHMARKS.md); what is still open is in [`docs/REVIEW-PLAN.md`](../../docs/REVIEW-PLAN.md).
None of this is part of `FolderLatch.slnx`, `build.ps1` or CI.

## Safety rules (all tools)

- **Throw-away folders only.** `New-BenchCopy.ps1` creates empty test folders with a `.folderlatch-bench` marker; the
  harness refuses a settings file whose folders lack it. Never lock, unlock or read the ACLs of the owner's folders
  (e.g. `G:\1`), not even read-only.
- **One FolderLatch per Windows session** (single-instance mutex). If the owner's copy is running, ask them to exit it.
  **Never kill the owner's FolderLatch**; the harness only ends the process it started itself.
- **2.0 note:** `New-BenchCopy.ps1` writes a v1-format settings file, which a 2.0 exe converts on its first start (the
  folders are moved into a `.folderlatch-store` and the file becomes `folderlatch2.settings.json`).
  `Remove-BenchCopy.ps1` only knows the v1 state, so it does not clean that up. Use the Reset logic in
  [`tools/testenv`](../testenv/) or run [`tools/recovery/Recover-FolderLatch.ps1`](../recovery/) with `-Path <bench root>`.
  `Measure-GetState.ps1` measures the v1 `Latch.GetState` path, not `JunctionLatch.GetState`.
- Afterwards, run `Remove-BenchCopy.ps1` to unlock the test folders (and `-Delete` to remove them).

## Tools

| Tool | Purpose |
|---|---|
| `New-BenchCopy.ps1` | Test copy: exe + settings with a known code (PBKDF2 1,000 iterations) + empty marked folders |
| `Harness/` (C#) | Runs the test copy on an invisible desktop. Modes: `idle` (tray, 30 s samples), `soak` (UI cycles), `startup` (launch → window), `probe` (step-by-step diagnostics). Samples GDI/USER objects, handles, private bytes, working set, threads, CPU time to CSV |
| `Measure-GetState.ps1` | Times `Latch.GetState` (the refresh's ACL read) per folder |
| `Test-BenchDiskWrites.ps1` | Snapshot before / compare after: settings file, files next to the exe, `%TEMP%\.net` |
| `Remove-BenchCopy.ps1` | Unlocks the bench folders; `-Delete` removes the bench root |
| `LockScale/` (C#) | Lock/unlock time and disk writes on synthetic trees of any size; interrupted-lock check; junction-swap prototype. Refuses drive G: and unmarked roots |
| `ShortcutLatch/` (C#) | Prototype of the junction swap + targeted shortcut deny ("option 1"): feasibility checks (`feas`), lock/unlock with a write-ahead deny record, shortcut scanner over EXPLICIT sources only, bench (`bench`: timings, disk writes, protection checks, shell delete, interrupt/repair), Recycle Bin checks (`recycle`), several folders on two volumes locked together (`multi`), and `deletetest` (can someone at the PC delete or lose a LOCKED folder's files? option 1 vs today's lock, shell/command-line/move actions, with an unlocked control). `Test-InstalledApp.ps1` (+ `lnkinfo`, `procpath`, `finalpath`, `probe`, `acecheck`): a real program (VS Code user installer) installed inside an option-1 folder, then locked (BENCHMARKS 8d). Bench roots only under %TEMP% or `E:\flbench-lockscale`; refuses G: and network paths everywhere |
| `Measure-IdleUsage.ps1` | Quick idle check without the harness: tray start, warm-up, then CPU / private / working set / threads / handles / GDI / USER in one line |
| `Measure-MonitorSwitch.ps1` | Times moving a window between two monitors (`-Settings` for the Settings window); used to choose SystemAware over PerMonitorV2 |
| `Capture-Windows.ps1` | Screenshots the real windows (status, wrong code, folder list, after all locked, Settings) in light or dark; `DUMP=1` prints control bounds |
| `Capture-Setup.ps1` | First-run Setup: prints left/right margins and saves a screenshot |

## Example

```powershell
./build.ps1
./tools/bench/New-BenchCopy.ps1 -Root D:\flbench -Exe artifacts\publish\FolderLatch.exe
./tools/bench/Test-BenchDiskWrites.ps1 -Root D:\flbench -Snapshot
dotnet run --project tools/bench/Harness -c Release -- idle D:\flbench\copy\FolderLatch.exe 30 D:\flbench\idle.csv
dotnet run --project tools/bench/Harness -c Release -- soak D:\flbench\copy\FolderLatch.exe 45 D:\flbench\soak.csv test1234
./tools/bench/Test-BenchDiskWrites.ps1 -Root D:\flbench
./tools/bench/Remove-BenchCopy.ps1 -Root D:\flbench -Delete
```

Long runs: start them in the background; the harness writes each sample as it goes, so a stopped run keeps its data.

## Limits

- The tray doesn't exist on the hidden desktop: tray icon, balloons and tray menu aren't exercised.
  `BENCH_VISIBLE=1` runs on the normal desktop instead (windows appear and take focus).
- Win+L can't be simulated without locking the screen.
- Not yet sampled: context switches / wake-ups (add with `GetProcessTimes` + ETW or `Get-Counter '\Thread(*)\Context Switches/sec'`).
