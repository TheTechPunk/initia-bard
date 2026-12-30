// Initia Bard: a tray app that plays Initia's music cues in Pocket Bard.
// First run opens Setup (Pocket Bard, Java Access Bridge, Initia, pairing). After that it sits in the tray,
// checks Initia every 2 seconds, and switches Pocket Bard's scene and music state by name through the bridge.
// All bridge work runs on the UI thread (the bridge needs this thread's message pump); network calls don't.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

static class Program {
  [STAThread]
  static void Main(string[] args) {
    bool first;
    // Build check only (release.yml): shows Lore's face host on a test page, saves a screenshot, quits.
    if (args.Length >= 3 && args[0] == "--face-demo") { FaceDemo.Run(args[1], args[2]); return; }
    // Build check only (release.yml): renders the start-up splash off screen into PNG frames (Splash.cs).
    if (args.Length >= 2 && args[0] == "--splash-demo") { Environment.ExitCode = Splash.Demo(args[1]); return; }
    // Install.cs: "--install" / "--uninstall" (Settings › Apps runs that one), each with "--quiet" for the build check.
    // Double-clicked .loreconfig (ConfigTransfer.cs): import it, then start as usual (or tell the running copy's user).
    int imp = Array.IndexOf(args, "--import");
    if (imp >= 0 && imp + 1 < args.Length) {
      Application.EnableVisualStyles();
      bool running; using (var probe = new Mutex(false, @"Local\InitiaBard")) { running = !probe.WaitOne(0); if (!running) probe.ReleaseMutex(); }
      if (running) { MessageBox.Show("Quit Lore Desktop or " + Brand.OldApp + " first (right-click its tray icon › Quit), then open the file again.", Brand.Name); return; }
      ConfigTransfer.ImportWithDialog(args[imp + 1]);
      args = new string[0];
    }
    if (args.Contains("--install") || args.Contains("--uninstall") || args.Contains("--export-config") || args.Contains("--import-config")) {
      Application.EnableVisualStyles();
      Environment.ExitCode = Installer.RunCommand(args); return;
    }
    bool updated = args.Contains("--updated"), handover = updated || args.Contains("--handover");
    using (var m = new Mutex(true, @"Local\InitiaBard", out first)) {
      // Just updated or installed: the old copy is still quitting, so wait for it.
      if (!first && handover) { try { first = m.WaitOne(TimeSpan.FromSeconds(30)); } catch (AbandonedMutexException) { first = true; } }
      // Lore Desktop while Initia Bard runs: offer to close it and take over (same pairing, same folder).
      if (!first && !handover && Brand.IsLore && Process.GetProcessesByName("InitiaBard").Length > 0) {
        Application.EnableVisualStyles();
        if (MessageBox.Show(Brand.OldApp + " is running. Close it and run Lore Desktop 2.0 instead? Same pairing, same settings.", Brand.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) {
          foreach (var p in Process.GetProcessesByName("InitiaBard")) { try { p.Kill(); p.WaitForExit(5000); } catch { } }
          Ears.KillStale();
          try { first = m.WaitOne(TimeSpan.FromSeconds(10)); } catch (AbandonedMutexException) { first = true; }
        } else return;
      }
      // A copy outside the install folder: offers to install itself, or hands over to the installed copy.
      if (!handover && !args.Contains("--here")) {
        Application.EnableVisualStyles();
        bool forwarded = false;
        try { forwarded = Installer.OfferOrForward(!first); } catch (Exception e) { BardApp.Log("Install check failed: " + e.Message); }
        if (forwarded) { if (first) m.ReleaseMutex(); return; }
      }
      if (!first) { MessageBox.Show("Lore Desktop or " + Brand.OldApp + " is already running (look for its icon in the tray).", Brand.Name); return; }
      // Crashes are logged and queued for Initia (Reports.cs), then sent on the next start or poll.
      Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
      Application.ThreadException += (s, e) => { BardApp.Log("Unexpected error: " + e.Exception); Reports.Add("unhandled-exception", e.Exception); };
      AppDomain.CurrentDomain.UnhandledException += (s, e) => { var x = e.ExceptionObject as Exception; if (x != null) { BardApp.Log("Crash: " + x); Reports.Add("crash", x); } };
      Application.EnableVisualStyles();
      Application.SetCompatibleTextRenderingDefault(false);
      Splash.Show(); // Lore Desktop only: Lore powering on while the modules come up (Splash.cs)
      Application.Run(new BardApp(args.Contains("--setup"), updated, args.Contains("--installed")));
    }
  }
}

partial class BardApp : ApplicationContext {
  BardSettings settings;
  readonly NotifyIcon tray = new NotifyIcon();
  readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
  readonly ToolStripMenuItem statusItem = new ToolStripMenuItem("Starting...") { Enabled = false };
  readonly ToolStripMenuItem pauseItem = new ToolStripMenuItem("Pause music cues");
  readonly ToolStripMenuItem autoItem = new ToolStripMenuItem("Start with Windows");
  Initia initia; PbNow now; DateTime lastRead = DateTime.MinValue, lastScenes = DateTime.MinValue;
  string sentScenes = ""; bool busy, bridgeStarted, warnedOffline; int failures; string lastProblem;
  Dictionary<string, object> pendingCatalog;
  bool catalogAsked; // Initia said it has no library scan: answered once per run (saved scan, or a nudge to Re-scan)
  SetupForm setupForm;
  readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer();
  readonly ToolStripMenuItem updateItem = new ToolStripMenuItem("Check for updates");
  bool justUpdated, updating; DateTime lastDiag = DateTime.MinValue;

  public BardApp(bool forceSetup, bool updated, bool installed) {
    justUpdated = updated;
    settings = Setup.Load();
    Mic.Blocked = settings.table; // Table.cs: before AddMicMenu starts the mic
    ProcLoop.StartKeeper(); // keeps Pocket Bard's level where "Hear Pocket Bard on this computer" wants it
    PocketBard.Log = Log;
    Log(Brand.Name + " " + Brand.LabelAndVersion + " started" + (Installer.RunningInstalled ? " (installed)." : " from " + Installer.Self + "."));
    // Installed: keep Settings › Apps showing the version that runs now (it changes with every self-update).
    if (Installer.RunningInstalled) try { Installer.Register(); } catch (Exception e) { Log("Couldn't refresh the Settings › Apps entry: " + e.Message); }
    // Right-click: quick commands first; settings under Settings (until the Config tab is final).
    var menu = new ContextMenuStrip();
    menu.Items.Add(statusItem);
    menu.Items.Add(new ToolStripSeparator());
    // Open chat, Ask or note and Undo went with the desktop chat window (bloat review, 2026-12-16).
    menu.Items.Add(new ToolStripMenuItem("Open Lore in Initia", null, delegate { OpenInitia("/#/lore"); }) { Font = new Font(menu.Font, FontStyle.Bold) });
    menu.Items.Add(new ToolStripSeparator());
    if (Brand.IsLore) menu.Items.Add(new ToolStripMenuItem(Brand.MusicLabel) { Enabled = false });
    menu.Items.Add("Next track", null, delegate { Quick("pb.next", null); });
    var combatItem = new ToolStripMenuItem("Combat music", null, delegate { Quick("combat.toggle", null); });
    menu.Items.Add(combatItem);
    menu.Items.Add(pauseItem);
    pauseItem.Click += delegate { pauseItem.Checked = !pauseItem.Checked; Log(pauseItem.Checked ? "Cues paused." : "Cues resumed."); };
    menu.Items.Add("Mark this moment", null, delegate { Quick("mark.tap", "Marked."); });
    var muteItem = new ToolStripMenuItem("Mute Lore (off the record)", null, delegate { Quick("pause.toggle", null); }) { ToolTipText = "No recording and no Hey Lore until you press it again (the same as /listen pause)." };
    menu.Items.Add(muteItem);
    menu.Items.Add(new ToolStripSeparator());
    if (Brand.IsLore) menu.Items.Add("Ready for Friday?", null, delegate { ShowFridayCheck(); }); // Welcome.cs
    var settingsItem = new ToolStripMenuItem("Settings");
    var sm = settingsItem.DropDown;
    sm.Items.Add("Config...", null, delegate { ShowConfig(); }); // moved here from the face's right-click menu (2026-12-16)
    sm.Items.Add("Check Pocket Bard now", null, delegate { CheckNow(); });
    sm.Items.Add("Re-scan Pocket Bard library (about 5 min)", null, delegate { Rescan(); });
    sm.Items.Add("Setup...", null, delegate { OpenSetup(); });
    sm.Items.Add(new ToolStripSeparator());
    autoItem.Checked = Setup.Autostart;
    autoItem.Click += delegate { Setup.Autostart = !Setup.Autostart; autoItem.Checked = Setup.Autostart; };
    sm.Items.Add(autoItem);
    AddFaceMenu(sm);
    AddDeckMenu(sm);
    AddMicMenu(sm);
    // Lore's music: which recording device (the virtual cable Pocket Bard plays into) Lore streams to the voice channel.
    var musicItem = new ToolStripMenuItem("Lore's music device");
    musicItem.DropDownItems.Add("(loading)");
    musicItem.DropDownOpening += delegate { FillMusicMenu(musicItem); };
    sm.Items.Add(musicItem);
    sm.Items.Add(new ToolStripSeparator());
    sm.Items.Add("Open log", null, delegate { try { Process.Start("notepad.exe", "\"" + Setup.LogFile + "\""); } catch { } });
    sm.Items.Add("Open Lore's ears log (table recording)", null, delegate { try { Process.Start("notepad.exe", "\"" + Ears.LogFile + "\""); } catch { } });
    sm.Items.Add(new ToolStripSeparator());
    sm.Items.Add("Copy diagnostics", null, delegate { CopyDiagnostics(); });
    sm.Items.Add("Export config...", null, delegate { ConfigTransfer.ExportWithDialog(); });
    sm.Items.Add("Import config...", null, delegate { if (ConfigTransfer.ImportWithDialog(null)) Restart(); });
    AddHandsMenu(sm); // Hands.cs: Claude drives the cloud test box (off unless ticked there)
    AddInstallMenu(sm);
    // Settings stay here until the Config tab is final (Director, 2026-12-03); then a single "Config..." replaces them.
    menu.Items.Add(settingsItem);
    menu.Items.Add(new ToolStripSeparator());
    updateItem.Text = "Check for updates (now " + Initia.Version + ")";
    // By hand: Initia Bard itself, then Lore's ears (a new ears release comes without a new Initia Bard sometimes).
    updateItem.Click += async delegate { await CheckUpdate(true); if (initia != null) await Ears.Ensure(settings.url, Setup.Unprotect(settings.deviceKey)); };
    menu.Items.Add(updateItem);
    if (Brand.IsLore) menu.Items.Add("About " + Brand.Name + " " + Brand.Label + "...", null, delegate { using (var f = new AboutForm()) f.ShowDialog(); });
    menu.Items.Add("Quit", null, delegate { Quit(); });
    menu.Opening += delegate {
      bool ready = initia != null;
      foreach (ToolStripItem it in new ToolStripItem[] { combatItem, muteItem }) it.Enabled = ready;
      muteItem.Checked = LorePaused;
    };
    TableMenu(menu); // Table.cs: a table display hides the Director's Lore link and face
    tray.ContextMenuStrip = menu;
    tray.DoubleClick += delegate { OpenSetup(); };
    SetIcon("grey", Brand.Name + ": starting");
    tray.Visible = true;

    timer.Interval = Math.Max(1, settings.pollSeconds) * 1000;
    timer.Tick += async delegate { await Tick(); };
    // Updates: a minute after start, then every hour.
    updateTimer.Interval = 60 * 1000;
    updateTimer.Tick += async delegate { updateTimer.Interval = 3600 * 1000; await CheckUpdate(false); if (initia != null) await Ears.Ensure(settings.url, Setup.Unprotect(settings.deviceKey)); };
    if (justUpdated) { Log("Updated to " + Initia.Version + "."); tray.ShowBalloonTip(4000, Brand.Name, "Updated to " + Initia.Version + "." + (Installer.Installed ? "" : " New: install Lore properly (Start menu, uninstaller): right-click › Install on this PC..."), ToolTipIcon.Info); }
    else if (installed) tray.ShowBalloonTip(6000, Installer.Title, "Installed. Find Lore in the Start menu; uninstall it from Settings › Apps.", ToolTipIcon.Info);
    else if (!Installer.RunningInstalled && !Installer.Installed) tray.ShowBalloonTip(6000, Brand.Name, "Install Lore properly (Start menu, uninstaller): right-click here › Install on this PC...", ToolTipIcon.Info);
    if (forceSetup || !Ready()) { Splash.Done("Setup first, sir."); OpenSetup(); } else { Begin(); if (Brand.IsLore) MaybeWelcomeBack(); } // Welcome.cs
    // Retired Lore Desktop 1.0 (Initia Bard): the installed Lore removes an old 1.0 install it finds (Install.cs).
    if (Installer.RunningInstalled) System.Threading.Tasks.Task.Run(() => Handover.RetireInitiaBard());
  }

  // Tray quick commands: the Stream Deck's commands (Deck.cs), answered with a balloon only when they fail or say so.
  async void Quick(string cmd, string okText) {
    var r = await DeckCommand(cmd, new Dictionary<string, object>(), new LocalApi.Client { name = "tray" });
    bool ok = Equals(r.ContainsKey("ok") ? r["ok"] : null, true);
    if (!ok) tray.ShowBalloonTip(4000, "Lore", Initia.S(r, "error") ?? "That didn't work.", ToolTipIcon.Warning);
    else if (okText != null) tray.ShowBalloonTip(2000, "Lore", okText, ToolTipIcon.Info);
  }
  void OpenInitia(string hash) { try { Process.Start(settings.url.TrimEnd('/') + hash); } catch (Exception e) { Log("Couldn't open Initia: " + e.Message); } }

  // The last 300 log lines plus versions, for pasting into any Claude thread (the live stream is in Initia too).
  void CopyDiagnostics() {
    try {
      var lines = File.Exists(Setup.LogFile) ? File.ReadAllLines(Setup.LogFile) : new string[0];
      var text = Brand.Name + " " + Initia.Version + " on " + Environment.MachineName + " (" + Environment.OSVersion + ")\r\n" +
        "Ears: " + Ears.State + " · Face: " + (FaceOn ? "on" : "off") + " · Stream Deck keys: " + (DeckOn ? "on" : "off") + " · Push link: " + (PushOn ? "up since " + push.Since.ToString("HH:mm") : "down (2 s poll)") + (push != null && push.Drops > 0 ? ", " + push.Drops + " drops" : "") + " · Installed: " + Installer.RunningInstalled + "\r\n\r\n" +
        Supervisor.Text() + "\r\n\r\n" +
        string.Join("\r\n", lines.Skip(Math.Max(0, lines.Length - 300))) + "\r\n\r\nHealth JSON (the same as GET /health):\r\n" + Supervisor.HealthJson();
      Clipboard.SetText(text);
      tray.ShowBalloonTip(2500, Brand.Name, "Diagnostics copied (last 300 log lines).", ToolTipIcon.Info);
    } catch (Exception e) { Log("Copy diagnostics failed: " + e.Message); }
  }

  void Restart() { Quit(); try { Process.Start(new ProcessStartInfo(Brand.ExePath, "--handover") { UseShellExecute = false }); } catch (Exception e) { Log("Restart failed: " + e.Message); } }

  void Quit() { StopSupervising(); tray.Visible = false; timer.Stop(); StopPush(); if (FaceOn) StopFace(); StopDeck(); Ears.Stop(); ProcLoop.Shutdown(); ExitThread(); }

  // Install.cs from the tray: "Install on this PC..." for a loose copy, "Uninstall..." for the installed one.
  void AddInstallMenu(ToolStrip menu) {
    if (!Installer.RunningInstalled) {
      menu.Items.Add("Install on this PC...", null, delegate {
        using (var f = new InstallForm()) {
          if (f.ShowDialog() != DialogResult.OK) return;
          try { Installer.Install(f.Result); }
          catch (Exception e) { Log("Install failed: " + e.Message); MessageBox.Show("Couldn't install: " + e.Message, Installer.Title); return; }
        }
        Quit();
        Installer.StartInstalled("--installed");
      });
    } else {
      menu.Items.Add("Uninstall...", null, delegate {
        bool removeData;
        using (var f = new UninstallForm()) { if (f.ShowDialog() != DialogResult.OK) return; removeData = f.RemoveData; }
        Quit();
        try { Installer.Uninstall(removeData); } catch (Exception e) { Log("Uninstall failed: " + e.Message); }
      });
    }
  }

  static void FillMusicMenu(ToolStripMenuItem parent) {
    parent.DropDownItems.Clear();
    string chosen = Audio.Chosen, inUse = Audio.InUse;
    List<string> devs; try { devs = Audio.Devices(); } catch { devs = new List<string>(); }
    var auto = new ToolStripMenuItem("Automatic (first virtual cable)") { Checked = chosen == "" };
    auto.Click += delegate { Audio.Choose("", true); };
    parent.DropDownItems.Add(auto);
    parent.DropDownItems.Add(new ToolStripSeparator());
    foreach (var d in devs) {
      string name = d;
      var it = new ToolStripMenuItem(name + (name == inUse ? "   (playing)" : "")) { Checked = chosen != "" && Audio.Pick(new List<string> { name }, chosen) == 0 };
      it.Click += delegate { Audio.Choose(name, true); };
      parent.DropDownItems.Add(it);
    }
    if (devs.Count == 0) parent.DropDownItems.Add(new ToolStripMenuItem("No recording devices found") { Enabled = false });
    if (chosen != "" && !devs.Any(d => Audio.Pick(new List<string> { d }, chosen) == 0))
      parent.DropDownItems.Add(new ToolStripMenuItem("Saved: " + chosen + " (not plugged in)") { Checked = true, Enabled = false });
    // Direct only (ProcLoop.cs): which apps go to the voice channel, and whether each is heard here too.
    if (ProcLoop.Supported) {
      bool direct = Audio.DirectSelected();
      string why = "Works when Lore's music comes from Pocket Bard (direct)";
      foreach (var s in ProcLoop.Sources) {
        var src = s;
        parent.DropDownItems.Add(new ToolStripSeparator());
        var send = new ToolStripMenuItem("Send " + src.Label + " to the voice channel") { Checked = src.Capture, Enabled = direct,
          ToolTipText = direct ? "Untick: Lore stops playing " + src.Label + " to Discord" : why };
        send.Click += delegate { ProcLoop.Set(src, !src.Capture, null, true); };
        parent.DropDownItems.Add(send);
        var hear = new ToolStripMenuItem("Hear " + src.Label + " on this computer") { Checked = src.Listen, Enabled = direct && src.Capture,
          ToolTipText = direct ? "Untick: " + src.Label + " goes quiet here and still plays in the voice channel" : why };
        hear.Click += delegate { ProcLoop.Set(src, null, !src.Listen, true); };
        parent.DropDownItems.Add(hear);
      }
    }
  }

  bool Ready() { return Setup.Unprotect(settings.deviceKey) != null && Setup.BridgeDllFolder(settings) != null; }

  void Begin() {
    settings = Setup.Load();
    Mic.Blocked = settings.table;
    initia = new Initia(settings.url, Setup.Unprotect(settings.deviceKey));
    // The splash (Splash.cs) waits for these; each reports in as the supervisor sees it come up (Supervise.cs),
    // and it closes after 15 s regardless.
    Splash.Expect("initia"); Splash.Expect("pb"); Splash.Expect("ears");
    if (settings.localApi || (facePrefs != null && facePrefs.on && !TableMode)) Splash.Expect("api");
    if (facePrefs != null && facePrefs.on && !TableMode) Splash.Expect("face");
    if (Mic.On) Splash.Expect("mic");
    timer.Start();
    updateTimer.Start();
    StartPush(); // Push.cs: cues the moment they're queued; the 2 s poll above stays as the fallback
    // Pocket Bard's bridge, Lore's ears (they idle until a game starts), the Local API, Lore's face and the local mic
    // all start and heal under the supervisor (Supervise.cs): one failing never stops the others.
    Supervise();
  }

  void OpenSetup() {
    // Lore Desktop: the Welcome page (Welcome.cs) instead of this form, unless it can't show.
    if (Brand.IsLore && OpenWelcomeInstead()) return;
    if (setupForm != null && !setupForm.IsDisposed) { setupForm.Activate(); return; }
    timer.Stop();
    setupForm = new SetupForm(settings, delegate { bridgeStarted = bridgeStarted || PbBridge.Ready; });
    setupForm.FormClosed += delegate { settings = Setup.Load(); autoItem.Checked = Setup.Autostart; if (Ready()) Begin(); else SetIcon("grey", Brand.Name + ": not set up (double-click)"); };
    setupForm.Show();
  }

  async Task Tick() {
    if (busy) return;
    busy = true;
    try {
      long hwnd = PocketBard.Window();
      // A push nudge (Push.cs): poll first. Reading Pocket Bard can take a second or more, and the cue is waiting.
      bool kicked = kickPending; kickPending = false;
      if (!StandingBy && !kicked && (DateTime.Now - lastRead).TotalSeconds >= 6) {
        if (!PbBridge.Ready) now = new PbNow { running = hwnd != 0 }; // the supervisor is bringing the bridge back
        else try { now = PocketBard.Read(hwnd); pbReadFails = 0; } catch (Exception e) { now = new PbNow { running = hwnd != 0 }; pbReadFails++; pbReadError = e.Message; Log("Read failed: " + e.Message); }
        lastRead = DateTime.Now;
      }
      var body = Initia.D("accept", !StandingBy && hwnd != 0 && !pauseItem.Checked, "now", now != null ? now.ToJson() : null);
      if (DeckOn) body["deck"] = true;
      var list = string.Join("|", PocketBard.SceneList);
      if (list != "" && (list != sentScenes || (DateTime.Now - lastScenes).TotalMinutes >= 10)) { body["scenes"] = PocketBard.SceneList.ToList(); sentScenes = list; lastScenes = DateTime.Now; }
      if (kicked) nudgeToPoll = nudgeSw.ElapsedMilliseconds;
      var r = await initia.Poll(body);
      if (SyncTableRole(r)) return; // Table.cs: Initia changed this PC's role; restarting into it
      if (failures > 0) timer.Interval = Math.Max(1, settings.pollSeconds) * 1000;
      SyncStandby(r); LaunchWanted(r, hwnd != 0); // StandBy.cs: who plays and records
      failures = 0; warnedOffline = false;
      Splash.Step("initia", true);
      OnPollDeck(r);
      if (StandingBy) { }
      else if (pendingCatalog != null) { var c = pendingCatalog; pendingCatalog = null; await SendCatalog(c); }
      else if (r.ContainsKey("needCatalog") && Equals(r["needCatalog"], true) && !catalogAsked) { catalogAsked = true; OfferSavedCatalog(); }
      if (!StandingBy) await SendSounds(r.ContainsKey("needSounds") && Equals(r["needSounds"], true));
      var cue = r.ContainsKey("cue") ? r["cue"] as Dictionary<string, object> : null;
      if (cue != null) await RunCue(cue);
      else if (pendingAmb != null) FinishAmbience();
      var pic = r.ContainsKey("portrait") ? r["portrait"] as Dictionary<string, object> : null;
      if (pic != null) await SavePortrait(pic);
      var cmod = r.ContainsKey("codexMod") ? r["codexMod"] as Dictionary<string, object> : null;
      if (cmod != null) await UpdateCodexMod(cmod);
      string what = now == null || !now.running ? "Pocket Bard closed" : (now.scene ?? "nothing playing") + (now.state != null ? " · " + now.state : "");
      if (StandingBy) SetIcon("green", Brand.Name + ": " + standby + " plays and records");
      else SetIcon(hwnd == 0 ? "amber" : "green", Brand.Name + (TableMode ? " (table display)" : "") + ": connected · " + what);
      if (justUpdated) { justUpdated = false; Updater.Cleanup(); }
      var flush = Reports.Flush(initia); // queued error reports, in the background
      if ((DateTime.Now - lastDiag).TotalSeconds >= 5) { lastDiag = DateTime.Now; var _d = Diag.Flush(initia); } // live diagnostics
      lastProblem = null;
    } catch (InitiaException e) {
      if (e.Status == 401) { Problem("Not paired any more: open Setup and pair again."); timer.Stop(); }
      else Backoff(e.Message);
    } catch (Exception e) { Backoff(e.Message); }
    finally { busy = false; PushDeck(); AfterTick(); }
  }

  long runningCue;
  // Ambience rows a newer order cut short, and the scene they belong to: finished once nothing else is waiting.
  Dictionary<string, int> pendingAmb; string pendingAmbScene;
  void FinishAmbience() {
    var amb = pendingAmb; pendingAmb = null;
    if (now == null || now.scene != pendingAmbScene || PocketBard.Window() == 0) return;
    try {
      cueRunning = true; runningCue = long.MaxValue; PocketBard.NewerWaiting = false; PocketBard.Stage = delegate { };
      now = PocketBard.Switch(null, null, null, amb); lastRead = DateTime.Now;
    } catch (Exception e) { Log("Ambience: couldn't finish the rows a newer order cut short (" + e.Message + ")"); }
    finally { cueRunning = false; }
  }
  // Progress goes out in order, in the background: Pocket Bard never waits for Initia.
  Task stageChain = Task.CompletedTask;
  void SendStage(object id, string stage, long ms) {
    var ini = initia; if (ini == null) return;
    stageChain = stageChain.ContinueWith(_ => { try { ini.CueStage(Initia.D("id", id, "stage", stage, "ms", ms)).Wait(4000); } catch { } }, TaskScheduler.Default);
  }

  async Task RunCue(Dictionary<string, object> cue) {
    string scene = Initia.S(cue, "scene"), state = Initia.S(cue, "state"), src = Initia.S(cue, "source"), variation = Initia.S(cue, "variation");
    // ambience: { "Location": 2, "Rain": 1, ... } (levels 0-3); absent = leave the ambience alone.
    Dictionary<string, int> amb = null;
    var ad = cue.ContainsKey("ambience") ? cue["ambience"] as Dictionary<string, object> : null;
    if (ad != null) { amb = new Dictionary<string, int>(); foreach (var kv in ad) { int lv; if (int.TryParse(Convert.ToString(kv.Value), out lv)) amb[kv.Key] = Math.Max(0, Math.Min(3, lv)); } }
    Log("Cue " + Initia.S(cue, "id") + " from " + src + ": scene=" + scene + " state=" + state + (variation != null ? " variation=" + variation : "") + (cue.ContainsKey("intensity") ? " intensity=" + Convert.ToString(cue["intensity"]) : "") + (cue.ContainsKey("pause") ? " pause=" + Convert.ToString(cue["pause"]) : "") + (amb != null ? " ambience=" + string.Join(",", amb.Select(kv => kv.Key + ":" + kv.Value)) : ""));
    var tl = cue.ContainsKey("tags") ? cue["tags"] as System.Collections.IEnumerable : null;
    PocketBard.CueTags = tl != null && !(tl is string) ? tl.OfType<string>().ToList() : null;
    var done = Initia.D("id", cue["id"]);
    string via = CueVia(); object waited = cue.ContainsKey("waited") ? cue["waited"] : null;
    var sw = Stopwatch.StartNew();
    if (scene != null || amb != null) pendingAmb = null;
    long cid; long.TryParse(Initia.S(cue, "id"), out cid); runningCue = cid; PocketBard.NewerWaiting = false;
    long liveAt = -1; object cueId = cue["id"];
    PocketBard.Stage = st => { if (st == "live") { if (liveAt >= 0) return; liveAt = sw.ElapsedMilliseconds; } SendStage(cueId, st, sw.ElapsedMilliseconds); };
    PocketBard.Interrupted = false;
    try {
      cueRunning = true; PushDeck();
      // intensity (0-100) and pause (true = pause, false = play): the cloud box's real-input controls (PocketBard.cs).
      int? inten = null; int iv; if (cue.ContainsKey("intensity") && cue["intensity"] != null && int.TryParse(Convert.ToString(cue["intensity"]), out iv)) inten = iv;
      bool? pause = cue.ContainsKey("pause") && cue["pause"] is bool ? (bool?)(bool)cue["pause"] : null;
      // mix: { "Master": 80, "Music": 90, "Ambience": 60, "One-shots": 90 } -> Pocket Bard's own Audio Settings sliders.
      Dictionary<string, int> mix = null;
      var md = cue.ContainsKey("mix") ? cue["mix"] as Dictionary<string, object> : null;
      if (md != null) { mix = new Dictionary<string, int>(); foreach (var kv in md) { int lv; if (int.TryParse(Convert.ToString(kv.Value), out lv)) mix[kv.Key] = lv; } }
      if (scene != null || state != null || variation != null || amb != null || (inten == null && pause == null && mix == null)) now = PocketBard.Switch(scene, state, variation, amb);
      if (mix != null) { now = PocketBard.SetMix(mix); done["mix"] = PocketBard.LastMix; }
      if (inten != null) now = PocketBard.SetIntensity(inten.Value);
      if (pause != null) now = PocketBard.SetPlaying(!pause.Value);
      if (mix != null || inten != null || pause != null) PocketBard.Stage("live"); // these are done when they return
      if (PocketBard.Interrupted && amb != null) { pendingAmb = amb; pendingAmbScene = now.scene; }
      // Was there really sound to send? null when Lore isn't sending music to a channel at all.
      var loud = ProcLoop.Pb.Level.Loudest(2500);
      done["sound"] = loud == null ? null : (object)(loud.Value > 0.0005f);
      lastRead = DateTime.Now;
      pbStuckAt = DateTime.MinValue;
      Log("  done in " + sw.ElapsedMilliseconds + " ms: now " + now.scene + " / " + now.state + (PocketBard.LastNote != null ? " (" + PocketBard.LastNote + ")" : ""));
      done["ok"] = true; done["now"] = now.ToJson();
      if (PocketBard.LastNote != null) done["note"] = PocketBard.LastNote;
    } catch (Exception e) {
      Log("  failed: " + e.Message);
      pbStuckAt = DateTime.Now;
      Reports.Add("pb-switch-failed", e, new Dictionary<string, string> { { "scene", scene }, { "state", state }, { "source", src }, { "pb_scene", now != null ? now.scene : null }, { "pb_running", now != null ? now.running.ToString() : null } });
      done["ok"] = false; done["error"] = e.Message;
      tray.ShowBalloonTip(4000, Brand.Name, "Couldn't play " + (scene ?? state) + ": " + e.Message, ToolTipIcon.Warning);
    }
    cueRunning = false; pbPendingUntil = DateTime.MinValue; PushDeck();
    // Latency for Initia (music_cues.timing): queued -> taken (Initia's clock), Pocket Bard's switch, push or poll.
    done["timing"] = Initia.D("waited", waited, "switch", sw.ElapsedMilliseconds, "via", via, "nudge", via == "push" ? (object)nudgeToPoll : null, "live", liveAt >= 0 ? (object)liveAt : null);
    if (waited != null) Log("  reached via " + via + " after " + waited + " ms in Initia" + (via == "push" ? " (nudge to poll " + nudgeToPoll + " ms)" : "") + ".");
    await initia.Done(done);
  }

  // A portrait the Director picked in Lore: copy it into the Portraits folder (Filen syncs it from there, and the
  // Codex mod imports it). Never overwrites: an existing Name.png makes this one Name-2.png, and so on.
  async Task SavePortrait(Dictionary<string, object> job) {
    string id = Initia.S(job, "id"), folder = Initia.S(job, "folder") ?? "", file = Initia.S(job, "file") ?? "", url = Initia.S(job, "url");
    var done = Initia.D("id", job["id"]);
    string tmp = null;
    try {
      string root = settings.portraitsDir;
      if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        throw new Exception("Portraits folder not found: " + root + ". Set \"portraitsDir\" in " + Path.Combine(Setup.Home, "settings.json") + ".");
      // Initia sends known folder names and clean file names; check anyway so nothing lands outside the folder.
      if (folder == "" || folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || folder.Contains("..")) throw new Exception("Bad folder name: " + folder);
      if (file == "" || Path.GetFileName(file) != file || !(file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))) throw new Exception("Bad file name: " + file);
      if (url == null || !url.StartsWith("/bard/portrait/")) throw new Exception("Bad portrait link");
      string dir = Path.Combine(root, folder);
      Directory.CreateDirectory(dir);
      string stem = Path.GetFileNameWithoutExtension(file), ext = Path.GetExtension(file), dest = Path.Combine(dir, file);
      for (int n = 2; File.Exists(dest); n++) { if (n > 99) throw new Exception("Too many copies of " + file); dest = Path.Combine(dir, stem + "-" + n + ext); }
      tmp = dest + ".part";
      await initia.DownloadPortrait(url, tmp);
      File.Move(tmp, dest); tmp = null;
      Log("Portrait " + id + " saved to " + dest);
      done["ok"] = true; done["path"] = folder + "\\" + Path.GetFileName(dest);
      tray.ShowBalloonTip(4000, Brand.Name, "Saved portrait: " + folder + "\\" + Path.GetFileName(dest), ToolTipIcon.Info);
    } catch (Exception e) {
      Log("Portrait " + id + " failed: " + e.Message);
      if (tmp != null) try { File.Delete(tmp); } catch { }
      done["ok"] = false; done["error"] = e.Message;
      tray.ShowBalloonTip(5000, Brand.Name, "Couldn't save the portrait: " + e.Message, ToolTipIcon.Warning);
    }
    try { await initia.PortraitDone(done); } catch (Exception e) { Log("Portrait report failed: " + e.Message); }
  }

  // A newer Initia Codex mod: put it in Codex's mod folder (CodexMod.cs). Codex reloads it and it checks itself in.
  async Task UpdateCodexMod(Dictionary<string, object> job) {
    var done = await CodexMod.Install(initia, job);
    bool ok = Equals(done.ContainsKey("ok") ? done["ok"] : null, true);
    string v = Initia.S(done, "version");
    if (ok && done.ContainsKey("note")) Log("Codex mod: " + Initia.S(done, "note"));
    else if (ok) { Log("Codex mod updated to " + v + " (" + Initia.S(done, "file") + ")"); tray.ShowBalloonTip(4000, Brand.Name, "Codex mod updated to " + v + ". Codex reloads it in a moment.", ToolTipIcon.Info); }
    else {
      Log("Codex mod update failed: " + Initia.S(done, "error"));
      Reports.Add("warn", "codex-mod-update-failed", Initia.S(done, "error"));
      tray.ShowBalloonTip(5000, Brand.Name, "Couldn't update the Codex mod: " + Initia.S(done, "error"), ToolTipIcon.Warning);
    }
    try { await initia.CodexModInstalled(done); } catch (Exception e) { Log("Codex mod report failed: " + e.Message); }
  }

  // Auto-update (Updater.cs). Downloads off the UI thread; swaps only between cues.
  async Task CheckUpdate(bool byHand) {
    if (updating) return;
    if (initia == null) { if (byHand) tray.ShowBalloonTip(3000, Brand.Name, "Finish Setup first.", ToolTipIcon.Info); return; }
    updating = true;
    try {
      var u = await Updater.Fetch(initia);
      if (u == null) { if (byHand) tray.ShowBalloonTip(3000, Brand.Name, Brand.Name + " " + Initia.Version + " is the latest.", ToolTipIcon.Info); return; }
      Log("Update " + u.version + " downloaded and verified.");
      for (int i = 0; busy && i < 30; i++) await Task.Delay(1000);
      if (busy) { Log("Update waits: still busy."); return; }
      busy = true; timer.Stop();
      tray.ShowBalloonTip(3000, Brand.Name, "Updating to " + u.version + "...", ToolTipIcon.Info);
      try { Updater.Install(u, BuildInfo.Build); }
      catch (Exception e) {
        busy = false; timer.Start();
        string where = e is UnauthorizedAccessException ? " Move InitiaBard.exe to a folder you own (Downloads or Documents) and start it from there." : "";
        Log("Update failed: " + e.Message);
        Reports.Add("update-install-failed", e, new Dictionary<string, string> { { "to", u.version } });
        tray.ShowBalloonTip(6000, Brand.Name, "Couldn't install " + u.version + ": " + e.Message + where, ToolTipIcon.Warning);
        return;
      }
      Log("Restarting as " + u.version + ".");
      StopSupervising(); tray.Visible = false; StopDeck(); Ears.Stop(); ProcLoop.Shutdown(); ExitThread();
    } catch (Exception e) {
      Log("Update check failed: " + e.Message);
      var ie = e as InitiaException;
      if (ie != null && ie.Status == 503 && !byHand) return; // updates not set up in Initia yet: stay quiet
      if (ie == null || ie.Status != 0) Reports.Add("update-check-failed", e); // not for "offline"
      if (byHand) tray.ShowBalloonTip(5000, Brand.Name, "Update check failed: " + e.Message, ToolTipIcon.Warning);
    } finally { updating = false; }
  }

  void Backoff(string msg) {
    failures++;
    timer.Interval = Math.Min(30000, Math.Max(settings.pollSeconds * 1000, 2000 * failures));
    if (msg != lastProblem) Log("Problem: " + msg);
    lastProblem = msg;
    SetIcon("red", Brand.Name + ": " + Trim(msg, 50));
    if (failures >= 3 && !warnedOffline) { warnedOffline = true; Reports.Add("warn", "poll-failed", msg); tray.ShowBalloonTip(4000, Brand.Name, msg, ToolTipIcon.Warning); }
  }
  void Problem(string msg) { Log(msg); SetIcon("red", Brand.Name + ": " + Trim(msg, 50)); tray.ShowBalloonTip(5000, Brand.Name, msg, ToolTipIcon.Warning); }

  // StandBy.cs: the Pocket Bard menu items have nothing to do here while another computer plays the music.
  bool StandbyNotice() {
    if (!StandingBy) return false;
    tray.ShowBalloonTip(4000, Brand.Name, standby + " runs Pocket Bard, Spotify and recording. This computer stands by.", ToolTipIcon.Info);
    return true;
  }

  void CheckNow() {
    if (StandbyNotice()) return;
    if (busy || !bridgeStarted) { tray.ShowBalloonTip(3000, Brand.Name, bridgeStarted ? "Busy, try again in a moment." : "Finish Setup first.", ToolTipIcon.Info); return; }
    busy = true;
    try {
      long hwnd = PocketBard.Window();
      if (hwnd == 0) { tray.ShowBalloonTip(3000, Brand.Name, "Pocket Bard is not open.", ToolTipIcon.Info); return; }
      now = PocketBard.Read(hwnd); lastRead = DateTime.Now;
      tray.ShowBalloonTip(4000, Brand.Name, "Pocket Bard: " + (now.scene ?? "nothing playing") + (now.state != null ? ", " + now.state : "") + ". " + PocketBard.SceneList.Count + " scenes seen.", ToolTipIcon.Info);
    } catch (Exception e) { tray.ShowBalloonTip(4000, Brand.Name, e.Message, ToolTipIcon.Warning); }
    finally { busy = false; }
  }

  void Rescan() {
    if (StandbyNotice()) return;
    if (busy || !bridgeStarted) { tray.ShowBalloonTip(3000, Brand.Name, bridgeStarted ? "Busy, try again in a moment." : "Finish Setup first.", ToolTipIcon.Info); return; }
    busy = true;
    tray.ShowBalloonTip(4000, Brand.Name, "Scanning Pocket Bard's library. This takes about 5 minutes; nothing will play. Making Pocket Bard's window tall finds more.", ToolTipIcon.Info);
    try {
      var c = PocketBard.Catalog(Initia.Version);
      try { File.WriteAllText(Path.Combine(Setup.Home, "pb-catalog.json"), new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(c)); } catch { }
      pendingCatalog = c; // sent on the next poll, off the UI thread
      var scenes = c.ContainsKey("scenes") ? ((System.Collections.ICollection)c["scenes"]).Count : 0;
      Log("Catalog: " + scenes + " scenes.");
    } catch (Exception e) { Log("Catalog failed: " + e.Message); Reports.Add("catalog-failed", e); tray.ShowBalloonTip(5000, Brand.Name, "Library scan failed: " + e.Message, ToolTipIcon.Warning); }
    finally { busy = false; }
  }
  async Task SendCatalog(Dictionary<string, object> c) {
    try { var r = await initia.Catalog(c); Log("Catalog sent: " + Initia.S(r, "scenes") + " scenes."); tray.ShowBalloonTip(4000, Brand.Name, "Library sent to Initia: " + Initia.S(r, "scenes") + " scenes.", ToolTipIcon.Info); }
    catch (Exception e) { Log("Catalog upload failed: " + e.Message); Reports.Add("catalog-upload-failed", e); tray.ShowBalloonTip(6000, Brand.Name, "Couldn't send the library to Initia: " + e.Message, ToolTipIcon.Warning); }
  }

  // Initia has no library scan: send the last one saved on this PC, or ask for a Re-scan (it clicks Pocket Bard's
  // filters for about 5 minutes, so it never starts by itself).
  void OfferSavedCatalog() {
    var file = Path.Combine(Setup.Home, "pb-catalog.json");
    try {
      if (File.Exists(file)) {
        var c = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }.Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
        if (c != null && c.ContainsKey("scenes")) { pendingCatalog = c; Log("Initia has no library scan: sending the one saved on " + File.GetLastWriteTime(file).ToString("d MMM") + "."); return; }
      }
    } catch (Exception e) { Log("Saved catalog unreadable: " + e.Message); }
    Log("Initia has no library scan and none is saved here.");
    tray.ShowBalloonTip(8000, Brand.Name, "Initia doesn't have your full Pocket Bard library yet. Right-click this icon and choose Re-scan Pocket Bard library (about 5 minutes, nothing plays).", ToolTipIcon.Info);
  }

  // The per-scene sound catalogue (ambience rows under Environment/Mood/Action, variations, one-shots) lives in
  // pb-sounds.json in this app's folder. It goes to Initia whenever the file changes, or when Initia has none.
  bool soundsAsked;
  async Task SendSounds(bool initiaHasNone) {
    var file = Path.Combine(Setup.Home, "pb-sounds.json");
    var mark = Path.Combine(Setup.Home, "pb-sounds.sent");
    if (!File.Exists(file)) return;
    string stamp = File.GetLastWriteTimeUtc(file).Ticks.ToString();
    string sent = null;
    try { if (File.Exists(mark)) sent = File.ReadAllText(mark).Trim(); } catch { }
    bool force = initiaHasNone && !soundsAsked;
    if (initiaHasNone) soundsAsked = true;
    if (sent == stamp && !force) return;
    try {
      var c = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }.Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
      var r = await initia.Sounds(c);
      File.WriteAllText(mark, stamp);
      Log("Sound catalogue sent: " + Initia.S(r, "scenes") + " scenes.");
    } catch (Exception e) { Log("Sound catalogue upload failed: " + e.Message); Reports.Add("sounds-upload-failed", e); File.WriteAllText(mark, stamp); }
  }

  static string Trim(string s, int n) { return s.Length <= n ? s : s.Substring(0, n - 1) + "…"; }
  // Tray status = phosphor colour of the Bard Die icon (icon/initia-bard-<state>.ico, embedded at build time).
  static readonly Dictionary<string, Icon> icons = new Dictionary<string, Icon>();
  public static Icon BardIcon(string state, Size size) {
    var key = state + size.Width;
    Icon ic;
    if (!icons.TryGetValue(key, out ic)) {
      using (var s = typeof(BardApp).Assembly.GetManifestResourceStream((state.StartsWith("lore-") ? "" : "initia-bard-") + state + ".ico")) ic = new Icon(s, size);
      icons[key] = ic;
    }
    return ic;
  }
  // Lore Desktop shows Lore's face instead (icon/lore-<state>.ico): ready, rec (red dot), listening (bright rim),
  // error (amber), off (grey: starting or not set up). Its tooltip says "Lore Desktop 2.0".
  string iconState = "grey", iconTip = "";
  void SetIcon(string state, string tip) {
    iconState = state; iconTip = tip;
    tray.Icon = BardIcon(Brand.IsLore ? LoreIcon(state) : state, SystemInformation.SmallIconSize);
    tray.Text = Trim(Brand.IsLore && tip.StartsWith(Brand.Name) ? Brand.Name + " " + Brand.Major + "." + Brand.Minor + tip.Substring(Brand.Name.Length) : tip, 63);
    statusItem.Text = Trim(tip.Replace(Brand.Name + ": ", ""), 70);
  }

  string LoreIcon(string state) {
    if (state == "grey") return "lore-off";
    if (state == "red") return "lore-error";
    if (DeckOn) {
      if (Face() == "listening") return "lore-listening";
      if (earsRec ?? ServerFlag("rec")) return "lore-rec";
    }
    return "lore-ready";
  }
  // Recording and Hey Lore change between polls: the ears' updates (Deck.cs) refresh the face in the tray too.
  void RefreshTrayFace() { if (Brand.IsLore) SetIcon(iconState, iconTip); }

  public static void Log(string msg) {
    try {
      Directory.CreateDirectory(Setup.Home);
      if (File.Exists(Setup.LogFile) && new FileInfo(Setup.LogFile).Length > 1024 * 1024) File.Copy(Setup.LogFile, Setup.LogFile + ".old", true);
      if (File.Exists(Setup.LogFile + ".old") && File.Exists(Setup.LogFile) && new FileInfo(Setup.LogFile).Length > 1024 * 1024) File.Delete(Setup.LogFile);
      File.AppendAllText(Setup.LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + msg + Environment.NewLine);
      Diag.Add(msg);
    } catch { }
  }
}


/* ---------------- Setup: four steps, each with a check and a fix ---------------- */
class SetupForm : Form {
  readonly BardSettings s; readonly Action onBridge;
  readonly Label pbStatus = new Label(), jabStatus = new Label(), netStatus = new Label(), pairStatus = new Label(), codeLabel = new Label();
  readonly Button pbBtn = new Button(), jabBtn = new Button(), netBtn = new Button(), pairBtn = new Button(), doneBtn = new Button(), undoBtn = new Button();
  readonly TextBox urlBox = new TextBox(), nameBox = new TextBox();
  readonly CheckBox autoBox = new CheckBox();
  string pairId; System.Windows.Forms.Timer pairTimer;

  public SetupForm(BardSettings settings, Action onBridgeStarted) {
    s = settings; onBridge = onBridgeStarted;
    Text = Brand.Name + " setup"; Icon = BardApp.BardIcon("green", new Size(32, 32)); Width = 560; Height = 560; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
    Font = new Font("Segoe UI", 9.5f);
    var y = 12;
    Controls.Add(new Label { Text = (Brand.IsLore ? "Initia Bard (powered by Lore)" : "Initia Bard") + " plays Initia's music cues in Pocket Bard. It presses Pocket Bard's buttons by name (Java Access Bridge): no keyboard, no mouse, works minimized.", Left = 14, Top = y, Width = 520, Height = 40 });
    y += 48;
    y = Step(y, "1. Pocket Bard", pbStatus, pbBtn, "Check", delegate { CheckPb(); });
    y = Step(y, "2. Java Access Bridge (for your Windows user only)", jabStatus, jabBtn, "Turn on", delegate { FixBridge(); });
    undoBtn.Text = "Turn off"; undoBtn.Left = 340; undoBtn.Top = y - 34; undoBtn.Width = 90; undoBtn.Click += delegate { Setup.TurnOffBridge(); CheckBridge(); }; Controls.Add(undoBtn);
    Controls.Add(new Label { Text = "Initia address", Left = 30, Top = y + 4, Width = 100 });
    urlBox.Left = 130; urlBox.Top = y; urlBox.Width = 300; urlBox.Text = s.url; Controls.Add(urlBox);
    y += 30;
    y = Step(y, "3. Reach Initia", netStatus, netBtn, "Check", async delegate { await CheckNet(); });
    Controls.Add(new Label { Text = "This computer", Left = 30, Top = y + 4, Width = 100 });
    nameBox.Left = 130; nameBox.Top = y; nameBox.Width = 300; nameBox.Text = s.deviceName; Controls.Add(nameBox);
    y += 30;
    y = Step(y, "4. Pair with Initia", pairStatus, pairBtn, "Get code", async delegate { await StartPair(); });
    codeLabel.Left = 30; codeLabel.Top = y; codeLabel.Width = 500; codeLabel.Height = 44; codeLabel.Font = new Font("Segoe UI", 20f, FontStyle.Bold); Controls.Add(codeLabel);
    y += 52;
    autoBox.Text = "Start " + Brand.Name + " when I sign in to Windows"; autoBox.Left = 14; autoBox.Top = y; autoBox.Width = 400; autoBox.Checked = Setup.Autostart || string.IsNullOrEmpty(s.deviceKey); Controls.Add(autoBox);
    doneBtn.Text = "Done"; doneBtn.Left = 430; doneBtn.Top = y + 30; doneBtn.Width = 90; doneBtn.Click += delegate { Save(); Close(); }; Controls.Add(doneBtn);
    Shown += async delegate { CheckPb(); CheckBridge(); if (Setup.BridgeOn()) await CheckNet(); ShowPaired(); };
  }

  int Step(int y, string title, Label status, Button btn, string btnText, EventHandler click) {
    Controls.Add(new Label { Text = title, Left = 14, Top = y, Width = 420, Font = new Font(Font, FontStyle.Bold) });
    status.Left = 30; status.Top = y + 22; status.Width = 300; status.Height = 36; Controls.Add(status);
    btn.Text = btnText; btn.Left = 440; btn.Top = y + 18; btn.Width = 90; btn.Click += click; Controls.Add(btn);
    return y + 62;
  }
  void Ok(Label l, string t) { l.ForeColor = Color.SeaGreen; l.Text = "✓ " + t; }
  void Bad(Label l, string t) { l.ForeColor = Color.Firebrick; l.Text = t; }

  void Save() {
    s.url = urlBox.Text.Trim().TrimEnd('/');
    s.deviceName = nameBox.Text.Trim() == "" ? Environment.MachineName : nameBox.Text.Trim();
    Setup.Save(s);
    try { Setup.Autostart = autoBox.Checked; } catch { }
  }

  void CheckPb() {
    var folder = PocketBard.InstallFolder();
    if (folder == null) Bad(pbStatus, "Pocket Bard isn't open. Open it (download your scenes there), then Check.");
    else Ok(pbStatus, "Pocket Bard is open.");
  }

  void CheckBridge() {
    if (!Setup.BridgeOn()) { Bad(jabStatus, "Off. Turn on, then restart Pocket Bard."); jabBtn.Text = "Turn on"; return; }
    if (Setup.BridgeDllFolder(s) == null) { Bad(jabStatus, "On, but the bridge file isn't copied yet. Open Pocket Bard, then Turn on."); jabBtn.Text = "Turn on"; return; }
    try {
      if (!PbBridge.Ready) { PbBridge.Start(Setup.BridgeDllFolder(s)); onBridge(); }
      long h = PocketBard.Window();
      if (h == 0) { Ok(jabStatus, "On. Open Pocket Bard to test it."); jabBtn.Text = "Check"; return; }
      var n = PocketBard.Read(h);
      Ok(jabStatus, "Working: " + (n.scene ?? "nothing playing") + (n.state != null ? ", " + n.state : "") + ".");
      jabBtn.Text = "Check";
    } catch (Exception e) { Bad(jabStatus, "On, but Pocket Bard isn't answering yet. Restart Pocket Bard, then Check. (" + e.Message + ")"); jabBtn.Text = "Check"; }
  }
  void FixBridge() {
    try {
      if (!Setup.BridgeOn()) {
        Setup.TurnOnBridge();
        BardApp.Log("Java Access Bridge turned on for this user.");
      }
      if (Setup.BridgeDllFolder(s) == null) { s.jabDir = Setup.CopyBridgeDll(PocketBard.InstallFolder()); Setup.Save(s); BardApp.Log("Bridge DLL copied to " + s.jabDir); }
      if (!PbBridge.Ready && PocketBard.Window() != 0) {
        try { PbBridge.Start(Setup.BridgeDllFolder(s)); onBridge(); if (PbBridge.Walk(PocketBard.Window()) != null) throw new Exception("restart"); }
        catch { MessageBox.Show(this, "Now close Pocket Bard completely and open it again, then press Check.", Brand.Name); }
      }
    } catch (Exception e) { Bad(jabStatus, e.Message); return; }
    CheckBridge();
  }

  async Task CheckNet() {
    netBtn.Enabled = false; netStatus.ForeColor = Color.Black; netStatus.Text = "Checking...";
    try { await new Initia(urlBox.Text.Trim(), null).Ping(); Ok(netStatus, "Initia answers."); }
    catch (Exception e) { Bad(netStatus, e.Message); }
    netBtn.Enabled = true;
  }

  void ShowPaired() { if (Setup.Unprotect(s.deviceKey) != null) Ok(pairStatus, "Paired as " + s.deviceName + ". Get code pairs again."); else pairStatus.Text = "Not paired yet."; }

  async Task StartPair() {
    Save();
    pairBtn.Enabled = false; codeLabel.Text = "";
    try {
      var r = await new Initia(s.url, null).PairStart(s.deviceName);
      pairId = Initia.S(r, "pair_id");
      var code = Initia.S(r, "code");
      codeLabel.Text = code.Substring(0, 3) + " " + code.Substring(3);
      pairStatus.ForeColor = Color.Black;
      pairStatus.Text = "In Initia: Settings › Music › type this code › Pair. Waiting...";
      if (pairTimer != null) pairTimer.Stop();
      pairTimer = new System.Windows.Forms.Timer { Interval = 2000 };
      var started = DateTime.Now;
      pairTimer.Tick += async delegate {
        pairTimer.Stop();
        try {
          var c = await new Initia(s.url, null).PairCheck(pairId);
          var st = Initia.S(c, "status");
          if (st == "approved") {
            s.deviceKey = Setup.Protect(Initia.S(c, "key")); s.deviceId = Initia.S(c, "device_id"); Setup.Save(s);
            codeLabel.Text = ""; Ok(pairStatus, "Paired as " + s.deviceName + ". Press Done."); pairBtn.Enabled = true;
            BardApp.Log("Paired as " + s.deviceName + ".");
            return;
          }
          if (st == "expired" || (DateTime.Now - started).TotalMinutes > 10) { codeLabel.Text = ""; Bad(pairStatus, "The code expired. Get a new one."); pairBtn.Enabled = true; return; }
        } catch (Exception e) { pairStatus.Text = "Waiting... (" + e.Message + ")"; }
        pairTimer.Start();
      };
      pairTimer.Start();
    } catch (Exception e) { Bad(pairStatus, e.Message); pairBtn.Enabled = true; }
  }
  protected override void OnFormClosed(FormClosedEventArgs e) { if (pairTimer != null) pairTimer.Stop(); base.OnFormClosed(e); }
}
