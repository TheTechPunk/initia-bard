# Lore Desktop

**Names (Director, 2026-12-03).** The app is **Lore Desktop** (`Lore.exe`, .NET 8, release `lore-desktop-latest`).
**Initia Bard** is the name of Lore's Pocket Bard music component ("Initia Bard, powered by Lore").

**Lore Desktop 1.0 is retired (Director, 2026-12-12).** The original `InitiaBard.exe` (.NET Framework) is no longer
built or released; its last release, `initia-bard-latest`, is left frozen. Lore Desktop takes over 1.0's settings
and pairing (the shared `%LOCALAPPDATA%\InitiaBard` folder) and removes an old 1.0 install it finds: its program
folder, shortcuts, Settings › Apps entry and Start with Windows.

## Initia Bard (the music component)

Lore Desktop plays [Initia](https://app.initia-ds.com)'s music cues in Pocket Bard: the cockpit's Music buttons,
Lore's scene rotation, and anything Lore proposes that you Apply. It's only useful with an Initia account, since it
pairs with Initia before it does anything.

- **One file**, `Lore.exe`: self-contained (.NET 8 inside), no admin rights. Settings stay in
  `%LOCALAPPDATA%\InitiaBard`.
- **Safe by design.** It presses Pocket Bard's own buttons by name through the Java Access Bridge. It sends no
  keyboard or mouse input and never reads or changes the foreground window, so it can't touch another app. It
  works with Pocket Bard minimized.
- **Limits.** Intensity stays manual. Scenes must be downloaded in Pocket Bard.

## Download

**[Lore.exe](https://github.com/TheTechPunk/initia-bard/releases/download/lore-desktop-latest/Lore.exe)** (always the
newest build). Every change on `main` rebuilds it (`.github/workflows/release.yml`). To build it yourself:
`dotnet publish desktop/LoreDesktop.csproj -c Release` on Windows.

It isn't code-signed, so the first time you run it Windows may show "Windows protected your PC". Choose
**More info › Run anyway**.

## Install

The first time it runs, it offers to install itself for your Windows user (no admin rights):

- into `%LOCALAPPDATA%\Programs\Lore Desktop`, where it keeps updating itself,
- a **Start menu** shortcut (and, if ticked, a desktop one) called **Lore Desktop**,
- **Start with Windows**, pointing at the installed copy,
- **Lore's face** on,
- an entry in **Settings › Apps** to uninstall it (or right-click the tray icon › **Uninstall...**). Uninstalling
  keeps your settings and pairing in `%LOCALAPPDATA%\InitiaBard` unless you tick "also delete".

**Not now** runs the downloaded copy where it is; right-click the tray icon › **Install on this PC...** any time.
Once it's installed, any other copy you start just starts the installed one, after updating it if it's newer.
`Lore.exe --here` runs a copy in place anyway (testing). Scripted: `--install --quiet`,
`--uninstall --quiet [--remove-data]`.

## Updates

Lore Desktop updates itself. A minute after it starts and every hour (or right-click › **Check for updates**) it
reads the `lore-desktop-latest` release. A newer build is downloaded and checked against the release's
`version.json` (size and SHA-256) and must really be Lore Desktop. Then the app waits for any music cue to finish,
swaps the exe in place and restarts, and the tray says "Updated to 2.0.N". Lore's ears (`LoreEars.zip`) come from
the same release. If anything fails, the current copy keeps running and the log says why. If GitHub can't be
reached, it asks Initia for the same release instead (`/bard/update`). A copy you build yourself is build 0, so the
next release replaces it.

## Set up a computer (about 1 minute)

Run `Lore.exe`. Setup opens on the first run, or later by double-clicking the tray icon:

1. **Pocket Bard**: open it.
2. **Java Access Bridge**: press *Turn on*. This sets the bridge for your Windows user only and copies the bridge
   file from Pocket Bard's own Java folder. Then restart Pocket Bard once and press *Check*. *Turn off* undoes
   the bridge setting.
3. **Reach Initia**: press *Check*. If it says Cloudflare blocked it, the Bypass rule above is missing.
4. **Pair**: press *Get code*. In Initia, go to **Settings › Music**, type the code and press **Pair**.
5. Tick **Start with Windows**, then press **Done**.

The tray icon (Lore's d20 with a music note) is green when it's connected, amber when Pocket Bard is closed, red when something's wrong (hover
over it for the reason), and grey when it isn't set up. Right-click it for quick commands:
- **Open chat** (Lore's chat window; Initia's Lore page if the face is off), **Ask or note...** (Ctrl+Space),
  **Undo Lore's last action** (Ctrl+Alt+Z)
- **Next track**, **Combat music**, **Pause music cues**, **Mark this moment**, **Mute Lore (off the record)**
- **Open Lore dashboard**
- **Settings** › Pocket Bard check and re-scan, Setup..., Start with Windows, Lore's face, Stream Deck keys, Lore's
  mic, Lore's music device, logs, Export / Import config, Install / Uninstall (moving to the Config tab once it's final)
- Check for updates (shows the running version), Quit

## Lore's face

On when you install (or right-click the tray icon › **Lore's face**). A 48 px Lore face appears in the bottom-right corner, on top of
everything (Codex must be *borderless windowed*, not exclusive fullscreen), hidden from screen sharing, and
click-through everywhere except the face and whatever it is showing.

- **Ctrl+Space** anywhere: the quick bar. Type and press Enter to ask Lore; **Tab** switches to Note, which goes into
  tonight's session notes with its time. Esc closes it. Either way Codex gets the keyboard back.
- **Ctrl+Alt+Z** anywhere: undo Lore's last action (needs Initia › Lore › Memory › Lore desktop › Undo).
- **Click** the face: the chat window, the same conversation as your Discord DMs with Lore. **Drag** it to move it.
- **Right-click**: talk (tap), mark this moment, switch up the track, pre-flight check, hide for 30 minutes, open Lore.
- The face shows Lore ready, listening, thinking, speaking, in trouble, muted, or the red crosshair in combat. Answers
  to "Hey Lore" and hero commands appear next to it; combat advice only while Codex is in front; nothing pops up
  while you're talking. 15 minutes before a game it runs a pre-flight check with one-click fixes.

The pages come from Initia (`/bard/desktop/`), so most changes don't need a new Initia Bard. It uses the WebView2
runtime that ships with Windows 10 and 11. Turning the face on also starts the local API for that run, because
Lore's ears tell the face what he's doing through it.

## Portraits from Lore

When the Director presses **Save** on a portrait draft in Initia's Lore chat, Initia Bard picks it up on its next check
(within a couple of seconds) and copies it into the Portraits folder as `<Folder>\<Name>.png`. Filen syncs it from there.
It never overwrites a file: if `Josiah.png` exists, the new one is `Josiah-2.png`. The folder defaults to
`D:\Draw Steel\Portraits`; to change it, edit `"portraitsDir"` in `%LOCALAPPDATA%\InitiaBard\settings.json` and restart the app.
This works even while Pocket Bard is closed or cues are paused.

## Error reports

When something fails (a Pocket Bard switch, an update, a library scan, a crash, or Initia unreachable for a while),
Initia Bard queues a short report in `%LOCALAPPDATA%\InitiaBard\errors-pending.json` and sends it after the next
successful check-in. Lore reads them and tells you what to do. A report holds the error message, the app and
Windows versions and what Pocket Bard was playing, never the device key or your files.

## Claude's hands (the cloud test computer only)

On the cloud test computer, and only there, right-click › Settings › **Let Claude drive this computer (test box
only)**. Lore Desktop then takes jobs from Claude threads through Initia (`/bard/hands/*`, initia `src/hands.js`):
screenshots, clicks, typing, keys, PowerShell, reading and writing files, listing and focusing windows. That lets
Claude test the Codex and mods with no Claude app prompts. It is off by default (`hands.json`), asks before it turns
on, and logs every job. **Never tick it on your own PC.** Claude's side: `tools/hands.sh` in the initia repo.
Screenshots need an unlocked, connected desktop (a console session, not a disconnected Remote Desktop).

## Remove a computer

Go to Initia › Settings › Music › **Remove**. That computer stops at once, and pairing it again gives it a new key.

## For the Initia admin

Initia's `/bard/*` endpoints sit outside Cloudflare Access through one Access application: hostname
`app.initia-ds.com`, path `bard/*`, policy Action **Bypass**, Include **Everyone**. The Worker answers them only
for paired computers and limits each address (pairing starts, checks, pings and wrong keys). Delete that Access
application to cut every computer off at once.

## Files

| File | What it does |
| --- | --- |
| `App.cs` | Tray icon, the cue loop (every 2 s) and the Setup window |
| `Push.cs` | The push link: a WebSocket to Initia's `/bard/push` that runs the cue loop the moment a cue is queued (the 2 s loop stays as the fallback) |
| `PocketBard.cs` | Reading and switching Pocket Bard; the library catalog |
| `PbBridge.cs` | Java Access Bridge calls (click actions only) |
| `Initia.cs` | `/bard/*` calls with this computer's key |
| `icon/` | The Bard Die icon: one `.ico` per tray state (16-256 px), embedded by `desktop/LoreDesktop.csproj`. Redraw with `build_bard_icon.py` → `node render.js` → `pack_ico.py` |
| `Setup.cs` | Bridge on/off, the DLL copy, settings (key encrypted with DPAPI), Start with Windows |
| `Updater.cs` | Auto-update: check, download, verify, swap the exe, restart |
| `Reports.cs` | Error reports to Initia for Lore (queued on disk while offline; no keys, tokens or file contents) |
| `LocalApi.cs`, `Deck.cs` | Stream Deck keys: the Lore Local API on 127.0.0.1 ([LOCAL_API.md](LOCAL_API.md)) and the commands behind each key |
| `streamdeck/` | The Initia Lore Stream Deck plugin (Node, Elgato SDK); released as `InitiaLore.streamDeckPlugin` |

## Stream Deck keys

Four live keys for the bottom row of a Stream Deck: **Lore** (tap, then speak; shows his face and turns to Trouble
when something breaks), **Pocket Bard** (scene, music state and status; press = switch up the track silently,
hold 1 s = back), **Combat** (Start; in a fight round and Malice, press ends it) and **Mark** (bookmark this minute;
keep talking within 3 s for a spoken note).

1. Right-click the Initia Bard tray icon and tick **Stream Deck keys** (off until you do).
2. Download **[InitiaLore.streamDeckPlugin](https://github.com/TheTechPunk/initia-bard/releases/download/lore-desktop-latest/InitiaLore.streamDeckPlugin)**
   and double-click it. The Stream Deck app installs it.
3. In the Stream Deck app, open the **Initia Lore** group on the right and drag Lore, Pocket Bard, Combat and Mark
   onto the keys you want.

The plugin talks only to Initia Bard on this PC ([LOCAL_API.md](LOCAL_API.md)) and holds no keys. A key that says
"Initia Bard not linked" means the tick in step 1 is off or Initia Bard isn't running. Tap to talk listens through
your Discord track for now, so your Discord mic must be on. Mark and undo need the Lore desktop flags on in Initia
(Lore > Memory > Lore desktop); until then marks wait on this PC and go up later.

## Lore at the table (recording the voice channel)

Lore Desktop also runs **Lore's ears**, the recorder behind Initia's "Lore at the table". It downloads
`LoreEars.zip` from the `lore-desktop-latest` release (checked against `version.json`), unpacks it to
`%LOCALAPPDATA%\InitiaBard\ears` and keeps it running hidden. It idles until the Director presses **Start listening**
(Initia's Lore page › Listening, or `/lore listen` in Discord), then joins the voice channel the Director is in and
sends each burst of speech to Initia as a short clip. Only people who opted in (`/lore consent`) are recorded.

- It holds no Discord token. Lore's own Discord connection, inside Initia, asks Discord to join and passes the
  short-lived voice pass along.
- Clips that can't be uploaded wait in `%LOCALAPPDATA%\InitiaBard\ears-data\spool` and are retried every 30 seconds.
- **Hey Lore, heard locally:** the Director's own track also goes through an offline speech model on this PC
  (sherpa-onnx streaming Zipformer, English, shipped inside LoreEars.zip; nothing leaves the PC for it). It hears the
  end of a sentence about half a second after the Director stops, so a "Hey Lore, ..." clip is sent right then with
  its words, and Initia acts without waiting for the cloud transcript. Nobody else's audio goes through it. If the
  model is missing, the log says "Local listening off" and everything works as before.
- **Hey Lore in two steps (ears 1.5.0):** say "Hey Lore", pause, and a short rising beep (made on this PC) says Lore
  is ready; then give the order. The clip stays open up to 8 seconds for it. When the order ends, "Processing." plays
  from this PC too, once Initia has sent that line once this run. "Hey Lore, <order>" in one breath still works.
- Its log: tray menu › **Open Lore's ears log**.
- Source: [`ears/`](ears) (Node, `@discordjs/voice` with Discord's end-to-end voice encryption).

### Lore hears your own mic (local listening, ears 1.7.0, off by default)

Tray menu › **Lore's mic (local listening)** › **Lore hears my mic**. While Lore records a session, Initia Bard records
the Director's PC mic ([`Mic.cs`](Mic.cs), plain waveIn, 48 kHz mono) into a private named pipe (only this Windows
user can open it) and the ears ([`ears/mic.mjs`](ears/mic.mjs)) hear "Hey Lore" there instead of on the Discord track:

- A tiny offline keyword spotter (sherpa-onnx KWS, ~5 MB, no key) listens for "Hey Lore" on every word, next to the
  same streaming recognizer as before. Tonight's campaign names come from Initia as hotwords for that recognizer.
- "Hey Lore" and the Stream Deck Lore key work with Discord muted. Plain table talk is put on the record only when
  Discord also heard you (mute and push-to-talk still mean off the record), unless **Record me even while Discord has
  me muted** is ticked.
- **Ready beep in my headset only** plays the "I'm listening" chirp on the chosen **Headset**, not in the channel.
  Lore's spoken lines ("Processing.", answers) still go to the voice channel.
- **Keep a copy of my track on this PC** (on by default once the mic is on): every clip that goes to Initia is also
  saved in `%LOCALAPPDATA%\InitiaBard\ears-data\mic-backup\<session>\`, kept 30 days.
- If the mic stops (unplugged, Windows' mic privacy switch, Initia Bard restarting), the ears go back to the Discord
  track by themselves within a couple of seconds.

### Lore's music in the voice channel

Lore can play Pocket Bard into the voice channel himself, so no Kenku FM or second bot. Point Pocket Bard's output at
a virtual audio cable (for example VB-Audio's "CABLE Input"); Initia Bard records the other end ("CABLE Output") with
plain Windows waveIn ([`Audio.cs`](Audio.cs)) and pipes it to the ears, which play it on the same voice connection
they record on. Turn it on, set the volume and pick the device on Initia's **Lore › Listening** page.
- It ducks under voices: while anyone talks, the music drops to about half and comes back after they stop.
- Lore never hears his own music: Discord doesn't send a bot its own audio, and the ears drop Lore's id anyway.
- Lore needs **Speak** in the voice channel.

### Lore's voice

Lore can speak in the voice channel: a greeting, a short "heard you" when the Director says "Hey Lore", and reading an
approved recap. Initia makes the audio (ElevenLabs, with its robot filter) and the ears fetch it as a WAV from
`/bard/ears/say` and play it on the same player as the music ([`ears/speech.mjs`](ears/speech.mjs)). The music dips to
about a third while he talks. Lore's own voice never reaches the transcript, the same way his music doesn't.
