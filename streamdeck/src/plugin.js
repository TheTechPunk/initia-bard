// Initia Lore: the Director's four Stream Deck keys (the Lore desktop app plan, W2).
//   Lore         tap to talk (Lore lets go himself when you stop); shows his face, doubles as the error light
//   Pocket Bard  scene, explore/combat strip, status dot; press = switch up the track (silent), hold 1 s = back
//   Combat       Start combat; in a fight shows round and Malice, press ends it
//   Mark         tap = bookmark this minute; keep talking within 3 s and it becomes a spoken note
// Everything goes through Initia Bard on this PC (src/link.js); the plugin holds no keys or secrets.
import streamDeck, { SingletonAction } from "@elgato/streamdeck";
import { Link, HoldKey } from "./link.js";
import { loreKey, pbKey, combatKey, markKey, dataUrl } from "./keys.js";

const log = streamDeck.logger.createScope("initia-lore");
const ANIMATED = new Set(["listening", "thinking", "speaking"]);
let state = null, frame = 0, pbPendingUntil = 0, notingUntil = 0;

class Key extends SingletonAction {
  constructor(manifestId, draw) { super(); this.manifestId = manifestId; this.draw = draw; }
  render() { const img = dataUrl(this.draw()); for (const a of this.actions) a.setImage(img).catch(() => {}); }
  onWillAppear(ev) { ev.action.setImage(dataUrl(this.draw())).catch(() => {}); }
  // Bard's answer to a press: a tick, or the alert triangle (and the reason in the plugin log).
  async run(ev, cmd) {
    const r = await link.command(cmd);
    if (r.ok) { if (cmd !== "talk.tap") ev.action.showOk().catch(() => {}); }
    else { log.warn(`${cmd}: ${r.error}`); ev.action.showAlert().catch(() => {}); }
    return r;
  }
}

class LoreKey extends Key {
  constructor() { super("com.initia.lore.talk", () => loreKey(state, { frame })); }
  async onKeyDown(ev) { await this.run(ev, "talk.tap"); }
}

class PocketBardKey extends Key {
  constructor() {
    super("com.initia.lore.pocketbard", () => pbKey(state, { pending: Date.now() < pbPendingUntil }));
    this.holds = new Map();
  }
  hold(ev) {
    let h = this.holds.get(ev.action.id);
    if (!h) {
      h = new HoldKey({ holdMs: 1000, onTap: (e) => this.music(e, "pb.next"), onHold: (e) => this.music(e, "pb.prev") });
      this.holds.set(ev.action.id, h);
    }
    return h;
  }
  async music(ev, cmd) {
    pbPendingUntil = Date.now() + 8000; this.render();
    const r = await this.run(ev, cmd);
    if (!r.ok) pbPendingUntil = 0;
    this.render();
  }
  onKeyDown(ev) { this.hold(ev).keyDown(ev); }
  onKeyUp(ev) { this.hold(ev).keyUp(ev); }
}

class CombatKey extends Key {
  constructor() { super("com.initia.lore.combat", () => combatKey(state)); }
  async onKeyDown(ev) { await this.run(ev, "combat.toggle"); }
}

class MarkKey extends Key {
  constructor() { super("com.initia.lore.mark", () => markKey(state, { noting: Date.now() < notingUntil })); }
  async onKeyDown(ev) {
    notingUntil = Date.now() + 3000; this.render();
    setTimeout(() => this.render(), 3100);
    const r = await this.run(ev, "mark.tap");
    if (r.ok && r.result?.queued) log.info(`mark kept on the PC: ${r.result.note || ""}`);
  }
}

const keys = [new LoreKey(), new PocketBardKey(), new CombatKey(), new MarkKey()];
const renderAll = () => keys.forEach((k) => k.render());
const link = new Link({
  log: (m) => log.info(m),
  onState: (s) => {
    // Bard reports the switch done (or failed): the amber "switching" is over.
    if (s?.pb?.status && s.pb.status !== "switching" && state?.pb?.status === "switching") pbPendingUntil = 0;
    state = s; renderAll();
  },
});

// Lore's face moves while he listens, thinks or speaks (five frames a second, only on that key).
setInterval(() => {
  if (!state || !ANIMATED.has(state.lore?.face)) return;
  frame = (frame + 1) % 1000;
  keys[0].render();
}, 200);
// Time-outs on the keys' own states (switching, the note window).
setInterval(() => { if (pbPendingUntil && Date.now() > pbPendingUntil) { pbPendingUntil = 0; keys[1].render(); } }, 1000);

for (const k of keys) streamDeck.actions.registerAction(k);
streamDeck.connect();
link.start();
