// Pocket Bard, read and switched through the Java Access Bridge (PbBridge.cs). Port of tools/pb-helper/pb-helper.ps1,
// whose flows were verified with Pocket Bard 3.2.4.
//
// SAFETY: on the Director's PCs the only action is the bridge's own "click" on a control found by its exact role and
// name. No keyboard or mouse input is ever sent and the foreground window is never read or changed, so nothing can
// land in another app.
// REAL INPUT, the cloud box only (the Director, 2026-12-16: "move everything to PB control via clicks on the VM ... I
// want Lore to succeed at literally everything a human could do in PB"): where Claude's hands are on (hands.json,
// "test box only"), Pocket Bard is put at a fixed place in front and every press is a real mouse click at the
// control's on-screen centre from the same accessibility map (role, name, bounds), never a guessed pixel. That reaches
// what the bridge can't press (the Intensity slider, tiles, a search box that refuses the bridge's text). Each action
// still checks the result in the tree (state buttons, title, Pause/Play, slider value).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

public class PbNow {
  public bool running; public string scene; public string state; public bool? playing;
  public int? intensity; // Pocket Bard's Intensity slider, 0-100 (set only with real input, on the cloud box)
  public Dictionary<string, object> ToJson() {
    var d = new Dictionary<string, object>();
    d["running"] = running; d["scene"] = scene; d["state"] = state; d["playing"] = playing; d["intensity"] = intensity;
    return d;
  }
}

public class PbItem { public string name; public string group; public List<string> tags = new List<string>(); }

public static class PocketBard {
  public static readonly string[] States = { "Off", "Explore", "Combat", "Victory" };
  public static List<string> SceneList = new List<string>();
  public static Action<string> Log = delegate { };

  // Pocket Bard's main window, or 0 when it isn't open.
  public static long Window() {
    foreach (var p in Process.GetProcessesByName("Pocket Bard")) {
      try { if (p.MainWindowHandle != IntPtr.Zero) return p.MainWindowHandle.ToInt64(); } catch { }
    }
    return 0;
  }
  public static string InstallFolder() {
    foreach (var p in Process.GetProcessesByName("Pocket Bard")) {
      try { return System.IO.Path.GetDirectoryName(p.MainModule.FileName); } catch { }
    }
    return null;
  }

  static void Walk(long hwnd) { var err = PbBridge.Walk(hwnd); if (err != null) throw new Exception(err); }
  // Only the top of the scene page: title, Pause, the four mood buttons and the Intensity slider (about a third of the
  // tree). Other pages have no slider, so they are read whole.
  static void WalkTop(long hwnd) { var err = PbBridge.Walk(hwnd, n => n.Role == "slider"); if (err != null) throw new Exception(err); }
  // Between looks while waiting for Pocket Bard to react. Real clicks on the cloud box are answered fast.
  static int LookMs { get { return RealInput ? 60 : 250; } }

  // How far a change has got, for the cockpit (App.cs sends it to Initia): switching, queued (Pocket Bard is
  // waiting for the beat), live (the music asked for is what plays), ambience.
  public static Action<string> Stage = delegate { };
  // A newer order is waiting (Push.cs): the slow last part of this one, the ambience rows, gives way to it.
  public static volatile bool NewerWaiting;
  public static bool Interrupted;
  public static long LiveMs = -1; static Stopwatch cueClock; static readonly List<string> laps = new List<string>(); static long lapAt;
  static void Lap(string what) { if (cueClock == null) return; long t = cueClock.ElapsedMilliseconds; laps.Add(what + " " + (t - lapAt)); lapAt = t; }
  static void Live() { if (LiveMs < 0 && cueClock != null) LiveMs = cueClock.ElapsedMilliseconds; Stage("live"); }
  static PbNode Find(Func<PbNode, bool> pred) { return PbBridge.Nodes.FirstOrDefault(pred); }
  static PbNode Key(string key) { return Find(n => n.Key == key); }
  static bool On(PbNode n) { return n != null && (n.Value == "1" || n.Value == "1.0"); }

  // Views, as the bridge shows them:
  //   scene view: Music radios Off/Explore/Combat/Victory (selected = value 1); the title label sits just before Pause.
  //   library:    scene tiles are labels with [click, Scene options]; the now-playing bar is a label with one child
  //               and only [click]; with nothing playing it reads "Select a scene".
  static bool SceneView() { return Key("radio button|Explore") != null; }
  static string SceneTitle() {
    var btn = Find(n => n.Role == "push button" && (n.Name == "Pause" || n.Name == "Play"));
    if (btn != null && btn.Index > 0) { var t = PbBridge.Nodes[btn.Index - 1]; if (t.Role == "label") return t.Name; }
    return null;
  }
  static PbNode NowPlayingBar() { return Find(n => n.Role == "label" && n.Children == 1 && n.Actions == "click"); }
  static List<PbNode> Tiles() {
    var t = PbBridge.Nodes.Where(n => n.Role == "label" && n.Has("Scene options")).ToList();
    if (t.Count > 0) return t;
    // Newer Pocket Bard library (CARDINAL, 15 Dec 2026: Type / Free / Status filters, no Scenes tab): items may not
    // carry "Scene options". Anything named, clickable and below the filter row counts as an item for scrolling.
    var filter = PbBridge.Nodes.Where(n => n.Role == "check box" && n.H > 0).ToList();
    int below = filter.Count > 0 ? filter.Max(n => n.Y + n.H) : 0;
    var bar = NowPlayingBar();
    return PbBridge.Nodes.Where(n => !string.IsNullOrEmpty(n.Name) && n.Actions != "" && n.H > 0 && n.Y >= below
      && n.Role != "check box" && n.Role != "page tab" && n.Role != "text" && n.Role != "push button" && (bar == null || n.Index != bar.Index)).ToList();
  }
  // One full dump of Pocket Bard's tree per run when a scene can't be found, so the next fix is built on facts.
  static bool treeDumped;
  static void DumpTree(string why) {
    if (treeDumped) return; treeDumped = true;
    var lines = PbBridge.Nodes.Take(250).Select(n => n.Depth + "|" + n.Role + "|" + n.Name + "|" + n.Actions + "|" + n.States + "|" + n.X + "," + n.Y + "," + n.W + "x" + n.H + "|c" + n.Children).ToList();
    for (int i = 0; i < lines.Count; i += 15) Log("Tree (" + why + ") " + i + ": " + string.Join(" ; ", lines.Skip(i).Take(15)));
  }

  // The slider that follows the "Intensity" label on the scene screen (JAB value 0.0-100.0, verified 2026-12-01).
  static int? LastIntensity;
  static int? ReadIntensity() {
    var all = PbBridge.Nodes;
    for (int i = 0; i < all.Count; i++) {
      if (all[i].Role != "label" || all[i].Name != "Intensity") continue;
      for (int j = i + 1; j < all.Count && j <= i + 4; j++) {
        if (all[j].Role != "slider") continue;
        double v;
        if (double.TryParse((all[j].Value ?? "").Replace(",", "."), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) return (int)Math.Round(Math.Max(0, Math.Min(100, v)));
        return null;
      }
    }
    return null;
  }

  public static PbNow Read(long hwnd) {
    var now = new PbNow();
    if (hwnd == 0) return now;
    now.running = true;
    Walk(hwnd);
    if (SceneView()) {
      now.scene = SceneTitle();
      foreach (var s in States) if (On(Key("radio button|" + s))) now.state = s;
      if (Key("push button|Pause") != null) now.playing = !Silent(); else if (Key("push button|Play") != null) now.playing = false;
      var i = ReadIntensity(); if (i != null) LastIntensity = i;
    } else {
      var bar = NowPlayingBar();
      if (bar != null) now.scene = bar.Name;
    }
    now.intensity = LastIntensity; // the slider is only on the scene screen: keep the last value seen
    var tiles = Tiles();
    if (tiles.Count > 0) {
      foreach (var t in tiles) if (!SceneList.Contains(t.Name)) SceneList.Add(t.Name);
      SceneList.Sort(StringComparer.OrdinalIgnoreCase);
    }
    return now;
  }

  // Press a control, then wait (pumping bridge messages) until `until` is true or 4 s pass.
  static void Press(PbNode node, string what, long hwnd, Func<bool> until, bool top = false) {
    if (node == null) throw new Exception("Not found in Pocket Bard: " + what);
    if (!PbBridge.Click(node.Index)) throw new Exception("Pocket Bard refused the click on " + what);
    var end = DateTime.Now.AddSeconds(4);
    do { PbBridge.Pump(LookMs); if (top) WalkTop(hwnd); else Walk(hwnd); if (until == null || until()) return; } while (DateTime.Now < end);
    throw new Exception("Pocket Bard did not respond to " + what);
  }
  // Pages slide in: a real click aimed while one is still moving lands beside the control. Wait until it stays put.
  static void Settle(long hwnd, Func<PbNode> what, bool top) {
    if (!RealInput) return;
    int lastY = int.MinValue; var end = DateTime.Now.AddSeconds(1.5);
    while (DateTime.Now < end) {
      var n = what(); int y = n == null || n.W <= 0 ? int.MinValue : n.Y;
      if (y != int.MinValue && y == lastY) return;
      lastY = y; PbBridge.Pump(40); if (top) WalkTop(hwnd); else Walk(hwnd);
    }
  }

  // The scene page's Back button (the down arrow, top left: the first unnamed push button). A click can land while
  // Pocket Bard is still settling from the last change (a variation menu closing, an ambience level, Play) and only
  // flash the page, so it re-finds the button and tries again, three times in all (Director's report, 3 Dec 2026).
  static void Back(long hwnd) {
    string diag = null;
    for (int attempt = 1; attempt <= 3; attempt++) {
      Walk(hwnd);
      if (!SceneView()) return;
      var buttons = PbBridge.Nodes.Where(n => n.Role == "push button" && string.IsNullOrEmpty(n.Name) && n.Has("click")).ToList();
      var b = buttons.FirstOrDefault();
      diag = buttons.Count + " unnamed buttons";
      if (b == null) { PbBridge.Pump(500); continue; }
      if (!PbBridge.Click(b.Index)) { PbBridge.Pump(500); continue; }
      var end = DateTime.Now.AddSeconds(3);
      do { PbBridge.Pump(LookMs); Walk(hwnd); if (!SceneView()) return; } while (DateTime.Now < end);
      PbBridge.Pump(400 * attempt);
    }
    throw new Exception("Pocket Bard did not respond to the Back button after 3 tries (" + diag + ")");
  }

  // The library list is windowed: a tile below the fold isn't in the tree, and the filter chips scroll away with it.
  // 1. If the chip row isn't on screen, the library is scrolled: Discover then Library brings it back to the top.
  // 2. Tick the scene's own tags from the last library scan (exact chip names), rarest first, up to two (chips AND,
  //    so two narrow the list to a handful). The caller unticks them after the click.
  // No more ticking every chip in turn (the Director watched it "futz around the filters", 3 Dec 2026).
  static List<string> RevealTile(string scene, long hwnd) {
    if (Chips().Count == 0) {
      var disc = Key("page tab|Discover"); var lib = Key("page tab|Library");
      if (disc != null && lib != null) {
        try { Press(disc, "the Discover tab", hwnd, () => Key("page tab|Discover") != null && Key("page tab|Discover").States.Contains("selected")); } catch { }
        lib = Key("page tab|Library");
        if (lib != null) try { Press(lib, "the Library tab", hwnd, () => Tiles().Count > 0); } catch { }
        var tab = Key("page tab|Scenes");
        if (tab != null && !tab.States.Contains("selected")) try { Press(tab, "the Scenes tab", hwnd, () => Tiles().Count > 0); } catch { }
        if (Tiles().Any(t => t.Name == scene)) return new List<string>();
      }
    }
    var on = new List<string>();
    foreach (var tag in SceneTags(scene)) {
      if (Key("check box|" + tag) == null) continue;
      try { ToggleChip(tag, hwnd); on.Add(tag); } catch { continue; }
      if (Tiles().Any(t => t.Name == scene)) return on;
      if (on.Count >= 2) break;
    }
    ClearChips(hwnd);
    if (!searchBroken && SearchFor(scene, hwnd)) return new List<string>();
    if (SearchFailed) searchBroken = true; // the bridge can't type into this Pocket Bard: skip search until restart
    if (ScrollTo(scene, hwnd)) return new List<string>();
    return null;
  }

  // Search wouldn't help (its box refused the text on CARDINAL, 15 Dec 2026, and Night Sky, City and Mountains all
  // "weren't downloaded"): scroll the library list a step at a time and pick the tile once it's on screen.
  // Down to the end, then back up to the top, so a list left scrolled halfway still gets covered.
  public static bool Scrolled;
  // A failed search can leave Pocket Bard on its search page (no library tiles), and a scene page has none either:
  // Back out of a scene, then Discover -> Library -> Scenes puts the library grid on screen at the top.
  static void LibraryGrid(long hwnd) {
    Walk(hwnd);
    if (Tiles().Count > 0) return;
    if (SceneView()) try { Back(hwnd); } catch { }
    // A failed search leaves the Search page up, where the side tabs report no size and pressing them does nothing:
    // its back arrow returns to the library (box, bridge only, 18 Dec 2026: 'Derelict Station' failed exactly like CARDINAL).
    try { LeaveSearch(hwnd); } catch { }
    if (Tiles().Count > 0) return;
    var disc = Key("page tab|Discover");
    if (disc != null) try { Press(disc, "the Discover tab", hwnd, () => { var d = Key("page tab|Discover"); return d != null && d.States.Contains("selected"); }); } catch { }
    var lib = Key("page tab|Library");
    if (lib != null) try { Press(lib, "the Library tab", hwnd, () => Key("page tab|Scenes") != null || Tiles().Count > 0); } catch { }
    var tab = Key("page tab|Scenes");
    if (tab != null && !tab.States.Contains("selected")) try { Press(tab, "the Scenes tab", hwnd, () => Tiles().Count > 0); } catch { }
    var end = DateTime.Now.AddSeconds(2);
    while (Tiles().Count == 0 && DateTime.Now < end) { PbBridge.Pump(250); Walk(hwnd); }
    if (Tiles().Count == 0) Log("Scroll: still no tiles; screen shows: " + string.Join(" ; ", PbBridge.Nodes.Where(n => n.Has("click") || n.Role == "page tab" || n.Role == "text").Take(30).Select(n => n.Role + "|" + n.Name + "|" + n.Actions + "|" + n.States)));
  }
  static bool ScrollTo(string scene, long hwnd) {
    Scrolled = true;
    LibraryGrid(hwnd);
    foreach (int dir in new[] { 1, -1 }) {
      string last = null; int same = 0;
      for (int step = 0; step < 60; step++) {
        var tiles = Tiles();
        if (tiles.Any(t => t.Name == scene)) { Log("Scroll: found '" + scene + "' after " + step + " steps"); return true; }
        if (tiles.Count == 0) {
          // Right after a wheel step the list can be mid-recompose and show no tiles for a moment: wait for them.
          var until = DateTime.Now.AddSeconds(2.5);
          while (tiles.Count == 0 && DateTime.Now < until) { PbBridge.Pump(250); Walk(hwnd); tiles = Tiles(); }
          if (tiles.Count == 0) { Log("Scroll: no tiles on screen (step " + step + ", " + (dir > 0 ? "down" : "up") + "); screen shows: " + string.Join(" ; ", PbBridge.Nodes.Where(n => n.Has("click") || n.Role == "page tab").Take(25).Select(n => n.Role + "|" + n.Name + "|" + n.States))); return false; }
          if (tiles.Any(t => t.Name == scene)) { Log("Scroll: found '" + scene + "' after " + step + " steps"); return true; }
        }
        string names = string.Join("|", tiles.Select(t => t.Name));
        if (names == last) { if (++same >= 2) break; } else same = 0;
        last = names;
        int x0 = tiles.Min(t => t.X), x1 = tiles.Max(t => t.X + t.W), y0 = tiles.Min(t => t.Y), y1 = tiles.Max(t => t.Y + t.H);
        if (x1 <= x0 || y1 <= y0) { Log("Scroll: tiles have no screen bounds"); return false; }
        if (!PbBridge.Wheel(hwnd, (x0 + x1) / 2, (y0 + y1) / 2, 3 * dir)) { Log("Scroll: Pocket Bard's window refused the wheel"); return false; }
        PbBridge.Pump(350); Walk(hwnd);
      }
    }
    Log("Scroll: '" + scene + "' never showed in the library list");
    return false;
  }

  // Last resort (the Director approved it, 3 Dec 2026): Pocket Bard's search (the magnifier, top right). The exact
  // scene name goes into the search field through the bridge; true when a clickable item with that exact name shows.
  // Logs what the search shows the first time, since this path hasn't been seen working yet.
  static bool searchLogged;
  // Prefer a field the bridge calls editable: a plain "text" node can be a read-only label, and filling that fails.
  static PbNode SearchField() { return Find(n => (n.Role == "text" || n.Role == "edit") && (n.States ?? "").Contains("editable")) ?? Find(n => n.Role == "text" || n.Role == "edit"); }
  public static bool SearchFailed; static bool searchBroken;
  static PbNode SearchHit(string scene) { return Find(n => n.Name == scene && n.Has("click") && n.Role != "check box" && n.Role != "page tab"); }
  static bool SearchFor(string scene, long hwnd) {
    var btn = Key("push button|Search");
    if (btn == null && SearchField() == null) return false;
    try { if (SearchField() == null) Press(btn, "Search", hwnd, () => SearchField() != null); } catch (Exception e) { Log("Search: no text field after the magnifier (" + e.Message + ")"); return false; }
    var f = SearchField();
    if ((f == null || !(f.States ?? "").Contains("editable")) && btn != null) {
      try { Press(btn, "Search", hwnd, () => SearchField() != null && (SearchField().States ?? "").Contains("editable")); } catch { }
      f = SearchField();
    }
    bool filled = f != null && PbBridge.SetText(f.Index, scene);
    if (!filled && f != null && f.Has("click")) {
      // The bridge's text call can refuse an unfocused field: click it (inside Pocket Bard only; no OS focus change) and retry.
      PbBridge.Click(f.Index); PbBridge.Pump(400); Walk(hwnd); f = SearchField();
      filled = f != null && PbBridge.SetText(f.Index, scene);
      if (filled) Log("Search: filled after clicking the field");
    }
    if (!filled) {
      SearchFailed = true;
      Log("Search: couldn't fill the search field (" + (f == null ? "none found" : f.Role + " '" + f.Name + "' states=" + f.States + " actions=" + f.Actions) + ")");
      return false;
    }
    var end = DateTime.Now.AddSeconds(4);
    do { PbBridge.Pump(300); Walk(hwnd); if (SearchHit(scene) != null) break; } while (DateTime.Now < end);
    if (!searchLogged) { searchLogged = true; Log("Search shows: " + string.Join(" ; ", PbBridge.Nodes.Where(n => n.Has("click") || n.Role == "text" || n.Role == "edit").Take(40).Select(n => n.Role + "|" + n.Name + "|" + n.Actions))); }
    return SearchHit(scene) != null;
  }

  // The scene's Pocket Bard tags from pb-catalog.json (Re-scan), rarest across the library first.
  // Tags Initia sent with the cue (its library catalogue), used when this PC has no saved scan.
  public static List<string> CueTags;
  static List<string> SceneTags(string scene) {
    var saved = SavedTags(scene);
    return saved.Count > 0 ? saved : (CueTags ?? new List<string>());
  }
  static List<string> SavedTags(string scene) {
    try {
      var file = System.IO.Path.Combine(Setup.Home, "pb-catalog.json");
      if (!System.IO.File.Exists(file)) return new List<string>();
      var c = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }.Deserialize<Dictionary<string, object>>(System.IO.File.ReadAllText(file));
      var scenes = (c["scenes"] as System.Collections.ArrayList ?? new System.Collections.ArrayList()).OfType<Dictionary<string, object>>().ToList();
      Func<Dictionary<string, object>, List<string>> tagsOf = d => d.ContainsKey("tags") && d["tags"] is System.Collections.ArrayList ? ((System.Collections.ArrayList)d["tags"]).OfType<string>().ToList() : new List<string>();
      var me = scenes.FirstOrDefault(d => Convert.ToString(d.ContainsKey("name") ? d["name"] : null) == scene);
      if (me == null) return new List<string>();
      var count = new Dictionary<string, int>();
      foreach (var d in scenes) foreach (var t in tagsOf(d)) count[t] = (count.ContainsKey(t) ? count[t] : 0) + 1;
      return tagsOf(me).OrderBy(t => count.ContainsKey(t) ? count[t] : 0).ToList();
    } catch { return new List<string>(); }
  }

  // Switch scene and/or music state, and optionally the scene's Variation and its ambience levels.
  // ambience: name -> level 0-3 (0 = off); listed rows are set, every other ambience row on screen is turned off.
  // Throws with a readable reason on failure; returns a note about rows it couldn't reach (or null).
  public static string LastNote;
  public static PbNow Switch(string scene, string state) { return Switch(scene, state, null, null); }
  public static PbNow Switch(string scene, string state, string variation, Dictionary<string, int> ambience) {
    long hw = Window();
    if (hw == 0) throw new Exception("Pocket Bard is not open");
    Arm(hw);
    cueClock = Stopwatch.StartNew(); laps.Clear(); lapAt = 0; LiveMs = -1; Interrupted = false;
    try { return SwitchCore(scene, state, variation, ambience); }
    finally { Disarm(); Log("  steps: " + string.Join(", ", laps) + " ms"); cueClock = null; }
  }

  // The quick way to a scene (the cloud box, Dec 28 2026): Pocket Bard's own search lists the scene with a "Play scene"
  // button that starts it and opens its page in one press. Hunting for the tile took 6 to 14 seconds, most of it
  // scrolling the library a step at a time. False when anything looks different: the library way still follows.
  static PbNode EditField() { return Find(n => n.Role == "text" && n.W > 0 && (n.States ?? "").Contains("editable")); }
  static PbNode PlayButtonFor(string scene) {
    var all = PbBridge.Nodes;
    for (int i = 0; i < all.Count; i++) {
      if (all[i].Role != "label" || all[i].Name != scene || !all[i].Has("Scene options")) continue;
      for (int j = i + 1; j < all.Count && j <= i + 3 && all[j].Depth > all[i].Depth; j++) if (all[j].Name == "Play scene" && all[j].W > 0) return all[j];
    }
    return null;
  }
  static bool QuickScene(string scene, long hwnd) {
    if (SceneView()) Back(hwnd);
    // Right after Back the page under the scene isn't there yet: neither the search box nor its button shows for a moment
    // (box, 28 Dec 2026: every second scene change fell through to the library and failed).
    Func<PbNode> button = () => { var b = Key("push button|Search"); return b != null && b.W > 0 ? b : null; };
    var ready = DateTime.Now.AddSeconds(3);
    while (EditField() == null && button() == null && DateTime.Now < ready) { PbBridge.Pump(LookMs); Walk(hwnd); }
    if (EditField() == null) {
      var btn = button();
      if (btn == null) { Log("Quick scene: no search on this page"); return false; }
      Press(btn, "Search", hwnd, () => EditField() != null);
    }
    Settle(hwnd, EditField, false);
    Lap("search page");
    if (PlayButtonFor(scene) == null) {
      if (EditField() == null || !PbBridge.SetText(EditField().Index, scene)) return false;
      var end = DateTime.Now.AddSeconds(3);
      do { PbBridge.Pump(LookMs); Walk(hwnd); } while (PlayButtonFor(scene) == null && DateTime.Now < end);
    }
    if (PlayButtonFor(scene) == null) { Log("Quick scene: '" + scene + "' has no Play button in Pocket Bard's search"); return false; }
    Settle(hwnd, () => PlayButtonFor(scene), false);
    Lap("found");
    Stage("switching");
    Press(PlayButtonFor(scene), "Play scene for '" + scene + "'", hwnd, () => SceneView() && SceneTitle() == scene, true);
    Lap("scene page");
    return true;
  }
  static PbNow SwitchCore(string scene, string state, string variation, Dictionary<string, int> ambience) {
    LastNote = null; SearchFailed = false; Scrolled = false;
    long hwnd = Window();
    if (hwnd == 0) throw new Exception("Pocket Bard is not open");
    Walk(hwnd);
    Stage("switching");
    bool newScene = !string.IsNullOrEmpty(scene) && !(SceneView() && SceneTitle() == scene);
    if (newScene && !SceneView()) {
      // It's the scene already on, with another page in front: open its page instead of starting it over.
      var on = NowPlayingBar();
      if (on != null && on.Name == scene) { Press(on, "the now-playing bar", hwnd, () => SceneView() && SceneTitle() == scene); newScene = false; }
    }
    bool fresh = newScene, quick = false;
    if (newScene && RealInput) {
      // Twice before the library: that way is slow, and a page caught mid-slide is the usual reason.
      for (int attempt = 1; attempt <= 2 && !quick; attempt++) {
        try { quick = QuickScene(scene, hwnd); } catch (Exception e) { Log("Quick scene: " + e.Message); }
        if (!quick) { Walk(hwnd); if (SceneView() && SceneTitle() == scene) break; }
      }
    }
    if (newScene && !quick && !(SceneView() && SceneTitle() == scene)) {
      if (SceneView()) Back(hwnd);
      LeaveSearch(hwnd);
      var lib = Key("page tab|Library");
      if (lib != null && !lib.States.Contains("selected")) Press(lib, "the Library tab", hwnd, () => Tiles().Count > 0);
      var tab = Key("page tab|Scenes");
      if (tab != null && !tab.States.Contains("selected") && !Tiles().Any(t => t.Name == scene)) Press(tab, "the Scenes tab", hwnd, () => Tiles().Count > 0);
      ClearChips(hwnd);
      // A search left from the last switch would filter the library: empty it first.
      var sf = SearchField();
      if (sf != null && PbBridge.SetText(sf.Index, "")) { PbBridge.Pump(600); Walk(hwnd); }
      var tile = Tiles().FirstOrDefault(t => t.Name == scene);
      var chips = tile == null ? RevealTile(scene, hwnd) : null;
      if (chips != null) tile = Tiles().FirstOrDefault(t => t.Name == scene) ?? SearchHit(scene);
      if (tile == null) { Walk(hwnd); tile = Find(n => n.Name == scene && n.Actions != "" && n.Role != "check box" && n.Role != "page tab" && n.Index != (NowPlayingBar() ?? new PbNode { Index = -1 }).Index); }
      if (tile == null) {
        DumpTree("no '" + scene + "'");
        if (SearchFailed || searchBroken) throw new Exception("Couldn't find '" + scene + "' in Pocket Bard: its search box wouldn't take text and scrolling the library didn't show the tile. If it's downloaded, open it in Pocket Bard by hand once.");
        throw new Exception("Scene '" + scene + "' isn't in Pocket Bard's library (searched and scrolled). Download it in Pocket Bard first.");
      }
      tile = InView(tile, scene, hwnd);
      Press(tile, "the '" + scene + "' tile", hwnd, () => { var b = NowPlayingBar(); return (b != null && b.Name == scene) || (SceneView() && SceneTitle() == scene) || DetailPage(scene); });
      // A real click on a tile (the cloud box) opens the scene's details page (Preview / Play, the ambiences it adds);
      // the bridge's click action plays it straight away. Press that page's Play.
      if (DetailPage(scene)) Press(Key("push button|Play"), "Play on the '" + scene + "' page", hwnd, () => { var b = NowPlayingBar(); return (b != null && b.Name == scene) || (SceneView() && SceneTitle() == scene); });
      if (chips != null && !SceneView()) ClearChips(hwnd);
      if (!SceneView()) Press(NowPlayingBar(), "the now-playing bar", hwnd, () => SceneView() && SceneTitle() == scene);
      if (ChipsOn.Count > 0) {
        // The chips are still on in the library behind the scene page: go back, untick them, and come back.
        Back(hwnd);
        ClearChips(hwnd);
        Press(NowPlayingBar(), "the now-playing bar", hwnd, () => SceneView() && SceneTitle() == scene);
      }
    }
    if (!string.IsNullOrEmpty(state)) {
      state = new[] { "Off", "Explore", "Combat", "Victory" }.FirstOrDefault(n => string.Equals(n, state.Trim(), StringComparison.OrdinalIgnoreCase)) ?? state;
      if (!SceneView()) {
        var bar = NowPlayingBar();
        if (bar == null) throw new Exception("Nothing is playing in Pocket Bard, so there is no music to set to " + state + ". Send a scene too.");
        Press(bar, "the now-playing bar", hwnd, SceneView);
      }
      // Pocket Bard can queue a mood until the music reaches a good beat: the button is renamed "Victory cue queued"
      // and only selected later. That is the click working (box, bridge only, 18 Dec 2026: Enemy Base / Victory).
      string st = state;
      Func<PbNode> mood = () => Key("radio button|" + st) ?? Find(n => n.Role == "radio button" && n.Name != null && n.Name.StartsWith(st + " ", StringComparison.OrdinalIgnoreCase) && n.W > 0);
      if (fresh) Settle(hwnd, mood, true);
      Func<bool> moodSet = () => { var m = mood(); return m != null && (On(m) || m.Name != st); };
      // A paused scene greys its mood buttons out and a real click on one does nothing (box pass, 17 Dec 2026): play first.
      if (!moodSet() && Key("push button|Play") != null) Press(Key("push button|Play"), "Play", hwnd, () => Key("push button|Pause") != null);
      // Right after a scene change a mood click can land while Pocket Bard is still settling and be dropped: press again.
      for (int attempt = 1; !moodSet(); attempt++) {
        try { Press(mood(), "the " + state + " button", hwnd, moodSet, true); }
        catch { if (attempt >= 3) throw; PbBridge.Pump(500 * attempt); Walk(hwnd); }
      }
      // Queued for the beat: it isn't playing yet, so don't say so.
      if (!On(mood())) {
        Stage("queued");
        var end = DateTime.Now.AddSeconds(12);
        while (!On(mood()) && DateTime.Now < end && !NewerWaiting) { PbBridge.Pump(LookMs); WalkTop(hwnd); }
        if (!On(mood()) && !NewerWaiting) LastNote = "Pocket Bard has " + state + " queued and hadn't started it after 12 s";
      }
      Lap("track");
    }
    if (!string.IsNullOrEmpty(scene) || !string.IsNullOrEmpty(state)) {
      // A cue means "play this": a paused scene starts (Pocket Bard keeps a tile paused if it was paused before).
      if (!SceneView()) { var bar = NowPlayingBar(); if (bar != null) Press(bar, "the now-playing bar", hwnd, SceneView); }
      var play = Key("push button|Play");
      if (play != null) Press(play, "Play", hwnd, () => Key("push button|Pause") != null);
      if (LastNote == null) Live();
    }
    if (fresh) Levels.Clear(); // a scene comes up with its own ambience, whatever it had before
    if (!string.IsNullOrEmpty(variation) || ambience != null) {
      Stage("ambience");
      string scn = SceneView() ? SceneTitle() : NowPlayingBar() != null ? NowPlayingBar().Name : null;
      // The levels Lore set last on this scene are still there: nothing to scroll through (2 s saved on every track change).
      bool same = string.IsNullOrEmpty(variation) && scn != null && LevelsOf == scn && ambience.All(a => Levels.ContainsKey(a.Key) && Levels[a.Key] == a.Value);
      if (!same) {
        if (LevelsOf != scn) Levels.Clear();
        LevelsOf = scn;
        Walk(hwnd); // the waits above read only the top of the page: the Variation list and the rows are below it
        string n = SetSound(hwnd, variation, ambience);
        if (n != null) LastNote = LastNote == null ? n : LastNote + "; " + n;
      }
      if (LiveMs < 0) Live();
      Lap("ambience");
    }
    return Read(hwnd);
  }
  // The ambience levels Lore left on the scene that's playing (row -> 0-3).
  static readonly Dictionary<string, int> Levels = new Dictionary<string, int>(); static string LevelsOf;

  // The scene page's sound bed (Variation) and ambience rows. Ambience rows are labels with three radio children
  // named I, II, III right after them (value 1 = that level is on; clicking the active level turns it off).
  // Rows below the window's edge aren't in the tree: those are skipped and named in the returned note.
  // A point inside the scene page's scrolling body: just under the Ambiences tab (or the state buttons), kept above the
  // bottom edge of what's on screen. Bridge (logical) screen pixels; null if nothing has bounds.
  static int[] ScenePoint() {
    var vis = PbBridge.Nodes.Where(n => n.W > 0 && n.H > 0).ToList();
    if (vis.Count == 0) return null;
    int bottom = vis.Max(n => n.Y + n.H);
    var anchor = Find(n => n.Role == "page tab" && n.Name == "Ambiences" && n.W > 0) ?? Find(n => n.Key == "radio button|Explore" && n.W > 0);
    int x = anchor != null ? anchor.X + anchor.W / 2 : vis.Min(n => n.X) + (vis.Max(n => n.X + n.W) - vis.Min(n => n.X)) / 2;
    int y = anchor != null ? anchor.Y + anchor.H + 60 : bottom - 80;
    if (y > bottom - 20) y = bottom - 20;
    return new[] { x, y };
  }
  static string SetSound(long hwnd, string variation, Dictionary<string, int> ambience) {
    if (!SceneView()) {
      var bar = NowPlayingBar();
      if (bar == null) throw new Exception("No scene is open in Pocket Bard, so there's no ambience to set");
      Press(bar, "the now-playing bar", hwnd, SceneView);
    }
    // A paused scene greys its ambience controls out: press Play first.
    var play = Key("push button|Play");
    if (play != null) Press(play, "Play", hwnd, () => Key("push button|Pause") != null);
    var sub = Find(n => n.Role == "page tab" && n.Name == "Ambiences");
    if (sub != null && !sub.States.Contains("selected")) Press(sub, "the Ambiences tab", hwnd, () => { var t = Find(n => n.Role == "page tab" && n.Name == "Ambiences"); return t != null && t.States.Contains("selected"); });
    var notes = new List<string>();
    if (!string.IsNullOrEmpty(variation)) {
      var combo = Key("combo box|Variation");
      if (combo == null) notes.Add("this scene has no variations");
      else {
        Press(combo, "the Variation menu", hwnd, () => Find(n => n.Role == "label" && n.Name == variation && n.Has("click")) != null);
        var item = Find(n => n.Role == "label" && n.Name == variation && n.Has("click"));
        Press(item, "the '" + variation + "' variation", hwnd, () => Find(n => n.Role == "label" && n.Name == variation && n.Has("click")) == null);
      }
    }
    if (ambience != null) {
      // Rows below the window's edge aren't in the tree. On a short screen (CARDINAL: 1280x672, maximized) every row
      // can be below the fold, so set what's on screen, scroll the scene page down a step (a wheel message to Pocket
      // Bard's own window, no focus change), and repeat until nothing new shows; then scroll back to the top.
      var seen = new List<string>(); int scrolled = 0; string lastNames = null;
      for (int pass = 0; pass < 12; pass++) {
        if (NewerWaiting) { Interrupted = true; Log("Ambience: stopped for a newer order"); break; }
        var all = PbBridge.Nodes;
        var rows = new List<int>();
        for (int i = 0; i + 3 < all.Count; i++)
          if (all[i].Role == "label" && all[i].Children == 3 && all[i + 1].Role == "radio button" && all[i + 1].Name == "I") rows.Add(i);
        bool clicked = false;
        foreach (var r in rows) {
          string name = all[r].Name;
          if (seen.Contains(name)) continue;
          seen.Add(name);
          int want; if (!ambience.TryGetValue(name, out want)) want = 0;
          int have = 0; for (int k = 1; k <= 3; k++) if (On(all[r + k])) have = k;
          Levels[name] = want;
          if (want == have) continue;
          int idx = want == 0 ? r + have : r + want;   // click the active level to turn it off, or the wanted level
          string label = name + " " + (want == 0 ? "off" : new[] { "", "I", "II", "III" }[want]);
          if (!PbBridge.Click(all[idx].Index)) { notes.Add("refused: " + label); Levels.Remove(name); continue; }
          clicked = true; PbBridge.Pump(300);
        }
        if (clicked) Walk(hwnd);
        if (ambience.Count > 0 && ambience.Keys.All(seen.Contains)) break; // every row Initia named is done
        string names = string.Join("|", PbBridge.Nodes.Where(n => n.Role == "label" || n.Role == "radio button").Select(n => n.Name + "@" + n.Y));
        if (names == lastNames && pass > 0) break;   // the page didn't move: we're at the bottom
        lastNames = names;
        int[] pt = ScenePoint();
        if (pt == null || !PbBridge.Wheel(hwnd, pt[0], pt[1], 3)) { if (pass == 0) Log("Ambience: couldn't scroll the scene page"); break; }
        scrolled++; PbBridge.Pump(350); Walk(hwnd);
      }
      if (scrolled > 0) {
        int[] pt = ScenePoint();
        if (pt != null) { PbBridge.Wheel(hwnd, pt[0], pt[1], -3 * (scrolled + 1)); PbBridge.Pump(300); }
        Walk(hwnd);
        Log("Ambience: scrolled " + scrolled + " steps, reached " + seen.Count + " rows");
      }
      var missing = ambience.Where(a => a.Value > 0 && !seen.Contains(a.Key)).Select(a => a.Key).ToList();
      if (missing.Count > 0 && !Interrupted) notes.Add("not reached even after scrolling: " + string.Join(", ", missing));
    }
    return notes.Count > 0 ? string.Join("; ", notes) : null;
  }

  /* ---------------- catalog: tabs and filter chips only, never a tile or row, so nothing plays ----------------
     Pocket Bard's lists are windowed: the bridge sees only the rows on screen, and the chip row is windowed too.
     Chips AND together and expose no checked state. So each tab is read unfiltered, with every visible chip on,
     and with every pair of chips on, and the results are unioned. Every chip is clicked an even number of times
     (on, read, off), so the filters end as they started. Verified approach (catalog run 2026-12-01). */
  static List<string> Chips() { return PbBridge.Nodes.Where(n => n.Role == "check box" && n.Has("click")).Select(n => n.Name).Distinct().ToList(); }
  static List<PbItem> ReadItems(bool scenesTab) {
    var all = PbBridge.Nodes; string group = null; var items = new List<PbItem>();
    for (int i = 0; i < all.Count; i++) {
      var n = all[i];
      if (n.Role == "label" && n.Actions == "" && n.Children == 0 && !string.IsNullOrEmpty(n.Name) && n.Name != "Pocket Bard") { group = n.Name; continue; }
      if (scenesTab) { if (n.Role == "label" && n.Has("Scene options")) items.Add(new PbItem { name = n.Name, group = group }); }
      else if (n.Role == "unknown" && n.Actions == "click" && i + 1 < all.Count && all[i + 1].Role == "label" && !string.IsNullOrEmpty(all[i + 1].Name))
        items.Add(new PbItem { name = all[i + 1].Name, group = group });
    }
    return items;
  }
  static void ToggleChip(string chip, long hwnd) {
    var c = Key("check box|" + chip);
    if (c == null) throw new Exception("the " + chip + " filter is not on screen");
    if (!PbBridge.Click(c.Index)) throw new Exception("Pocket Bard refused the click on the " + chip + " filter");
    if (!ChipsOn.Remove(chip)) ChipsOn.Add(chip);
    PbBridge.Pump(1200); Walk(hwnd);
  }
  // Filter chips Initia Bard has ticked and not yet unticked (chips show no checked state, so it keeps count).
  // A switch that failed halfway can leave one on, and chips AND together, so the next switch would find the
  // library filtered down and miss its scene (Night Sky failed, then Dark Streets "wasn't in the library", 3 Dec 2026).
  static readonly HashSet<string> ChipsOn = new HashSet<string>();
  static void ClearChips(long hwnd) {
    foreach (var chip in ChipsOn.ToList()) {
      try { if (Key("check box|" + chip) != null) ToggleChip(chip, hwnd); else ChipsOn.Remove(chip); } catch { ChipsOn.Remove(chip); }
    }
  }
  static List<PbItem> ReadTab(string tabName, long hwnd, List<string> tagsOut) {
    bool scenesTab = tabName == "Scenes";
    var found = new List<PbItem>(); var byName = new Dictionary<string, PbItem>(); var pairs = new HashSet<string>();
    Action<string[]> note = on => {
      foreach (var it in ReadItems(scenesTab)) {
        PbItem e;
        if (!byName.TryGetValue(it.name, out e)) { e = new PbItem { name = it.name, group = it.group }; byName[it.name] = e; found.Add(e); }
        if (e.group == null && it.group != null) e.group = it.group;
        foreach (var t in on) if (!e.tags.Contains(t)) e.tags.Add(t);
      }
    };
    note(new string[0]);
    string bases = string.Join("|", ReadItems(scenesTab).Select(x => x.name));
    foreach (var a in Chips()) {
      try { ToggleChip(a, hwnd); } catch (Exception ex) { Log("Catalog: " + tabName + " " + a + " filter: " + ex.Message); continue; }
      if (!tagsOut.Contains(a)) tagsOut.Add(a);
      note(new[] { a });
      foreach (var b in Chips().Where(x => x != a).ToList()) {
        var key = string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a;
        if (!pairs.Add(key)) continue;
        try { ToggleChip(b, hwnd); } catch (Exception ex) { Log("Catalog: " + tabName + " " + a + "+" + b + " filter: " + ex.Message); continue; }
        if (!tagsOut.Contains(b)) tagsOut.Add(b);
        note(new[] { a, b });
        ToggleChip(b, hwnd); // a failure here would leave a filter on: let it stop the catalog
      }
      ToggleChip(a, hwnd);
    }
    if (string.Join("|", ReadItems(scenesTab).Select(x => x.name)) != bases) Log("Catalog: WARNING the " + tabName + " list differs from how it started; check Pocket Bard's filters.");
    Log("Catalog: " + tabName + " " + found.Count + " items, " + pairs.Count + " chip pairs");
    return found;
  }

  public static Dictionary<string, object> Catalog(string version) {
    long hw = Window();
    if (hw == 0) throw new Exception("Pocket Bard is not open");
    Arm(hw);
    try { return CatalogCore(version, hw); } finally { Disarm(); }
  }
  static Dictionary<string, object> CatalogCore(string version, long hwnd) {
    Walk(hwnd);
    bool wasSceneView = SceneView();
    if (wasSceneView) Back(hwnd);
    LeaveSearch(hwnd); // a quick scene change leaves the Search page behind the scene
    var lib = Key("page tab|Library");
    if (lib != null && !lib.States.Contains("selected")) Press(lib, "the Library tab", hwnd, () => Key("page tab|Scenes") != null);
    var start = Find(n => n.Role == "page tab" && (n.Name == "Scenes" || n.Name == "Ambiences" || n.Name == "One-shots") && n.States.Contains("selected"));
    string startTab = start != null ? start.Name : "Scenes";
    var outp = new Dictionary<string, object>();
    outp["version"] = version;
    var sceneTags = new List<string>(); var ignore = new List<string>();
    foreach (var tabName in new[] { "Ambiences", "One-shots", "Scenes" }) {
      var tab = Key("page tab|" + tabName);
      if (tab == null) { Log("Catalog: no " + tabName + " tab"); continue; }
      string tn = tabName;
      if (!tab.States.Contains("selected")) { Press(tab, "the " + tabName + " tab", hwnd, () => { var t = Key("page tab|" + tn); return t != null && t.States.Contains("selected"); }); PbBridge.Pump(800); Walk(hwnd); }
      var items = ReadTab(tabName, hwnd, tabName == "Scenes" ? sceneTags : ignore);
      if (tabName == "Ambiences") outp["ambiences"] = items.Select(x => x.name).ToList();
      else if (tabName == "One-shots") outp["oneShots"] = items.Select(x => x.name).ToList();
      else {
        outp["tags"] = sceneTags;
        outp["scenes"] = items.Select(x => { var d = new Dictionary<string, object>(); d["name"] = x.name; d["group"] = x.group; d["tags"] = x.tags; return d; }).ToList();
        foreach (var x in items) if (!SceneList.Contains(x.name)) SceneList.Add(x.name);
      }
    }
    if (startTab != "Scenes") { var t = Key("page tab|" + startTab); if (t != null) Press(t, "the " + startTab + " tab", hwnd, () => { var x = Key("page tab|" + startTab); return x != null && x.States.Contains("selected"); }); }
    if (wasSceneView) { var bar = NowPlayingBar(); if (bar != null) Press(bar, "the now-playing bar", hwnd, SceneView); }
    return outp;
  }

  /* ---------------- real input (the cloud box) ---------------- */
  public static bool RealInput { get { return Hands.On && !BridgeOnly; } }
  // Hands op "pb" with bridge:true: run one action with no real input, exactly as on the Director's PCs, so the box can
  // test that path too (Pocket Bard fix before the 18 Dec game).
  public static bool BridgeOnly;
  // Where Pocket Bard sits on the box's 1920x1080 screen while Lore drives it (the taskbar stays clear below).
  public const int PlaceX = 0, PlaceY = 0, PlaceW = 1600, PlaceH = 1000;
  // Real clicks only: a tile mostly under the header (top) or the now-playing bar (bottom) gets a wheel step toward the
  // middle first. The last row of the library sat under the header at the end of the list (box pass, 17 Dec 2026).
  static PbNode InView(PbNode tile, string scene, long hwnd) {
    if (!RealInput || tile == null) return tile;
    for (int i = 0; i < 4; i++) {
      var bar = NowPlayingBar();
      int barTop = bar != null && bar.W > 0 ? bar.Y : int.MaxValue;
      int dir = tile.Y < HeaderBottom ? -1 : tile.Y + tile.H > barTop ? 1 : 0;
      if (dir == 0 || tile.W <= 0) return tile;
      if (!PbBridge.Wheel(hwnd, tile.X + tile.W / 2, Math.Max(HeaderBottom + 40, Math.Min(barTop - 40, tile.Y + tile.H / 2)), dir)) return tile;
      PbBridge.Pump(350); Walk(hwnd);
      tile = Tiles().FirstOrDefault(t => t.Name == scene) ?? tile;
    }
    return tile;
  }
  // Logical y where Pocket Bard's header (title, Search, Announcements) ends over a scrolled list.
  const int HeaderBottom = 80;
  static void Arm(long hwnd) {
    if (!RealInput) { Disarm(); return; }
    var h = new IntPtr(hwnd);
    Hands.Place(h, PlaceX, PlaceY, PlaceW, PlaceH);
    PbBridge.Pump(200);
    double sc = Hands.Scale(h);
    // The bridge reports Java's logical pixels; a point outside Pocket Bard's window falls back to the bridge's action.
    PbBridge.RealClick = i => {
      var n = PbBridge.Nodes[i];
      // Click the part of the node nothing covers. The now-playing bar sits over the bottom of the library list, and the
      // header over its top once it scrolls: a tile half under the bar took the click and opened the playing scene
      // instead (box pass, 17 Dec 2026, Derelict Station). Too little showing = the bridge's own click action.
      double top = n.Y, bottom = n.Y + n.H;
      var bar = NowPlayingBar();
      bool inBar = bar != null && n.Y >= bar.Y && n.Y + n.H <= bar.Y + bar.H + 1;
      if (bar != null && bar.W > 0 && !inBar && bar.Index != n.Index && bottom > bar.Y && top < bar.Y) bottom = bar.Y;
      if (!SceneView() && top < HeaderBottom && bottom > HeaderBottom && n.Role != "page tab") top = HeaderBottom;
      if (bottom - top < 12) return false;
      int x = (int)Math.Round((n.X + n.W / 2.0) * sc), y = (int)Math.Round((top + bottom) / 2.0 * sc);
      if (!Hands.Inside(h, x, y)) return false;
      Hands.Place(h, PlaceX, PlaceY, PlaceW, PlaceH);
      Hands.ClickAt(x, y);
      return true;
    };
    PbBridge.RealType = (i, text) => {
      var n = PbBridge.Nodes[i];
      int x = (int)Math.Round((n.X + n.W / 2.0) * sc), y = (int)Math.Round((n.Y + n.H / 2.0) * sc);
      if (!Hands.Inside(h, x, y)) return false;
      Hands.Place(h, PlaceX, PlaceY, PlaceW, PlaceH);
      Hands.ClickAt(x, y); System.Threading.Thread.Sleep(120);
      Hands.PressKeys("ctrl+a"); Hands.PressKeys("backspace");
      if (!string.IsNullOrEmpty(text)) Hands.TypeText(text);
      return true;
    };
  }
  static void Disarm() { PbBridge.RealClick = null; PbBridge.RealType = null; }

  // The Search page and a scene's details page hide the side tabs (they report no size): the back arrow (the unnamed button at the top left)
  // returns to the library. Found on the box pass, 17 Dec 2026: a switch from Search failed on "the Library tab".
  static void LeaveSearch(long hwnd) {
    for (int i = 0; i < 2; i++) {
      var lib = Key("page tab|Library");
      if (lib == null || lib.W > 0 || SceneView()) return;
      // Measured from Pocket Bard's window, not the screen: the Director's window can sit anywhere.
      var frame = PbBridge.Nodes.FirstOrDefault(n => n.Role == "frame");
      int fx = frame != null && frame.W > 0 ? frame.X : 0, fy = frame != null && frame.W > 0 ? frame.Y : 0;
      var back = Find(n => n.Role == "push button" && (n.Name == "" || n.Name == "Close") && n.W > 0 && n.Y - fy < 120 && n.X - fx < 120);
      if (back == null) return;
      Press(back, "the Search page's back arrow", hwnd, () => { var l = Key("page tab|Library"); return l != null && l.W > 0; });
    }
  }
  // Music Off and every ambience row off: Pocket Bard keeps its Pause button but has nothing to pause, and a click on
  // it does nothing (box pass, 17 Dec 2026). Only rows on screen are seen, so a lower row left on is missed.
  // A scene's details page: its title label, then Preview and Play buttons (box pass, 17 Dec 2026).
  static bool DetailPage(string scene) {
    return !SceneView() && Key("push button|Preview") != null && Key("push button|Play") != null && Find(n => n.Role == "label" && n.Name == scene && n.W > 0) != null;
  }
  static bool Silent() {
    if (!On(Key("radio button|Off"))) return false;
    return !PbBridge.Nodes.Any(n => n.Role == "radio button" && (n.Name == "I" || n.Name == "II" || n.Name == "III") && On(n));
  }
  static void OpenScene(long hwnd) {
    Walk(hwnd);
    if (SceneView()) return;
    var bar = NowPlayingBar();
    if (bar == null || bar.Name == "Select a scene") throw new Exception("No scene is playing in Pocket Bard. Pick one first.");
    Press(bar, "the now-playing bar", hwnd, SceneView);
  }
  static PbNode IntensitySlider() {
    var all = PbBridge.Nodes;
    for (int i = 0; i < all.Count; i++) {
      if (all[i].Role != "label" || all[i].Name != "Intensity") continue;
      for (int j = i + 1; j < all.Count && j <= i + 4; j++) if (all[j].Role == "slider") return all[j];
    }
    return null;
  }

  // Pocket Bard's own mixer (gear > Audio Settings): Master, Music, Ambience, One-shots, each 0-100 (JAB value
  // 0.0-100.0). Box pass 18 Dec 2026: drags did nothing, a click on the track jumps there (63% gave 61), arrow keys
  // didn't move it after a click. So Lore clicks, reads the value back and corrects the aim up to three times.
  public static readonly string[] MixNames = { "Master", "Music", "Ambience", "One-shots" };
  public static Dictionary<string, int> LastMix;
  static List<PbNode> MixSliders() {
    var all = PbBridge.Nodes; var found = new List<PbNode>();
    foreach (var name in MixNames) {
      PbNode hit = null;
      for (int i = 0; i < all.Count && hit == null; i++) {
        if (all[i].Role != "label" || !(all[i].Name ?? "").StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
        for (int j = i + 1; j < all.Count && j <= i + 4; j++) if (all[j].Role == "slider") { hit = all[j]; break; }
      }
      found.Add(hit);
    }
    if (found.All(n => n == null)) {
      // No labels: the four sliders of the dialog, top to bottom (the scene's Intensity slider is wider).
      var sl = all.Where(n => n.Role == "slider" && IntensitySlider() != n).OrderBy(n => n.Y).ToList();
      if (sl.Count >= 4) return sl.Take(4).ToList();
    }
    return found;
  }
  static double? ValueOf(PbNode n) {
    double v;
    if (n != null && double.TryParse((n.Value ?? "").Replace(",", "."), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) return Math.Max(0, Math.Min(100, v));
    return null;
  }
  public static Dictionary<string, int> ReadMixNow() {
    var sl = MixSliders(); var r = new Dictionary<string, int>();
    for (int i = 0; i < MixNames.Length; i++) { var v = ValueOf(i < sl.Count ? sl[i] : null); if (v != null) r[MixNames[i]] = (int)Math.Round(v.Value); }
    return r;
  }
  // want: name -> 0-100 (names as MixNames, any case); null values are left alone. Empty = just read them.
  public static PbNow SetMix(Dictionary<string, int> want) {
    LastNote = null;
    long hwnd = Window();
    if (hwnd == 0) throw new Exception("Pocket Bard is not open");
    if (!RealInput) throw new Exception("Pocket Bard's volume sliders only move with a real mouse, which Lore uses only on the cloud box");
    Arm(hwnd);
    var h = new IntPtr(hwnd);
    try {
      Hands.Place(h, PlaceX, PlaceY, PlaceW, PlaceH); PbBridge.Pump(200);
      Walk(hwnd);
      if (MixSliders().Count(n => n != null) < 4) Press(Key("push button|Settings"), "the Settings (gear) button", hwnd, () => MixSliders().Count(n => n != null) >= 4);
      double sc = Hands.Scale(h);
      var misses = new List<string>();
      for (int i = 0; i < MixNames.Length; i++) {
        var name = MixNames[i];
        var k = want.Keys.FirstOrDefault(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Replace("-", ""), name.Replace("-", ""), StringComparison.OrdinalIgnoreCase));
        if (k == null) continue;
        int goal = Math.Max(0, Math.Min(100, want[k]));
        double aim = goal; int inset = 12;
        for (int attempt = 1; attempt <= 3; attempt++) {
          var sl = MixSliders()[i];
          if (sl == null || sl.W <= 0) { DumpTree("no " + name + " slider"); throw new Exception("Couldn't find Pocket Bard's " + name + " Volume slider"); }
          var have = ValueOf(sl);
          if (have != null && Math.Abs(have.Value - goal) <= 2) break;
          double frac = Math.Max(0.0, Math.Min(1.0, aim / 100.0));
          // The track starts about 12 px inside the control: a click nearer the edge does nothing, so 0 never took
          // (box, 28 Dec 2026: +8 px ignored, +14 px gave 0.6).
          int x = (int)Math.Round((sl.X + inset + (sl.W - 2 * inset) * frac) * sc), y = (int)Math.Round((sl.Y + sl.H / 2.0) * sc);
          Hands.ClickAt(x, y);
          PbBridge.Pump(300); Walk(hwnd);
          var got = ValueOf(MixSliders()[i]);
          if (got == null) break;
          if (Math.Abs(got.Value - goal) <= 2) break;
          if (have != null && Math.Abs(got.Value - have.Value) < 0.01) inset += 4; // the click missed the track
          aim = Math.Max(0, Math.Min(100, aim + (goal - got.Value)));
          if (attempt == 3) misses.Add(name + " ended at " + Math.Round(got.Value));
        }
      }
      LastMix = ReadMixNow();
      Log("Mix: " + string.Join(", ", LastMix.Select(kv => kv.Key + " " + kv.Value)));
      if (misses.Count > 0) LastNote = string.Join("; ", misses);
      // Close the dialog: its Close button, else Escape.
      var close = Key("push button|Close");
      if (close != null) { try { Press(close, "Close", hwnd, () => MixSliders().Count(n => n != null) < 4); } catch { Hands.PressKeys("esc"); } }
      else Hands.PressKeys("esc");
      PbBridge.Pump(200);
      return Read(hwnd);
    } finally { Disarm(); }
  }

  // Intensity 0-100. Pocket Bard's slider has five stops (0, 25, 50, 75, 100; the dots on the track) and a click on
  // the track jumps straight to the nearest stop, so Lore rounds to a stop, clicks that spot and reads the value back.
  // The slider is greyed out (no "enabled" state) while the scene is paused or its music is Off.
  // Box pass 17 Dec 2026: drags from the thumb ended at 0 every time; clicks at 30%/70% gave 25/75.
  public static int IntensityStop(int want) { return (int)Math.Round(Math.Max(0, Math.Min(100, want)) / 25.0) * 25; }
  public static PbNow SetIntensity(int want) {
    LastNote = null;
    int stop = IntensityStop(want);
    long hwnd = Window();
    if (hwnd == 0) throw new Exception("Pocket Bard is not open");
    if (!RealInput) throw new Exception("Pocket Bard's Intensity slider only moves with a real mouse, which Lore uses only on the cloud box");
    Arm(hwnd);
    try {
      OpenScene(hwnd);
      var h = new IntPtr(hwnd); double sc = Hands.Scale(h);
      int? have = ReadIntensity();
      if (have == stop) return Read(hwnd);
      for (int attempt = 1; attempt <= 3; attempt++) {
        var sl = IntensitySlider();
        if (sl == null || sl.W <= 0) { DumpTree("no Intensity slider"); throw new Exception("Couldn't find Pocket Bard's Intensity slider on the scene page"); }
        if (!sl.States.Contains("enabled")) {
          var st = new[] { "Off", "Explore", "Combat", "Victory" }.FirstOrDefault(n => On(Key("radio button|" + n)));
          throw new Exception(Key("push button|Play") != null ? "Pocket Bard is paused, and its intensity only moves while it plays" : st == "Off" ? "Pocket Bard's music is Off, so there's no intensity to set. Pick Explore, Combat or Victory first" : "Pocket Bard's Intensity slider is greyed out");
        }
        // Aim inside the track: the very ends sit on the slider's rounded caps.
        double frac = Math.Max(0.01, Math.Min(0.99, stop / 100.0));
        int x = (int)Math.Round((sl.X + sl.W * frac) * sc), y = (int)Math.Round((sl.Y + sl.H / 2.0) * sc);
        Hands.Place(h, PlaceX, PlaceY, PlaceW, PlaceH);
        Hands.ClickAt(x, y);
        PbBridge.Pump(400); Walk(hwnd);
        have = ReadIntensity();
        if (have != null) LastIntensity = have;
        if (have == stop) { Log("Intensity: " + have + " (asked " + want + ", " + attempt + " tries)"); if (stop != want) LastNote = "Pocket Bard's intensity has five stops, so " + want + " became " + stop; return Read(hwnd); }
      }
      throw new Exception("Pocket Bard's intensity ended at " + (have == null ? "an unreadable value" : have.ToString()) + ", not " + stop);
    } finally { Disarm(); }
  }

  // Pause or play the scene that's on (Pause/Play on the scene page). Works through the bridge too.
  public static PbNow SetPlaying(bool play) {
    long hwnd = Window();
    if (hwnd == 0) throw new Exception("Pocket Bard is not open");
    Arm(hwnd);
    try {
      OpenScene(hwnd);
      string press = play ? "Play" : "Pause", after = play ? "Pause" : "Play";
      LastNote = null;
      if (!play && Silent()) { LastNote = "Pocket Bard's music is Off and no ambience is on, so there was nothing to pause"; return Read(hwnd); }
      var b = Key("push button|" + press);
      if (b != null) Press(b, press, hwnd, () => Key("push button|" + after) != null);
      else if (Key("push button|" + after) == null) throw new Exception("Pocket Bard shows no Play or Pause button");
      return Read(hwnd);
    } finally { Disarm(); }
  }

  // The accessibility map, for building and checking the click map (hands op "pbtree").
  public static Dictionary<string, object> Tree(bool place) {
    long hwnd = Window();
    if (hwnd == 0) throw new Exception("Pocket Bard is not open");
    var h = new IntPtr(hwnd);
    if (place && RealInput) { Hands.Place(h, PlaceX, PlaceY, PlaceW, PlaceH); PbBridge.Pump(300); }
    Walk(hwnd);
    var nodes = PbBridge.Nodes.Take(600).Select(n => (object)new Dictionary<string, object> {
      { "i", n.Index }, { "d", n.Depth }, { "role", n.Role }, { "name", n.Name }, { "actions", n.Actions }, { "states", n.States },
      { "value", n.Value }, { "x", n.X }, { "y", n.Y }, { "w", n.W }, { "h", n.H }, { "kids", n.Children } }).ToList();
    return new Dictionary<string, object> { { "scale", Hands.Scale(h) }, { "count", PbBridge.Nodes.Count }, { "sceneView", SceneView() }, { "nodes", nodes } };
  }

  // One Pocket Bard action for Claude's hands (op "pb"), exactly as Lore runs it for a cue.
  public static Dictionary<string, object> Job(Dictionary<string, object> a) {
    Func<string, string> S = k => a != null && a.ContainsKey(k) && a[k] != null ? Convert.ToString(a[k], System.Globalization.CultureInfo.InvariantCulture) : null;
    string action = (S("action") ?? "read").ToLowerInvariant();
    BridgeOnly = a != null && a.ContainsKey("bridge") && a["bridge"] is bool && (bool)a["bridge"];
    try { return JobCore(action, a, S); } finally { BridgeOnly = false; }
  }
  static Dictionary<string, object> JobCore(string action, Dictionary<string, object> a, Func<string, string> S) {
    long hwnd = Window();
    PbNow now;
    switch (action) {
      case "read": now = Read(hwnd); break;
      case "place": if (hwnd == 0) throw new Exception("Pocket Bard is not open"); Hands.Place(new IntPtr(hwnd), PlaceX, PlaceY, PlaceW, PlaceH); now = Read(hwnd); break;
      case "switch": {
        Dictionary<string, int> amb = null;
        var ad = a != null && a.ContainsKey("ambience") ? a["ambience"] as Dictionary<string, object> : null;
        if (ad != null) { amb = new Dictionary<string, int>(); foreach (var kv in ad) { int lv; if (int.TryParse(Convert.ToString(kv.Value), out lv)) amb[kv.Key] = Math.Max(0, Math.Min(3, lv)); } }
        now = Switch(S("scene"), S("state"), S("variation"), amb); break;
      }
      case "intensity": { int v; if (!int.TryParse(S("value"), out v)) throw new Exception("intensity needs value 0-100"); now = SetIntensity(v); break; }
      case "pause": now = SetPlaying(false); break;
      case "mix": {
        var w = new Dictionary<string, int>();
        foreach (var n in MixNames) { int v; var raw = S(n.ToLowerInvariant()) ?? S(n.ToLowerInvariant().Replace("-", "")); if (raw != null && int.TryParse(raw, out v)) w[n] = v; }
        now = SetMix(w); break;
      }
      case "play": now = SetPlaying(true); break;
      // How loud Pocket Bard was over the last seconds (0-30).
      case "levels": {
        int sec; if (!int.TryParse(S("seconds"), out sec)) sec = 10;
        return new Dictionary<string, object> { { "capturing", ProcLoop.Pb.Level.Running }, { "history", ProcLoop.Pb.Level.History(Math.Max(1, Math.Min(30, sec)) * 1000) } };
      }
      case "back": if (hwnd == 0) throw new Exception("Pocket Bard is not open"); Arm(hwnd); try { Walk(hwnd); Back(hwnd); } finally { Disarm(); } now = Read(hwnd); break;
      default: throw new Exception("pb action must be read, place, switch, intensity, pause, play or back");
    }
    var d = now.ToJson(); if (LastNote != null) d["note"] = LastNote;
    if (action == "switch") { d["liveMs"] = LiveMs; d["steps"] = string.Join(", ", laps); }
    return d;
  }
}
