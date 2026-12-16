# AGENTS.md — instructions for AI assistants and developers

This file is the single source of truth for anyone (human or AI tool) working on this repo.
Tool-specific files such as `CLAUDE.md` only point here. Read this file and `docs/DESIGN.md` before changing code. The history of the lock design (options, measurements,
implementation notes) is in `docs/LOCK-V2-DESIGN.md`.

## What this project is

**FolderLatch** is a small Windows 11 tray app that *hides and blocks* private folders (up to 10, one unlock code) on a shared PC
where everyone uses the same Windows account. It is a **deterrent against casual browsing, not security**:

- No encryption. The folder's owner (the shared Windows account) can always undo the lock with
  built-in tools (`docs/RECOVERY.md`). This is intentional — data must never become unrecoverable.
- Never describe FolderLatch as "secure", "encrypted" or "protected" in UI text, docs or release notes.

**No idle work.** The app does, holds and writes nothing unless the user acts or an event requires it: no polling,
no periodic timers while nothing is due, no background retries, no memory kept "just in case", no disk writes that
change nothing (e.g. saving unchanged settings), no extra start-up work, no UI refresh while the window is hidden.
React to events (watchers, session and power events, one-shot timers) instead. This covers CPU, memory, disk,
start-up and UI alike.

## Repo map

| Path | Purpose |
|---|---|
| `src/FolderLatch.Core/` | All lock logic: junction swap, ACEs, deny record, shortcut scan, migration, code hashing, settings, path safety. **No UI references.** |
| `src/FolderLatch.App/` | WinForms tray app (thin UI over Core; latch worker, parent watchers). Builds `FolderLatch.exe`. |
| `tests/FolderLatch.Core.Tests/` | xUnit tests for Core. Lock tests touch real NTFS permissions and junctions in `%TEMP%`. |
| `tests/FolderLatch.App.Tests/` | xUnit tests for the app's latch worker and status-window rules (no UI shown; real folders in `%TEMP%`). |
| `docs/DESIGN.md` | Threat model, lock mechanism, decisions log. |
| `docs/LOCK-V2-DESIGN.md` | The full lock v2 design: options, measurements, implementation notes (deviations from the plan). |
| `docs/RECOVERY.md` | Manual unlock without the app. |
| `docs/TESTING.md` | Manual test checklist (owner's full test). |
| `tools/recovery/` | Last-resort recovery script `Recover-FolderLatch.ps1` (PowerShell 5.1/7, no app needed; puts every folder back and un-sets-up FolderLatch), its tests and test harness (not in the solution). Keep it in sync with the on-disk format. |
| `tools/testenv/`, `tools/functest/` | Shared test environment on E:/H: and the automated functional test of the real exe. |
| `docs/NEXT-STEPS.md` | **Start here for ongoing work:** current state, owner rules, what is still open. |
| `docs/REVIEW-PLAN.md` | Optimisation/bug review: what's done and what is still open. |
| `docs/BENCHMARKS.md` | All measurements (idle, soak, DPI, start-up, disk) with method and raw numbers. |
| `tools/bench/` | Benchmark, soak and screenshot tools (throw-away test folders only; see its README). |
| `CHANGELOG.md` | Keep-a-Changelog format. |
| `build.ps1` | Test + publish the single-file, **self-contained** exe to `artifacts\publish\`. |

## Build and test (Windows only)

```powershell
./build.ps1                  # run tests, then publish artifacts\publish\FolderLatch.exe
dotnet test FolderLatch.slnx # tests only
```

- SDK is pinned in `global.json` (.NET 10, LTS until Nov 2028). Upgrading: change `TargetFramework` in
  `Directory.Build.props` and `global.json`, run `build.ps1`, update `CHANGELOG.md`.
- Tests **must run on Windows** (NTFS ACLs). Linux/macOS can't validate this project.
- The exe is **self-contained** (runtime bundled, nothing to install). Publish settings live in
  `FolderLatch.App.csproj` — keep it that way so plain `dotnet publish` gives the same result.
- CI: `.github/workflows/build.yml` runs `build.ps1` on `windows-latest` and uploads the exe.
  Dependabot (`.github/dependabot.yml`) updates NuGet packages and Actions weekly.
- `nuget.config` clears machine-wide feeds and uses only nuget.org, so restores are identical everywhere.

## Lock mechanism invariants — do not break

The lock is (see `JunctionLatch.cs`, `docs/DESIGN.md`):

1. **Adopt (once):** the folder is renamed into `<parent>\.folderlatch-store\<id>` and a junction is left at the old
   path. The store is Hidden + System with one explicit non-inherited Deny Everyone (`S-1-1-0`) `ReadData`.
   `<id>.origin` holds the old path.
2. **Lock:** deny `ReadData` on the id folder, remove the junction, then deny each shortcut target listed in
   `<id>.denies` (files `ReadData|ExecuteFile`, folders `ReadData`). All v2 ACEs are explicit and **never inherited**.
3. **Unlock:** remove the target denies, recreate the junction, delete the record, remove the id-folder deny.

Rules:

- Every step is idempotent; lock and unlock finish from any cut-off point. Automatic repairs go toward Locked only.
- The app never removes or changes anything at a latched folder's path except **its own junction** — an empty folder
  there (e.g. a junction cut off between `CreateDirectoryW` and the reparse write) is a Conflict like anything else.
  A Conflict's data is still locked silently where it is (id folder, record, targets), without touching the path
  (`JunctionLatch.NeedsHiding`). Unlock checks the path is free before any change. Only the recovery script, run on
  purpose to put everything back, may remove an EMPTY folder at the path, after listing it.
- Everything stays removable **by the folder owner without elevation** (owner has implicit WRITE_DAC), and
  recoverable with built-in tools (`docs/RECOVERY.md`). Keep `<id>.origin` and the record format in sync with RECOVERY.
- `JunctionLatch.Unlock` and migration must still remove locks made by **every earlier version**: explicit inherited
  (`ContainerInherit|ObjectInherit`) Deny Everyone `ReadData|ExecuteFile` + Hidden/System (v0.1–v1.0, `Latch.cs`),
  removed with forced propagation.
- Never write a deny to a file opened by ID unless its final path is inside the id folder, and never to a file with more
  than one hard link (2.0.2). The only exception is removing a deny: a hard-linked file one of whose names is inside the
  id folder (recorded by 2.0.0/2.0.1) gets its deny removed even when its final path is the outside name.
- `JunctionLatch.GetState` (v2 folders) and `FolderMigration.GetState` (any settings entry) are the only places that
  decide the state. Don't duplicate that logic in the UI.
- Any change to the steps, ACEs or files needs `docs/DESIGN.md`, `docs/RECOVERY.md`, `tools/recovery/Recover-FolderLatch.ps1`
  (and its tests), tests and the migration rule above.

## Safety rules

- Never latch a path rejected by `PathGuard` (drive roots, Windows, Program Files, user-profile roots,
  the app's own folder or settings folder). Add to `PathGuard`, never bypass it.
- Never store the unlock code in plain text. Only the PBKDF2 hash + salt (`UnlockCode`).
- Never adopt a reparse point, a cloud-synced folder, a non-NTFS or network folder, or a path inside
  `.folderlatch-store` (`JunctionLatch.CheckAdoptable`).
- Never kill or close the user's processes. Locking with files open is allowed. Adopt and release never close the
  user's programs; they fail and say so.
- The app must try to lock on exit, Windows sign-out/shutdown and (if enabled) Windows lock.
- No network access, telemetry, auto-update or elevation (runs `asInvoker`). **One exception:** "Recover folders"
  (after a Windows reinstall or from another account) may start ONE elevated copy of the app (`runas`,
  `--recover-ownership`, `ElevatedRecovery` / `OwnershipRepair`), only when a store, id folder or denied target belongs
  to another account, and only after the code. That copy only sets owners to the invoking user's SID, re-derives every
  path from the settings file (stores in the folders' parents, id folders with an exact `.origin`, record targets inside
  them) and never moves, deletes or reads user files. Keep it that small; normal use must never elevate. Never add
  another elevated path.
- **Tests and agents never elevate**, never click or approve a UAC prompt and never create or delete Windows accounts.
  Test the helper's logic non-elevated (`OwnershipRepairTests`: owners the user already has, so writes are no-ops) and
  the app's request through the Debug-only seam `FOLDERLATCH_TEST_ELEVATION_LOG` (records the request instead of
  `runas`). The elevated path is tested only by the owner (docs/TESTING.md section R).
- If settings are missing, the app must refuse to adopt an **already-latched** folder (prevents a new code
  being set by deleting the settings file; `LatchedElsewhere`). The same applies to every folder added in Settings.
- Without the unlock code, the UI must not reveal which folders are latched: no names, paths or counts in the
  tray menu, tooltip, balloons, status window or errors reachable without the code (see docs/DESIGN.md).
- Before the code every folder shows only **Locked** or **Unlocked** (`EntryLatch.ToPublic`, `WorkerView.PublicStates`):
  the tray icon, tooltip, menu (Lock all enabled exactly when a folder shows Unlocked), balloons, failure counts and the
  status window's start screen never show "needs attention", the warning colour or anything else. The real state,
  the fixes and "Recover folders…" show after the code (folder list, Settings).

## Conventions

- C# latest, nullable enabled, file-scoped namespaces, one public type per file.
- **UI is built in code — no `.Designer.cs` files**, so any text-based tool can edit it.
- Look and feel: colours come from `Theme.Current` (`Palette` light/dark), fonts from `Theme`, icons from `Glyphs`.
  Use the custom controls (`ModernButton`, `ToggleSwitch`, `CardPanel`, `FolderRowView`) and `Ui` helpers; never hard-code colours.
  `FOLDERLATCH_THEME=light|dark` forces a theme for testing.
- DPI: the app runs in system DPI mode (`ApplicationHighDpiMode` in the csproj; see the DESIGN decisions log before changing it).
  Sizes are 96-DPI units set before a form loads (WinForms scales them). Controls created after load (folder rows)
  use device pixels (`LogicalToDeviceUnits`) and take widths from existing controls.
- The padlock artwork lives in `PadlockArt.cs`; after changing it, run `tools/New-AppIcon.ps1` and commit the `.ico`.
- P/Invoke stays in small, named classes (`HotkeyWindow`, `ShellNotify`).
- Version lives in `Directory.Build.props` (`<Version>`, SemVer). Add an entry under `## [Unreleased]`
  in `CHANGELOG.md` for every user-visible change.
- Keep docs in sync with behaviour in the same change.

## Releasing

1. Merge the work to `main` (`<Version>` in `Directory.Build.props` already bumped).
2. Open a PR that dates the section in `CHANGELOG.md` (`## [X.Y.Z] - YYYY-MM-DD`) and merge it.
3. Tag that merge commit and push the tag: `git tag vX.Y.Z <commit>` then `git push origin vX.Y.Z`.
   The `release` workflow (`.github/workflows/release.yml`) builds the exe from the tagged commit, checks the tag
   (form `vX.Y.Z`, commit on `origin/main`, `<Version>`, exe ProductVersion, dated CHANGELOG section, no release yet),
   then creates the GitHub release "FolderLatch X.Y.Z" (marked latest) with `FolderLatch.exe`. The notes are the
   CHANGELOG section plus a Download section with size and SHA-256 (`tools/release/Get-ReleaseNotes.ps1`).
4. Dry run first if wanted: Actions > release > Run workflow, enter the existing tag, keep `dry_run` ticked. It runs
   every check and prints the notes but creates no release.

## Definition of done

1. `./build.ps1` passes on Windows (tests green, exe published).
2. Relevant items in `docs/TESTING.md` checked manually for UI changes.
3. Docs and `CHANGELOG.md` updated.
