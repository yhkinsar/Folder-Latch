# FolderLatch — design

This file describes FolderLatch **2.0** (lock v2, "junction swap + targeted shortcut deny"). The full design with
measurements, options that were rejected and the implementation notes is `docs/LOCK-V2-DESIGN.md`; this file is the
short, current version. The v0.1–v1.0 lock is described at the end as history (2.0 still removes it).

## Problem

One Windows 11 PC, one Windows account that is always signed in, and a PIN/password every household
member knows. Requirement: stop household members from casually browsing or opening one folder, while the
owner can unlock it quickly and run programs from it.

Hard constraints (from the owner): no separate Windows accounts, no encryption, no closed-source or
discontinued folder-lock tools, no static archives.

## Threat model

| Actor | In scope? |
|---|---|
| Family member browsing File Explorer, Recent files, search | ✅ Stop them (a locked folder is not there at all) |
| Family member who types the old path | ✅ Not found |
| … double-clicks an old shortcut, Recent file, Quick Access pin or jump-list entry | ✅ Target denied |
| Someone who knows the real store path (`<parent>\.folderlatch-store\<id>`) and a file or subfolder name | ❌ Opens (known gap; the id is shown only by `dir` while unlocked) |
| An app's own recent list (Office, media players, browsers) that stored the **real store path** | ❌ Opens (lists that stored the old path: not found) |
| A Recent entry Windows writes a moment **after** the lock's shortcut scan | ❌ Race (rare; the next lock covers it) |
| A shortcut kept outside the scanned places (e.g. in Documents or on a USB stick) to a file that is in no Recent list, jump list, Desktop or Start Menu shortcut | ❓ Its target gets no deny; it opens if Windows' link tracking finds the file in the store (not verified) |
| During the one-time conversion of a 1.0-locked folder (M2) | ❌ Shortcuts to a subfolder can open it until the conversion ends (same window as the id folder, see Migration) |
| Thumbnail cache, Windows Search entries made while unlocked | Not changed |
| Someone deliberately using `icacls`, `attrib`, `takeown`, a Linux USB, or reading this repo | ❌ Out of scope — cannot be stopped without encryption or separate accounts |
| Someone on the same Windows account who edits the settings file, e.g. pastes another `CodeSalt`/`CodeHash` to set a code they know | ❌ Out of scope, like `icacls`: the file must stay writable by the account (it is the owner's own file), and the account can remove the blocks directly anyway (independent review M2) |
| Malware running as the user | ❌ Out of scope |

Consequence: **every lock must be reversible by the owner with built-in Windows tools** (`RECOVERY.md`).

## Lock mechanism (v2)

Code: `JunctionLatch` (adopt, lock, unlock, release, state), `DenyAce`, `DenyRecord`, `Junction`, `FileIds`,
`ShortcutScanner`. Words:

| Word | Meaning |
|---|---|
| old path | The folder path the owner chose, e.g. `D:\Private`. A junction while unlocked, absent while locked. |
| store | `<parent>\.folderlatch-store`: Hidden + System, one explicit Deny Everyone `ReadData` (nobody can list it). Shared by every latched folder with the same parent. |
| id folder | `<store>\<id>`: the real folder. `<id>` = 32 random hex characters. |
| record | `<store>\<id>.denies`: write-ahead list of the per-file denies (below). |
| origin file | `<store>\<id>.origin`: the old path in UTF-8, one line, for recovery without the app. |
| target | A file or folder inside the id folder that a shortcut, Recent entry or jump list points to. |

### ACEs

Every v2 ACE is **explicit and never inherited**, for **Everyone (`S-1-1-0`)**, on exactly one object (no tree walk):

| Object | Deny | When |
|---|---|---|
| Store | `ReadData` (`0x1`, List folder) | Always |
| Id folder | `ReadData` (`0x1`) | While locked |
| Target file | `ReadData | ExecuteFile` (`0x21`) | While locked |
| Target folder | `ReadData` (`0x1`) | While locked |

The folder **owner keeps implicit READ_CONTROL + WRITE_DAC**, so the app removes every ACE without elevation.
An item with a NULL DACL (everyone has full access) gets an explicit Allow Everyone full access after the deny, which
stays after the unlock (same access as before; 2.0.1).
Everyone (not only the current user) so that other local accounts and a fresh Windows install are blocked too.
v0.1–v1.0 ACEs always carry `ContainerInherit | ObjectInherit`; that is how the code tells old locks from new ones
(`DenyAce.HasOldStyle`).

### Adopt (once, when a folder is added)

Checks (`JunctionLatch.CheckAdoptable`, see Path safety), save the entry as `Pending` with its DPAPI-protected id,
create the store if needed, write `<id>.origin`, **rename** the folder to the id folder (same volume: instant; fails
while anything inside is open, nothing changes then), create a junction at the old path, save the entry as `Adopted`.
A crash in between is finished on the next start. Every junction FolderLatch makes (adopt, unlock, the release
roll-back) gets the folder's own **Hidden** attribute, read from the id folder (the original folder keeps its
attributes in the store, so nothing else is stored and release moves it back with them; 2.0.2, independent review L18).
Hidden set or cleared on the junction itself while unlocked is not kept.

### Lock ("hide first")

| Step | What |
|---|---|
| L1 | Append `state locking` to the record (flushed to disk). |
| L2 | Deny `ReadData` on the id folder. |
| L3 | Remove the junction (the link only) and any extra junction in the parent that points to the id folder. |
| L4 | Scan the shortcut sources once for all folders being locked (below). |
| L5 | Append new targets (file ID, kind, path) to the record (flushed). Since 2.0.2 a file with more than one hard link is never recorded (its deny would also block its other names outside the folder). |
| L6 | Deny each recorded target, opened **by file ID**; written only if its final path is inside the id folder and (files) it has one hard link. |
| L7 | Append `state locked`, or `scan incomplete <n>` if some source files could not be read (the next lock rescans). |

The folder is hidden after L3 (about a millisecond), so Win+L, sign-out and shutdown are covered even when the scan is
slow or cut off. Locking a Locked folder only reads its state (no scan, no write). Lock all hides every folder first,
then scans once. Measured: whole lock 37–394 ms for 10–1,000 targets (BENCHMARKS §8).

Record format (`for /f` friendly; RECOVERY reads it):

```
FLDENY 1
volume \\?\Volume{...}\
state locking
T F 00000000000000000000000000012a4f D:\.folderlatch-store\<id>\photos\a.jpg
T D 0000000000000000000000000000b311 D:\.folderlatch-store\<id>\videos
state locked
```

The key is the 128-bit file ID (`FILE_ID_INFO`); the path is a hint for manual recovery and may be stale. The volume
GUID is a hint only: a mismatch never blocks unlock. A file ID that now names a file outside the id folder (restore,
clone) is never touched.

### Unlock

First the old path must be free (nothing, or our junction): anything else there refuses the unlock before any change
(2.0.2). U1 append `state unlocking` (only if a record exists), U2 remove every recorded target deny (missing files
skipped, and targets whose permissions the user can't change but that carry no deny; if one can't be removed, stop here
and stay hidden — a retry finishes), U3 recreate the junction (if something appeared at the path meanwhile, it is left
alone and the unlock stops; the folder stays hidden), U4 delete the record (if that fails the unlock reports a
failure instead of "Unlocked"; a retry finishes),
U5 remove the id-folder deny. A v0.1–v1.0 lock still on the id folder is removed (forced propagation) before U3, so a
folder never becomes visible with the old deny inside. Unlocking never opens File Explorer.

### Release (Remove in Settings)

Unlock, remove the junction, rename the id folder back to the old path, delete the record and origin file, delete the
store if it is now empty. Fails while anything inside is open; the folder then stays in the list, adopted and unlocked.

### State (`JunctionLatch.GetState`, `FolderMigration.GetState`)

The only places that decide the state. They read disk only (a few metadata reads; the record only if it exists).

| Old path | Id folder / record | State |
|---|---|---|
| our junction | no deny, no record | **Unlocked** |
| nothing | deny, record `locked` or none, store denied, no extra junction | **Locked** |
| our junction | deny or record | **NeedsRepair** (a lock or unlock was cut off) |
| nothing | no deny, or record `locking`/`unlocking`, or store listable, or an extra junction | **NeedsRepair** (cut off, or changed from outside, e.g. the junction deleted to the Recycle Bin) |
| a real folder (an EMPTY one too), a file, a junction elsewhere | id folder present (and not empty, for a real folder) | **Conflict** (after the code: "Something else is now at this path", for an empty folder "An empty folder is now at this path. Delete it"; also a folder only partly put back by hand, or a junction cut off between `CreateDirectoryW` and the reparse write at adopt A5, unlock U3 or the release roll-back). Nothing at the path is ever removed or changed |
| a real folder | id folder absent or empty | **NotAdopted** (v1 entry or an adoption that never ran: read with the old rules; an Adopted entry put back by hand: "needs attention") |
| — | volume or id folder gone | **Missing** |
| any | the settings entry's id can't be read on this Windows account | **NeedsRecovery** (`FolderMigration.GetState` only; "needs attention", Recover folders) |

Rules:

- Every step checks before it writes, so lock and unlock finish from any cut-off point (tested at every step).
- Repairs go **toward Locked only**; the app never unlocks on its own. The worker repairs a NeedsRepair folder once
  (lock), and tries again only after the folder read Locked or Unlocked in between, or at the next lock event. A
  folder whose record says `scan incomplete` is not repaired in a loop; the next lock rescans.
- A Conflict's data is still locked where it is, silently and toward Locked only (2.0.2): if the id folder lacks its
  deny, the record is not `locked`, the store is listable or an extra junction exists (e.g. after one of the cut-offs
  above), the repair (and Lock all) runs L1, L2, the extra-junction removal and L4–L7 **without touching the path**
  (`JunctionLatch.NeedsHiding`). A Conflict whose data is already locked writes nothing. Once the item at the path is
  moved away, the folder reads Locked.
- A link that is not ours placed at the path (a symbolic link, or a junction to anywhere but this folder's id folder, also
  to another place in the store) is a Conflict and is left alone like anything else there; the store stays denied, but such a link is not
  removed. Junctions are removed only after checking, right before, that they point to this folder's id folder.
- **Before the code** (tray icon, tooltip, tray menu, balloons, the status window's start screen, Lock all enabled)
  every folder shows only **Locked** or **Unlocked** (`EntryLatch.ToPublic`, 2.0.2): Unlocked if its data is reachable at
  its path (our junction, a folder put back by hand, a NeedsRepair or NeedsRecovery folder with its junction there),
  Locked otherwise (a Conflict and a hidden NeedsRecovery folder included); Missing (drive not there) stays "not found".
  Before the code there is no "needs attention", no warning colour and no other count. Lock all is enabled exactly when
  a folder shows Unlocked; Lock all, Exit and `--lock` report only failures of folders that still show Unlocked. Repairs
  still run in the background. Auto-lock follows the same state: every folder that shows Unlocked locks after the
  auto-lock time (a folder put back by hand is set up again by that lock), so "Unlocked folders lock automatically
  after N min" holds for all of them. A one-time update ("Updating…") shows only on its row after the code.
- **After the code** (the folder list after Unlock…, Settings) the real state shows (`EntryLatch.ToDisplay`): NeedsRepair
  as Locked while the folder is hidden and as Unlocked while the junction exists; "Needs attention", in the warning
  colour with the fix text, for Conflict, NotAdopted and NeedsRecovery. There Lock all also stays enabled while any
  folder's raw state is NeedsRepair, also when it shows as Locked (`WorkerView.NeedsRepair`, `EntryLatch.CanLockAll`).
- A folder put back by hand (RECOVERY 2.3 A) while it is still listed reads NotAdopted. Remove forgets it and cleans up
  only FolderLatch's own files (record, origin, empty id folder, empty store, any FolderLatch deny on it or on files in
  it); it never moves or deletes the user's files. Locking or unlocking it from the app adopts it again first.
  Locks that write no settings (`--lock`, sign-out, exit) report it as not locked. A folder only partly put back (the
  id folder still holds something) is a Conflict: Remove is refused and nothing is touched (docs/LOCK-V2-DESIGN.md,
  implementation notes 2026-12-03).
- Without a readable id (DPAPI lost after a Windows reinstall or from another account, or the id missing or damaged
  in the settings file) an adopted entry reads **NeedsRecovery**: after the code "needs attention" with the row text
  "This Windows account can't open its storage" (before the code Locked, or Unlocked while its junction is there). Nothing is repaired or locked automatically for it (a hidden one stays as it is;
  Lock all still tries an unlocked one through its junction). **Recover folders** brings it back (below).

### Shortcut scan (`ShortcutScanner`)

Fixed sources, no option in the UI: `%APPDATA%\Microsoft\Windows\Recent\*.lnk`, `Recent\AutomaticDestinations`
(includes Quick Access pins), `Recent\CustomDestinations`, `*.lnk` on the user's and the public Desktop (top level),
and in the user's and the common Start Menu (recursive). Links are parsed as bytes only: nothing is resolved through the
shell and no source file is changed. Each link is matched by its tracker object IDs (opened by ID on every volume that
holds a latched folder) and by every stored path (old paths mapped to the id folder). An unreadable source (held with
`FileShare.None`) is skipped at once, never waited for. Dehydrated cloud files are not read. Cost: about 0.15 ms per link.

### Known side effects

| Topic | What happens |
|---|---|
| Unlocked folder in Explorer | Shows a link arrow; `dir` in its parent shows the junction target with the id. |
| Deleting the unlocked folder in Explorer | The junction goes to the Recycle Bin; the real files stay in the store. The app sees it at once and locks the folder again. Emptying the bin with that item was not tested. |
| Recycling or moving a locked store | Refused (no List right). |
| Programs running from inside, open files | Keep working through lock and unlock (handles point to the id folder). Adopt and release fail while something inside is open and say so. |
| Explorer window open on the folder at lock | The app sends `SHChangeNotify` (RMDIR / MKDIR / UPDATEDIR) so Explorer refreshes. |
| Backup and sync tools | Many skip junctions (e.g. `robocopy /XJ`), and the store is hidden, system and unlistable: a file-level backup of the old path may silently stop, also while unlocked. Block-level snapshots are unaffected. Check your backup. |
| Windows Search, antivirus scheduled scans | Can't list the store; old index entries stay until re-crawled. |
| Media servers and indexers watching the old path | See the folder vanish at lock. |
| Nesting | Adopting a folder that **contains** a `.folderlatch-store` is refused; a store deeper down is not searched (residual risk: adopting `D:\Data` after `D:\Data\X` would move X's store with it). |

## Unlock code

- PBKDF2-HMAC-SHA256, 600,000 iterations, 16-byte random salt, 32-byte hash (`UnlockCode`).
- Wrong-code delay (`AttemptLimiter`): 3 free attempts, then 30 s, 60 s, 120 s, 240 s, 300 s (cap).
  In memory only — restarting the app resets it. Acceptable for a deterrent. Measured on the monotonic clock (2.0.1):
  setting the Windows clock forward doesn't end it.
- The code is separate from the Windows PIN on purpose; the UI tells the user not to reuse the PIN.

## Multiple folders, threads and events

- Up to **10 folders**, **one unlock code** for all of them. No duplicates and **no nesting** (`FolderList.CheckCanAdd`).
- **Unlock one folder at a time**: Unlock… asks for the code, then shows the folder list (with a single folder it
  unlocks it directly). When the last unlocked folder is locked again, the list closes.
- **Lock all** on Win+L (if on), the lock shortcut, sign-out/shutdown, exit, start (if on) and `--lock`. The status
  window can also lock one folder.
- **Latch worker** (`LatchWorker`): one background thread runs every lock, unlock, repair, conversion, settings change
  and state read, in the order of `LatchQueue`: locks first, **lock wins** (a lock drops queued unlocks of the same
  folders), no double runs, repairs never fight a user's unlock. The UI only shows copies of the worker's view and never
  decides a state. A row shows "Locking…" / "Unlocking…" while its job runs (usually too short to see).
- **While a lock runs** (2.0.3; row Lock, Lock all in the window or the tray, the shortcut, Win+L, auto-lock): the worker
  posts its last view again with the folders the job changes marked as locking (`WorkerView.Locking`; no state is read,
  so no repair is queued) and reads the states only after the last step (L7). The folder disappears at L3, but nothing
  shows Locked before L7: after the code the rows show "Locking…"; before the code (tray icon, tooltip, menu, start
  screen) the folder still counts as Unlocked until the lock is done. An open folder list stays during the lock and
  closes only when every folder is fully locked (`WorkerView.BackToStartScreen`), so the start screen always means that.
  After a lock that failed partway (`WorkerView.CloseListWhenLockEnds`): a lock the user pressed (a row's Lock, Lock all
  in the window or the tray menu) keeps the list, which shows the problem; an unattended lock (the shortcut, Win+L,
  auto-lock) closes it when the job ends, and the start screen shows the honest state before the code (e.g. Unlocked,
  never Locked early); the problem shows after the code. A hidden window or the start screen is not switched to the list.
- **StoreGate**: a named mutex per store (`Local\FolderLatch.Store.<16 hex of SHA-256 of the store path>`, nothing
  readable), so the worker, the sign-out lock and `--lock` in a second process never work on the same folder at once.
  A lock waits up to 5 s in total (not per store) and then goes ahead anyway (every step is idempotent); unlock and release wait up to 10 s and
  then say "FolderLatch is busy with this folder".
- **Sign-out/shutdown**: `SessionEnding` locks every folder synchronously on that thread (hide first) but the app keeps
  running, because Windows can still cancel; `SessionEnded` and exit lock again and stop. Such a lock also drops an
  unlock the worker had already taken from the queue (for example one waiting for the store gate): the unlock checks,
  once it holds the gate, that no such lock ran since (2.0.1). An unlock that waited for a conversion goes back into the
  queue in the same step that takes it from the waiting list, so a lock in between drops it too.
- **Close requests** (2.0.1): a plain `WM_CLOSE` to the status window only hides it. A `WM_CLOSE` to the hidden hotkey
  window (a close tool that closes every window of the process) is treated like Exit: lock all, then end. Otherwise the
  hotkey, tray-icon and SystemEvents windows would be destroyed while the app kept running without its shortcut, tray icon
  and Win+L/sign-out locking. `taskkill` without `/f` reaches only the process's input-method windows on Windows 11
  build 26300; the app keeps running with all its windows (functional test s15).
- **Auto-lock** uses one setting, counted per folder from when that folder was unlocked, on a monotonic clock
  (`Environment.TickCount64`): changing the Windows clock doesn't move it, and time asleep counts. One one-shot timer for
  the earliest deadline, running only while a folder is unlocked and auto-lock is on.
- **Refresh without polling** (`ParentWatchers`): one non-recursive `FileSystemWatcher` per latched folder's parent
  (`DirectoryName | Attributes | Security`, filtered to the folder names and `.folderlatch-store`). It catches the
  junction vanishing or appearing, a new folder at the old path, renames and ACL/attribute changes on the folder or the
  store; events are collected for ~250 ms, then only those folders are re-read. States are also re-read when the window
  or tray menu opens, Settings opens, after resume, after session unlock and when `--lock` in a second process signals
  the running copy (named event `Local\FolderLatch.Refresh.*`, waited on in the thread pool's wait thread like the
  single-instance "show" event). **Blind spots:** a deny removed from the id
  folder (inside the unlistable store) is seen only at the next re-read; removable drives are not watched (a watcher
  would block "Safely remove"); a watcher that fails is dropped and re-created at the next re-read. With everything
  locked and the window closed, nothing runs.
- **Removing a folder** (Settings) **releases** it: it is moved back to its path as a normal folder; refused while
  something inside is open (the folder stays in the list), while it is being converted, and for a Conflict. A missing
  folder is removed from the list without changes (with a pointer to `RECOVERY.md`). Removing the **last** folder deletes
  the settings file, turns off Start with Windows and exits without locking — the way to stop using FolderLatch.

## Migration from 1.0

- **Settings:** on the first start, `folderlatch.settings.json` (v0.1, v0.2 or v1.0 format) is read, written as
  `folderlatch2.settings.json` with every folder `NotAdopted`, then deleted.
- **Unlocked v1 folder:** adopted like a new one.
- **Locked v1 folder** (`Migrating`): **M1** renames it into the store while it is still locked (the old ACE denies
  only `ReadData | ExecuteFile`, not `DELETE`), adds the v2 id deny and clears Hidden + System; it is now v2 Locked and
  never visible. **M2**, on a low-priority thread, locks it again (targets get their explicit denies), lifts the deny of
  recorded folder targets, removes the old inherited deny from the whole tree with **forced propagation**
  (`TreeResetNamedSecurityInfo`; the one tree walk, about the old unlock time: 44 s for 552,000 items with a warm cache,
  up to ~3 min cold), puts the id deny and the folder-target denies back, then saves `Adopted`. During the walk the id
  folder and folder targets can be listed **by their exact store path** (the walk needs List; the id was never shown
  anywhere). Interrupted: starts again from the beginning at the next start. No Cancel. The folder's row shows
  "Updating… N items" after the code (2.0.2: nothing about it before the code: no tooltip or start-screen text); an unlock of that folder waits for it, Lock
  all skips it, Remove is refused.
- An item inside whose permissions the user can't change (e.g. created by an administrator) is skipped by the walk; it
  counts as a failure only if it still carries the old deny (2.0.1: before, one such item kept the folder "Updating"
  and locked for ever). The same rule applies when Unlock removes an old lock.
- A folder that can't be converted (something open inside) stays a v1 entry, is locked the old way (fails closed) and is
  tried again at the next start. Since 2.0.2 there is no tray message for it (nothing that signals a problem shows
  before the code): after the code its row says "Not updated to the new lock yet (FolderLatch tries again at the next
  start): …". A one-time conversion (M2) that did not finish likewise shows only on its row ("Updating this folder did
  not finish; it stays locked …").
- **Downgrade to 1.0** is not supported and fails safe: 1.0 finds no `folderlatch.settings.json` and runs Setup; a
  locked v2 folder can't be chosen (its path doesn't exist). Lock all folders before going back, then use RECOVERY.

## Privacy in the UI

People who don't know the code must not learn which folders are latched:

- The **tray** menu (Open FolderLatch · Unlock… · Lock all · Settings… · Exit), tooltip and balloons never show folder
  names, paths or counts. The tooltip says only *locked* / *unlocked* / *not found* (2.0.2: no *, updating…*;
  a conversion shows on its row after the code). The tray icon is the locked, unlocked or not-found padlock only.
- Before the code every folder counts only as **Locked** or **Unlocked** (2.0.2, `EntryLatch.ToPublic`; see State):
  the tray icon, tooltip, menu (Lock all enabled exactly when a folder shows Unlocked), balloons and the status window's
  start screen show nothing else. Details, the warning colour and the fixes show after the code.
- The **status window** shows only the overall state until Unlock… and the code. Then it lists the folders
  (folder name, state, location). The list hides again when the window is closed or minimized, when a lock (Lock all,
  Win+L, the shortcut, a row, auto-lock) has finished with every folder fully locked, when an unattended lock (the
  shortcut, Win+L, auto-lock) has ended even if it failed partway, and on Windows lock when Win+L does not lock.
  Settings also asks for the code first.
- Error messages reachable without the code (Lock all, Exit, `--lock`) give counts of failures, not names, and count
  only folders that still show Unlocked. Conversion problems have no tray message (2.0.2); they show on the folder's
  row after the code.
- **Recover folders…** is offered after the code (2.0.2): in the folder list after Unlock… and in Settings, while some
  folder needs recovery. It asks for the code again before anything else. Its result is a message box with counts only,
  never a balloon.
- The settings file holds the old paths in plain text (RECOVERY needs them) but never the store id in plain text.

## Settings

`folderlatch2.settings.json`, first match wins (2.0.2): next to the exe if a settings file is already there; in
`%LOCALAPPDATA%\FolderLatch\` if a settings file is already there; next to the exe if that folder is writable (portable,
survives an OS reinstall when the exe is on a non-system drive); else `%LOCALAPPDATA%\FolderLatch\`. (Until 2.0.1 a
writable exe folder won over an existing `%LOCALAPPDATA%` file, so a new copy of the exe in a writable folder ran Setup
again.) Debug builds only: `FOLDERLATCH_TEST_SETTINGS_DIR` puts the settings in that folder (test copies never touch the
owner's real file; compiled out of the Release exe like the other `FOLDERLATCH_TEST_*` switches). Written
atomically (temp file flushed to disk, then moved), and **only when something changed** (Save without a change writes
nothing).

Format (schema 3): `"SchemaVersion": 3` and `"Folders": [ { "Path": "D:\\Private", "Id": "<base64>", "Status": "Adopted" } ]`.

- `Id`: the store id protected with DPAPI for the current Windows user (`CryptProtectData`, entropy `"FolderLatch.v2"`),
  base64. Lets the app lock and repair without the code; a reader of the file sees no real store path. Lost with a
  Windows reinstall or a new account; **Recover folders** then finds it again from the `.origin` files (or RECOVERY by
  hand). No second copy wrapped with the code.
- `Status`: `NotAdopted`, `Pending`, `Adopted` or `Migrating`, always saved **before** the disk step it announces.
- A file with a schema newer than 3 is refused. A v1 file next to a v3 file is deleted if it is not newer (crash during
  migration); a newer one (written by 1.0 after a downgrade) is left alone and ignored.

If the settings file is missing, Setup **refuses to adopt a folder that is already latched** (`LatchedElsewhere`):
a v1 deny on the folder (an unreadable ACL counts), a junction into a `.folderlatch-store`, or a `.folderlatch-store` in
the parent that no folder of the current settings shares (a locked v2 folder has no path to choose, so the store is the
sign). Otherwise anyone could delete the settings file and set a new code. The same applies to every folder added later
in Settings. Setup also starts with an empty folder list when an unfinished settings file exists (for example one whose
code was deleted). A settings file with a damaged code is treated like a damaged file. Since 2.0.2 Setup renames a
settings file it could not parse to `folderlatch2.settings.damaged.json` (a v1 file: `folderlatch.settings.damaged.json`)
before its first save, so the damaged file is never overwritten; an older, different damaged copy is kept and the new
one goes to the next free name (`…damaged-2.json`, `-3`, …). If the rename fails, Setup does not save. A settings file
that can't be **read** (in use, access denied) is not damaged: the app says so and ends without changing anything.
Removing the last folder in Settings also deletes the kept damaged copies (they hold folder paths in plain text and an
old code hash).

First-run Setup ticks **Start with Windows** by default: the tray icon reminds the owner that folders are
latched, and auto-lock and the shortcut only work while the app runs. Setup refuses Start while the chosen lock
shortcut is used by another app (change it or turn it off).

## Path safety

`PathGuard` rejects relative, network and device paths, drive roots, and any folder that **is or contains** Windows,
System32, Program Files (x86), ProgramData, the user profile, AppData (Local/Roaming), Desktop, Documents, the app's
own folder and the settings folder. `JunctionLatch.CheckAdoptable` then refuses:

- a path with a `.folderlatch-store` segment ("This folder belongs to FolderLatch's storage.");
- a reparse point, or a folder with a junction, symbolic link or `subst` drive in its parent chain;
- a different drive mounted in a folder (the rename needs the same volume);
- anything but a local fixed or removable **NTFS** drive;
- a folder inside a cloud-filter sync root (OneDrive and other cloud-file providers; Dropbox or Google Drive without the
  cloud filter may not be detected);
- a folder that contains a `.folderlatch-store`;
- a folder whose permissions the user can't change (no WRITE_DAC, e.g. created by an administrator on a drive that gives
  users "Modify"): its id-folder deny could never be written, so every lock would fail to hide it (2.0.1);
- a folder still locked by 1.0 (only migration adopts those).

## Reinstalling Windows: Recover folders

The folder **stays locked**: the ACEs use the universal Everyone SID. After a reinstall (or from another account) the
DPAPI ids in the settings file can't be read, and the store, the id folders and the denied targets belong to the old
account's SID, so the new user can't change their denies without admin. With the old settings file in place, after
Unlock… and the code the folder list shows those folders as **Needs attention** and offers **Recover folders** (there,
and in Settings; before the code they show as Locked):

1. It asks for the code in the settings (the old code). No code, no recovery. A wrong code changes nothing.
2. `FolderRecovery.Analyze` (no elevation): for each store in the parent of such a folder, if the user owns it (its own SID or
   an enabled group of its token, e.g. BUILTIN\Administrators for the built-in Administrator or with UAC off: Windows
   gives the owner's rights to both; a deny-only group of a filtered token doesn't count), its
   deny is lifted, the `<id>.origin` files are listed and read, and the deny is put back at once. Each entry is matched
   to the ONE origin that names **exactly** its path (`RecoveryPaths`: full path, no trailing separator, compared
   case-insensitively; no Unicode folding, no short names; several origins for one path, a missing id folder or a
   junction to elsewhere: not matched). The user must own the store, the id folder and every recorded target.
3. Only if not (reinstall, other account): the app asks for administrator rights **once** and starts ONE elevated copy
   of itself (`runas`, hidden switch `--recover-ownership --sid <user SID> --settings <settings file>`). That copy
   (`OwnershipRepair`) handles every affected drive in one go and exits. It takes nothing else from the command line:
   it checks the SID is a real user account (not Administrators or a well-known SID), the settings file is
   `folderlatch2.settings.json` next to the exe or in that user's `%LOCALAPPDATA%\FolderLatch`, and re-derives every
   path from it. It sets the **owner** (to the invoking user, never Administrators; OWNER only, no DACL change, nothing
   propagates) of: each `.folderlatch-store` in an entry's parent, each id folder whose single origin names exactly that
   entry's path, and each target listed in its record, opened by file ID, only if its final path is inside that id
   folder, not a link and (files) with one hard link. Every object is opened itself (no-follow) and its final path is
   checked, so a junction can't redirect it. It never moves, deletes or reads the user's files. Cancelling the UAC
   prompt changes nothing. Same account (only DPAPI lost): no elevation at all.
4. `FolderRecovery.Apply` (no elevation): protects the matched ids again with DPAPI for this user and saves the
   settings **once**. Status, code, shortcut, auto-lock and the other options stay as they were; the state (Locked,
   Unlocked, ...) is what `GetState` then reads from the disk. A message gives counts only: "N folder(s) recovered",
   and how many still need attention. Unmatched folders stay "needs attention" (RECOVERY section 3 by hand).

Without the settings file, Setup still refuses an already-latched folder (`LatchedElsewhere`); taking a folder back
without the old settings is **not** offered (it would let anyone with the shared account set a new code), so RECOVERY
section 3 and 5 apply.

## Before 2.0: the v0.1–v1.0 lock (history)

`Latch.Lock` put one explicit Deny Everyone `ReadData | ExecuteFile` with `ContainerInherit | ObjectInherit` on the
folder (every item inside inherited it) and set Hidden + System. Lock and unlock wrote every item: ~3.5 min / ~3 min
and ~3 GB of writes for a 552,000-item folder on the owner's HDD-backed drive, and a lock cut off at shutdown left the
folder reading Unlocked with many files still denied. It was replaced by lock v2. `Latch` is kept to read, remove
(migration) and, for a folder that can't be converted yet, apply that lock; it matches only inheritable Deny ACEs, so it
never sees a v2 ACE. The 5 s state poll of v0.2–v1.0 was replaced by the parent watchers.

## Decisions log

| Date | Decision | Why |
|---|---|---|
| 2026-12-02 | ACL deny + Hidden/System instead of encryption | Owner requirement: no encryption; data must stay recoverable |
| 2026-12-02 | Deny **Everyone**, not the current user | Also blocks other local accounts and survives OS reinstall |
| 2026-12-02 | .NET 10 + WinForms over Rust | ACL, tray, hotkey and session events are built in → less code; LTS to Nov 2028 |
| 2026-12-02 | Self-contained single-file exe | Runs on any Windows PC with nothing to install; size accepted; 2026-12-03: 102 MB uncompressed (was 46.9 MB compressed), see the packaging row below |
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
| 2026-12-03 | Packaging: single-file exe, uncompressed, no ReadyToRun (owner, 2026-12-03) | Measured in `benchmarks/2026-12-02/packaging.md`: start-up to window ~310 → ~230 ms, idle private memory ~52 → ~12 MB, exe 47 → 102 MB. ReadyToRun adds 12 MB for ~25 ms: not worth it |
| 2026-12-02 | Release the new UI as **1.0.0**, not 0.3.0 | Core function is stable and owner-tested; first polished release |
| 2026-12-02 | 2.0: per-file ACL lock rejected for big folders | `G:\1` (552k items, HDD): ~3.5 min lock / ~3 min unlock / ~3 GB written; a lock cut off at shutdown left files unlocked |
| 2026-12-02 | 2.0: junction swap + targeted shortcut deny (option 1) | Lock 37–394 ms, unlock 3.4–68 ms, cost independent of folder size; shortcuts, Recent and jump lists still blocked |
| 2026-12-02 | 2.0: hide first (id deny + remove junction), then scan | Hidden after ~1 ms, so Win+L, sign-out and shutdown are covered even if the scan is slow or cut off |
| 2026-12-02 | 2.0: store in the folder's parent, not the volume root | The user can always write there (the rename needs it); never needs admin |
| 2026-12-02 | 2.0: store id protected with DPAPI only, no code-derived copy | Lock and repair without the code; RECOVERY reads `.origin` when DPAPI is lost |
| 2026-12-02 | 2.0: new settings file `folderlatch2.settings.json` | 1.0 would drop the store ids if it ever saved the file; going back fails safe |
| 2026-12-02 | 2.0: migrate a 1.0-locked folder by adopting it while locked, then strip the old ACE in the background | Never visible during the conversion; resumes after a restart |
| 2026-12-02 | 2.0: parent watchers + one-shot auto-lock timer instead of the 5 s poll | Nothing runs while idle (no idle work) |
| 2026-12-02 | 2.0: Remove = release (move back); refused while something inside is open | Nothing stays in the store without the app tracking it; programs are never closed |
| 2026-12-02 | 2.0: version 2.0.0 | Lock mechanism, settings file and recovery change; going back to 1.0 is not supported |
| 2026-12-03 | 2.0: **the app may elevate once, only for Recover folders** (one `runas` helper that only sets owners, scope re-derived from the settings file); normal use never elevates | After a reinstall the old account's SID owns the stores; without it the owner had to type `takeown`/`icacls` commands as administrator per drive |
| 2026-12-03 | 2.0: no "take back without settings" in Setup | Would let anyone using the shared account delete the settings and set a new code (same reason as `LatchedElsewhere`) |
| 2026-12-03 | Store location: next to the folder, not a fixed place per drive (owner) | (1) The drive root may not be writable for a normal user, and a fallback to a next-to-folder store would bring the search problem back; (2) a locked folder stays in its surroundings, so per-folder search indexing scope, disk quotas and sync tools see no move. The recovery script makes the search fast instead (settings-first quick check, folder-only parallel scan) |
| 2026-12-03 | Keep PBKDF2 at **600,000 iterations** on purpose | Each code attempt costs one full PBKDF2 run: 54–58 ms of CPU on the owner's PC (5 runs, .NET 10, 2026-12-03; slower PCs take longer), and only when a code is entered. It slows offline guessing against a copied settings file; the wrong-code delay (3 free attempts, then 30 s doubling to 300 s) slows guessing in the app. Never optimise it away |
| 2026-12-03 | Keep "minimizing the status window hides the folder list" (8b12439) | Privacy: a minimized window can be restored from the taskbar by anyone, who could then unlock folders without the code. Owner kept it as shipped in 2.0.0 |
| 2026-12-03 | 2.0.1: keep the status window hidden and reused (no create-on-open / dispose-on-close) | Measured (`benchmarks/2026-12-03/review-after-2.0.md` D): disposing it saves 13 USER and 3 GDI objects and no measurable private memory (18–22 MB either way); re-opening took 11–21 ms instead of 6–8 ms back to back, and 6–21 ms for the kept window in a later run, so it is at best equal, never faster. The code prompts and Settings are already created on open and disposed on close |
| 2026-12-03 | 2.0.1: keep the one-shot memory trim 5 s after the window hides (and after `--tray` start) | Working set 25–54 MB while the window is open → 3–7 MB after the trim; it runs once per hide, never on a timer (the first 60 s after a hide cost ≤ 47 ms CPU in total, trim included; then 0 ms in 30 min idle) |
| 2026-12-03 | 2.0.1: keep the 15 s row timer while the folder list shows an unlocked folder with auto-lock on | Only while the window is visible and the user is looking at a countdown ("Locks in N min"); since 2.0.1 a tick that changes nothing does no layout |
| 2026-12-03 | 2.0.1: `--lock` signals the running copy through a second named event | Covers parents no watcher sees (removable drives, a failed watcher); waits in the thread pool's existing wait thread, no polling |
| 2026-12-03 | 2.0.1: a `WM_CLOSE` to the hidden hotkey window exits like Exit (lock all) | A close tool that closes every window would otherwise leave the app running without shortcut, tray icon and session events (functional test s15) |
| 2026-12-03 | 2.0.1: items whose permissions the user can't change (no WRITE_DAC): unlock skips a recorded target that carries no deny, the 1.0 walk counts such an item only if it still has the old deny, and adopting such a folder is refused | Independent review H1/H2/L3: one administrator-owned file made a folder impossible to unlock, remove or finish converting; a folder the user can't WRITE_DAC could never be hidden |
| 2026-12-03 | 2.0.1: sign-out/exit lock wins over an unlock already taken from the queue (checked once the unlock holds the store gate) | Independent review M5: the unlock ran right after the lock |
| 2026-12-03 | 2.0.1: Lock all hides every v2 folder before any 1.0 lock; a lock waits at most 5 s in total for busy stores | Independent review M3/L4: sign-out could end before the v2 folders were hidden |
| 2026-12-03 | 2.0.2: an existing `%LOCALAPPDATA%\FolderLatch` settings file wins over a writable exe folder without one (owner) | Independent review M4: a new copy of the exe in a writable folder ignored the settings and ran Setup. Test copies use the Debug-only `FOLDERLATCH_TEST_SETTINGS_DIR`, so they never pick up the owner's real file |
| 2026-12-04 | 2.0.2: FolderLatch never removes or changes anything at a latched folder's path, an empty folder included: it is a Conflict; the folder's data is still locked silently where it is, and after the code the list says what is at the path and what to do (owner; replaces the automatic removal of an empty folder added earlier in 2.0.2 for independent review L5) | A kill between `CreateDirectoryW` and the reparse write (adopt, unlock, release roll-back) leaves an empty folder at the path; the owner deletes it when the list asks. The recovery script, run on purpose to put everything back, may remove such an empty folder after listing it |
| 2026-12-04 | 2.0.2: before the code every folder shows only Locked or Unlocked (tray icon, tooltip, menu, balloons, start screen, Lock all enabled); "needs attention", the warning colour, the fixes and Recover folders… show after the code (owner) | The tray and the start screen are visible without the code; details are for the owner |
| 2026-12-03 | 2.0.2: shortcut targets with more than one hard link are never recorded or denied (owner) | Independent review L7: the deny also blocked the file's other names outside the folder, and unlock could skip it when the final path was the outside name. Unlock removes such a deny when one of the file's names is inside the id folder (removal only) |
| 2026-12-03 | 2.0.2: Lock all stays enabled while a folder that shows as Locked needs a repair (owner) | Independent review L11: a hidden folder whose lock was cut off (e.g. targets without their deny after a scan failure) showed Locked with Lock all greyed out; the shortcut, Win+L and `--lock` locked it, the menu and button did not |
| 2026-12-03 | 2.0.2: Setup keeps a settings file it could not read as `folderlatch2.settings.damaged.json` (owner) | Independent review L17: Setup saved over the damaged file, so its paths (needed by RECOVERY) were lost |
| 2026-12-03 | 2.0.2: the junction gets the folder's own Hidden attribute (owner) | Independent review L18: a hidden folder became visible once adopted. The id folder already keeps the attribute (a rename), so it is the only copy: works with 2.0.0/2.0.1 stores, no format change |
| 2026-12-03 | 2.0.2: the recovery script reads `<id>.denies` leniently and sweeps any 2.0 folder whose record exists but is damaged; its help says a store's block is lifted for a moment while scanning (owner) | Independent review L14/L15: a path line torn inside a multi-byte character made the whole record "damaged", and only locked folders were swept, so an unlocked or mid-conversion folder with a damaged record could keep target denies. "Nothing is changed" was not exact for a non-administrator scan (also `-WhatIf`) |
| 2026-12-03 | 2.0.2: replacing `CodeSalt`/`CodeHash` in the settings file is out of scope, no code change (owner) | Independent review M2: anyone using the shared account can edit the file, just as they can run `icacls`; signing or protecting it would need a secret the same account can't read |
