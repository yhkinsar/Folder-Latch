# AGENTS.md — instructions for AI assistants and developers

This file is the single source of truth for anyone (human or AI tool) working on this repo.
Tool-specific files such as `CLAUDE.md` only point here. Read this file and `docs/DESIGN.md` before changing code.

## What this project is

**FolderLatch** is a small Windows 11 tray app that *hides and blocks* private folders (up to 10, one unlock code) on a shared PC
where everyone uses the same Windows account. It is a **deterrent against casual browsing, not security**:

- No encryption. The folder's owner (the shared Windows account) can always undo the lock with
  built-in tools (`docs/RECOVERY.md`). This is intentional — data must never become unrecoverable.
- Never describe FolderLatch as "secure", "encrypted" or "protected" in UI text, docs or release notes.

## Repo map

| Path | Purpose |
|---|---|
| `src/FolderLatch.Core/` | All lock logic: permissions, attributes, code hashing, settings, path safety. **No UI references.** |
| `src/FolderLatch.App/` | WinForms tray app (thin UI over Core). Builds `FolderLatch.exe`. |
| `tests/FolderLatch.Core.Tests/` | xUnit tests for Core. Lock tests touch real NTFS permissions in `%TEMP%`. |
| `docs/DESIGN.md` | Threat model, lock mechanism, decisions log. |
| `docs/RECOVERY.md` | Manual unlock without the app. |
| `docs/TESTING.md` | Manual test checklist for UI behaviour. |
| `docs/NEXT-STEPS.md` | **Start here for ongoing work:** current state, owner rules, open lock-design question, kickoff for the next session. |
| `docs/REVIEW-PLAN.md` | Optimisation/bug review: what's done and the full remaining list. |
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

The lock is exactly (see `Latch.cs`):

1. One **explicit Deny ACE** for **Everyone (`S-1-1-0`)** with rights `ReadData | ExecuteFile`
   (= List folder / Read data, Traverse / Execute), inheritance `ContainerInherit | ObjectInherit`.
2. Folder attributes **Hidden + System**.

Rules:

- The lock must stay removable **by the folder owner without elevation** (owner has implicit WRITE_DAC).
- Any change to the ACE or attributes needs: updated `docs/DESIGN.md`, updated `docs/RECOVERY.md`, tests,
  and `Latch.Unlock` must still remove locks made by **every earlier version** (migration).
- `Latch.GetState` is the only place that decides locked/unlocked. Don't duplicate that logic in the UI.

## Safety rules

- Never latch a path rejected by `PathGuard` (drive roots, Windows, Program Files, user-profile roots,
  the app's own folder or settings folder). Add to `PathGuard`, never bypass it.
- Never store the unlock code in plain text. Only the PBKDF2 hash + salt (`UnlockCode`).
- Never kill or close the user's processes. Locking with files open is allowed.
- The app must try to lock on exit, Windows sign-out/shutdown and (if enabled) Windows lock.
- No network access, telemetry, auto-update or elevation (runs `asInvoker`).
- If settings are missing, the app must refuse to adopt an **already-latched** folder (prevents a new code
  being set by deleting the settings file). The same applies to every folder added in Settings.
- Without the unlock code, the UI must not reveal which folders are latched: no names, paths or counts in the
  tray menu, tooltip, balloons, status window or errors reachable without the code (see docs/DESIGN.md).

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

## Definition of done

1. `./build.ps1` passes on Windows (tests green, exe published).
2. Relevant items in `docs/TESTING.md` checked manually for UI changes.
3. Docs and `CHANGELOG.md` updated.