// The Lore Local API's commands (LocalApi.cs, LOCAL_API.md): the face's right-click menu, the tray and the ears use
// them. (Its first client, the Stream Deck plugin, was deleted 2026-12-16.) Off until the face starts it or the
// Director ticks "Lore Local API" in the tray menu. Keeps the state the keys show and runs their commands:
//   talk.tap  -> Lore's ears open a command window (they're a client of the same API)
//   pb.next / pb.prev / combat.toggle -> POST /bard/deck; Initia queues a silent music cue and we poll at once
//   mark.tap  -> POST /bard/lore/mark (queued on this PC when Initia can't take it) + a 3 s spoken-note window
//   undo.last -> POST /bard/lore/undo-last
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

partial class BardApp {
  LocalApi api;
  readonly System.Windows.Forms.Timer deckTimer = new System.Windows.Forms.Timer { Interval = 1000 };
  readonly ToolStripMenuItem deckItem = new ToolStripMenuItem("Lore Local API");
  string lastDeck; DateTime lastMarksCheck = DateTime.MinValue; bool marksChecking, marksFlushing;
  // From Lore's ears: what he's doing, and since when (each state has a time limit in case the "done" never comes).
  string earsFace; DateTime earsFaceAt; bool? earsRec, earsPaused;
  // From Initia's poll answer: deck {combat, rec, paused, error}; null until the first one.
  Dictionary<string, object> serverDeck;
  int marksCount; bool cueRunning; DateTime pbPendingUntil = DateTime.MinValue, pbStuckAt = DateTime.MinValue;
  public static string MarksFile { get { return Path.Combine(Setup.Home, "marks-pending.json"); } }

  void AddDeckMenu(ToolStrip menu) {
    deckItem.Checked = settings.localApi;
    deckItem.ToolTipText = "Keeps the Lore Local API on even with the face off (the face turns it on for itself).";
    deckItem.Click += delegate {
      settings = Setup.Load(); settings.localApi = !settings.localApi; Setup.Save(settings);
      deckItem.Checked = settings.localApi;
      if (settings.localApi) StartDeck(); else StopDeck();
    };
    menu.Items.Add(deckItem);
    deckTimer.Tick += delegate { PushDeck(); CheckMarks(); };
  }

  void StartDeck() {
    if (api != null && api.Running) return;
    try {
      api = new LocalApi(SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext()) { Log = Log, Snapshot = DeckState, OnCommand = DeckCommand, OnEars = OnEarsState };
      api.Start();
      lastDeck = null; deckTimer.Start();
    } catch (Exception e) { Log("Stream Deck keys: couldn't start (" + e.Message + ")."); Reports.Add("local-api-start-failed", e); api = null; }
  }
  void StopDeck() { deckTimer.Stop(); if (api != null) api.Stop(); api = null; serverDeck = null; }
  bool DeckOn { get { return api != null && api.Running; } }

  // ---- state ----
  bool Online { get { return initia != null && failures == 0 && lastProblem == null; } }
  bool PbStuck { get { return (DateTime.Now - pbStuckAt).TotalMinutes < 2; } }
  Dictionary<string, object> Combat() { return serverDeck != null && serverDeck.ContainsKey("combat") ? serverDeck["combat"] as Dictionary<string, object> : null; }
  bool CombatActive { get { var c = Combat(); return c != null && Equals(c.ContainsKey("active") ? c["active"] : null, true); } }
  bool ServerFlag(string k) { return serverDeck != null && Equals(serverDeck.ContainsKey(k) ? serverDeck[k] : null, true); }

  // Lore's ears' state, unless it has run past its limit (a lost "done").
  string EarsFace() {
    if (earsFace == null || api == null || !api.EarsConnected) return null;
    double s = (DateTime.Now - earsFaceAt).TotalSeconds;
    // Listening holds while the Director is still talking (a long order), up to 45 s.
    bool talkingNow = earsTalking == true && (DateTime.Now - earsTalkingAt).TotalSeconds < 30;
    if (earsFace == "listening" && (s < 10 || talkingNow && s < 45) || earsFace == "thinking" && s < 30 || earsFace == "speaking" && s < 90) return earsFace;
    return null;
  }
  public string Face() {
    var ef = EarsFace();
    if (ef != null) return ef;
    if (!Online || PbStuck || ServerFlag("error")) return "error";
    if (CombatActive) return "combat";
    if (earsPaused == true || (earsPaused == null && ServerFlag("paused"))) return "muted";
    return "ready";
  }
  string PbStatus() {
    if (now == null || !now.running) return "closed";
    if (cueRunning || DateTime.Now < pbPendingUntil) return "switching";
    if (PbStuck) return "stuck";
    return "ok";
  }
  Dictionary<string, object> DeckState() {
    var c = Combat();
    bool rec = earsRec ?? ServerFlag("rec");
    return Initia.D("t", "state",
      "lore", Initia.D("face", Face(), "rec", rec, "talking", earsTalking == true && (DateTime.Now - earsTalkingAt).TotalSeconds < 30),
      "pb", Initia.D("scene", now != null && now.running ? now.scene : null, "state", now != null && now.running && now.state != null ? now.state.ToLowerInvariant() : "off", "status", PbStatus()),
      "combat", Initia.D("active", CombatActive, "round", c != null && c.ContainsKey("round") ? c["round"] : null, "malice", c != null && c.ContainsKey("malice") ? c["malice"] : null),
      "marks", Initia.D("count", marksCount + PendingMarks().Count),
      "online", Online);
  }
  // Sends the state when it changed (called every second, and straight after anything that changes it).
  void PushDeck() {
    if (!DeckOn) return;
    var s = DeckState();
    var json = new JavaScriptSerializer().Serialize(s);
    if (json == lastDeck) return;
    lastDeck = json; api.Broadcast(s);
  }
  // From Tick: Initia's poll answer.
  void OnPollDeck(Dictionary<string, object> r) {
    if (!DeckOn) return;
    serverDeck = r.ContainsKey("deck") ? r["deck"] as Dictionary<string, object> : null;
    var _ = FlushMarks();
  }

  void OnEarsState(Dictionary<string, object> m, LocalApi.Client c) {
    if (m == null) { PushDeck(); return; }
    string f = Initia.S(m, "face");
    if (f != null) { earsFace = f == "ready" ? null : f; earsFaceAt = DateTime.Now; }
    if (m.ContainsKey("rec")) earsRec = Equals(m["rec"], true);
    if (m.ContainsKey("paused")) earsPaused = Equals(m["paused"], true);
    // For Lore's face (Face.cs): the Director is talking (remarks wait), and what the ears have heard so far.
    if (m.ContainsKey("talking")) { earsTalking = Equals(m["talking"], true); earsTalkingAt = DateTime.Now; }
    if (m.ContainsKey("heard")) earsHeard = Initia.S(m, "heard");
    PushDeck(); RefreshTrayFace();
  }

  // ---- commands ----
  static Dictionary<string, object> Ok(object result = null) { var d = Initia.D("ok", true); if (result != null) d["result"] = result; return d; }
  static Dictionary<string, object> Fail(string error) { return Initia.D("ok", false, "error", error); }
  static long Ms() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }

  async Task<Dictionary<string, object>> DeckCommand(string cmd, Dictionary<string, object> args, LocalApi.Client from) {
    if (initia == null) return Fail(Brand.Name + " isn't set up yet.");
    Log("Stream Deck: " + cmd + " (" + from.name + ")");
    try {
      switch (cmd) {
        case "talk.tap": return TalkTap();
        case "pb.next": case "pb.prev": return await Music(cmd);
        case "combat.toggle": return await CombatToggle();
        case "mark.tap": return await MarkTap();
        case "undo.last": return await UndoLast();
        case "pause.toggle": return await PauseToggle();
        default: return Fail("Unknown command: " + cmd);
      }
    } catch (InitiaException e) {
      if (e.Status == 404 || e.Status == 501) return Fail("Initia doesn't know that key yet (update pending).");
      return Fail(e.Message);
    } finally { PushDeck(); }
  }

  Dictionary<string, object> TalkTap() {
    if (EarsFace() == "listening") { api.SendToEars(Initia.D("t", "ears", "cmd", "cancel")); earsFace = null; return Ok(Initia.D("cancelled", true)); }
    if (!api.SendToEars(Initia.D("t", "ears", "cmd", "talk", "ms", 8000))) return Fail("Lore's ears aren't running.");
    earsFace = "listening"; earsFaceAt = DateTime.Now; // the ears confirm (or correct) in a moment
    return Ok();
  }

  async Task<Dictionary<string, object>> Music(string cmd) {
    if (now == null || !now.running) return Fail("Pocket Bard is not open.");
    pbPendingUntil = DateTime.Now.AddSeconds(15); PushDeck();
    Dictionary<string, object> r;
    try { r = await initia.Deck(Initia.D("cmd", cmd, "at", Ms())); }
    catch { pbPendingUntil = DateTime.MinValue; throw; }
    if (Initia.S(r, "error") != null || !Equals(r.ContainsKey("ok") ? r["ok"] : null, true)) { pbPendingUntil = DateTime.MinValue; return Fail(Initia.S(r, "error") ?? "Nothing else to switch to."); }
    PollSoon();
    return Ok(Initia.D("scene", Initia.S(r, "scene"), "state", Initia.S(r, "state")));
  }

  async Task<Dictionary<string, object>> CombatToggle() {
    var r = await initia.Deck(Initia.D("cmd", "combat.toggle", "at", Ms()));
    if (Initia.S(r, "error") != null) return Fail(Initia.S(r, "error"));
    var c = r.ContainsKey("combat") ? r["combat"] as Dictionary<string, object> : null;
    if (c != null) { if (serverDeck == null) serverDeck = new Dictionary<string, object>(); serverDeck["combat"] = c; }
    PollSoon();
    return Ok(Initia.D("state", Initia.S(r, "state")));
  }

  // Mute Lore: off the record (no recording, no Hey Lore) until pressed again.
  internal bool LorePaused { get { return earsPaused == true || (earsPaused == null && ServerFlag("paused")); } }
  async Task<Dictionary<string, object>> PauseToggle() {
    bool on = !LorePaused;
    var r = await initia.LorePause(on);
    if (!Equals(r.ContainsKey("ok") ? r["ok"] : null, true)) return Fail(Initia.S(r, "error") ?? "Initia said no.");
    earsPaused = Equals(r.ContainsKey("paused") ? r["paused"] : null, true);
    return Ok(Initia.D("paused", earsPaused));
  }

  async Task<Dictionary<string, object>> MarkTap() {
    long at = Ms();
    // The note window opens first: the Director may already be talking.
    if (api != null && api.EarsConnected) api.SendToEars(Initia.D("t", "ears", "cmd", "note", "ms", 3000, "at", at));
    Dictionary<string, object> r = null; string why = null;
    try { r = await initia.LoreMark(Initia.D("at", at)); }
    catch (InitiaException e) { why = e.Status == 404 ? "Initia's marks aren't there yet" : e.Message; }
    if (r != null && Equals(r.ContainsKey("ok") ? r["ok"] : null, true)) {
      int n; if (int.TryParse(Initia.S(r, "count"), out n)) marksCount = n; else marksCount++;
      if (api != null && api.EarsConnected) api.SendToEars(Initia.D("t", "ears", "cmd", "note.id", "at", at, "markId", Initia.S(r, "id")));
      return Ok(Initia.D("id", Initia.S(r, "id"), "count", marksCount + PendingMarks().Count));
    }
    // Initia's notes are off or out of reach: keep the mark here and send it later.
    if (why == null) why = Initia.S(r, "error") ?? "Initia's notes are off";
    var list = PendingMarks(); list.Add(at); SavePendingMarks(list);
    Log("Mark kept on this PC (" + why + ").");
    return Ok(Initia.D("queued", true, "note", why, "count", marksCount + list.Count));
  }

  async Task<Dictionary<string, object>> UndoLast() {
    var r = await initia.UndoLast();
    if (!Equals(r.ContainsKey("ok") ? r["ok"] : null, true)) return Fail(Initia.S(r, "error") ?? "Nothing to undo.");
    PollSoon();
    return Ok(Initia.D("answer", Initia.S(r, "answer"), "kind", Initia.S(r, "kind")));
  }

  // A cue is waiting in Initia: poll now instead of in up to 2 s.
  void PollSoon() { var t = new System.Windows.Forms.Timer { Interval = 150 }; t.Tick += async delegate { t.Stop(); t.Dispose(); await Tick(); }; t.Start(); }

  // ---- marks kept on this PC ----
  static List<long> PendingMarks() {
    try { if (File.Exists(MarksFile)) return new JavaScriptSerializer().Deserialize<List<long>>(File.ReadAllText(MarksFile)) ?? new List<long>(); } catch { }
    return new List<long>();
  }
  static void SavePendingMarks(List<long> list) {
    try { if (list.Count == 0) File.Delete(MarksFile); else File.WriteAllText(MarksFile, new JavaScriptSerializer().Serialize(list)); } catch { }
  }
  async Task FlushMarks() {
    if (marksFlushing || initia == null) return;
    var list = PendingMarks();
    if (list.Count == 0) return;
    marksFlushing = true;
    try {
      while (list.Count > 0) {
        var r = await initia.LoreMark(Initia.D("at", list[0]));
        if (!Equals(r.ContainsKey("ok") ? r["ok"] : null, true)) break; // still off: try on a later poll
        int n; if (int.TryParse(Initia.S(r, "count"), out n)) marksCount = n; else marksCount++;
        list.RemoveAt(0); SavePendingMarks(list);
        Log("Sent a mark kept on this PC.");
      }
    } catch { } finally { marksFlushing = false; }
  }
  async void CheckMarks() {
    if (!DeckOn || initia == null || marksChecking || (DateTime.Now - lastMarksCheck).TotalSeconds < 15) return;
    marksChecking = true; lastMarksCheck = DateTime.Now;
    try { var r = await initia.LoreMarks(); int n; if (int.TryParse(Initia.S(r, "count"), out n)) marksCount = n; PushDeck(); }
    catch { } finally { marksChecking = false; }
  }
}
