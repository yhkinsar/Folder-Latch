# Lock v2 — junction swap + targeted shortcut deny (design)

Status: **accepted (2026-12-02) and implemented** on branch `claude/lock-design`. `docs/DESIGN.md` is the current
description of the lock; this file keeps the options, measurements and plan as they were decided, and the
"Implementation notes" sections list where the code differs from the plan. Numbers come from `docs/BENCHMARKS.md` §7 and §8 (prototype `tools/bench/ShortcutLatch/`). Anything marked
**untested** or **assumption** has not been run.

Words used here:

| Word | Meaning |
|---|---|
| old path | The folder path the owner chose, e.g. `G:\1`. A junction while unlocked, absent while locked. |
| store | `<parent>\.folderlatch-store`, a hidden + system folder that nobody can list. |
| id folder | `<store>\<id>`, the real folder after adoption. `<id>` = 32 random hex characters. |
| record | `<store>\<id>.denies`: the write-ahead list of per-file denies. |
| origin file | `<store>\<id>.origin`: the old path in plain text, for recovery without the app. |
| target | A file or folder inside the id folder that a shortcut, Recent entry or jump list points to. |
| adopt / release | Move the folder into the store and put a junction at the old path / move it back. |

---

## Decisions for the owner

**Accepted by the owner on 2026-12-02 (all as recommended; decision 13 done partly: custom jump lists and Recent
verified, automatic jump lists with real entries still unverified).**

Each line: the decision, then my recommendation.

1. **Lock order:** hide first (deny the id folder, remove the junction), then scan shortcuts and deny targets. → **Yes** (§1).
2. **Store place:** the folder's parent, `<parent>\.folderlatch-store`, not the volume root. → **Parent** (§2).
3. **Store id in settings:** DPAPI (CurrentUser) only; no second copy wrapped with the code. → **DPAPI only** (§4).
4. **Origin file** `<id>.origin` (old path in plain text) inside the unlistable store, for recovery. → **Yes** (§4, §11).
5. **Deny record** in the store, keyed by the 128-bit file ID; volume GUID only as a hint; check the path before every write. → **Yes** (§4).
6. **Shortcut sources:** the fixed default list (Recent, jump lists, Desktops, Start Menus); no option in the UI. → **Yes** (§5).
7. **Refuse cloud-synced folders** (OneDrive and other cloud-filter sync roots), reparse points and non-NTFS drives. → **Yes** (§6).
8. **New settings file** `folderlatch2.settings.json`; delete the v1 file after migration; going back to v1.0 is not supported (it fails safe). → **Yes** (§7).
9. **Migration of an old-style locked folder:** adopt it while still locked, then remove the old ACEs in the background (resumes after a restart, no Cancel). → **Yes** (§7).
10. **Remove folder = release** (move it back); fails with a clear message while something inside is open. → **Yes** (§8).
11. **Threading:** one background worker for lock/unlock; lock wins; sign-out/shutdown/exit lock stays synchronous. → **Yes** (§9).
12. **Replace the 5 s poll** with a non-recursive watcher on each parent + a one-shot auto-lock timer (REVIEW-PLAN B), in this release. → **Yes** (§9).
13. **Allow the real jump-list test** (writes one test jump list under a made-up AppID in your profile, then deletes it). → **Your call; needed before release** (§12).
14. **Version 2.0.0.** → **Yes** (§13).
15. **The app may elevate once, only for Recover folders** (added and approved 2026-12-03): after a Windows reinstall
    or from another account, one elevated copy of the app (`runas`, `--recover-ownership`) gives the stores, id folders
    and recorded targets back to the invoking user (owner only), then the non-elevated app finds the ids again. Normal
    use never elevates; tests and agents never elevate. → **Yes** (implementation notes 2026-12-03, Recover folders).

---

## Summary

| | v1.0 per-file ACL lock | v2 junction swap + shortcut deny |
|---|---|---|
| Lock / unlock time, `G:\1`-like folder (552k items, iSCSI HDD) | ~3.5 min / ~3 min (extrapolated from 500k: 193 s / 159 s) | Hide ~1 ms; whole lock 37–394 ms for 10–1,000 targets; unlock 3.4–68 ms |
| Disk written per lock | ~3.2 GB | Kilobytes (record flush); 1,000 targets ≈ 9–13 MB incl. settle |
| Lock cut off at shutdown | Folder reads Unlocked, 34–80 % of files without deny | Hidden after the first ~1 ms; the rest is repaired on the next start |
| Old path, Explorer, typed path | Access denied | Not found |
| Shortcuts / Recent / jump lists | Denied | Denied (every kind tested in §8 passed) |
| A file whose exact real path someone knows, with no shortcut to it | Denied | **Opens** (known gap) |
| Recovery without the app | `attrib` + `icacls` | `icacls` + `move` (or `mklink /J`), see §11 |

---

## 1. Mechanism and order

### Adopt (once, when a folder is added)

| Step | What | Fails when |
|---|---|---|
| A1 | Checks in §6. Pick `<id>`. Create the store if needed (Hidden + System, explicit non-inherited Deny Everyone `ReadData`). | Parent not writable |
| A2 | Save settings with the entry marked `Pending` + protected id (atomic write). | Settings not writable |
| A3 | Write `<id>.origin` (old path, UTF-8). | — |
| A4 | Rename old path → id folder (same volume, instant; measured 10 ms–5.0 s on E:, 17–49 ms on H:). | Anything inside is open (measured), incl. **assumption:** a process whose current directory is inside |
| A5 | Create the junction old path → id folder (no admin). Since 2.0.2 it gets the id folder's Hidden attribute (also at U3 and the release roll-back). | — |
| A6 | Save settings with the entry marked `Adopted`. | — |

A crash between A2 and A6 is repaired on the next start: old path is a real folder and the id folder is absent →
adoption didn't happen, drop `Pending`; old path absent and id folder present → create the junction (A5).

### Lock — recommended order "hide first" (B)

| Step | What | Measured |
|---|---|---|
| L1 | Append `state locking` to the record (flush). | Flush cost at this point **untested** (record flush in §8 was 0.02–0.3 MB, 3–8 ops) |
| L2 | Deny `ReadData` on the id folder (one object, `SetFileSecurity`). | 0.1–0.2 ms |
| L3 | Check the old path is **our** junction, then remove it (the link only). `SHChangeNotify(SHCNE_RMDIR)`. | 0.2–0.6 ms (<1 ms on E:) |
| L4 | Scan shortcut sources (once for all folders in a Lock all; §5). | 19–312 ms for 10–1,000 links |
| L5 | Append new targets (file ID + kind + path) to the record (flush). | in §8 totals |
| L6 | Deny each recorded target (non-inherited; file `ReadData|ExecuteFile`, folder `ReadData`), opened by file ID; **check its final path is inside the id folder before writing**. Since 2.0.2 (independent review L7) a file with more than one hard link is neither recorded (L5) nor denied: the deny would also block its names outside the folder. | 7–78 ms for 10–1,000 |
| L7 | Append `state locked`. | — |

Locking a folder that is already `Locked` does nothing (no scan, no write). Lock all scans only if at least one
folder actually goes from unlocked to locked. Reason: a new shortcut to a hidden file can't be made while it is
locked. This makes Win+L with everything locked a no-op (today the prototype rescans: 6–298 ms).

### Unlock

| Step | What |
|---|---|
| — | Check the old path is free (nothing, or our junction); anything else → Conflict, nothing changed (2.0.2). |
| U1 | Append `state unlocking`. |
| U2 | Remove each recorded target deny (opened by file ID, path checked). Missing files are skipped. A hard-linked file recorded by 2.0.0/2.0.1 whose final path is its outside name still gets its deny removed when one of its names is inside the id folder (removal only; never added; names that can't be read count as an error, 2.0.2). If any deny can't be removed, stop here (hidden; a retry finishes). |
| U3 | Create the junction (something that appeared at the old path meanwhile is left alone → Conflict, the unlock stops). `SHChangeNotify(SHCNE_MKDIR)`. |
| U4 | Delete the record. |
| U5 | Remove the id-folder deny. |

This is the implemented order (junction before record; see the implementation notes, "Unlock: junction before
record"). The folder becomes visible only at U3, and listable at U5. Our own steps never produce "no junction and no
id-folder deny"; that state therefore means an outside change (see §3, Recycle Bin).

### Release (remove from FolderLatch)

Unlock (U1–U5), remove the junction, rename id folder → old path, delete `<id>.origin`, delete the store if it is now
empty (remove its deny, list, `RemoveDirectory`). Fails while anything inside is open; the folder then stays in the
list (§8).

### Prototype order (A) vs hide first (B)

The prototype (`Latch1.Lock`) does scan → record → target denies → remove junction → id-folder deny.

| Cut off after | Order A (prototype) | Order B (recommended) |
|---|---|---|
| first ~1 ms | Nothing done; **folder fully visible** | Folder hidden or unlistable |
| scan (0.1–1 s) | Folder visible | Hidden; targets not yet denied |
| some target denies | Folder visible, some targets denied | Hidden; some targets denied |
| everything but the last step | Hidden, id folder still listable by exact path | Hidden, all denied, `state locked` missing |
| Repair on next start/lock | Re-run lock (works, §8: 14/14) | Re-run lock: `state locking` tells it to rescan |

Order B is hidden after ~1 ms, so Win+L, sign-out and shutdown are covered even when the scan is slow or cut off.
Its cost: during the scan, a shortcut target is not yet denied for up to ~0.4 s (1,000 links). Order A leaves the
whole folder visible for that time. **The interrupt tests in §8 used order A; order B must be re-run** (same
`SL_EXIT_AT` points) before it ships.

---

## 2. Store location, naming, attributes, ACEs

| Option | For | Against |
|---|---|---|
| **Parent folder** `<parent>\.folderlatch-store` (recommended, as the prototype) | The user must be able to write to the parent anyway (the rename needs it). Never needs admin. Shared by all latched folders with the same parent. | One store per parent (≤10). A visible hint to anyone who shows hidden + system files. If the **parent** is later moved or adopted, the junction target (absolute path) breaks. |
| Volume root `X:\.folderlatch-store` | One store per volume; never moves with an adopted folder. | Writing to `C:\` and to roots with restrictive ACLs may need admin. Data leaves the user profile tree. |

Details (recommended):

- Name `.folderlatch-store`: honest, easy to find in RECOVERY. Attributes Hidden + System.
- Store ACE: one explicit, **non-inherited** Deny Everyone (`S-1-1-0`) `ReadData` (List folder). The owner keeps
  implicit `READ_CONTROL | WRITE_DAC`, so the app removes it without elevation (same rule as today).
- Id folder ACE while locked: one explicit, non-inherited Deny Everyone `ReadData`. No ACE while unlocked.
- Target ACEs: explicit, non-inherited Deny Everyone, files `ReadData | ExecuteFile` (`0x21`), folders `ReadData` (`0x1`).
- **No v2 ACE is ever inherited.** v1.0 ACEs always carry `ContainerInherit | ObjectInherit`. This is how the code
  tells old locks from new ones (§7).
- Several folders with the same parent share one store: each has its own `<id>`, `<id>.denies`, `<id>.origin`.
- Nesting hazard (parent store): adopting `D:\Data` after `D:\Data\X` moves `D:\Data\.folderlatch-store` with it and
  breaks X's junction. With settings, `FolderList.CheckCanAdd` already refuses this. Without settings (different
  install), adoption also refuses a candidate that has a `.folderlatch-store` child; deeper stores are not searched
  (a full walk of `G:\1` would take long). Residual risk, written into DESIGN.

---

## 3. GetState — the only state decider

`Latch.GetState(entry)` reads disk only: what is at the old path (P), the id folder and its deny (I), the record's
last `state` line (R), and old-style inherited Deny ACEs (O). Cost: a few metadata reads per folder; the record is
read only when it exists.

| P (old path) | I (id folder) | R (record) | State | UI (tray / window without code) | Automatic action |
|---|---|---|---|---|---|
| our junction | no deny | none | **Unlocked** | unlocked | auto-lock timer |
| none | deny | none or `locked` | **Locked** | locked | — |
| none | — (volume missing) | — | **Missing** | not found | skip in Lock all |
| none | id folder gone, volume present | — | **Missing** | not found | none; RECOVERY |
| our junction | deny | any | **NeedsRepair** (lock cut after L2, or unlock cut after U3) | unlocked (the junction is there) | lock (unless the user's unlock is running) |
| none | deny | `locking` / `unlocking` | **NeedsRepair** | locked | lock (rescan) |
| our junction | no deny | `locking`/`unlocking` | **NeedsRepair** | unlocked | lock |
| none | no deny | any | **NeedsRepair** — junction deleted from outside (e.g. Recycle Bin) or id deny removed with icacls | locked | lock (adds the id deny; safe) |
| real folder (an EMPTY one too) / file / junction elsewhere | present (not empty, for a real folder) | any | **Conflict** (also a junction whose creation was cut off between `CreateDirectoryW` and the reparse write at A5, U3 or the release roll-back: an empty folder) | locked | nothing at the path is ever touched. If the data is not fully locked (no id deny, record not `locked`, store listable, extra junction), a silent repair locks it where it is: L1, L2, extra junctions, L4–L7 without L3 (2.0.2). After the code: "Something else is now at this path. Move or rename it, then lock again." (an empty folder: "An empty folder is now at this path. Delete it (it holds nothing), then lock again.") |
| real folder, entry `Pending` or v1 entry | absent | — | **NotAdopted** (v1 entry or adoption pending) | as v1: locked/unlocked by O | migration (§7) |

Rules:

- Repairs go **toward Locked only**. The app never unlocks on its own.
- Repair needs the id. If DPAPI can't read it (§4), the app can still lock an unlocked folder (the junction shows its
  target), but a hidden folder shows **Locked (not verified)** = tray "locked", and repairs wait for "Find folders" (§4).
- Tray and status window without the code show only *locked / unlocked / not found*, never names or counts (2.0.2:
  every state maps to Locked or Unlocked before the code, `EntryLatch.ToPublic`; until 2.0.1 a fourth "needs attention"
  showed there). After the code the folder list shows the real state, "needs attention" with the fix text included.
- The current `LatchState` enum (3 values) is used by `LatchIcons`, `StatusHeader`, `FolderRowView`, `MainForm`,
  `SettingsForm`, `TrayContext.Combine` and `LockResult`. New values: `NeedsRepair`, `Conflict`, `NotAdopted`.
  `Combine` order: Unlocked > needs attention > Locked > Missing.

---

## 4. What the app stores, and where

| Data | Where | Format | Why |
|---|---|---|---|
| Old path | settings (`Folders[].Path`) | plain text (as today) | RECOVERY and the UI need it |
| Store id | settings (`Folders[].Id`) | DPAPI CurrentUser, base64, with entropy `"FolderLatch.v2"` | Lock/repair without the code; a Notepad reader sees no real path |
| Adoption status | settings (`Folders[].Status`: `Pending`/`Adopted`) | plain | Crash repair (§1) |
| Deny record | `<store>\<id>.denies` | UTF-8 lines, append-only | Same volume as the data; survives lost settings and reinstall |
| Origin | `<store>\<id>.origin` | UTF-8, one line | Recovery without settings or DPAPI |

Record format (one line each; `for /f` friendly, used by RECOVERY):

```
FLDENY 1
volume \\?\Volume{...}\
state locking
T F 00000000000000000000000000012a4f G:\.folderlatch-store\<id>\photos\a.jpg
T D 0000000000000000000000000000b311 G:\.folderlatch-store\<id>\videos
state locked
```

- Key: the 128-bit file ID from `FILE_ID_INFO`. **Not the volume serial**: H: reports serial 0 (§8).
- The volume GUID is a hint only. Assumption: it may change after a reinstall or when the iSCSI LUN is mounted on
  another PC, so a mismatch does not block unlock. The real safety check is: open by file ID, then
  `GetFinalPathNameByHandle` must be inside the id folder, else skip. (After a restore from backup or a disk clone,
  file IDs can point to different files. The prototype checks this only during the scan, not before writing a deny.)
- The path is a hint for manual recovery; it may be stale after a rename.

### DPAPI vs a key from the code

| | DPAPI CurrentUser (recommended) | Key derived from the unlock code | Both |
|---|---|---|---|
| Lock on start / repair without the code | Yes | No (hidden folders can't be verified or repaired) | Yes |
| Notepad reader sees the real path | No | No | No |
| Lost when | Windows reinstall, new account, admin password reset (**assumption**, documented DPAPI behaviour) | Code forgotten | Both lost |
| After a reinstall | The new account doesn't own the store anyway, so the app (no elevation) can't unlock; RECOVERY with `takeown` is needed **in every option** | same | same |
| Extra work | Small P/Invoke class (`CryptProtectData`; .NET 10 needs the `System.Security.Cryptography.ProtectedData` package otherwise) | Extra PBKDF2 (0.3–0.5 s) and the code string must be kept in memory during Settings | both |

A code-derived copy only helps when DPAPI is lost **and** the account still owns the store. That is rare, so it is
not worth the extra code. Instead, add **"Find folders"** (after the code; later phase if needed): the app removes
the store deny for a moment, lists it, reads each `<id>.origin`, matches the old paths in settings, writes new DPAPI
ids and puts the deny back. Same account only.

---

## 5. Shortcut sources and scan

Default list (from the prototype header; fixed, no UI option):

| Source | Kind | Notes |
|---|---|---|
| `%APPDATA%\Microsoft\Windows\Recent\*.lnk` | shell links | Explorer's Recent files. Count on the owner's PC unknown (not read). |
| `...\Recent\AutomaticDestinations\*.automaticDestinations-ms` | OLE compound files | Includes Quick Access pins (`f01b4d95cf55d32a...`). Open with `STGM_READ|STGM_SHARE_DENY_NONE|STGM_TRANSACTED` (measured). |
| `...\Recent\CustomDestinations\*.customDestinations-ms` | concatenated links | Found by header signature. |
| `%USERPROFILE%\Desktop`, `%PUBLIC%\Desktop` | `*.lnk`, top level | |
| `%APPDATA%\...\Start Menu`, `%ProgramData%\...\Start Menu` | `*.lnk`, recursive | |

Resolution per link (as in the prototype): (a) tracker object IDs (droid, birth droid) via `OpenFileById`;
(b) every stored path, mapped from the old path to the id folder. A hit counts only if its final path is inside an
id folder. Links are only parsed as bytes; nothing is resolved through the shell and no source file is changed
(measured byte-identical).

**Multi-volume (not in the prototype):** read all sources **once** per Lock all and parse every link once. For object
IDs, open a hint handle on each latched id folder's volume (≤10). Recommended filter: try a volume only if the link's
drive/volume info or its tracker volume ID matches it; fall back to all latched volumes. Worst case without the
filter: links × volumes opens (1,000 × 10 ≈ 2–3 s, **estimate**). Mapping the tracker volume ID to a mounted volume
is **untested**.

Unreadable files: a jump list held with `FileShare.None` fails with 0x80070020 (measured). Retry each such file up to
3 times, 100 ms apart, within the same lock run; then skip it and append `scan incomplete <n>` to the record. The
next lock rescans everything. No timer retries later (principle: no idle work).

Scan cost: 0.2–0.3 ms per link (§8) → 0.1–1 s for typical Recent sizes (**estimate**, to measure on the owner's PC by
counting files only, with OK).

**As implemented (`ShortcutScanner`, phase 3) — deviations from the text above:**

- No retries inside the scan: an unreadable source file (e.g. held with `FileShare.None`) is skipped at once and
  returned in `ShortcutScanResult.SkippedSources`; the lock writes `scan incomplete <n>` and the next lock rescans.
  Reason: a scan must never wait (Win+L, sign-out).
- automaticDestinations are opened with `STGM_NOSNAPSHOT` added (fallback without it on `STG_E_INVALIDFLAG`).
  Reason: TRANSACTED + DENY_NONE alone makes OLE copy the whole list to a `~DF*.TMP` file in %TEMP% on every read
  (measured: 4.9 MB written for a 4.9 MB synthetic list; with NOSNAPSHOT only a 512-byte scratch file).
- The IDList path is converted only when the link has no LinkInfo path (the shell call was ~0.27 ms of a ~0.3 ms
  per-link cost; both paths come from the same `SetPath`). Measured after the change: ~0.15 ms per link (500 synthetic
  links, H:, Release).
- Object IDs are tried on every volume that holds a root (no tracker-volume filter; ≤10 volumes).
- Old-path mapping is optional (`Scan(roots, oldPathsByRoot)`): without it, an old path still works while the
  junction exists; after L3 only tracker data and real-path links are found.
- Source enumeration skips dehydrated cloud files (would download them) and does not follow junctions.

### Residual gaps (for the DESIGN threat model)

| Way to reach a latched file | Blocked? |
|---|---|
| Browsing, typed old path, search box in Explorer | Yes (not found) |
| `.lnk`, Recent, jump lists, Quick Access, Desktop/Start shortcuts | Yes (target denied) |
| A shortcut created after the scan and before the junction was removed | Yes — order B removes the junction first |
| A Recent entry Windows writes a moment **after** the scan (file opened just before Lock) | **No** (race; untested how often) |
| Stale shortcut by old path only (no tracker) | Yes (not found) |
| App-own MRU lists, registry MRUs, Office recent list, browser history, media-player libraries that store the **old** path | Yes (not found) |
| The same, when the app stored the **real** store path (apps that normalise paths with `GetFinalPathNameByHandle`, measured) | **No** — file opens |
| Someone who learned the id (shown by `dir` while unlocked: `<JUNCTION> 1 [G:\.folderlatch-store\<id>]`) and a file or subfolder name | **No** — opens / lists by exact path |
| Thumbnail cache, Windows Search index entries made while unlocked | Not changed (as today) |
| `icacls`, `takeown`, admin, other OS, reading this repo | Out of scope (as today) |
| Editing the settings file on the same account (e.g. another `CodeSalt`/`CodeHash`, so a known code unlocks) | Out of scope, like `icacls` (2.0.2, independent review M2) |

---

## 6. Adding a folder (Setup and Settings)

Checks, in order (new ones in **bold**). All before anything is written; adoption itself runs when the user presses
OK (Setup) or Save (Settings).

| Check | Where | Message (shown only in Setup/Settings, after the code) |
|---|---|---|
| `PathGuard.Check` (as today) | PathGuard | as today |
| **No `.folderlatch-store` segment in the path** | PathGuard | "This folder belongs to FolderLatch's storage." |
| **Local fixed or removable drive, NTFS** (`GetDriveType`, `GetVolumeInformation`) | new `VolumeCheck` | "Only folders on a local NTFS drive can be latched." |
| **Not a reparse point itself, and no junction/symlink/subst in the parent chain** (final path of the parent == given parent) | new | "This folder is a link (or inside one). Choose the real folder." |
| **Not in a cloud sync root** (`CfGetSyncRootInfoByPath` succeeds → refuse; also refuse any cloud reparse tag on the folder) | new | "This folder is synced by OneDrive or another cloud app and can't be latched." Dropbox/Google Drive without the cloud filter may not be detected (**assumption**); DESIGN says so. |
| `FolderList.CheckCanAdd` (dupes, nesting, max 10) | as today | as today |
| **No `.folderlatch-store` directly inside the candidate** | new | "This folder contains FolderLatch storage. Remove the folders inside it first." |
| Already latched — old style: explicit inherited Deny Everyone on the folder (unreadable ACL counts as latched) | `SettingsForm.CheckNewFolder` (as today) | as today |
| **Already latched — new style:** covered by "not a reparse point" (an unlocked v2 folder is a junction; a locked one doesn't exist) | | |
| Adopt (A4) fails because something is open | at Save | "Close programs and File Explorer windows using this folder, then try again." Never closes anything. |

Notes:

- The "refuse an already-latched folder when settings are missing" rule keeps working: v1 locks by the ACE check, v2
  locks because the old path is a junction (unlocked) or absent (locked).
- Today `Latch.GetState` follows a junction (**assumption**: `GetAccessControl` opens without
  `FILE_FLAG_OPEN_REPARSE_POINT`) and would report an unlocked v2 folder as plain "Unlocked". The reparse-point check
  must come first.
- `PathGuard` allows folders **inside** the profile (e.g. `Pictures\Private`). Those are often OneDrive-synced
  (Known Folder Move), so the cloud check matters there.

---

## 7. Migration from v1.0

### Settings

- New file **`folderlatch2.settings.json`** (same two locations), `"SchemaVersion": 3`, entries
  `{ "Path", "Id" (DPAPI), "Status" }`.
- On first start of v2: read `folderlatch.settings.json` (v0.1/v0.2/v1 formats as today), write the v2 file, then
  delete the v1 file. Entries start as `NotAdopted`.
- Why a new name: v1.0's `MigrateLegacy` forces `SchemaVersion` to 2 and System.Text.Json drops unknown fields, so a
  v1.0 that saved a v2 file would silently delete the store ids.

### Converting a folder

| v1 state | Steps | Time |
|---|---|---|
| Unlocked (no ACE) | Adopt (§1) | ms (H:) to 5 s (E:, 500k items) |
| Locked (inherited Deny Everyone + Hidden/System) | M1 adopt **while locked**: rename (the old ACE denies only `ReadData|ExecuteFile`, not `DELETE`), no junction, clear Hidden/System, add the v2 id deny. Folder is now v2 **Locked**. M2 in the background: remove the old explicit ACE from the id folder **with forced propagation** (always write the DACL through `SetNamedSecurityInfo` / `TreeResetNamedSecurityInfo`, even when the top ACE is already gone). M3 record `migrated` in settings. | M1 ms; M2 ≈ v1 unlock time (~3 min for `G:\1`, ~3 GB written), **once** |

- M1 renaming a locked folder is **untested**. It needs nothing open inside (programs running from a locked folder
  block it; then the folder stays v1 and the app asks again later).
- During M2 the folder stays hidden and unlistable, so Win+L, sign-out and shutdown need nothing extra. Lock all
  simply skips it. If interrupted (shutdown, crash), M2 starts again on the next start, from the beginning
  (forced propagation is idempotent). **No Cancel button**: stopping halfway leaves files with stale denies, which is
  safe (fail closed) but confusing; restart covers it.
- Unlock of that folder waits for M2 ("Converting… N items", progress from the
  `TreeResetNamedSecurityInfo` callback; total unknown). Background thread, UI stays responsive.
- Why forced propagation: the bench (§7) showed that a cut-off v1 lock writes the top ACE last, and today's
  `Latch.Unlock` writes nothing when the top ACE is missing, leaving deep files denied.

### Invariant: remove locks of every earlier version

`Latch.Unlock` (v2) on any entry also removes old-style locks: explicit Deny Everyone with `ReadData` or
`ExecuteFile` **and** `ContainerInherit|ObjectInherit`, on the old path or the id folder, with forced propagation, plus
Hidden/System on the old path. Today's `FindLatchRules` ignores inheritance flags and would also match the new
non-inherited id deny; it must check them.

### Downgrade to v1.0 (not supported, fails safe)

v1.0 finds no `folderlatch.settings.json` (deleted after migration) and starts Setup.

- Locked v2 folders: the old path doesn't exist; v1.0 can't pick them.
- Unlocked v2 folders: the old path is a junction. v1.0's GetState follows it (**assumption**), so v1.0 would accept
  it and lock it the old way **through the junction**: inherited deny on the id folder's tree (minutes for big
  folders), Hidden/System on the junction or the target (**untested** which). No data is lost; v2's migration unlock
  removes it. RELEASE NOTES: "Lock all folders before going back to 1.0; then use RECOVERY."

---

## 8. Removing a folder, last folder, missing drive

| Case | Behaviour |
|---|---|
| Remove (any state but Missing) | Release (§1). Something open inside → stays in the list, message as today's "could not be unlocked" list. |
| Remove, Missing (drive unplugged) | Removed from the list without changes, warning with RECOVERY pointer (as today). The store stays on that drive. |
| Remove, Conflict | Refused until the conflict is solved (the app can't put the folder back). |
| Remove, migration M2 running | Waits for M2, then releases. |
| Last folder removed | As today: release, delete the settings file, turn off Start with Windows, exit without locking. |

Changed for the user: today Remove never fails because of open files; release does (it renames).

---

## 9. Threading, triggers, REVIEW-PLAN B and E

| Trigger | Today | v2 |
|---|---|---|
| Lock button, Lock all, shortcut, Win+L, auto-lock | Synchronous on the UI thread | Queued to one **latch worker** (one background thread). Row shows "Locking…" only if it takes > 300 ms. |
| Unlock | UI thread | Worker; "Unlocking…" |
| `SessionEnding` | `FolderList.LockAll` on the SystemEvents thread | Synchronous on that thread: hide steps L1–L3 for all folders first (~ms), then L4–L7. Total ≤ 0.4 s with 1,000 targets (measured). |
| `SessionEnded`, exit | Synchronous | Same as SessionEnding. No `ShutdownBlockReasonCreate` needed (assumption: well within the time Windows gives). |
| `--lock` (runs before the single-instance check) | Separate process | Same, but takes the per-store mutex. |
| Migration M2 | — | Worker, low priority; abandoned at session end. |

Rules:

- One operation per folder at a time: an in-process lock object **and** a named mutex per store
  (`Local\FolderLatch.Store.<SHA-256 of the store path, 16 hex>`, nothing readable) for `--lock` and SessionEnding,
  which today can run at the same time as a UI-thread lock (existing race).
- **Lock wins:** a lock request cancels a running unlock between steps; every step is idempotent, so the lock then
  starts from whatever state the unlock left.
- The UI never decides state; after each operation it calls `GetState`.

### REVIEW-PLAN B (event-driven state) — simpler with v2

- The 5 s poll's security job (catching an outside unlock) changes: outside unlock now means recreating the junction
  (needs the id) or removing the id deny with `icacls`.
- A `FileSystemWatcher` on each **parent**, non-recursive, `DirectoryName | Attributes | Security`, filtered to the
  folder name and the store name: catches the junction appearing or vanishing (Recycle Bin), a new folder at the old
  path, and ACL changes on the store. Debounce ~250 ms, re-read that folder only.
- Not visible: a deny removed from the id folder (a grandchild in an unlistable store; a watcher needs List rights
  there). Seen at the next `GetState` (window or menu opens, session unlock, resume). Low risk: the folder stays
  hidden. Written into DESIGN.
- Auto-lock: one-shot timer for the earliest deadline, only while something is unlocked.
- Result: nothing runs while idle and everything is locked.

### REVIEW-PLAN E (big folders) — mostly obsolete

| E item | v2 |
|---|---|
| Measure lock at 50k–500k | Done (BENCHMARKS §7) |
| No-op lock in ms | Built in (Locked → skip) |
| Off the UI thread | Still done (worker), but lock ≤ 0.4 s |
| Shutdown block reason, partial-lock repair by sampling | Not needed; state machine §3 |
| Different defaults for big folders | Not needed: cost doesn't depend on size |
| **Remains:** the one-time v1 → v2 conversion of a locked big folder (M2): background, progress, resumes after restart | §7 |

---

## 10. Side effects and risks

| Topic | What happens | Tested? | Plan |
|---|---|---|---|
| Recycle Bin: user deletes the unlocked folder in Explorer | Junction moved to `$RECYCLE.BIN\<SID>\$R…`, still a junction; **real files survive** (47,250/47,250) | Yes (§8) | State NeedsRepair → lock |
| Emptying the Recycle Bin with that item | Should delete only the link | **No** | **Must test before release** on a throw-away tree (data-loss risk if wrong). If unsafe: also put Deny Everyone `DELETE` on the junction (alternative, untested; a parent's Delete-child right may override it). |
| Restoring it after FolderLatch recreated the junction | Name conflict | **No** | Test; expect Explorer's "replace/skip" dialog |
| Explorer window open on the folder at lock | Shows the old listing until refresh (as today) | No | `SHCNE_RMDIR` so Explorer leaves the folder |
| Programs running from inside, files open | Keep working (handles go to the id folder) | Yes (§7, §8) | — |
| Program with current directory inside, during adopt/release | Rename fails | Assumed | Message, retry |
| Junction look in Explorer | Unlocked folder shows a link arrow; `dir` shows the target with the id | Known | Accept; DESIGN |
| Windows Search index | Store is unlistable for SYSTEM too (Everyone); old entries stay until re-crawl (as today) | No | Accept |
| Backup / sync tools | Many skip junctions (e.g. `robocopy /XJ`); the store is hidden, system and unlistable → a file-level backup of the old path may **silently stop** while unlocked too. Block-level snapshots (the Synology LUN) are unaffected. | No | DESIGN + release note: check your backup. |
| File History | Assumption: doesn't follow junctions | No | Same note |
| Antivirus scheduled scans | Can't list the store (as today with the ACL lock); on-access scanning unchanged | No | Accept |
| Media servers / indexers watching the old path | See the folder vanish at lock (today: access denied) | No | Note |
| Two FolderLatch versions | Same single-instance mutex name → one per session; `--lock` of v1.0 on v2 settings: no v1 file → exit code 2 | Reasoned | Keep mutex name |
| Disk ID reuse after restore/clone | Record ID may name another file | — | Path check before each write (§4) |

---

## 11. Recovery without the app (for the new RECOVERY.md)

Built-in commands only; `*S-1-1-0` = Everyone in any Windows language. Example: latched folder `D:\Private`.

**Same account, folder locked:**

```bat
icacls "D:\.folderlatch-store" /remove:d *S-1-1-0
dir /a "D:\.folderlatch-store"
type "D:\.folderlatch-store\<id>.origin"
icacls "D:\.folderlatch-store\<id>" /remove:d *S-1-1-0
chcp 65001
for /f "usebackq tokens=1,2,3*" %a in ("D:\.folderlatch-store\<id>.denies") do @if "%a"=="T" icacls "%d" /remove:d *S-1-1-0
```

- Line 1 lets you list the store; line 2 shows one `<id>` folder plus `<id>.origin` / `<id>.denies` per latched
  folder; line 3 tells you which folder it was.
- The `for` line removes the per-file denies listed in the record (type it at the prompt; in a .bat file use `%%`).
  `chcp 65001` is needed for non-ASCII names (**untested** on the owner's Chinese Windows). If it fails or the record
  is gone, use instead (slow on big folders, **untested** time):
  `icacls "D:\.folderlatch-store\<id>" /remove:d *S-1-1-0 /t /c /q`

Then **either** put the folder back for good:

```bat
rmdir "D:\Private"
move "D:\.folderlatch-store\<id>" "D:\Private"
```

(`rmdir` without `/s` removes only a leftover junction and fails safely on a real folder; skip it if `D:\Private`
doesn't exist.) **Or** make it reachable again with FolderLatch's layout: `mklink /J "D:\Private" "D:\.folderlatch-store\<id>"`.

Afterwards, to remove the store when no `<id>` folder is left: `attrib -h -s "D:\.folderlatch-store"`, delete the
`.origin`/`.denies` files, `rmdir "D:\.folderlatch-store"`.

**After a Windows reinstall or from another account** (Command Prompt as administrator): the new account doesn't own
the store, so first `takeown /f "D:\.folderlatch-store"`, then `icacls … /remove:d *S-1-1-0`, `dir /a`, then
`takeown /f "D:\.folderlatch-store\<id>" /r /d y` and `icacls "D:\.folderlatch-store\<id>" /reset /t` (this also
removes all per-file denies), then `move` as above. DPAPI data being lost doesn't matter here: the `.origin` files
name each folder.

**Folders locked by v1.0 or earlier:** the current RECOVERY steps (`attrib -s -h`, `icacls /remove:d`) stay, as a
separate section.

---

## 12. Tests

Status: all done; see the implementation notes below and `docs/benchmarks/2026-12-02/functional-test.md`.

### Core unit tests (in `%TEMP%`, like `TempFolder`)

| Area | Tests |
|---|---|
| Adopt / release | Round trip keeps every file and timestamps; refused while a file inside is open; store created once, shared by two siblings, deleted with the last |
| Lock / unlock | Old path gone; id folder and store unlistable; recorded targets denied by real path; unlock restores all; no v2 ACE left; locking a Locked folder writes nothing (LastWriteTime/ChangeTime of record and id folder unchanged) |
| Interrupts | Injected step hook (not an env var) after each of L1–L7, U1–U5, A2–A6 → `GetState` as in §3 → lock and unlock both finish |
| GetState | Every row of the §3 table, incl. junction elsewhere, real folder at old path, Recycle-Bin-like state (junction removed by hand) |
| Record | Parse/append; deleted target skipped; file ID reused by a file outside the id folder → no write; volume GUID mismatch → still unlocks |
| Scanner | Synthetic `.lnk` via `IShellLink` (STA test thread), tracker-only, stale path, real-path link, synthetic custom/automatic jump lists, file held with `FileShare.None` → skipped + `scan incomplete` |
| Migration | v1 lock on a plain folder → adopt while locked → forced-propagation strip → files readable; cut-off strip → rerun completes; v1 settings → v2 file, v1 file deleted |
| Old locks | `Unlock` removes v0.1/v0.2/v1.0 ACEs (inherited flags) on old path and id folder |
| Checks | PathGuard store segment; reparse point; subst/junction in parent chain; non-NTFS (if a test volume exists, else skip) |
| Settings | DPAPI round trip; unreadable id → "not verified" path |

CI note: `windows-latest` has NTFS temp folders; object IDs and shell links on the runner are **untested**.

### Manual (TESTING.md, new items)

Lock/unlock with Explorer open on the folder; Win+L and sign-out with 3 folders on 2 drives; delete the unlocked
folder in Explorer → the folder reads Locked again (repair) → Unlock works; create a new folder at a locked path →
Conflict (shows Locked before the code, "Something else is now at this path" after it), nothing touched; Remove while a file is open → refused, then works; migrate a v1-locked test folder (with a
v1.0 build) and unlock during conversion; `--lock` while the app runs; tray texts never name a folder in the new states.

### Bench checks to keep

`ShortcutLatch bench` on H: and E: as the regression for timings and the 110 protection checks; add order B and the
multi-volume scan.

### Open checks before implementation (throw-away trees only, never `G:\1`)

| Check | Needs |
|---|---|
| Real Windows jump-list format: a test AppID writes a real jump list, scan it, delete it | **Owner OK** (writes to your profile's Recent folder) |
| Emptying the Recycle Bin with a recycled junction; restoring it after the junction was recreated | Test volume |
| 10 folders on 2+ volumes: one scan, per-volume object-ID lookup, tracker volume-ID mapping | H: + E: |
| Order B interrupt tests (same 14 cut points) and hide latency incl. the L1 flush on E: | Bench |
| Rename (adopt) of a folder locked by v1.0 | Bench |
| v1.0 behaviour on an unlocked v2 junction (downgrade) | v1.0 exe + test folder |
| Current directory inside blocks rename; Explorer window behaviour at `SHCNE_RMDIR` | Manual |
| Cloud-filter detection on a OneDrive folder | A OneDrive test folder |
| Recent / jump-list file counts on the owner's PC (counts only) | **Owner OK** |
| `icacls /remove:d /t` time on a 500k test tree (recovery fallback) | E: |

---

## 13. Effort, phases, version

Status: all done; see the implementation notes below and `docs/benchmarks/2026-12-02/functional-test.md`.

Each phase is a few small commits, tests green, owner tests before anything is pushed.

| Phase | Content | Size (rough) |
|---|---|---|
| 0 | Open checks in §12 (bench only) | 1 session |
| 1 | Core: `Junction`, `FileIds` and `Dpapi` P/Invoke classes; record reader/writer; tests | ~600 lines incl. tests |
| 2 | Core: new `Latch` (adopt/lock/unlock/release, GetState, repair), step hook; tests | ~800 |
| 3 | Core: `ShortcutScanner` (link parser + jump lists from the prototype, multi-volume); tests | ~700 |
| 4 | Core: settings v3 file + v1 migration, forced-propagation old-lock removal (M2); tests | ~400 |
| 5 | App: latch worker, new states in tray/window/rows, Setup/Settings adopt and release, progress for M2 | ~500 |
| 6 | App: parent watchers + one-shot auto-lock timer (B); remove the 5 s poll | ~250 |
| 7 | Docs: DESIGN, RECOVERY, AGENTS, TESTING, CHANGELOG; owner's manual test; release | 1 session |

**Version: 2.0.0.** The lock mechanism, the settings file and the recovery steps change, and going back to 1.0 is
not supported (SemVer major).

---

## Implementation notes (phases 1–2, 2026-12-02)

Phases 1–2 are in `src/FolderLatch.Core` (`Junction`, `FileIds`, `Dpapi`, `DenyRecord`, `JunctionLatch`, `AdoptedFolder`);
the scanner seam is `IShortcutScanner` / `ShortcutTarget` (phase 3). Where the code differs from the text above, and why:

- **Class name.** The v2 logic is `JunctionLatch`; `Latch` stays the v0.1–v1.0 lock, unchanged for the app until it
  switches (phase 5). `Latch` now matches only **inheritable** Deny ACEs, so it never sees or removes a v2 ACE.
- **Unlock: junction before record.** The first plan deleted the record before recreating the junction; with that order
  a cut after "delete the record" reads as **Locked** (no junction, id deny, no record) although the per-file denies are
  already gone, and Lock then does nothing. The junction is recreated first, so every cut point reads as NeedsRepair
  (tested). §1 and the code number the steps in this implemented order: U3 junction, U4 record (2.0.2: the step
  numbers were swapped between the table and the code until then).
- **Unlock stops after U2 if a target deny can't be removed** (folder stays hidden, NeedsRepair; a retry finishes) instead
  of continuing with a kept record, which GetState would report as NeedsRepair and the app would lock again.
- **U1 is written only when a record exists** (nothing to protect otherwise).
- **GetState → Locked also needs the store deny**; a listable store reads NeedsRepair (cheap, one ACL read).
- **Extra junction** (§8a restore with rename-on-collision): `FindExtraJunctions` lists the **parent** only (non-recursive,
  attributes from the directory listing), and only when the folder is otherwise Locked; such a junction makes it
  NeedsRepair, and every lock (L3) and release removes extras. **Gap:** a junction to the id folder anywhere else
  (another folder, still inside the Recycle Bin) is not found.
- **Failed scan:** recorded targets still get their denies, `state locked` is not written (NeedsRepair; next lock rescans),
  and Lock throws. No `scan incomplete <n>` line yet: the scanner interface does not report partial reads (phase 3/4).
- **Adopt checks:** the "link in the parent chain" check looks for a reparse-point attribute on every ancestor and compares
  the drive root of the parent's final path (a whole-path comparison would also reject 8.3 short names). A folder still
  locked by v1 is **refused** for now; adopt-while-locked (M1/M2) is phase 4.
- **Not in Core:** `SHChangeNotify` at L3/U3, the store mutex and the worker (phase 5); settings fields `Id`/`Status` (phase 4).
- **Pitfall found:** .NET `Directory.Delete(path, recursive: true)` on a tree that **contains** a junction fails with access
  denied (it calls `DeleteVolumeMountPoint` on it). Remove junctions with `Junction.Remove` / `RemoveDirectory` first.

## Implementation notes (scanner merge and phase 4, 2026-12-02)

Phase 3 (`claude/lockv2-scanner`) is merged. `ScannerNative` now only wraps `FileIds` / `VolumeInfo` P/Invokes (no
duplicate `CreateFile`, `OpenFileById`, `GetFinalPathNameByHandle`, volume or drive-type imports); it keeps only
`SHGetPathFromIDListEx`. Phase 4 is in `SettingsStoreV3`, `FolderEntry` (`Id`, `Status`), `FolderStatus`,
`FolderMigration`, `TreeSecurity`, `LatchedElsewhere` and `JunctionLatch.AdoptLocked`. The app still uses
`SettingsStore` and `Latch` (unchanged behaviour) until phase 5.

- **Scan integration:** `JunctionLatch` calls `ShortcutScanner.Scan(roots, oldPathsByRoot)` when the scanner is the real
  one (fakes keep `IShortcutScanner.FindTargets`). Skipped sources → the record gets `scan incomplete <n>` instead of
  `state locked` (`DenyRecord.ScanIncomplete` reads it until the next `state` line); `GetState` is NeedsRepair, so the
  next lock rescans. `Lock` returns normally (`LatchReport.SkippedSources`); `LockAll` gives the folder an error text
  without names. A scan that **throws** still behaves as in note 8 above.
- **Settings:** `SettingsStoreV3` is a separate class, so the app's v1 store is untouched. `Id`/`Status` are omitted
  when null, so the v1 file stays byte-for-byte as before. Location rule as v1, plus "a v1 file is already here".
  A v1 file next to an existing v3 file is deleted only if it is not newer (a crash between "write v3" and "delete v1");
  a newer one was written by v1.0 after a downgrade and is left alone and ignored. A v3 file with schema > 3 is refused.
  Saves flush the temp file to disk before the move (the `Migrating` status must survive a power cut).
- **Status values:** `NotAdopted` (v1 entries after migration, or an adoption that failed before the rename), `Pending`,
  `Adopted`, `Migrating`. A missing `Status` reads as `NotAdopted`. A failed rename (something open) puts the entry back
  to `NotAdopted` and saves it.
- **M1 order:** store, origin, rename, then the v2 id deny, then clear Hidden + System on the id folder (deny first so a
  cut leaves the folder v2 Locked). Renaming a v1-locked folder works (temp-tree tests; same as BENCHMARKS 8c): the old
  ACE does not deny `DELETE`. `CheckAdoptable` skips only the old-lock check on this path (`allowOldLock`); note 9's
  refusal stays for `Adopt`.
- **M2 differs from §7 in one point:** `TreeResetNamedSecurityInfo` must list the id folder, and the owner has no List
  right while **either** deny (old inherited or the v2 id deny) is on it; without elevation there is no way around that.
  So the walk writes the id folder's DACL **without** the v2 deny and puts it back at the end. During the walk (≈ the v1
  unlock time, minutes for `G:\1`) the id folder can be listed **by its exact store path**; the old path does not exist
  and the store stays unlistable, and the id of a folder migrated while locked has never been shown anywhere (no
  junction ever existed). `FolderMigration.GetState` reads such a `Migrating` folder as Locked.
- **M2 steps:** finish M1 if cut, append `state locking`, `JunctionLatch.Lock` (scan + explicit target denies, which
  `KeepExplicit` preserves), forced reset (root DACL = its explicit ACEs minus old-style and v2 folder denies; children
  keep explicit ACEs, inherited ones recomputed), v2 id deny back, then `Status = Adopted` (M3). Every step is idempotent;
  a cut (crash, `CancellationToken`) restarts from the beginning. Progress: an object count only (no names, no total).
  Per-object failures → `IOException`, entry stays `Migrating`, retried at the next start.
- **Interop pitfalls:** the progress callback's `pSecuritySet` is NULL (pointer parameters, not `ref`/`out`); after
  `ProgressCancelOperation` the call returns ERROR_ACCESS_DENIED, not ERROR_CANCELLED.
- **Unlock safety net:** `JunctionLatch.Unlock` removes an old-style lock on the id folder (forced propagation) before
  the junction comes back, so it never shows a folder that still carries the v1 deny. It does **not** cover a v2
  folder that reads Unlocked while v1.0 (after a downgrade) locked its target through the junction: Unlock is a no-op
  then. Gap, accepted with the "downgrade not supported" rule.
- **Already-latched rule (`LatchedElsewhere.Check`):** v1 ACE (unreadable ACL counts), a junction whose target is inside a
  `.folderlatch-store`, or a `.folderlatch-store` in the parent that no folder of the current settings shares (a locked
  v2 folder has no old path to pick, so a foreign store is the sign; a new sibling of a folder with lost settings is
  therefore refused too — fail safe).
- **Downgrade, checked against `v1.0.0` code:** v1.0's `SettingsStore` only reads `folderlatch.settings.json` (same
  folder rule), so after migration it finds nothing: the tray app runs Setup, `--lock` exits with 2, and it never
  touches the v3 file. In Setup, a locked v2 folder can't be chosen (old path absent: "doesn't exist"); an unlocked one is
  a junction that v1.0's `GetState` follows (reads the id folder's ACL) — as §7 says.
- **Left for phase 5 (app):** switch to `SettingsStoreV3` (tray, Setup, `--lock`, SessionEnding); run
  `FolderMigration.Convert` for non-Adopted entries and `CompleteMigration` on the latch worker ("Updating…", no names;
  unlock of that folder waits for it); state from `FolderMigration.GetState`; Lock all must skip `Migrating` folders and
  must not auto-repair a folder whose record says `scan incomplete` in a loop (repair only on the next lock event);
  `LatchedElsewhere.Check` + `JunctionLatch.CheckAdoptable` in Setup/Settings; `JunctionLatch.Release` on Remove.

## Implementation notes (automated functional test, 2026-12-02)

Fixes from the automated functional test of the real exe (`tools/functest`, results in
`docs/benchmarks/2026-12-02/functional-test.md`):

- **M2 with a folder shortcut target:** M2 denies the shortcut targets before the walk; a target that is a FOLDER (a
  Recent or Quick Access entry for a subfolder) denies List, so `TreeResetNamedSecurityInfo` could not list it and M2 failed
  on every run ("n item(s) inside could not be updated"); the folder could then never be unlocked from the app. M2 now
  lifts the deny of recorded folder targets for the walk (`JunctionLatch.SetFolderTargetDenies`) and puts it back after
  (new cut points `M2:open`, `M2:folders`); file targets keep their deny throughout. During the walk a folder target can be
  listed by its exact store path, the same exposure as the id folder itself (note above). A cut in between is repaired by
  the next run's lock, which re-applies every recorded deny.

## Implementation notes (folder put back by hand, 2026-12-03)

- **A folder put back by hand while FolderLatch still lists it** (RECOVERY 2.3 A: the real folder is back at its path,
  no junction, the id folder gone, or left empty because only its contents were moved). Before: it read Unlocked (the
  old rules), Lock all skipped it without an error, and Remove failed ("can't find this folder's storage"). Chosen
  design, the simplest one that fits the existing states:
  - **State:** `JunctionLatch.GetState` reads a real folder at the path with the id folder absent **or empty** as
    `NotAdopted` (empty = listable and holding nothing; unlistable counts as not empty). `FolderMigration.GetState`
    reports `NotAdopted` for an `Adopted` entry in that state (after the code "needs attention", row text "A normal
    folder again (put back by hand)"; before the code Unlocked, 2.0.2) instead of the old-rules Unlocked; `Pending` and v1 entries still read with the old rules.
  - **Lock sets it up again:** it is still listed, so locking it means latching it again, as for a v1 entry whose
    conversion failed. When the owner locks (row Lock, Lock all, shortcut, lock on start, and since 2.0.2 auto-lock, as it shows Unlocked) or unlocks it, the worker runs
    `FolderMigration.ResetPutBack` (clean-up below, entry saved `NotAdopted`), then the usual `Convert` (adopt again,
    same id) and the lock. Nothing happens without an owner action (no idle work). Lock all is enabled while it
    shows Unlocked (before the code) or needs attention (after the code; it repairs or reports). Locks that must not write settings (`--lock`, sign-out,
    shutdown, exit: `EntryLatch.LockEntries`) report it as **not locked** (`JunctionLatch.NotAdoptedMessage`), never as
    success.
  - **Remove forgets it:** `JunctionLatch.Release` of a `NotAdopted` folder cleans up only what is FolderLatch's own:
    lifts every recorded target deny that still applies to a file now under the folder (opened by file ID, final path
    checked to be inside the folder; a file moved elsewhere is never touched), removes the v2 id-folder deny if it came
    back with the folder, deletes an empty leftover id folder (non-recursive delete, so never user data), the record,
    the origin file and the store if it is then empty. It never moves or deletes the user's files and leaves no Deny ACE
    on the folder or anything in it. The same clean-up runs before re-adopting.
  - **Partly put back** (the id folder still holds something): stays **Conflict**. Remove is refused with a message
    that says to finish putting it back by hand (`EntryLatch.ConflictReleaseMessage`, Settings shows the same), and
    nothing is moved or deleted; Lock reports the conflict (since 2.0.2 it first locks what is still in the id folder
    again, without touching the path). Once the rest is moved back (id folder empty) it reads
    `NotAdopted` and Remove or Lock work as above. Leaving the decision to the owner is deliberate: FolderLatch cannot
    tell a half-finished restore from a new folder someone made at the path.
  - Not covered: an entry whose id can't be read (DPAPI lost, another Windows account) still fails Remove with "can't
    find this folder's storage"; RECOVERY section 3 and 5 apply.
  - Tests: `PutBackTests` (Core), functional-test scenario `s12`.

## Implementation notes (Recover folders, 2026-12-03)

The "Find folders" idea of §4, extended to the reinstall case (decision 15). Owner-approved feature; `docs/DESIGN.md`
("Reinstalling Windows: Recover folders") is the short description, `docs/RECOVERY.md` §3 the user's view, TESTING
section R the owner's test with a second Windows account.

- **State.** An entry with status Adopted, Migrating, or Pending after the rename whose id can't be read on this
  account (`FolderRecovery.NeedsRecovery`: DPAPI fails, id missing, damaged or not a valid id) reads the new
  `LatchState.NeedsRecovery` in `FolderMigration.GetState` (Missing if its drive is gone). Before, a hidden one read
  Locked without checking and an unlocked one was resolved through its junction. After the code the UI shows it as
  "needs attention" (before the code Locked, or Unlocked while its junction is there; 2.0.2),
  row text "This Windows account can't open its storage (after reinstalling Windows?). Use Recover folders.", no Lock or
  Unlock button; Remove is refused with a pointer to Recover. No automatic repair. `EntryLatch.LockEntries` leaves a
  hidden one alone (state NeedsRecovery, no error) and still locks an unlocked one through its junction (fails closed
  if another account owns it).
- **Matching (`RecoveryPaths`).** Paths count only as full local drive-letter paths below a drive root, outside any
  `.folderlatch-store`; normalized with `Path.GetFullPath` and a trimmed trailing separator, compared ordinal
  ignore-case. No Unicode normalization (NFC and NFD names are different NTFS names), no short-name expansion. An origin
  file must be strict UTF-8, one line (optional final CR LF), no BOM, at most 32,767 characters. An entry matches only
  if exactly one origin in its parent's store names it, that id folder is a real folder, and the old path is nothing,
  a real folder or file (GetState decides) or a junction to that same id folder. One id is never given to two entries.
  An origin file that can't be read makes the whole store unmatched (it could be a duplicate).
- **Non-elevated flow (`FolderRecovery`, on the latch worker).** `Analyze`: per store (inside its `StoreGate`), read the
  owner (OWNER_SECURITY_INFORMATION only); if it is the user, lift the store deny, list `*.origin`, put the deny back
  (also if it was missing: the store must be unlistable), read the origins by exact path, match, and check the owner of
  the id folder and of every recorded target still inside it (opened by file ID, no-follow). Entries end up in exactly
  one list: Matches, NeedOwnership, Unmatched. `Apply`: `SetStoreId` for the matches that still need it, one
  `SettingsStoreV3.Save` (rolled back in memory if it fails). Status, code and options are not touched.
- **UI (`TrayContext.RecoverFolders`).** "Recover folders…" is offered in the folder list after Unlock… and the code,
  and in Settings (2.0.2: no longer on the start screen). Code prompt "Recover folders" (the settings' `VerifyCode`, the same wrong-code
  delay) → worker `AnalyzeRecovery` → if NeedOwnership is not empty: an OK/Cancel explanation, then
  `ElevatedRecovery.RunAsync` (ShellExecute `runas`, awaited without blocking the window; `ERROR_CANCELLED` 1223 → "Recovery
  was cancelled. Nothing was changed.") → worker `Recover` (Analyze + Apply again, so the result reflects the disk after
  the helper) → message box with counts. Cancel at either prompt applies nothing, also not the matches that needed no
  elevation. Settings shows the same button; it closes Settings without saving and starts the same flow.
- **The elevated helper (`OwnershipRepair`, `Program.RecoverOwnership`).** Runs before the single-instance check, shows
  no window, writes no settings. Command line exactly `--recover-ownership --sid <SID> --settings <file>` (anything else:
  exit 2). Input checks: the SID parses, is canonical, S-1-5-21-…, and `LookupAccountSid` says SidTypeUser (Everyone,
  SYSTEM, Administrators, a group or an unknown SID are refused); the settings path is fully qualified, named
  `folderlatch2.settings.json`, in the exe's folder or in `<ProfileImagePath of that SID>\AppData\Local\FolderLatch`
  (HKLM ProfileList, read only), a plain file (no-follow), at most 1 MB, schema 3, at most 10 folders. Scope, all
  re-derived from that file: `<parent>\.folderlatch-store` of each v2 entry (opened no-follow with WRITE_OWNER: a real
  folder, not a reparse point, final path equal to the expected path, local NTFS); the id folder `<store>\<id>` whose
  single origin names exactly that entry's path (same checks); each target in `<id>.denies`, opened by file ID
  (no-follow) and taken only if its final path is inside that id folder's final path, it is not a reparse point and, for
  a file, `NumberOfLinks` is 1 (a hard link from elsewhere could otherwise hand over a system file). The listing and
  the reads of FolderLatch's own files (settings, origins, records) use backup semantics with SeBackupPrivilege; the
  owner is written with `SetKernelObjectSecurity(OWNER_SECURITY_INFORMATION)` and SeRestorePrivilege, only where it
  differs. Nothing else is written: no DACL, no attribute, no move or delete, no user file read. Exit codes 0 done, 1
  some objects failed, 2 refused (nothing changed), 3 failed. Data passes only as these arguments (no pipe, no service,
  no temp file).
- **Not covered / limits.** The `.origin` and `.denies` files and the files inside the id folder keep the old owner:
  the new user reads and writes them through the inherited permissions of the parent (on a data drive normally
  Authenticated Users: Modify). A parent with no such permissions needs RECOVERY §3 by hand. A folder that was being
  converted from 1.0 (`Migrating`) gets its id back, but the conversion's tree walk may still fail on items owned by
  the old account (it retries at each start; RECOVERY §3). **Take back without the old settings** (Setup or Settings
  adding a path whose store has a matching origin, point 5 of the request) is **not done**: without the old settings
  there is no old code to check, so it would let anyone using the shared account delete the settings file and set a
  new code, exactly what `LatchedElsewhere` prevents; and a locked folder's path doesn't exist, so the folder picker
  can't choose it. RECOVERY §3 and §5 remain the way for that case.
- **Tests.** Core: `RecoveryPathsTests` (normalization, origin parsing, exact matching only), `FolderRecoveryTests` (ids
  made unreadable with another DPAPI entropy, a damaged blob or no id; both states come back; differing, ambiguous,
  missing and junction-redirected origins never match; the store's ACL is the same after Analyze), `OwnershipRepairTests`
  (the helper run non-elevated on stores the user owns: owner writes are no-ops and nothing changes; links, targets
  outside the id folder and files with a second hard link are skipped; bad SIDs, files, settings and arguments are
  refused). Functional: `s14` (same account, no elevation requested, recorded through the Debug-only seam
  `FOLDERLATCH_TEST_ELEVATION_LOG`). The elevated path itself (UAC, another account's SID) is only in TESTING R.
- **Tests on an elevated runner (CI, 2026-12-03).** The GitHub-hosted runner runs as the built-in Administrator with UAC
  off. Two things broke 38 tests there that pass non-elevated: (1) new files are owned by BUILTIN\Administrators, not the
  user's SID, and `FolderRecovery` accepted only the user's SID: a real bug for such accounts (needless elevation), now
  any enabled SID of the token counts (`Ownership.CurrentOwners`); (2) `OwnershipRepair.Run` turns on the backup and
  restore privileges for the whole process, so every later or parallel test listed through its denies. The test
  assembly's module initializer `NonElevatedToken` removes both privileges and makes the user's SID the default owner,
  so the tests always run as the non-elevated app does (a no-op on a normal run).

---

## Appendix A — changes DESIGN.md will need

> **Appendices A–C: applied 2026-12-03 — historical. `docs/DESIGN.md` and `AGENTS.md` are authoritative.** Appendix B's
> unlock order and class names are outdated (the code uses `JunctionLatch`, `DenyAce`, `DenyRecord`; unlock order is in DESIGN).

- **Threat model:** add rows "Someone who knows the real store path and a file name: ❌ opens (gap)",
  "App-own recent lists that stored the real path: ❌", and change "double-clicks an old shortcut" to
  "… old shortcut, Recent file or jump-list entry: ✅ target denied".
- **Lock mechanism:** replace the section with §1 (adopt, lock order B, unlock, release), §2 (store, ACEs: all
  non-inherited) and the record/origin files (§4).
- **Known side effects while locked:** replace with the §10 table (backups and junctions, Recycle Bin, link arrow).
- **Multiple folders → Refresh:** replace the 5 s refresh with the watcher + one-shot timer (§9) and its blind spot.
- **Multiple folders → Removing a folder:** "unlocked first" → "released (moved back); refused while something inside
  is open".
- **Settings:** new file name, v3 format, DPAPI id, v1 migration, downgrade note (§7).
- **Path safety:** add the store segment, NTFS-only, reparse points, cloud sync roots (§6).
- **Reinstalling Windows:** "stays locked; the new account doesn't own the store; RECOVERY §2 with takeown; DPAPI ids
  are lost but `.origin` files name each folder".
- **Decisions log** rows (2026-12-xx): per-file ACL lock rejected for big folders (`G:\1`: ~3.5 min / ~3 min /
  ~3 GB); option 1 chosen (lock 37–394 ms, unlock 3.4–68 ms); hide-first order; parent store; DPAPI id, no code-derived
  copy; new settings file; migration by adopt-while-locked; watcher instead of poll.

## Appendix B — new AGENTS.md "Lock mechanism invariants" text

> The lock is (see `Latch.cs`, `docs/DESIGN.md`):
>
> 1. **Adopt (once):** the folder is renamed into `<parent>\.folderlatch-store\<id>` and a junction is left at the old
>    path. The store is Hidden + System with one explicit non-inherited Deny Everyone (`S-1-1-0`) `ReadData`.
> 2. **Lock:** deny `ReadData` on the id folder, remove the junction, then deny each shortcut target listed in
>    `<id>.denies` (files `ReadData|ExecuteFile`, folders `ReadData`). All v2 ACEs are explicit and **never inherited**.
> 3. **Unlock:** remove the target denies, delete the record, recreate the junction, remove the id-folder deny.
>
> Rules:
> - Every step is idempotent; lock and unlock finish from any cut-off point. Automatic repairs go toward Locked only.
> - Everything stays removable by the folder owner without elevation, and recoverable with built-in tools
>   (`docs/RECOVERY.md`). Keep `<id>.origin` and the record format in sync with RECOVERY.
> - `Latch.Unlock` must still remove locks made by **every earlier version**: explicit inherited
>   (`ContainerInherit|ObjectInherit`) Deny Everyone `ReadData|ExecuteFile` + Hidden/System (v0.1–v1.0), removed with
>   forced propagation.
> - Never write a deny to a file opened by ID unless its final path is inside the id folder.
> - `Latch.GetState` is the only place that decides the state. Don't duplicate that logic in the UI.
> - Any change to the steps, ACEs or files needs DESIGN, RECOVERY, tests and the migration rule above.

Safety rules to add: "Never adopt a reparse point, a cloud-synced folder, a non-NTFS or network folder, or a path
inside `.folderlatch-store`." and "Adopt and release never close the user's programs; they fail and say so."
Repo map: add this file until it is merged into DESIGN.

## Appendix C — RECOVERY.md

Replace sections 1–3 with §11 above (v2 folders first), keep today's sections as "Folders locked by FolderLatch 1.0 or
earlier", and change "If you don't remember which folders were latched" to: look in `folderlatch2.settings.json`
(`"Path"` entries), or list each `.folderlatch-store` (after `icacls … /remove:d`) and read the `.origin` files.
