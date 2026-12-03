// Lore Desktop's first run and its "Ready for Friday?" check (Lore Desktop 2.0, crew D).
//
// The page is Initia's public/desktop/welcome.html, shown in a FaceHost window (FaceWindow, chat style). It loads
// before this PC is paired, so Initia serves it without a device key, and it never calls Initia itself: every
// question goes through this file. Messages (the page's side is documented at the top of welcome.js):
//   page -> here   ready, welcome.get, import, pair, pb, bridge, face {on}, autostart {on}, check, fix {fix}, done, close
//   here -> page   {t:"welcome", ...this PC's setup...}, {t:"pair", status, code, detail}, {t:"check", game, checks},
//                  {t:"view", view}
//
// When it shows:
//   - Lore Desktop's Setup (first run, tray › Settings › Setup..., double-click on the tray) opens this page instead
//     of the grey Setup form. No WebView2, or Initia doesn't answer within 15 s: the Setup form, as before.
//   - Once, on the first start of Lore Desktop on a PC Initia Bard already set up ("Welcome back, sir.").
//   - "Ready for Friday?" (tray, and Config's "friday" action): the check on its own.
// Initia Bard (the .NET Framework build) never opens it: Brand.IsLore is false there and the calls compile away.
//
// The check reads each module's health from Supervisor (crew B: Supervisor.Snapshot() / Supervisor.Retry(name)) by
// reflection, so this file builds with or without it; without it, it checks the modules itself.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

partial class BardApp {
  FaceWindow welWin; bool welStarting, welReady, welFailed; string welView = "welcome";
  System.Windows.Forms.Timer welPairTimer, welWatch;
  string welPairId; DateTime welPairStarted;

  static string WelcomeSeenFile { get { return Path.Combine(Setup.Home, "lore-welcome.json"); } }

  // The Setup entry point in Lore Desktop. false: use the Setup form (Initia Bard, or the page can't show).
  bool OpenWelcomeInstead() {
    if (!Brand.IsLore || welFailed) return false;
    ShowWelcome("welcome");
    return true;
  }

  // After Begin(): once per PC, "Welcome back, sir." when Initia Bard had already set it up.
  void MaybeWelcomeBack() {
    if (!Brand.IsLore || File.Exists(WelcomeSeenFile)) return;
    if (Handover.InitiaBardExe == null) { MarkWelcomeSeen(); return; }
    ShowWelcome("welcome");
  }
  static void MarkWelcomeSeen() {
    try { Directory.CreateDirectory(Setup.Home); File.WriteAllText(WelcomeSeenFile, new JavaScriptSerializer().Serialize(Initia.D("version", Brand.Version, "at", DateTime.UtcNow.ToString("o")))); } catch { }
  }

  // "Ready for Friday?" on its own.
  internal void ShowFridayCheck() {
    if (!Brand.IsLore) { OpenSetup(); return; }
    ShowWelcome("check");
  }

  async void ShowWelcome(string view) {
    if (welWin != null) {
      welView = view;
      welWin.Post(Initia.D("t", "view", "view", view));
      if (view == "check") { var _ = PostChecks(welWin); }
      FrontWelcome();
      return;
    }
    if (welStarting) return;
    welStarting = true; welView = view; welReady = false;
    try {
      string why = WebView2Setup.Prepare();
      if (why != null) throw new Exception(why);
      await StartWelcomeWindow(view);
      PlaceWelcome();
      // Initia unreachable (or an old Initia without the page): the page never says ready. Fall back.
      welWatch = new System.Windows.Forms.Timer { Interval = 15000 };
      welWatch.Tick += delegate {
        welWatch.Stop();
        if (welReady || welWin == null) return;
        Log("Welcome page didn't load in 15 s; " + (welView == "check" ? "check not shown." : "using the Setup form."));
        bool check = welView == "check";
        CloseWelcome(false);
        if (check) MessageBox.Show("Initia didn't answer, so I can't run the check, sir. Is the internet up?", Brand.Name);
        else { welFailed = true; OpenSetup(); }
      };
      welWatch.Start();
    } catch (Exception e) {
      Log("Welcome page can't open: " + e.Message);
      Reports.Add("welcome-open-failed", e);
      CloseWelcome(false);
      if (view != "check") { welFailed = true; OpenSetup(); }
    } finally { welStarting = false; }
  }

  [MethodImpl(MethodImplOptions.NoInlining)]
  async Task StartWelcomeWindow(string view) {
    string key = Setup.Unprotect(settings.deviceKey) ?? "", profile = Path.Combine(Setup.Home, "face-profile");
    welWin = new FaceWindow(FaceKind.Chat, settings.url, key, "welcome.html" + (view == "check" ? "?view=check" : ""));
    welWin.Text = view == "check" ? "Ready for Friday?" : Brand.Name;
    welWin.ShowInTaskbar = true;
    welWin.Message += OnWelcomeMessage;
    // The window's X hides it (FaceWindow keeps chat windows): treat that as Close.
    var mine = welWin;
    mine.VisibleChanged += delegate {
      if (mine.Visible || mine.Quitting || welWin != mine) return;
      mine.BeginInvoke(new Action(delegate { if (welWin == mine) CloseWelcome(welView != "check"); }));
    };
    await welWin.Start(profile);
  }
  [MethodImpl(MethodImplOptions.NoInlining)]
  void PlaceWelcome() {
    if (welWin == null) return;
    var wa = Screen.PrimaryScreen.WorkingArea;
    float s = welWin.DpiScale;
    int w = Math.Min((int)(760 * s), wa.Width - 40), h = Math.Min((int)(780 * s), wa.Height - 40);
    welWin.Place(new System.Drawing.Rectangle(wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2, w, h), false);
    FrontWelcome();
  }
  [MethodImpl(MethodImplOptions.NoInlining)]
  void FrontWelcome() {
    if (welWin == null) return;
    using (new DpiScope()) { welWin.Show(); welWin.Activate(); }
    welWin.FocusPage();
  }
  [MethodImpl(MethodImplOptions.NoInlining)]
  void CloseWelcome(bool finished) {
    if (welWatch != null) { welWatch.Stop(); welWatch = null; }
    if (welPairTimer != null) { welPairTimer.Stop(); welPairTimer = null; }
    if (welWin != null) try { welWin.Quitting = true; welWin.Close(); welWin.Dispose(); } catch { }
    welWin = null;
    if (!finished) return;
    MarkWelcomeSeen();
    // As the Setup form's close: start everything once this PC is ready.
    settings = Setup.Load();
    autoItem.Checked = Setup.Autostart;
    if (Ready()) { if (initia == null) Begin(); }
    else SetIcon("grey", Brand.Name + ": not set up (double-click)");
  }

  void OnWelcomeMessage(FaceWindow from, Dictionary<string, object> m) {
    string t = Initia.S(m, "t");
    try {
      switch (t) {
        case "ready": welReady = true; break;
        case "welcome.get": from.Post(WelcomeState(null)); break;
        case "import": WelcomeImport(from); break;
        case "pair": var _p = WelcomePair(from); break;
        case "pb": {
          string note = null;
          if (PocketBard.Window() == 0) {
            FacePrefs fp = facePrefs ?? FacePrefs.Load();
            if (fp.pbExe != null && File.Exists(fp.pbExe)) { Process.Start(fp.pbExe); note = "Opening Pocket Bard. Press Check when it's up."; }
          }
          from.Post(WelcomeState(note));
          break;
        }
        case "bridge": from.Post(WelcomeState(WelcomeBridge())); break;
        case "face": from.Post(WelcomeState(WelcomeFace(m.ContainsKey("on") && Equals(m["on"], true)))); break;
        case "autostart": {
          bool on = m.ContainsKey("on") && Equals(m["on"], true);
          Setup.Autostart = on;
          if (on) Handover.TakeStartup();
          autoItem.Checked = Setup.Autostart;
          break;
        }
        case "check": { var _c = PostChecks(from); break; }
        case "fix": WelcomeFix(from, Initia.S(m, "fix") ?? ""); break;
        case "done": CloseWelcome(true); break;
        case "close": CloseWelcome(welView != "check"); break;
      }
    } catch (Exception e) {
      Log("Welcome: " + t + " failed: " + e.Message);
      if (t != "check") from.Post(WelcomeState("That didn't work: " + e.Message));
    }
  }

  /* ---------------- the first-run steps ---------------- */
  Dictionary<string, object> WelcomeState(string note) {
    settings = Setup.Load();
    bool paired = Setup.Unprotect(settings.deviceKey) != null;
    // An earlier setup: Lore Desktop 1.0 (Initia Bard) installed, or this shared folder already paired or bridged.
    Dictionary<string, object> found = null;
    string bardExe = Handover.InitiaBardExe;
    if (bardExe != null || paired || Setup.BridgeDllFolder(settings) != null) {
      string ver = "";
      if (bardExe != null) try { var fv = FileVersionInfo.GetVersionInfo(bardExe); ver = fv.FileMajorPart + "." + fv.FileMinorPart + "." + fv.FileBuildPart; } catch { }
      found = Initia.D("app", bardExe != null ? "Lore Desktop 1.0 (Initia Bard)" : "an earlier setup", "version", ver);
    }
    long hwnd = 0; try { hwnd = PocketBard.Window(); } catch { }
    string pbDetail = null;
    if (hwnd != 0) {
      PbNow n = now;
      if (PbBridge.Ready && (n == null || !n.running)) try { n = PocketBard.Read(hwnd); } catch { }
      pbDetail = n != null && n.running ? "Open: " + (n.scene ?? "nothing playing") + (n.state != null ? ", " + n.state : "") + "." : "Open.";
    }
    bool bridgeOn = Setup.BridgeOn(), dll = Setup.BridgeDllFolder(settings) != null;
    bool working = bridgeOn && dll && PbBridge.Ready && hwnd != 0;
    string bridgeDetail = working ? (pbDetail != null && pbDetail.StartsWith("Open: ") ? "Working: " + pbDetail.Substring(6) : "Working.")
      : bridgeOn && dll ? (hwnd == 0 ? "On. Open Pocket Bard to test it." : "On. Close Pocket Bard completely and open it again, then Check.")
      : bridgeOn ? "On, but the bridge file isn't copied yet. Open Pocket Bard, then Turn on." : null;
    if (bridgeOn && dll && hwnd == 0) working = PbBridge.Ready; // nothing to test against: on is as good as it gets
    var fp = facePrefs ?? FacePrefs.Load();
    bool otherAuto = false;
    try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) otherAuto = k != null && k.GetValue(Brand.OtherRunValue) != null; } catch { }
    return Initia.D(
      "t", "welcome", "app", Brand.Name, "version", Brand.Version, "machine", Environment.MachineName, "view", welView,
      "found", found, "paired", paired, "device", settings.deviceName ?? Environment.MachineName,
      "pb", Initia.D("open", hwnd != 0, "detail", pbDetail),
      "bridge", Initia.D("on", bridgeOn, "dll", dll, "working", working, "detail", bridgeDetail),
      "face", fp.on, "autostart", Setup.Autostart, "otherAutostart", otherAuto,
      "ready", paired && dll, "note", note);
  }

  void WelcomeImport(FaceWindow from) {
    string path;
    using (var d = new OpenFileDialog { Title = "Import a Lore config", Filter = "Lore config (*" + ConfigTransfer.Extension + ")|*" + ConfigTransfer.Extension, InitialDirectory = Directory.Exists(ConfigTransfer.DefaultFolder) ? ConfigTransfer.DefaultFolder : null }) {
      if (d.ShowDialog(from) != DialogResult.OK) return;
      path = d.FileName;
    }
    List<string> what;
    try { what = ConfigTransfer.Import(path); }
    catch (Exception e) { from.Post(WelcomeState("Couldn't import that file: " + e.Message)); return; }
    // Already running: the modules read their settings at start, so restart to use the imported ones.
    if (initia != null) { MarkWelcomeSeen(); Restart(); return; }
    facePrefs = FacePrefs.Load();
    from.Post(WelcomeState("Imported: " + string.Join(", ", what) + "." + (Setup.Unprotect(Setup.Load().deviceKey) == null ? " Next: pair this PC." : "")));
  }

  async Task WelcomePair(FaceWindow from) {
    if (welPairTimer != null) { welPairTimer.Stop(); welPairTimer = null; }
    settings = Setup.Load();
    Dictionary<string, object> r;
    try { r = await new Initia(settings.url, null).PairStart(settings.deviceName ?? Environment.MachineName); }
    catch (Exception e) { from.Post(Initia.D("t", "pair", "status", "error", "detail", "Initia didn't answer: " + e.Message)); return; }
    welPairId = Initia.S(r, "pair_id"); welPairStarted = DateTime.Now;
    from.Post(Initia.D("t", "pair", "status", "code", "code", Initia.S(r, "code")));
    var timer = new System.Windows.Forms.Timer { Interval = 2000 };
    welPairTimer = timer;
    timer.Tick += async delegate {
      timer.Stop();
      if (welPairTimer != timer || welWin == null) return;
      string status = null, error = null; Dictionary<string, object> c = null;
      try { c = await new Initia(settings.url, null).PairCheck(welPairId); status = Initia.S(c, "status"); }
      catch (Exception e) { error = e.Message; }
      if (welPairTimer != timer || welWin == null) return;
      if (status == "approved") {
        var s = Setup.Load();
        s.deviceKey = Setup.Protect(Initia.S(c, "key")); s.deviceId = Initia.S(c, "device_id"); Setup.Save(s);
        settings = s; welPairTimer = null;
        Log("Paired as " + s.deviceName + ".");
        from.Post(Initia.D("t", "pair", "status", "paired"));
        from.Post(WelcomeState("Paired, sir. Initia knows this PC now."));
        return;
      }
      if (status == "expired" || (DateTime.Now - welPairStarted).TotalMinutes > 10) {
        welPairTimer = null;
        from.Post(Initia.D("t", "pair", "status", "expired", "detail", "The code expired. Get a new one."));
        return;
      }
      if (error != null) Log("Pairing: still waiting (" + error + ")");
      timer.Start();
    };
    timer.Start();
  }

  // The Setup form's "Turn on": the Java Access Bridge for this Windows user, and a copy of Pocket Bard's bridge DLL.
  string WelcomeBridge() {
    var s = Setup.Load();
    if (!Setup.BridgeOn()) { Setup.TurnOnBridge(); Log("Java Access Bridge turned on for this user."); }
    if (Setup.BridgeDllFolder(s) == null) {
      string folder = PocketBard.InstallFolder();
      if (folder == null) return "Bridge on. Now open Pocket Bard so I can copy its bridge file, then press Turn on again.";
      s.jabDir = Setup.CopyBridgeDll(folder); Setup.Save(s); settings = s;
      Log("Bridge DLL copied to " + s.jabDir);
    }
    if (!PbBridge.Ready && PocketBard.Window() != 0) {
      try {
        PbBridge.Start(Setup.BridgeDllFolder(s)); bridgeStarted = true;
        if (PbBridge.Walk(PocketBard.Window()) != null) return "Now close Pocket Bard completely and open it again, then press Check.";
      } catch { return "Now close Pocket Bard completely and open it again, then press Check."; }
    }
    return null;
  }

  string WelcomeFace(bool on) {
    facePrefs = FacePrefs.Load(); facePrefs.on = on; facePrefs.Save();
    faceItem.Checked = on;
    if (on) { if (initia != null) { StartFace(); return "Coming up, bottom-right."; } return "I'll show my face when you press Done."; }
    if (FaceOn) StopFace();
    return null;
  }

  /* ---------------- "Ready for Friday?" ---------------- */
  async Task PostChecks(FaceWindow to) {
    Dictionary<string, object> r;
    try { r = await FridayChecks(); }
    catch (Exception e) {
      Log("Ready for Friday check failed: " + e.Message);
      r = Initia.D("t", "check", "at", Now(), "game", null, "checks", new List<object> { Check("self", "pc", "The check itself", "red", e.Message, null, null) });
    }
    if (to != null && !to.IsDisposed) to.Post(r);
  }
  static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }
  static Dictionary<string, object> Check(string id, string group, string label, string state, string detail, string fix, string fixLabel) {
    return Initia.D("id", id, "group", group, "label", label, "state", state, "detail", detail, "fix", fix, "fixLabel", fixLabel);
  }

  async Task<Dictionary<string, object>> FridayChecks() {
    settings = Setup.Load();
    var list = new List<object>();
    string key = Setup.Unprotect(settings.deviceKey);
    // Initia first, off the UI thread: the server's checks (Codex reporting, recording, switches) and the next game.
    Task<Dictionary<string, object>> feed = key == null ? null : new Initia(settings.url, key).DesktopFeed();

    // This PC.
    long hwnd = 0; try { hwnd = PocketBard.Window(); } catch { }
    if (hwnd != 0) {
      PbNow n = now;
      list.Add(Check("pb", "pc", "Pocket Bard", "green", n != null && n.running ? "Open: " + (n.scene ?? "nothing playing") + (n.state != null ? ", " + n.state : "") : "Open", null, null));
    } else list.Add(Check("pb", "pc", "Pocket Bard", "red", "Not open", "launch:pb", "Open"));
    bool bridgeOn = Setup.BridgeOn(), dll = Setup.BridgeDllFolder(settings) != null;
    if (!bridgeOn || !dll) list.Add(Check("bridge", "pc", "Java bridge", "red", !bridgeOn ? "Off for this Windows user" : "On, but the bridge file isn't copied yet", "bridge.on", "Turn on"));
    else if (!PbBridge.Ready) list.Add(Check("bridge", "pc", "Java bridge", "amber", "On, not started yet: restart Pocket Bard", "launch:pb", "Open"));
    else list.Add(Check("bridge", "pc", "Java bridge", "green", "On and talking to Pocket Bard", null, null));
    bool codex = false;
    foreach (var name in new[] { "Codex", "DrawSteelCodex" }) { try { if (Process.GetProcessesByName(name).Length > 0) codex = true; } catch { } }
    list.Add(codex ? Check("codex", "pc", "Codex", "green", "Running", null, null) : Check("codex", "pc", "Codex", "amber", "Not running (fine until the game)", "launch:codex", "Open"));
    if (FaceOn) list.Add(hkQuick && hkUndo ? Check("hotkeys", "pc", "Hotkeys", "green", "Ctrl+Space, Ctrl+Alt+Z", null, null)
      : Check("hotkeys", "pc", "Hotkeys", "amber", "Another app holds " + (!hkQuick ? "Ctrl+Space" : "Ctrl+Alt+Z"), "hotkeys.retry", "Retry"));
    list.Add(Setup.Autostart ? Check("autostart", "pc", "Starts with Windows", "green", "Yes", null, null) : Check("autostart", "pc", "Starts with Windows", "amber", "No: start me by hand before the game", "autostart.on", "Turn on"));

    // Lore's modules: crew B's supervisor when it's in this build, otherwise a look at each one.
    var mods = SupervisorSnapshot();
    if (mods != null) foreach (var d in mods) list.Add(ModuleCheck(d));
    else {
      list.Add(Ears.Running ? Check("mod:ears", "modules", "Ears (recorder)", "green", Ears.State, null, null) : Check("mod:ears", "modules", "Ears (recorder)", "red", "Not running (" + Ears.State + ")", "ears.restart", "Restart"));
      list.Add(FaceOn ? Check("mod:face", "modules", "Face", "green", "On", null, null) : Check("mod:face", "modules", "Face", "off", "Off", "face.on", "Turn on"));
      list.Add(DeckOn ? Check("mod:api", "modules", "Local API", "green", "Running", null, null)
        : FaceOn || settings.localApi ? Check("mod:api", "modules", "Local API", "red", "Not running", "api.on", "Start") : Check("mod:api", "modules", "Local API", "off", "Off (Stream Deck keys off)", null, null));
      var mic = Mic.Settings;
      list.Add(!mic.on ? Check("mod:mic", "modules", "Local mic", "off", "Off in Config", null, null)
        : (Mic.Status ?? "").StartsWith("on") ? Check("mod:mic", "modules", "Local mic", "green", Mic.Status, null, null) : Check("mod:mic", "modules", "Local mic", "amber", Mic.Status, null, null));
    }

    // Initia.
    Dictionary<string, object> game = null;
    if (key == null) list.Add(Check("initia", "initia", "Paired with Initia", "red", "This PC isn't paired", "pair", "Pair"));
    else {
      Dictionary<string, object> f = null; string err = null; int status = 0;
      try { f = await feed; }
      catch (InitiaException e) { err = e.Message; status = e.Status; }
      catch (Exception e) { err = e.Message; }
      if (f != null) {
        list.Add(Check("initia", "initia", "Initia reachable and paired", "green", "Paired as " + (settings.deviceName ?? Environment.MachineName), null, null));
        game = f.ContainsKey("game") ? f["game"] as Dictionary<string, object> : null;
        var checks = f.ContainsKey("checks") ? f["checks"] as IEnumerable : null;
        if (checks != null) foreach (var o in checks) {
          var c = o as Dictionary<string, object>; if (c == null) continue;
          bool ok = c.ContainsKey("ok") && Equals(c["ok"], true);
          list.Add(Check("srv:" + Initia.S(c, "id"), "initia", Initia.S(c, "label") ?? Initia.S(c, "id"), ok ? "green" : "amber", Initia.S(c, "detail"), ok ? null : Initia.S(c, "fix"), "Fix"));
        }
      } else if (status == 401) list.Add(Check("initia", "initia", "Paired with Initia", "red", "Initia doesn't know this PC any more", "pair", "Pair again"));
      else list.Add(Check("initia", "initia", "Initia reachable", "red", "Can't reach Initia: " + err, null, null));
    }
    return Initia.D("t", "check", "at", Now(), "game", game, "checks", list);
  }

  // One module from Supervisor.Snapshot(): {name, label, state, error, note, restarts, since, hint, ...}.
  static Dictionary<string, object> ModuleCheck(Dictionary<string, object> d) {
    string name = Initia.S(d, "name") ?? "?", state = Initia.S(d, "state") ?? "red";
    if (state == "starting") state = "amber";
    if (state != "green" && state != "amber" && state != "red" && state != "off") state = "red";
    string detail = Initia.S(d, "error") ?? Initia.S(d, "note");
    string hint = Initia.S(d, "hint");
    if ((state == "amber" || state == "red") && hint != null) detail = (detail != null ? detail + ". " : "") + hint;
    int restarts = 0; try { restarts = Convert.ToInt32(d.ContainsKey("restarts") ? d["restarts"] : 0); } catch { }
    if (restarts > 0) detail = (detail != null ? detail + " · " : "") + restarts + (restarts == 1 ? " restart" : " restarts");
    return Check("mod:" + name, "modules", Initia.S(d, "label") ?? name, state, detail, state == "amber" || state == "red" ? "retry:" + name : null, "Restart");
  }

  // Crew B's registry, if this build has it (Supervisor.cs). null: it doesn't.
  static List<Dictionary<string, object>> SupervisorSnapshot() {
    try {
      var t = typeof(BardApp).Assembly.GetType("Supervisor");
      if (t == null) return null;
      var m = t.GetMethod("Snapshot", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, Type.EmptyTypes, null);
      if (m == null) return null;
      var items = m.Invoke(null, null) as IEnumerable;
      if (items == null) return null;
      var list = new List<Dictionary<string, object>>();
      foreach (var o in items) { var d = o as Dictionary<string, object>; if (d != null) list.Add(d); }
      return list;
    } catch (Exception e) { Log("Supervisor snapshot failed: " + e.Message); return null; }
  }
  static bool SupervisorRetry(string name) {
    try {
      var t = typeof(BardApp).Assembly.GetType("Supervisor");
      var m = t == null ? null : t.GetMethod("Retry", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(string) }, null);
      if (m == null) return false;
      m.Invoke(null, new object[] { name });
      return true;
    } catch (Exception e) { Log("Supervisor retry " + name + " failed: " + e.Message); return false; }
  }

  // A check's Fix button. Most are the face pre-flight's (Face.cs RunFix).
  void WelcomeFix(FaceWindow from, string fix) {
    Log("Ready for Friday: fix " + fix);
    if (fix.StartsWith("retry:")) { if (!SupervisorRetry(fix.Substring(6))) RunFix(fix.Substring(6) == "ears" ? "ears.restart" : fix); }
    else if (fix == "bridge.on") { string note = WelcomeBridge(); if (note != null) MessageBox.Show(note, Brand.Name); }
    else if (fix == "face.on") WelcomeFace(true);
    else if (fix == "autostart.on") { Setup.Autostart = true; Handover.TakeStartup(); autoItem.Checked = true; }
    else if (fix == "pair") { welView = "welcome"; from.Post(Initia.D("t", "view", "view", "welcome")); from.Post(WelcomeState(null)); var _p = WelcomePair(from); return; }
    else RunFix(fix);
  }
}
