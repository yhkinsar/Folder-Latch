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

## Settings

`folderlatch.settings.json` next to the exe if writable (portable, survives an OS reinstall when the exe is on
a non-system drive), else `%LOCALAPPDATA%\FolderLatch\`. Written atomically (temp file + move).

If the settings file is missing, setup **refuses to adopt a folder that is already latched**, otherwise
anyone could delete the settings file and set a new code. The owner recovers with `RECOVERY.md`.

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
