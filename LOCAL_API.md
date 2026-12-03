# Lore Local API v1

A websocket on this PC that Initia Bard (later the Lore desktop app) serves to local clients: the Stream Deck
plugin (`streamdeck/`), Lore's ears (`ears/deck.mjs`) and, later, the face. Nothing here leaves the PC; Initia Bard
does the talking to Initia over its paired connection, and clients never see the device key.

**Off by default.** Turn it on from the tray: right-click Initia Bard > **Stream Deck keys**. While it is off there
is no listener and no `local-api.json`.

## Finding and joining it

When on, Initia Bard writes `%LOCALAPPDATA%\InitiaBard\local-api.json`:

```json
{ "v": 1, "port": 47615, "token": "<64 hex chars>", "pid": 1234, "bard": "2.1.130" }
```

- It listens on `127.0.0.1` only. Port 47615 if free, otherwise the next free one up to 47634.
- The token is new every time the API starts. Read the file again after a failed connect.
- Connect to `ws://127.0.0.1:<port>/?token=<token>`. A wrong or missing token gets HTTP 401 and no upgrade.
- Text frames only, one JSON object per frame, at most 64 KB.

## Messages

### Client to Bard

| Message | Meaning |
|---|---|
| `{"t":"hello","client":"streamdeck","v":1}` | Optional. Names the client in Bard's log. `client` is `streamdeck`, `ears`, `face` or anything short. |
| `{"t":"cmd","id":"k1","cmd":"pb.next"}` | Run a command (table below). `id` is any short string; the `ack` echoes it. |
| `{"t":"ears","face":"listening","rec":true}` | Lore's ears only: what Lore is doing right now (see `lore.face`). Either field may be left out. |
| `{"t":"ears","talking":true}` | Lore's ears only: the Director started (`true`) or stopped (`false`, after 300 ms of quiet) talking, on whichever track Lore hears them (local mic or Discord). For the face, which holds its remarks while they talk. |
| `{"t":"ears","heard":"switch to"}` | Lore's ears only (optional, for the face): the words heard so far in an open command window. |
| `{"t":"ping"}` | Bard answers `{"t":"pong"}`. |

### Bard to client

| Message | Meaning |
|---|---|
| `{"t":"welcome","v":1,"bard":"2.1.130"}` | Sent once, right after connecting. |
| `{"t":"state", ...}` | The whole state (below). Sent after `welcome` and again whenever anything in it changes. |
| `{"t":"ack","id":"k1","ok":true}` | A command finished. On failure: `"ok":false,"error":"Pocket Bard is not open."` (one short sentence, safe to show). |
| `{"t":"ears","cmd":"talk","ms":8000}` | Sent to `ears` clients only: open a command window now (tap to talk). |
| `{"t":"ears","cmd":"note","ms":3000}` | Sent to `ears` clients only: if the Director keeps talking within `ms`, that sentence is a spoken note. |
| `{"t":"ears","cmd":"cancel"}` | Sent to `ears` clients only: close an open window (a second tap on the Lore key). |

### State

```json
{
  "t": "state",
  "lore":   { "face": "ready", "rec": false, "talking": false },
  "pb":     { "scene": "Tavern", "state": "explore", "status": "ok" },
  "combat": { "active": false, "round": null, "malice": null },
  "marks":  { "count": 0 },
  "online": true
}
```

- `lore.face`: `ready | listening | thinking | speaking | error | combat | muted`.
  `listening` (a command window is open), `thinking` (an order went to Initia), `speaking` (Lore is talking in the
  voice channel) come from the ears. `error` = Initia Bard can't reach Initia, Pocket Bard's last switch failed, or a
  Lore error is waiting in Initia. `combat` = Codex is in a fight. `muted` = recording is paused (off the record).
- `lore.rec`: Lore is in the voice channel and recording.
- `lore.talking`: the ears say the Director is talking right now (false after 30 s without news).
- `pb.scene`: Pocket Bard's scene, or `null`. `pb.state`: `explore | combat | victory | off`.
  `pb.status`: `ok | switching | closed | stuck` (closed = Pocket Bard isn't open; stuck = the last switch failed).
- `combat`: from Codex's live report (`round`, `malice` are numbers or `null`).
- `marks.count`: marks taken in tonight's session.
- `online`: Initia Bard reached Initia on its last poll.

Clients must ignore fields they don't know; later versions only add fields.

## Commands

| `cmd` | What it does |
|---|---|
| `talk.tap` | Tap to talk. Lore's ears play the ready beep and treat the Director's next sentence (within 8 s) as a "Hey Lore" order. A second tap while listening cancels. With "Lore hears my mic" ticked in Initia Bard's tray (W4, `Mic.cs`, `ears/mic.mjs`) the order is heard on the PC's own mic, so it works with Discord muted; otherwise it uses the Director's Discord track, so their Discord mic must be on. |
| `pb.next` | Switch up the track, silently: another approved scene for the music state that's on (the same pick as "Hey Lore, switch up the track"), with no spoken line and no chat message. |
| `pb.prev` | Back to the scene that played before this one. |
| `combat.toggle` | Not in a fight: Combat music. In a fight: Victory music (Explore follows on its own, as when Codex ends a fight). It does not start or end initiative in Codex itself. |
| `mark.tap` | Bookmark this minute of the session in Initia's LIVE notes, and open a 3 s note window on the ears. A mark that can't reach Initia waits on this PC and is sent later. |
| `undo.last` | Undo Lore's last action (the same as Ctrl+Alt+Z). The ack has `"result":{"answer":"Undone: 5 damage to Bomb."}`. |

## Initia side

Bard holds the paired device key and makes every call; clients never talk to Initia.

- `pb.next`, `pb.prev`, `combat.toggle`: `POST /bard/deck {"cmd": "...", "at": <ms>}` (initia `src/deck.js`). Initia
  queues a music cue with `source: "deck"` (no spoken line, no chat message) and Bard plays it on an immediate poll.
- `mark.tap`: `POST /bard/lore/mark {at}` (W6). A spoken note after it goes up as the Director's normal clip with
  header `X-Local-Note: <markId>`, and Initia files the transcript as a VOICE note in place of that mark.
- `undo.last`: `POST /bard/lore/undo-last {}` (W6); the ack carries its `answer` as `result.answer`.
- `marks.count`: `GET /bard/lore/marks` (W6), every 15 s while the API is on and right after a mark.
- Bard's `/bard/poll` sends `"deck": true` while the API is on, and Initia's answer then carries
  `deck: { combat: {active, round, malice}, rec, paused, error }`.
- W6 routes answer `{ok:false, off:"notes"|"undo"}` while their Initia flag is off; Bard acks `ok:false` with that
  error and keeps marks queued on the PC until they go through.
