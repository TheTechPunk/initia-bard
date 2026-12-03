# Initia Bard becomes Lore

Initia Bard (the tray app that drives Pocket Bard, runs Lore's ears and the Stream Deck's Local API) is renamed to
**Lore**, the Lore desktop app. This page is the plan, what the code does, how it is tested, and the switch.

**Status:** built and tested on branch `claude/project-thread-8voxya`; **not released**. Nothing changes on any PC until
the Director (1) merges the PR and (2) turns the switch on. Merging alone is safe: see "What merging does".

## Goals

- Nothing the Director set up is lost or redone: pairing (device key), settings, Pocket Bard bridge, Start with Windows,
  the Stream Deck plugin's link, Lore's ears (recorder), music device, Codex mod updates, portraits folder.
- Self-update keeps working from the same GitHub release URL, for copies that are years old as well as new ones.
- Reversible on the PC (one command or tray item) and globally (one repository variable).
- No surprise before a game: the switch is off by default and is the Director's to flip.

## How it works

### One source, two programs

`Brand.cs` decides which app a build is from its assembly name. `build.cmd` builds `BARD_NAME=Lore` → `Lore.exe` and
`BARD_NAME=InitiaBard` → `InitiaBard.exe`, from the same files. The release (`initia-bard-latest`, same tag and URL as
today) now carries both, and `version.json` gains `loreSize`, `loreSha256` and `migrate`.

Why two: every Initia Bard ever shipped downloads only `InitiaBard.exe` and refuses any program whose assembly is not
named `InitiaBard` (`Updater.Verify`). So `InitiaBard.exe` must keep existing to reach old installs; it is the bridge.

| | `InitiaBard.exe` build | `Lore.exe` build |
| --- | --- | --- |
| Name in tray, balloons, Setup | Initia Bard | Lore |
| Data folder | `%LOCALAPPDATA%\InitiaBard` | `%LOCALAPPDATA%\Lore` (falls back to the old one if it can't be moved yet) |
| Log | `initia-bard.log` | `lore.log` (the old log moves along, untouched) |
| Updates itself to | `InitiaBard.exe` (`size`, `sha256`) | `Lore.exe` (`loreSize`, `loreSha256`) |
| Start with Windows (HKCU Run value) | `Initia Bard` | `Lore` |
| Moves to Lore | when `migrate` is true or `--migrate-to-lore` | n/a |

Kept identical on purpose: the single-instance mutex `Local\InitiaBard` (the two can never run together), the DPAPI
entropy `InitiaBard` (the saved device key keeps decrypting), Initia's `/bard/*` routes (Cloudflare Access bypass), the
release tag, and the build number sequence.

### The move on one PC (Migration.cs)

1. **Trigger.** The `InitiaBard.exe` build's update check sees `"migrate": true` (or was started with
   `--migrate-to-lore`) and this PC has no "stay" marker. It downloads `Lore.exe` from the release (or through Initia's
   `/bard/update/exe?file=Lore.exe` if GitHub is unreachable) and checks size, SHA-256 and that the assembly is `Lore`.
   Any failure: deleted, nothing changes, the log says why.
2. **Hand-off** (between music cues, like an update). `Lore.exe` is put next to `InitiaBard.exe`, `migration.json`
   records where both are and whether Start with Windows was on, Initia Bard starts `Lore.exe --migrated` and quits
   (stopping the ears and the Local API first).
3. **Finish** (in Lore, after it takes the mutex, before anything opens a file):
   - stray recorder processes under the old folder are ended;
   - `%LOCALAPPDATA%\InitiaBard` is renamed to `%LOCALAPPDATA%\Lore` (same volume, so it is one atomic rename, no
     copying), and a directory junction is left at the old name pointing to the new one. Anything that still looks
     under `InitiaBard` (an older Stream Deck plugin, a support note, a rollback) finds the same files;
   - if a file is held open and the rename fails, Lore runs from the old folder this time and tries again next start;
   - a `Lore` folder that already existed (someone ran Lore.exe by hand before) is kept aside as
     `Lore.before-migration-<time>`, never merged or deleted;
   - Start with Windows: the `Initia Bard` value is removed and `Lore` is added, only if it was on.
4. **Forwarder.** `InitiaBard.exe` stays where it was. Started by an old shortcut, it starts `Lore.exe` and quits.
5. The tray says "Initia Bard is now Lore. Same pairing, settings and keys." The ears restart from the new folder;
   the Stream Deck plugin (1.0.1+) and ears (1.6.1+) look for `Lore\local-api.json` first, then `InitiaBard\`.

Running `Lore.exe` by hand on a PC that has Initia Bard does the same Finish (choosing Lore = moving to Lore).

### Going back

- **One PC:** Lore's tray › **Go back to Initia Bard...** (or `Lore.exe --back-to-initia-bard` once Lore has quit).
  The junction is removed, the folder is renamed back, Start with Windows points to `InitiaBard.exe` again, a
  `stay-initia-bard.json` marker keeps the switch from moving this PC again, and Initia Bard starts. To move again:
  `InitiaBard.exe --migrate-to-lore` (clears the marker).
- **Everywhere:** set `LORE_MIGRATE` back to anything but `on` (or delete it). PCs not yet moved stay put; moved PCs
  keep Lore until someone goes back on that PC.
- **Code:** revert the PR. Old `InitiaBard.exe` builds still work after a move because the old folder name is a junction.

## The switch

Repository variable `LORE_MIGRATE` on TheTechPunk/initia-bard (Settings › Secrets and variables › Actions ›
Variables). `on` = the next release's `version.json` says `"migrate": true`. Off/absent = `false`. It is read when a
release is built, so after changing it, run the Release workflow once (Actions › Release › Run workflow on main).

### What merging does (switch off)

- Installed copies update to a new `InitiaBard.exe` build within the hour: same name, folder, behaviour. The only
  differences are the code paths above, which stay idle while `migrate` is false.
- `Lore.exe` appears in the release next to it; nothing downloads it.
- Ears 1.6.1 and the Stream Deck plugin 1.0.1 learn to look in `Lore\` first (they find nothing there and carry on).

Respect the house rule: no Bard release from Friday noon ET until the game ends.

## Tests

- `tests/MigrationTests.cs`, run by `tests/run.cmd` in the Release workflow on Windows after both builds (real
  directory junctions, a scratch registry key `HKCU\Software\LoreMigrationTest`, never the real Run key), and by
  `tests/run.sh` with mono elsewhere. Covers: full move with autostart on; the old path still reaching the files;
  forwarder; idempotent restart; rollback and re-move; autostart off stays off; an existing Lore folder kept aside;
  Lore.exe run by hand; a held-open file (falls back, moves next start; Windows); the DPAPI pairing key still
  decrypting after the move (Windows); both release programs carrying the assembly names the updaters check.
- `ears` and `streamdeck` node tests cover the new `local-api.json` lookup.
- Initia: `test/bard.test.mjs` covers the relayed Lore fields and `?file=Lore.exe` (initia PR 174, merged).

### On the Director's PC, before flipping the switch (5 minutes, after Friday's game)

1. Merge the PR; let Initia Bard update itself (tray › Check for updates).
2. Quit Initia Bard, then run `InitiaBard.exe --migrate-to-lore` from its folder. Within seconds the tray icon
   becomes Lore and says so.
3. Check: tray status connected; a music cue plays in Pocket Bard; Stream Deck keys light up; Lore › Listening shows
   the ears online; `%LOCALAPPDATA%\Lore\lore.log` has "Migration: Moved ..."; Task Manager › Startup lists Lore.
4. Happy: set `LORE_MIGRATE=on` (only matters for other PCs). Not happy: tray › Go back to Initia Bard.

## Still to do at switch time (not in this PR)

- **Initia's wording:** about 150 "Initia Bard" strings in 36 files (music pages, pairing, errors, presence cards,
  Codex mod). Proposed wording there: "the Lore app", since "Lore" alone in Initia means the assistant. Done as one
  sweep when the switch flips, so the names change together.
- **Pairing page download link** (`public/js/bardpair.js`) → `Lore.exe`.
- **Release title and notes** → "Lore 2.1.N".
- **Icons:** Lore currently uses the Bard Die tray icons; W5 (the floating face) brings Lore's own.
- **Stream Deck "not linked" key text** still says "Initia Bard"; reinstalling the plugin is manual anyway.
- **Repository name** stays `initia-bard`: renaming it would change the release URL every old copy uses.
