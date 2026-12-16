// Lore's face on the PC (Lore desktop app, workstream W5): what it does. FaceHost.cs has the windows.
//
// On when "Lore's face" is ticked in the tray menu or at install (Install.cs) (face.json "on"). Then:
//   - a 48 px face in the bottom-right corner (drag it anywhere), always on top of Codex, click-through around it,
//     hidden from screen sharing. Its state is the Lore Local API state (Deck.cs DeckState); the page adds the pill.
//   - Ctrl+Space anywhere: the quick bar (Ask, or Tab for a Note). Enter sends it and gives the keyboard back.
//   - Ctrl+Alt+Z anywhere: undo Lore's last action (the same as the Stream Deck's undo key), answered on the face.
//   - click the face: the chat window (the Director's one conversation with Lore, shared with Discord DMs).
//   - right-click: everything else (talk, mark, switch the track, pre-flight, hide for 30 min, open Lore in Initia).
//   - the T-15 pre-flight: Initia's checks plus this PC's (Pocket Bard, Codex, ears, keys, hotkeys), one-click fixes.
//   - context: the page is told which app is in front ("codex" or "other"); advice only shows over Codex.
//   - presence: a heartbeat to Initia every 30 s (POST /bard/lore/presence), so Initia's own pop-up and the Codex
//     panel's chat can step aside (each behind its own Initia flag).
// The face needs Lore's ears to tell it when Lore listens, speaks or hears the Director talking, so turning the face on
// also starts the Local API for this run (without ticking "Stream Deck keys").
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

public class FacePrefs {
  public bool on;
  public int right = -1, bottom = -1;           // the face's bottom-right corner on screen, physical px (-1: default)
  public int chatX = -1, chatY = -1, chatW = 0, chatH = 0;
  public bool chatPinned;
  public bool keepWithCodex;                    // true: keep the face and Ctrl+Space while Codex runs (off by default)
  public bool classicToasts;                    // true: the toasts in the page's own window again (before 2.1.15x)
  public string pbExe, codexExe;                // remembered while they run, for the pre-flight's Fix buttons
  public static string File { get { return Path.Combine(Setup.Home, "face.json"); } }
  public static FacePrefs Load() {
    try { if (System.IO.File.Exists(File)) return new JavaScriptSerializer().Deserialize<FacePrefs>(System.IO.File.ReadAllText(File)) ?? new FacePrefs(); } catch { }
    return new FacePrefs();
  }
  public void Save() { try { Directory.CreateDirectory(Setup.Home); System.IO.File.WriteAllText(File, new JavaScriptSerializer().Serialize(this)); } catch { } }
}

partial class BardApp {
  FacePrefs facePrefs;
  readonly ToolStripMenuItem faceItem = new ToolStripMenuItem("Lore's face");
  FaceWindow faceWin, quickWin, chatWin;
  // The chat window has an ask in flight (chat.js says {t:"busy"}): the face shows thinking. Expires after 90 s in case
  // the page never says it's done.
  DateTime chatBusyAt = DateTime.MinValue;
  bool ChatBusy { get { return (DateTime.Now - chatBusyAt).TotalSeconds < 90; } }
  // The face itself, drawn by Bard with true transparency (FaceGlyph.cs) from the page's frames. Older Initia pages
  // never send a frame, and then the page draws the face in its own (clipped) window as before.
  FaceGlyph glyph; float glyphX, glyphY; bool glyphReady;
  Rectangle glyphHot = Rectangle.Empty;
  float glyphScale = 1f; // screen px per CSS px of the last frame (for mapping a toast click back to the page)
  Hotkeys hotkeys; bool hkQuick, hkUndo;
  readonly System.Windows.Forms.Timer faceTimer = new System.Windows.Forms.Timer { Interval = 400 };
  readonly System.Windows.Forms.Timer dragTimer = new System.Windows.Forms.Timer { Interval = 10 };
  string lastFaceState; DateTime lastPresence = DateTime.MinValue, lastTopmost = DateTime.MinValue, lastProcScan = DateTime.MinValue, hiddenUntil = DateTime.MinValue;
  IntPtr lastForeign = IntPtr.Zero; string fgApp = "other"; bool codexRunning, faceStarting, startedDeckForFace;
  Point dragOffset; bool dragging;
  readonly Dictionary<uint, string> procNames = new Dictionary<uint, string>();
  // From Lore's ears (Deck.cs OnEarsState): the Director is talking now, and the words heard so far.
  internal bool? earsTalking; internal DateTime earsTalkingAt; internal string earsHeard;

  void AddFaceMenu(ToolStrip menu) {
    facePrefs = FacePrefs.Load();
    faceItem.Checked = facePrefs.on;
    faceItem.ToolTipText = "Lore's floating face: Ctrl+Space to ask or note, Ctrl+Alt+Z to undo, click for chat.";
    faceItem.Click += delegate {
      facePrefs = FacePrefs.Load(); facePrefs.on = !facePrefs.on; facePrefs.Save();
      faceItem.Checked = facePrefs.on;
      if (facePrefs.on) StartFace(); else StopFace();
    };
    menu.Items.Add(faceItem);
    var keepItem = new ToolStripMenuItem("Keep the face while Codex runs") { Checked = facePrefs.keepWithCodex,
      ToolTipText = "Off: while Codex is open, Lore's face and Ctrl+Space are in Codex (the Lore mod) and this face hides." };
    keepItem.Click += delegate { facePrefs.keepWithCodex = !facePrefs.keepWithCodex; facePrefs.Save(); keepItem.Checked = facePrefs.keepWithCodex; };
    menu.Items.Add(keepItem);
    faceTimer.Tick += delegate { FaceTick(); };
    dragTimer.Tick += delegate { DragTick(); };
  }

  // ---- on and off ----
  async void StartFace() {
    if (faceWin != null || faceStarting || initia == null || TableMode) return;
    faceStarting = true;
    try {
      string why = WebView2Setup.Prepare();
      if (why != null) { Splash.Step("face", false); FaceProblem("Lore's face can't start: " + why + "."); return; }
      await OpenFaceWindows();
      Splash.Step("face", faceWin != null); Splash.Step("api", DeckOn);
    } catch (Exception e) {
      Splash.Step("face", false);
      FaceProblem("Lore's face can't start: " + e.Message);
      Reports.Add("face-start-failed", e);
      CloseFaceWindows();
    } finally { faceStarting = false; }
  }
  void FaceProblem(string text) { Log(text); tray.ShowBalloonTip(6000, "Lore's face", text, ToolTipIcon.Warning); }

  // Everything that touches WebView2 types is in methods the JIT reaches only after WebView2Setup.Prepare.
  [MethodImpl(MethodImplOptions.NoInlining)]
  async Task OpenFaceWindows() {
    string key = Setup.Unprotect(settings.deviceKey), profile = Path.Combine(Setup.Home, "face-profile");
    faceWin = new FaceWindow(FaceKind.Face, settings.url, key, "face.html");
    quickWin = new FaceWindow(FaceKind.Quick, settings.url, key, "quick.html");
    chatWin = new FaceWindow(FaceKind.Chat, settings.url, key, "chat.html");
    foreach (var w in new[] { faceWin, quickWin, chatWin }) w.Message += OnFaceMessage;
    quickWin.Deactivate += delegate { if (quickWin.Visible) quickWin.Hide(); };
    chatWin.TopMost = facePrefs.chatPinned;
    glyph = new FaceGlyph(); glyph.Create(); glyphReady = false;
    glyph.Clicked += delegate { if (chatWin != null && chatWin.Visible && chatWin.ContainsFocus) HideChat(); else ShowChat(); };
    glyph.DragStarted += delegate { BeginDrag(); };
    glyph.MenuWanted += delegate { ShowFaceMenu(); };
    // A click on a toast the page drew into the frame: back to the page, in CSS px from the frame's top-left.
    glyph.ClickedAt += (p) => { if (faceWin != null) faceWin.Post(Initia.D("t", "glyphClick", "x", p.X / glyphScale, "y", p.Y / glyphScale)); };
    // The wheel over a card the page drew into the frame: the page scrolls the card (dy > 0 = down, in wheel notches * 120).
    glyph.WheeledAt += (p, d) => { if (faceWin != null) faceWin.Post(Initia.D("t", "glyphWheel", "x", p.X / glyphScale, "y", p.Y / glyphScale, "dy", -d)); };
    await faceWin.Start(profile);
    await quickWin.Start(profile);
    await chatWin.Start(profile);
    // The face: bottom-right of the main screen, or where the Director left it.
    var anchor = FaceAnchor();
    using (new DpiScope()) faceWin.Show();
    faceWin.Place(new Rectangle(anchor.X - 56, anchor.Y - 56, 56, 56), true);
    hotkeys = new Hotkeys();
    RegisterFaceKeys();
    if (!DeckOn) { StartDeck(); startedDeckForFace = DeckOn; }
    lastFaceState = null; faceTimer.Start();
    Log("Lore's face is on (hotkeys: Ctrl+Space " + (hkQuick ? "ok" : "taken") + ", Ctrl+Alt+Z " + (hkUndo ? "ok" : "taken") + ").");
    if (!hkQuick || !hkUndo) tray.ShowBalloonTip(5000, "Lore's face", "Another app already uses " + (!hkQuick ? "Ctrl+Space" : "Ctrl+Alt+Z") + ". Right-click the face for the same things.", ToolTipIcon.Info);
  }
  void RegisterFaceKeys() {
    if (hotkeys == null) return;
    hotkeys.Clear();
    // While Codex runs, Ctrl+Space is Codex's (the Lore mod's "Talk to Lore"), so Lore desktop doesn't take it.
    hkQuick = codexYield ? true : hotkeys.Add(1, Native.MOD_CONTROL, Keys.Space, delegate { ToggleQuick("ask"); });
    hkUndo = hotkeys.Add(2, Native.MOD_CONTROL | Native.MOD_ALT, Keys.Z, delegate { var _ = UndoFromFace(); });
  }

  void StopFace() {
    faceTimer.Stop(); dragTimer.Stop(); dragging = false;
    if (hotkeys != null) { hotkeys.Dispose(); hotkeys = null; }
    CloseFaceWindows();
    if (startedDeckForFace && !settings.localApi) StopDeck();
    startedDeckForFace = false;
    Log("Lore's face is off.");
  }
  [MethodImpl(MethodImplOptions.NoInlining)]
  void CloseFaceWindows() {
    foreach (var w in new[] { faceWin, quickWin, chatWin }) if (w != null) try { w.Quitting = true; w.Close(); w.Dispose(); } catch { }
    faceWin = quickWin = chatWin = null;
    if (glyph != null) try { glyph.Close(); glyph.Dispose(); } catch { }
    glyph = null; glyphReady = false;
  }
  bool FaceOn { get { return faceWin != null; } }

  // ---- placement ----
  Point FaceAnchor() {
    var p = facePrefs;
    if (p.right > 0 && p.bottom > 0) {
      var wa = Native.WorkArea(new Point(p.right - 30, p.bottom - 30));
      return new Point(Math.Max(wa.Left + 60, Math.Min(wa.Right, p.right)), Math.Max(wa.Top + 60, Math.Min(wa.Bottom, p.bottom)));
    }
    var w = Native.WorkArea(new Point(0, 0));
    w = Native.WorkArea(new Point(Screen.PrimaryScreen.Bounds.Width / 2, Screen.PrimaryScreen.Bounds.Height / 2));
    return new Point(w.Right - 16, w.Bottom - 16);
  }
  List<FaceShape> lastShapes = new List<FaceShape>(); // (FaceShape is plain: safe before WebView2 loads)
  void ApplyFaceLayout(object rects) {
    var list = new List<FaceShape>();
    var arr = rects as System.Collections.IEnumerable; // JavaScriptSerializer gives an ArrayList or object[]
    if (arr != null) foreach (var o in arr) {
      var d = o as Dictionary<string, object>;
      if (d == null) continue;
      list.Add(new FaceShape { X = Num(d, "x"), Y = Num(d, "y"), W = Num(d, "w"), H = Num(d, "h"), R = Num(d, "r") });
    }
    lastShapes = list;
    ReshapeFace();
  }
  void ReshapeFace() {
    if (faceWin == null || dragging) return;
    IntPtr rgn;
    var a = FaceAnchor();
    var b = faceWin.Shape(new List<FaceShape>(lastShapes), a, out rgn, faceScale, glyphReady);
    faceWin.ApplyShape(b, rgn);
    PlaceGlyph(a, null);
  }
  // The page's own devicePixelRatio: how many screen pixels one of its CSS pixels really takes. Windows' DPI for the
  // window can differ from it (text size, WebView2 zoom, a DPI-unaware process), and then the clip region missed the
  // face and boxes. 0 = the page didn't say (an older Initia): use the window's DPI as before.
  float faceScale;
  string lastScaleLog;
  float PageScale(Dictionary<string, object> m) {
    float p = Num(m, "scale");
    if (p < 0.5f || p > 4f) p = 0;
    try {
      string line = "Lore's face: page scale " + p.ToString("0.###") + ", window DPI scale " + (faceWin != null ? faceWin.DpiScale.ToString("0.###") : "?") + ", page " + Num(m, "vw") + "x" + Num(m, "vh");
      if (line != lastScaleLog) { lastScaleLog = line; Log(line); }
    } catch { }
    return p;
  }
  static float Num(Dictionary<string, object> d, string k) { object v; if (!d.TryGetValue(k, out v) || v == null) return 0; try { return Convert.ToSingle(v); } catch { return 0; } }

  // Dragging the face: follow the mouse until the button comes up (the page saw the press; capture is the browser's).
  // The anchor (the bottom-right corner of everything the face shows) follows the mouse; both windows move with it.
  void BeginDrag() {
    if (faceWin == null) return;
    var c = Native.Cursor(); var a = FaceAnchor();
    dragOffset = new Point(a.X - c.X, a.Y - c.Y);
    dragging = true; dragTimer.Start();
  }
  void DragTick() {
    if (faceWin == null) { dragTimer.Stop(); dragging = false; return; }
    var c = Native.Cursor(); var a = new Point(c.X + dragOffset.X, c.Y + dragOffset.Y);
    var r = faceWin.ScreenRect();
    faceWin.Place(new Rectangle(a.X - r.Width, a.Y - r.Height, r.Width, r.Height), false);
    PlaceGlyph(a, null);
    if (chatWin != null && chatWin.Visible) chatWin.Place(ChatRect(a), false);
    if (quickWin != null && quickWin.Visible) HideQuick(false);
    if ((Native.GetAsyncKeyState(0x01) & 0x8000) == 0) {
      dragTimer.Stop(); dragging = false;
      facePrefs.right = a.X; facePrefs.bottom = a.Y; facePrefs.Save();
      ReshapeFace(); RestoreFocus();
    }
  }
  // A frame from the page: PNG, and its bottom-right corner's offset from the anchor in CSS px.
  void OnFaceFrame(Dictionary<string, object> m) {
    if (glyph == null || faceWin == null) return;
    byte[] png;
    try { png = Convert.FromBase64String(Initia.S(m, "png") ?? ""); } catch { return; }
    if (png.Length == 0 || png.Length > 2 * 1024 * 1024) return;
    float sc = Num(m, "scale"); if (sc >= 0.5f && sc <= 4f) faceScale = sc;
    glyphX = Num(m, "x"); glyphY = Num(m, "y");
    glyphScale = faceScale > 0 ? faceScale : faceWin.DpiScale;
    // The face's own box in the frame (CSS px), when the page drew a toast beside it.
    var hot = Rectangle.Empty;
    var fd = m.ContainsKey("face") ? m["face"] as Dictionary<string, object> : null;
    if (fd != null) {
      float s = glyphScale;
      hot = Rectangle.Round(new RectangleF(Num(fd, "x") * s, Num(fd, "y") * s, Num(fd, "w") * s, Num(fd, "h") * s));
    }
    glyphHot = hot;
    bool first = !glyphReady; glyphReady = true;
    try { PlaceGlyph(dragging ? DragAnchor() : FaceAnchor(), png); } catch (Exception e) { Log("Lore's face: frame failed: " + e.Message); }
    if (first) { Log("Lore's face: drawn by Bard with true transparency."); ReshapeFace(); }
  }
  Point DragAnchor() { var c = Native.Cursor(); return new Point(c.X + dragOffset.X, c.Y + dragOffset.Y); }
  void PlaceGlyph(Point a, byte[] png) {
    if (glyph == null || !glyphReady) return;
    float s = faceScale > 0 ? faceScale : (faceWin != null ? faceWin.DpiScale : 1f);
    var br = new Point(a.X - (int)Math.Round(glyphX * s), a.Y - (int)Math.Round(glyphY * s));
    if (png != null) glyph.SetFrame(png, br, glyphHot); else glyph.MoveTo(br);
    bool show = faceWin != null && faceWin.Visible && glyph.HasFrame;
    if (show) glyph.ShowGlyph(); else if (glyph.Visible) glyph.Hide();
  }

  // ---- the quick bar, the chat ----
  // How many screen px one CSS px of the Lore pages takes (the page says; else the window's DPI).
  float UiScale { get { return faceScale > 0 ? faceScale : (faceWin != null ? faceWin.DpiScale : 1f); } }
  // The top edge of Lore's face on screen: the chat and quick bar sit just above it, right edges lined up with it.
  int FaceTop(Point a) {
    var b = glyph != null && glyphReady ? glyph.Box : Rectangle.Empty;
    return b.IsEmpty ? a.Y - (int)(56 * UiScale) : b.Top;
  }
  void ToggleQuick(string mode) {
    if (quickWin == null) return;
    if (quickWin.Visible) { HideQuick(true); return; }
    RememberForeign();
    float s = UiScale;
    int w = (int)(560 * s), h = (int)(56 * s);
    var a = FaceAnchor(); var wa = Native.WorkArea(new Point(a.X - 30, a.Y - 30));
    int x = Math.Max(wa.Left + 8, a.X - w), y = FaceTop(a) - (int)(8 * s) - h;
    if (y < wa.Top + 8) y = wa.Top + 8;
    quickWin.Place(new Rectangle(x, y, w, h), true);
    quickWin.RoundCorners(w, h, (int)Math.Round(14 * s)); // .qbar's border-radius in desktop.css
    using (new DpiScope()) { quickWin.Show(); quickWin.Activate(); }
    Native.SetForegroundWindow(quickWin.Handle);
    quickWin.FocusPage();
    quickWin.Post(Initia.D("t", "show", "mode", mode));
  }
  void HideQuick(bool giveBack) { if (quickWin != null && quickWin.Visible) quickWin.Hide(); if (giveBack) RestoreFocus(); }
  // view: "activity" opens the chat window on Lore's Activity dashboard (the same feed as Initia's Lore › Activity).
  void ShowChat(string view = null) {
    if (chatWin == null) return;
    RememberForeign();
    if (!chatWin.Visible) chatWin.Place(ChatRect(), false);
    using (new DpiScope()) { chatWin.Show(); chatWin.Activate(); }
    chatWin.FocusPage();
    var m = Initia.D("t", "show"); if (view != null) m["view"] = view;
    chatWin.Post(m);
  }
  // The chat hangs off Lore's face (Director, 2026-12-03): bottom-right just above the face, right edges lined up. Only
  // its size is remembered; it follows the face when you drag the face.
  Rectangle ChatRect() { return ChatRect(FaceAnchor()); }
  Rectangle ChatRect(Point a) {
    float s = UiScale;
    var p = facePrefs; var wa = Native.WorkArea(new Point(a.X - 30, a.Y - 30));
    int bottom = FaceTop(a) - (int)(8 * s);
    int w = p.chatW > 200 ? p.chatW : (int)(420 * s);
    int h = p.chatH > 200 ? p.chatH : (int)(640 * s);
    w = Math.Min(w, wa.Width - 16); h = Math.Min(h, bottom - wa.Top - 8);
    if (h < (int)(240 * s)) h = Math.Min((int)(240 * s), wa.Height - 16); // face near the top of the screen: overlap rather than vanish
    int x = Math.Max(wa.Left + 8, Math.Min(a.X - w, wa.Right - w - 8));
    int y = Math.Max(wa.Top + 8, bottom - h);
    return new Rectangle(x, y, w, h);
  }
  void HideChat() {
    if (chatWin == null || !chatWin.Visible) return;
    var r = chatWin.ScreenRect(); facePrefs.chatX = r.X; facePrefs.chatY = r.Y; facePrefs.chatW = r.Width; facePrefs.chatH = r.Height; facePrefs.Save();
    chatWin.Hide(); RestoreFocus();
  }
  bool Ours(IntPtr h) {
    foreach (var w in new[] { faceWin, quickWin, chatWin }) if (w != null && w.IsHandleCreated && w.Handle == h) return true;
    return Native.ProcessOf(h) == (uint)Process.GetCurrentProcess().Id;
  }
  void RememberForeign() { var h = Native.GetForegroundWindow(); if (h != IntPtr.Zero && !Ours(h)) lastForeign = h; }
  void RestoreFocus() { if (lastForeign != IntPtr.Zero && Native.IsWindow(lastForeign)) Native.SetForegroundWindow(lastForeign); }

  // ---- messages from the pages ----
  void OnFaceMessage(FaceWindow from, Dictionary<string, object> m) {
    string t = Initia.S(m, "t");
    switch (t) {
      case "ready": lastFaceState = null; PushFace(true); break;
      case "layout": if (from == faceWin) { faceScale = PageScale(m); ApplyFaceLayout(m.ContainsKey("rects") ? m["rects"] : null); } break;
      case "open": if (Initia.S(m, "what") == "chat") { if (chatWin != null && chatWin.Visible && chatWin.ContainsFocus) HideChat(); else ShowChat(); } break;
      case "drag": if (from == faceWin) BeginDrag(); else if (from == chatWin) chatWin.DragMove(); break;
      case "faceFrame": if (from == faceWin) OnFaceFrame(m); break;
      case "menu": ShowFaceMenu(); break;
      case "busy": if (from == chatWin) { chatBusyAt = Equals(m.ContainsKey("on") ? m["on"] : null, true) ? DateTime.Now : DateTime.MinValue; PushFace(false); } break;
      case "refocus": RestoreFocus(); break;
      case "cmd": { var id = Initia.S(m, "id"); var _ = FaceCmd(Initia.S(m, "cmd"), from, id); break; }
      case "fix": RunFix(Initia.S(m, "fix")); break;
      case "config.get": case "config.set": OnConfig(from, m); break; // Config.cs
      case "submit":
        HideQuick(true);
        if (faceWin != null) faceWin.Post(Initia.D("t", "submit", "mode", Initia.S(m, "mode") == "note" ? "note" : "ask", "text", Initia.S(m, "text")));
        break;
      case "close": if (from == quickWin) HideQuick(true); else if (from == chatWin) HideChat(); break;
      case "pin": if (chatWin != null) { chatWin.TopMost = Equals(m.ContainsKey("on") ? m["on"] : null, true); facePrefs.chatPinned = chatWin.TopMost; facePrefs.Save(); } break;
    }
  }

  async Task FaceCmd(string cmd, FaceWindow from, string id) {
    Dictionary<string, object> r;
    if ((cmd == "talk.tap" || cmd == "mark.tap") && !DeckOn) r = Fail("Lore's ears aren't connected yet.");
    else if (cmd == "undo.last" || cmd == "talk.tap" || cmd == "mark.tap" || cmd == "pb.next" || cmd == "pb.prev" || cmd == "combat.toggle")
      r = await DeckCommand(cmd, new Dictionary<string, object>(), new LocalApi.Client { name = "face" });
    else r = Fail("Unknown command.");
    r["t"] = "ack"; r["id"] = id;
    if (from != null) from.Post(r);
  }
  async Task UndoFromFace() {
    if (faceWin == null) return;
    faceWin.Post(Initia.D("t", "toast", "text", "Undoing.", "tone", "info"));
    Dictionary<string, object> r;
    try { r = await DeckCommand("undo.last", new Dictionary<string, object>(), new LocalApi.Client { name = "face" }); }
    catch (Exception e) { r = Fail(e.Message); }
    bool ok = Equals(r.ContainsKey("ok") ? r["ok"] : null, true);
    var res = r.ContainsKey("result") ? r["result"] as Dictionary<string, object> : null;
    faceWin.Post(Initia.D("t", "toast", "text", ok ? (Initia.S(res, "answer") ?? "Undone.") : (Initia.S(r, "error") ?? "Nothing to undo."), "tone", ok ? "info" : "warn"));
  }
  void FaceMenuCmd(string cmd) { var _ = FaceCmd(cmd, faceWin, "menu"); }

  void ShowFaceMenu() {
    var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = false };
    menu.Items.Add("Open chat", null, delegate { ShowChat(); });
    menu.Items.Add("Lore's activity", null, delegate { ShowChat("activity"); });
    menu.Items.Add("Config...", null, delegate { ShowConfig(); });
    menu.Items.Add(new ToolStripMenuItem("Ask or note...", null, delegate { ToggleQuick("ask"); }) { ShortcutKeyDisplayString = hkQuick ? "Ctrl+Space" : null });
    menu.Items.Add(new ToolStripMenuItem("Undo Lore's last action", null, delegate { var _ = UndoFromFace(); }) { ShortcutKeyDisplayString = hkUndo ? "Ctrl+Alt+Z" : null });
    menu.Items.Add(new ToolStripSeparator());
    menu.Items.Add("Talk to Lore (tap)", null, delegate { FaceMenuCmd("talk.tap"); });
    menu.Items.Add("Mark this moment", null, delegate { FaceMenuCmd("mark.tap"); });
    menu.Items.Add("Switch up the track", null, delegate { FaceMenuCmd("pb.next"); });
    menu.Items.Add("Pre-flight check", null, delegate { if (faceWin != null) faceWin.Post(Initia.D("t", "preflight")); });
    menu.Items.Add(new ToolStripSeparator());
    menu.Items.Add("Hide for 30 minutes", null, delegate { hiddenUntil = DateTime.Now.AddMinutes(30); if (faceWin != null) faceWin.Hide(); });
    menu.Items.Add("Open Lore in Initia", null, delegate { RunFix("open:lore"); });
    menu.Items.Add(new ToolStripMenuItem("Classic toasts", null, delegate { facePrefs.classicToasts = !facePrefs.classicToasts; facePrefs.Save(); lastFaceState = null; PushFace(true); }) { Checked = facePrefs.classicToasts });
    menu.Items.Add("Turn off Lore's face", null, delegate { facePrefs.on = false; facePrefs.Save(); faceItem.Checked = false; StopFace(); });
    menu.Closed += delegate { RestoreFocus(); var t = new System.Windows.Forms.Timer { Interval = 5000 }; t.Tick += delegate { t.Stop(); t.Dispose(); menu.Dispose(); }; t.Start(); };
    menu.Show(Cursor.Position);
  }

  // The pre-flight's Fix buttons.
  void RunFix(string fix) {
    Log("Lore's face: fix " + fix);
    try {
      switch (fix) {
        case "launch:pb": { string exe = facePrefs.pbExe; if (exe != null && File.Exists(exe)) Process.Start(exe); else FaceProblem("Start Pocket Bard yourself this once; Lore remembers where it is after that."); break; }
        case "launch:codex": {
          string exe = facePrefs.codexExe;
          if (exe != null && File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe) });
          else Process.Start("steam://open/games");
          break;
        }
        case "api.on": settings = Setup.Load(); settings.localApi = true; Setup.Save(settings); deckItem.Checked = true; StartDeck(); break;
        case "ears.restart": { var _ = Ears.Ensure(settings.url, Setup.Unprotect(settings.deviceKey)); break; }
        case "hotkeys.retry": RegisterFaceKeys(); break;
        case "open:lore-desktop": Process.Start(settings.url.TrimEnd('/') + "/#/lore/memory"); break;
        case "open:lore": Process.Start(settings.url.TrimEnd('/') + "/#/lore"); break;
        case "open:spotify": Process.Start(settings.url.TrimEnd('/') + "/api/spotify/login"); break;
        case "open:lore-activity": Process.Start(settings.url.TrimEnd('/') + "/#/lore/activity"); break;
      }
    } catch (Exception e) { Log("Fix " + fix + " failed: " + e.Message); }
    lastFaceState = null;
  }

  // ---- every 400 ms: what's in front, the face's state, presence, staying on top ----
  void FaceTick() {
    if (faceWin == null) return;
    var fg = Native.GetForegroundWindow();
    if (fg != IntPtr.Zero && !Ours(fg)) { lastForeign = fg; fgApp = AppOf(fg); }
    if ((DateTime.Now - lastProcScan).TotalSeconds >= 5) { lastProcScan = DateTime.Now; ScanProcesses(); }
    CodexYieldTick();
    if (!faceWin.Visible && DateTime.Now >= hiddenUntil && !dragging && !codexYield) { using (new DpiScope()) faceWin.Show(); ReshapeFace(); }
    if ((DateTime.Now - lastTopmost).TotalSeconds >= 3) { lastTopmost = DateTime.Now; faceWin.KeepOnTop(); if (glyph != null) glyph.KeepOnTop(); }
    if (glyph != null && glyphReady && !dragging) { bool show = faceWin.Visible; if (show && !glyph.Visible) glyph.ShowGlyph(); else if (!show && glyph.Visible) glyph.Hide(); }
    Mic.SetFaceUp(faceWin.Visible || codexYield); // Hey Lore keeps listening; his answers show in Codex
    PushFace(false);
    if ((DateTime.Now - lastPresence).TotalSeconds >= 30) { lastPresence = DateTime.Now; var _ = Presence(); }
  }
  // Codex comes first (the Director, 2026-12-16: "Lore desktop should surrender activation shortcut and face
  // functionality in favor of Codex when Codex is open"). While Codex runs on this PC, the face, its chat and quick
  // bar hide and Ctrl+Space goes back to Codex; the Lore mod there has the face, chat and Ctrl+Space. They come back
  // when Codex closes. Tray > Lore's face > "Keep the face while Codex runs" turns this off.
  bool codexYield;
  void CodexYieldTick() {
    bool yield = codexRunning && !facePrefs.keepWithCodex;
    if (yield == codexYield) return;
    codexYield = yield;
    if (yield) {
      if (faceWin != null && faceWin.Visible) faceWin.Hide();
      if (glyph != null && glyph.Visible) glyph.Hide();
      HideQuick(false);
      if (chatWin != null && chatWin.Visible) chatWin.Hide();
      Log("Codex is open: Lore's face and Ctrl+Space are Codex's until it closes.");
    } else {
      Log("Codex closed: Lore's face is back on this desktop.");
    }
    RegisterFaceKeys();
    lastFaceState = null;
  }

  string AppOf(IntPtr h) {
    uint pid = Native.ProcessOf(h); string name;
    if (!procNames.TryGetValue(pid, out name)) {
      try { name = Process.GetProcessById((int)pid).ProcessName; } catch { name = ""; }
      if (procNames.Count > 200) procNames.Clear();
      procNames[pid] = name;
    }
    return IsCodex(name) ? "codex" : "other";
  }
  static bool IsCodex(string processName) { return string.Equals(processName, "Codex", StringComparison.OrdinalIgnoreCase) || string.Equals(processName, "DrawSteelCodex", StringComparison.OrdinalIgnoreCase); }
  void ScanProcesses() {
    bool codex = false;
    foreach (var n in new[] { "Codex", "DrawSteelCodex" }) foreach (var p in Process.GetProcessesByName(n)) {
      codex = true;
      try { string f = p.MainModule.FileName; if (f != facePrefs.codexExe) { facePrefs.codexExe = f; facePrefs.Save(); } } catch { }
    }
    codexRunning = codex;
    foreach (var p in Process.GetProcessesByName("Pocket Bard")) { try { string f = p.MainModule.FileName; if (f != facePrefs.pbExe) { facePrefs.pbExe = f; facePrefs.Save(); } } catch { } }
  }
  bool Talking { get { return earsTalking == true && (DateTime.Now - earsTalkingAt).TotalSeconds < 30; } }

  void PushFace(bool force) {
    if (faceWin == null) return;
    var s = DeckState();
    var lore = s["lore"] as Dictionary<string, object>;
    if (lore != null) { lore["talking"] = Talking; lore["heard"] = EarsFace() == "listening" ? earsHeard : null; }
    s["fg"] = fgApp;
    s["nativeFace"] = true; // Bard draws the face (FaceGlyph.cs); the page sends frames
    s["glyphPill"] = !facePrefs.classicToasts; // and the toasts too, drawn into the same frame (clicks come back as glyphClick)
    s["pinned"] = chatWin != null && chatWin.TopMost;
    // For the face's look (faces.js): chat open = he looks up at it. (A chat ask in flight is lore.face "thinking".)
    s["chat"] = chatWin != null && chatWin.Visible;
    s["local"] = Initia.D("pb", now != null && now.running, "codex", codexRunning, "ears", Ears.Running, "api", DeckOn, "hotkeys", hkQuick && hkUndo);
    var json = new JavaScriptSerializer().Serialize(s);
    if (!force && json == lastFaceState) return;
    lastFaceState = json;
    foreach (var w in new[] { faceWin, chatWin }) if (w != null) w.Post(s);
  }
  async Task Presence() {
    if (initia == null) return;
    try { await initia.Presence(Initia.D("app", "lore-desktop", "version", Initia.Version, "face", Face())); } catch { }
  }
}

// A build check (release.yml): the face host on a local test page (facedemo/), then a screenshot of the screen.
// Proves WebView2 loads from the embedded files, the window is transparent and clipped, and the page's messages
// arrive. Not used by the app.
static class FaceDemo {
  public static void Run(string origin, string shot) {
    Application.EnableVisualStyles();
    string why = WebView2Setup.Prepare();
    if (why != null) { File.WriteAllText(shot + ".txt", "prepare failed: " + why); Environment.Exit(2); }
    Show(origin, shot);
  }
  [MethodImpl(MethodImplOptions.NoInlining)]
  static void Show(string origin, string shot) {
    var log = new List<string>();
    var w = new FaceWindow(FaceKind.Face, origin, "demo-key", "face.html");
    var glyph = new FaceGlyph(); glyph.Create();
    var wa = Native.WorkArea(new Point(10, 10));
    var anchor = new Point(wa.Right - 16, wa.Bottom - 16);
    int frames = 0;
    w.Message += (f, m) => {
      if (Initia.S(m, "t") == "faceFrame") {
        // The face drawn by Bard with per-pixel alpha (FaceGlyph.cs), as in the app.
        try {
          float sc = f.DpiScale; object v; if (m.TryGetValue("scale", out v)) { float p = Convert.ToSingle(v); if (p >= 0.5f && p <= 4f) sc = p; }
          var br = new Point(anchor.X - (int)Math.Round(Convert.ToSingle(m["x"]) * sc), anchor.Y - (int)Math.Round(Convert.ToSingle(m["y"]) * sc));
          glyph.SetFrame(Convert.FromBase64String(Initia.S(m, "png")), br); glyph.ShowGlyph();
          if (frames++ == 0) log.Add("glyph frame at " + br + " scale " + sc);
        } catch (Exception e) { log.Add("glyph failed: " + e.Message); }
        return;
      }
      log.Add(new JavaScriptSerializer().Serialize(m));
      if (Initia.S(m, "t") == "ready") f.Post(Initia.D("t", "state", "lore", Initia.D("face", "ready", "rec", true), "fg", "other", "nativeFace", true));
      if (Initia.S(m, "t") != "layout") return;
      var list = new List<FaceShape>();
      var arr = m.ContainsKey("rects") ? m["rects"] as System.Collections.IEnumerable : null;
      if (arr != null) foreach (var o in arr) { var d = o as Dictionary<string, object>; if (d != null) list.Add(new FaceShape { X = Convert.ToSingle(d["x"]), Y = Convert.ToSingle(d["y"]), W = Convert.ToSingle(d["w"]), H = Convert.ToSingle(d["h"]), R = Convert.ToSingle(d["r"]) }); }
      IntPtr rgn; var b = f.Shape(list, anchor, out rgn, 0, true); f.ApplyShape(b, rgn);
      log.Add("placed " + b + " at scale " + f.DpiScale);
    };
    // Two corner shots: as screen sharing sees it (the face must be missing), then with capture allowed (it must show).
    int cw = Math.Min(320, wa.Width), ch = Math.Min(96, wa.Height);
    Action<string> grab = (file) => {
      using (var bmp = new Bitmap(cw, ch)) {
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(wa.Right - cw, wa.Bottom - ch, 0, 0, bmp.Size);
        bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
      }
    };
    var quit = new Timer { Interval = 12000 };
    quit.Tick += delegate {
      quit.Stop();
      try { grab(shot.Replace(".png", "-shared.png")); log.Add("window " + w.ScreenRect()); } catch (Exception e) { log.Add("screenshot failed: " + e.Message); }
      try { Native.SetWindowDisplayAffinity(w.Handle, 0); Native.SetWindowDisplayAffinity(glyph.Handle, 0); } catch { }
      log.Add("glyph frames " + frames + ", visible " + glyph.Visible);
      var after = new Timer { Interval = 800 };
      after.Tick += delegate {
        after.Stop();
        try { grab(shot); } catch (Exception e) { log.Add("screenshot failed: " + e.Message); }
        File.WriteAllLines(shot + ".txt", log);
        w.Quitting = true; w.Close(); Application.Exit();
      };
      after.Start();
    };
    var start = new Timer { Interval = 50 };
    start.Tick += async delegate {
      start.Stop();
      try {
        await w.Start(Path.Combine(Path.GetTempPath(), "lore-face-demo"));
        using (new DpiScope()) w.Show();
        w.Place(new Rectangle(anchor.X - 56, anchor.Y - 56, 56, 56), true);
      } catch (Exception e) { log.Add("start failed: " + e); }
      quit.Start();
    };
    start.Start();
    Application.Run();
  }
}
