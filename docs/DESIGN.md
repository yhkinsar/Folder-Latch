# FolderLatch — design

## Problem

One Windows 11 PC, one Windows account that is always signed in, and a PIN/password every household
member knows. Requirement: stop household members from casually browsing or opening one folder, while the
owner can unlock it quickly and run programs from it.

Hard constraints (from the owner): no separate Windows accounts, no encryption, no closed-source or
discontinued folder-lock tools, no static archives.

## Threat model

| Actor | In scope? |
|---|---|
| Family member browsing File Explorer, Recent files, search | ✅ Stop them |
| Family member who opens a known path or double-clicks an old shortcut | ✅ Access denied |
| Someone deliberately using `icacls`, `attrib`, `takeown`, a Linux USB, or reading this repo | ❌ Out of scope — cannot be stopped without encryption or separate accounts |
| Malware running as the user | ❌ Out of scope |

Consequence: **every lock must be reversible by the owner with built-in Windows tools** (`RECOVERY.md`).

## Lock mechanism

Applied to the chosen folder by `Latch.Lock`:

1. **Explicit Deny ACE** — trustee **Everyone (`S-1-1-0`)**, rights `ReadData | ExecuteFile`
   (on folders: List folder contents + Traverse; on files: Read data + Execute),
   inheritance `ContainerInherit | ObjectInherit` so every file and subfolder inherits it.
   - Everyone (not only the current user) so that *other* local accounts and a fresh Windows install are
     blocked too. The SID is identical on every Windows install.
   - Deny ACEs are evaluated before Allow ACEs, so it overrides normal read access.
   - The folder **owner keeps implicit READ_CONTROL + WRITE_DAC**, so the app (running as the owner) can
     read and remove the ACE without elevation.
2. **Hidden + System attributes** — hidden from Explorer unless "Hide protected operating system files"
   is turned off.

`Latch.Unlock` removes exactly that ACE and clears Hidden + System.
`Latch.GetState` reports **Locked** if the explicit Deny ACE is present, else **Unlocked**, or **Missing**.

### Known side effects while locked

- Background services (Windows Search, some backup/sync tools) can't read the folder. Backup software
  using backup privileges (e.g. Veeam Agent) usually still can — verify with a test backup.
- Processes already running from the folder keep working (open handles are unaffected).

## Unlock code

- PBKDF2-HMAC-SHA256, 600,000 iterations, 16-byte random salt, 32-byte hash (`UnlockCode`).
- Wrong-code delay (`AttemptLimiter`): 3 free attempts, then 30 s, 60 s, 120 s, 240 s, 300 s (cap).
  In memory only — restarting the app resets it. Acceptable for a deterrent.
- The code is separate from the Windows PIN on purpose; the UI tells the user not to reuse the PIN.

## Multiple folders (v0.2)

- Up to **10 folders**, **one unlock code** for all of them. Each folder gets exactly the lock above;
  `Latch` works on one path at a time, `FolderList.LockAll` locks a list and keeps going when one fails.
- No duplicates and **no nesting** (`FolderList.CheckCanAdd`): unlocking an outer folder while an inner one stays
  latched would be confusing.
- **Unlock one folder at a time**: Unlock… asks for the code, then shows the folder list. With a single folder
  it unlocks that folder directly. Unlocking never opens File Explorer by itself (v1.0); the row's Open button does. When the last unlocked folder is locked again, the list closes and the window returns to the start screen.
- **Lock all** on Win+L, the lock shortcut, sign-out/shutdown, exit, start and `--lock`.
  The status window can also lock one folder.
- **Auto-lock** uses one setting, counted per folder from when that folder was unlocked, on a monotonic clock
  (`Environment.TickCount64`): changing the Windows clock doesn't move it, and time asleep counts.
- **Refresh**: every 5 s the app reads each folder's state (one ACL read per folder), runs auto-lock and updates the
  tray. The status window is only updated while it is visible, and brought up to date just before it shows.
- **Sign-out/shutdown**: `SessionEnding` locks every folder but the app keeps running, because Windows can still
  cancel; `SessionEnded` and exit lock again and stop.
- **Removing a folder** (Settings): a locked folder is unlocked first, so nothing stays latched without the
  app tracking it. A missing folder is removed without unlocking (with a pointer to `RECOVERY.md`).
  Removing the **last** folder deletes the settings file, turns off Start with Windows and exits without
  locking — the way to stop using FolderLatch.

## Privacy in the UI

People who don't know the code must not learn which folders are latched:

- The **tray** menu (Open · Unlock… · Lock all · Settings… · Exit), tooltip and balloons never show folder
  names, paths or counts. The tooltip says only *locked* / *unlocked* / *not found*.
- The **status window** shows only the overall state until Unlock… and the code. Then it lists the folders
  (folder name, state, location). The list hides again when the window is closed or minimized, on Lock all and on
  Windows lock. Settings also asks for the code first.
- Error messages reachable without the code (Lock all, `--lock`) give counts of failures, not names.

## Settings

`folderlatch.settings.json` next to the exe if writable (portable, survives an OS reinstall when the exe is on
a non-system drive), else `%LOCALAPPDATA%\FolderLatch\`. Written atomically (temp file + move).

Format v2 (v0.2+): `"SchemaVersion": 2` and `"Folders": [ { "Path": "D:\\Private" }, ... ]`. A v0.1 file has a
single `"FolderPath"`; it is moved into `Folders` on load (`LatchSettings.MigrateLegacy`) and not written again.
v0.1 can't read a v2 file: it sees no folder, starts Setup and refuses folders that are still latched (fails safe).

If the settings file is missing, setup **refuses to adopt a folder that is already latched**, otherwise
anyone could delete the settings file and set a new code. The owner recovers with `RECOVERY.md`.
The same rule applies to every folder added later in Settings. Setup also starts with an empty folder list when an
unfinished settings file exists (for example one whose code was deleted), so its folders must pass the same check.
A settings file with a damaged code is treated like a damaged file.

First-run Setup ticks **Start with Windows** by default: the tray icon reminds the owner that folders are
latched, and auto-lock and the shortcut only work while the app runs.

## Path safety (`PathGuard`)

Rejects: relative paths, drive roots, and any folder that **is or contains** Windows, System32,
Program Files (x86), ProgramData, the user profile, AppData (Local/Roaming), Desktop, Documents, the
app's own folder and the settings folder. Locking those would break Windows or the app.

## Reinstalling Windows

Because the ACE uses the universal Everyone SID, the folder **stays locked** after a clean reinstall.
The new account is not the owner, so recovery needs an admin `takeown` (see `RECOVERY.md`), or the
portable exe + settings file if they were kept on a non-system drive (the owner SID will differ, so
`takeown` is still the reliable path).

## Decisions log

| Date | Decision | Why |
|---|---|---|
| 2026-12-02 | ACL deny + Hidden/System instead of encryption | Owner requirement: no encryption; data must stay recoverable |
| 2026-12-02 | Deny **Everyone**, not the current user | Also blocks other local accounts and survives OS reinstall |
| 2026-12-02 | .NET 10 + WinForms over Rust | ACL, tray, hotkey and session events are built in → less code; LTS to Nov 2028 |
| 2026-12-02 | Self-contained single-file exe | Runs on any Windows PC with nothing to install; size (~60–70 MB) accepted |
| 2026-12-02 | UI built in code, no designer files | Any text-based tool or AI can maintain it |
| 2026-12-02 | Single folder per install | Simplicity for v1; multi-folder is a possible future change |
| 2026-12-02 | Lock shortcut is changeable (default Ctrl+Alt+L) | Another app can own a global shortcut; Ctrl+Alt+L was taken on the owner's PC |
| 2026-12-02 | v0.2: up to 10 folders, one code, unlock one at a time, lock all on triggers | Owner wants several folders under one tray icon without extra codes to remember |
| 2026-12-02 | v0.2: no folder info in the tray; window list only after the code | Showing names or paths would tell others what is hidden |
| 2026-12-02 | v0.2: folder's own name, no custom labels | Less to set up; a label could reveal what's inside |
| 2026-12-02 | v0.2: Remove folder unlocks it; removing the last forgets all settings | A clean way to stop using the app without manual `icacls` steps |
| 2026-12-02 | v0.2: Start with Windows ticked by default in Setup | Tray icon as a reminder; auto-lock and shortcut need the app running |
| 2026-12-02 | v1.0: modern look with custom-drawn WinForms controls, not WinUI 3/WPF | Same single self-contained exe, no new libraries, logic and tests untouched |
| 2026-12-02 | v1.0: trim memory once after the window hides, no background GC | Idle working set ~133 MB → ~34 MB at no CPU cost; nothing runs on a timer |
| 2026-12-02 | v1.0: system DPI mode (WinForms default) instead of per-monitor v2 | Per-monitor rescaling froze Settings ~0.4 s (status window ~80 ms) per move between monitors with different scaling; system DPI moves in ~3 ms. Cost: slightly soft text on a monitor whose scaling differs from the main one |
| 2026-12-02 | v1.0: keep the compressed single-file exe — **revisit in the next review** | Uncompressed cuts idle private memory ~60 MB → ~21 MB but the exe grows 47 → 102 MB; owner chose to keep it for now |
| 2026-12-02 | Release the new UI as **1.0.0**, not 0.3.0 | Core function is stable and owner-tested; first polished release |
