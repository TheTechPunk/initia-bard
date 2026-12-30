// Lore Desktop 2.0: which modules the supervisor (Supervisor.cs) looks after in this app, and how it knows they're
// healthy. Names are fixed (Crew A's splash and Crew D's pre-flight read the same registry): pb, ears, face, api, mic.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

partial class BardApp {
  readonly System.Windows.Forms.Timer healthTimer = new System.Windows.Forms.Timer { Interval = 1000 };
  bool supervising;
  string pbReadError; int pbReadFails;
  DateTime faceNotReadySince = DateTime.MinValue;

  // Called from Begin(): registers every module once, then starts the ones that should run.
  void Supervise() {
    if (!supervising) {
      supervising = true;
      Supervisor.Log = Log;
      Supervisor.Extra = HealthFacts;
      Supervisor.Changed += OnModuleChanged;

      Supervisor.Register("pb", "Pocket Bard bridge",
        "Turn on the Java Access Bridge (Setup), then close Pocket Bard completely and open it again.",
        delegate { if (!PbBridge.Ready) { string jab = Setup.BridgeDllFolder(settings); if (jab == null) throw new Exception("Setup hasn't found the Java Access Bridge yet"); PbBridge.Start(jab); } bridgeStarted = PbBridge.Ready; lastRead = DateTime.MinValue; pbReadFails = 0; },
        null,
        PbCheck);

      Supervisor.Register("ears", "Lore's ears (recorder)",
        "Check the internet connection; if it keeps failing, use Check for updates to reinstall the ears.",
        delegate { string key = Setup.Unprotect(settings.deviceKey); if (key != null) { var _e = Ears.Ensure(settings.url, key); } },
        delegate { Ears.Stop(); },
        EarsCheck);

      Supervisor.Register("api", "Local API (Stream Deck, face, ears)",
        "Another app may hold ports 47615-47634; restart the PC if it stays red.",
        delegate { StartDeck(); },
        delegate { StopDeck(); },
        ApiCheck);

      Supervisor.Register("face", "Lore's face",
        "Install or repair the WebView2 Runtime (Microsoft Edge WebView2), then turn the face off and on.",
        delegate { faceNotReadySince = DateTime.MinValue; StartFace(); },
        delegate { if (FaceOn) { faceTimer.Stop(); dragTimer.Stop(); dragging = false; } CloseFaceWindows(); },
        FaceCheck);

      Supervisor.Register("mic", "Lore's mic (local listening)",
        "Pick the mic again in Lore's mic menu, and allow desktop apps to use the microphone in Windows Settings > Privacy.",
        delegate { Mic.Apply(); },
        delegate { Mic.Restart(); },
        MicCheck);

      healthTimer.Tick += delegate { Supervisor.Tick(); };
      healthTimer.Start();
      Supervisor.StartAll();
    } else {
      Supervisor.StartAll();
      Supervisor.RetryAll();
    }
  }

  void StopSupervising() { healthTimer.Stop(); Supervisor.Shutdown(); }

  void OnModuleChanged(string name, string state, string error) {
    // The start-up splash (Splash.cs): a row turns ready when its module goes green, failed when it goes amber or red.
    if (state == "green") Splash.Step(name, true);
    else if (state == "amber" || state == "red") Splash.Step(name, false);
    // One error report per module per run when it first goes red (Initia's Errors tab triages it).
    // and one balloon, so a failure the Director can fix doesn't go unseen.
    if (state == "red" && !reportedRed.Contains(name)) {
      reportedRed.Add(name);
      Reports.Add("warn", name + "-unhealthy", error ?? "unhealthy");
      var m = Supervisor.Snapshot().FirstOrDefault(x => Equals(x["name"], name));
      string label = m != null ? m["label"] as string : name, hint = m != null ? m["hint"] as string : null;
      tray.ShowBalloonTip(8000, Brand.Name, label + " keeps failing" + (error != null ? ": " + error : "") + ". Still retrying every minute." + (hint != null ? " " + hint : ""), System.Windows.Forms.ToolTipIcon.Warning);
    }
  }
  readonly HashSet<string> reportedRed = new HashSet<string>();

  /* ---------------- health checks: null = healthy, Supervisor.Off = meant to be off, else the problem ---------------- */

  string PbCheck() {
    if (StandingBy) return Supervisor.Off; // StandBy.cs: the music host drives Pocket Bard
    if (!PbBridge.Ready) return "the Java Access Bridge isn't loaded";
    long hwnd = PocketBard.Window();
    Supervisor.Note("pb", hwnd == 0 ? "Pocket Bard closed" : PbStuck ? "Pocket Bard isn't answering clicks" : null);
    if (hwnd != 0 && pbReadFails >= 3) return "Pocket Bard can't be read (" + pbReadError + ")";
    return null;
  }

  string EarsCheck() {
    if (StandingBy) return Supervisor.Off; // StandBy.cs: the music host records
    if (Setup.Unprotect(settings.deviceKey) == null) return Supervisor.Off;
    if (Ears.Installing) { Supervisor.Note("ears", "installing or updating"); return null; }
    Supervisor.Note("ears", null);
    if (!File.Exists(Path.Combine(Ears.Dir, "node.exe"))) return Ears.State.StartsWith("not installed") ? Ears.State : "not installed yet";
    if (!Ears.Running) return "not running (" + Ears.State + ")";
    return null;
  }

  string ApiCheck() {
    if (!(settings.localApi || FaceOn)) return Supervisor.Off;
    if (api == null || !api.Running) return "not running";
    string p = api.Problem;
    Supervisor.Note("api", api.Count + " client" + (api.Count == 1 ? "" : "s") + (api.EarsConnected ? ", ears connected" : ""));
    return p;
  }

  string FaceCheck() {
    if (TableMode || facePrefs == null || !facePrefs.on) return Supervisor.Off;
    if (faceStarting) return null;
    if (faceWin == null || faceWin.IsDisposed) return "the face isn't open";
    if (faceWin.PageReady) { faceNotReadySince = DateTime.MinValue; Supervisor.Note("face", faceWin.Crashes > 0 ? "page crashed " + faceWin.Crashes + "x, reloaded" : null); return null; }
    if (faceNotReadySince == DateTime.MinValue) faceNotReadySince = DateTime.Now;
    if ((DateTime.Now - faceNotReadySince).TotalSeconds > 45) return "the face page hasn't loaded for " + (int)(DateTime.Now - faceNotReadySince).TotalSeconds + " s";
    return null;
  }

  string MicCheck() {
    if (!Mic.On) return Supervisor.Off;
    Supervisor.Note("mic", Mic.Status);
    if (!Mic.Alive) return "the mic pipe isn't running";
    if (Mic.Status.StartsWith("error")) return Mic.Status;
    return null;
  }

  // What the app as a whole is doing, for /health (no keys, no URLs with secrets).
  Dictionary<string, object> HealthFacts() {
    var d = new Dictionary<string, object>();
    d["setUp"] = Ready();
    d["online"] = Online;
    d["pollFailures"] = failures;
    d["lastProblem"] = Supervisor.Scrub(lastProblem);
    d["cuesPaused"] = pauseItem.Checked;
    d["installed"] = Installer.RunningInstalled;
    d["pocketBard"] = now == null ? null : now.ToJson();
    d["bridgeStarted"] = bridgeStarted;
    d["face"] = FaceOn;
    d["deck"] = settings != null && settings.localApi;
    d["apiClients"] = api != null ? api.Count : 0;
    d["earsConnected"] = api != null && api.EarsConnected;
    d["standby"] = standby;
    d["earsState"] = Ears.State;
    d["micStatus"] = Mic.Status;
    d["codexRunning"] = codexRunning;
    d["diagQueued"] = Diag.Queued;
    return d;
  }
}
