// Lore's Config tab (the Director, 2026-12-03): this PC's settings in Lore's chat window, desktop only (never mirrored
// in Initia), so the tray menu can be quick commands. The page is public/desktop/config.js in Initia; it talks to Bard:
//   {t:"config.get"}                      -> Bard posts {t:"config", ...this PC's state...}
//   {t:"config.set", key, value}          -> Bard changes one setting (the same code the tray items run), then posts
//                                            the new state. Actions ("do") take value = what to do.
// The Initia-side switches (notes, undo, presence, Spotify...) the page reads and writes itself at /bard/lore/config.
//
// ShowConfig() is the one entry point: the chat window on its Config tab when Lore's face is on, otherwise a
// stand-alone chat window just for it (so Config works with the face off).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Forms;

partial class BardApp {
  FaceWindow cfgWin; bool cfgStarting;

  internal void ShowConfig() {
    if (chatWin != null) { ShowChat("config"); return; }
    var _ = OpenConfigWindow();
  }

  async Task OpenConfigWindow() {
    if (initia == null) { OpenSetup(); return; }
    if (cfgWin != null) { ShowConfigWindow(); return; }
    if (cfgStarting) return;
    cfgStarting = true;
    try {
      string why = WebView2Setup.Prepare();
      if (why != null) { FaceProblem("Lore's Config can't open: " + why + "."); return; }
      await StartConfigWindow();
      ShowConfigWindow();
    } catch (Exception e) {
      FaceProblem("Lore's Config can't open: " + e.Message);
      Reports.Add("config-open-failed", e);
      CloseConfigWindow();
    } finally { cfgStarting = false; }
  }

  [MethodImpl(MethodImplOptions.NoInlining)]
  async Task StartConfigWindow() {
    string key = Setup.Unprotect(settings.deviceKey), profile = Path.Combine(Setup.Home, "face-profile");
    cfgWin = new FaceWindow(FaceKind.Chat, settings.url, key, "chat.html?view=config");
    cfgWin.Message += OnConfigWindowMessage;
    await cfgWin.Start(profile);
  }
  void ShowConfigWindow() {
    if (cfgWin == null) return;
    var wa = Screen.PrimaryScreen.WorkingArea;
    float s = cfgWin.DpiScale;
    int w = (int)(460 * s), h = Math.Min((int)(720 * s), wa.Height - (int)(60 * s));
    if (!cfgWin.Visible) cfgWin.Place(new Rectangle(wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2, w, h), false);
    using (new DpiScope()) { cfgWin.Show(); cfgWin.Activate(); }
    cfgWin.FocusPage();
    cfgWin.Post(Initia.D("t", "show", "view", "config", "alone", true));
  }
  [MethodImpl(MethodImplOptions.NoInlining)]
  void CloseConfigWindow() {
    if (cfgWin != null) try { cfgWin.Quitting = true; cfgWin.Close(); cfgWin.Dispose(); } catch { }
    cfgWin = null;
  }

  void OnConfigWindowMessage(FaceWindow from, Dictionary<string, object> m) {
    switch (Initia.S(m, "t")) {
      case "ready": from.Post(Initia.D("t", "show", "view", "config", "alone", true)); break;
      case "config.get": case "config.set": OnConfig(from, m); break;
      case "close": from.Hide(); break;
      case "fix": RunFix(Initia.S(m, "fix")); break;
      case "pin": from.TopMost = Equals(m.ContainsKey("on") ? m["on"] : null, true); break;
      case "open": if (Initia.S(m, "what") == "chat") { from.Hide(); if (!FaceOn) { facePrefs.on = true; facePrefs.Save(); faceItem.Checked = true; StartFace(); } else ShowChat(); } break;
    }
  }

  static bool Bool(Dictionary<string, object> m) { return m.ContainsKey("value") && Equals(m["value"], true); }

  void OnConfig(FaceWindow from, Dictionary<string, object> m) {
    string note = null;
    if (Initia.S(m, "t") == "config.set") {
      try { note = ApplyConfig(Initia.S(m, "key") ?? "", m, from); }
      catch (Exception e) { note = "Couldn't change that: " + e.Message; Log("Config: " + e.Message); }
    }
    if (from != null && !from.IsDisposed) from.Post(ConfigState(note));
  }

  // One setting, the same way its tray item does it. Returns a line for the page to show, or null.
  string ApplyConfig(string key, Dictionary<string, object> m, FaceWindow from) {
    string v = Initia.S(m, "value") ?? "";
    switch (key) {
      case "autostart": Setup.Autostart = Bool(m); autoItem.Checked = Setup.Autostart; return null;
      case "deck":
        settings = Setup.Load(); settings.localApi = Bool(m); Setup.Save(settings);
        deckItem.Checked = settings.localApi;
        if (settings.localApi) StartDeck(); else if (!FaceOn) StopDeck();
        return null;
      case "face": {
        bool on = Bool(m);
        facePrefs = FacePrefs.Load(); facePrefs.on = on; facePrefs.Save(); faceItem.Checked = on;
        if (on) StartFace();
        else if (FaceOn) {
          // This window may be the face's own chat window: close the face, then reopen Config on its own.
          bool mine = from == chatWin;
          StopFace();
          if (mine) { var _ = OpenConfigWindow(); }
        }
        return on ? "Lore's face is coming up." : "Lore's face is off.";
      }
      case "cues": pauseItem.Checked = Bool(m); Log(pauseItem.Checked ? "Cues paused." : "Cues resumed."); return null;
      case "mic.on": Mic.Change(c => c.on = Bool(m)); return null;
      case "mic.device": Mic.Change(c => c.device = v); return null;
      case "mic.beepLocal": Mic.Change(c => c.beepLocal = Bool(m)); return null;
      case "mic.beepDevice": Mic.Change(c => c.beepDevice = v); return null;
      case "mic.backup": Mic.Change(c => c.backup = Bool(m)); return null;
      case "mic.recordMuted": Mic.Change(c => c.recordMuted = Bool(m)); return null;
      case "music.device": Audio.Choose(v, true); return null;
      case "do": return ConfigAction(v);
    }
    return "Unknown setting: " + key;
  }

  string ConfigAction(string what) {
    switch (what) {
      case "pb.check": CheckNow(); return "Checking Pocket Bard now.";
      case "pb.rescan": Rescan(); return "Re-scanning Pocket Bard's library (about 5 minutes).";
      case "update": { var _ = CheckUpdateFromConfig(); return "Checking for updates."; }
      case "setup": OpenSetup(); return null;
      case "friday": ShowFridayCheck(); return null; // Welcome.cs: "Ready for Friday?"
      case "beep": Mic.Beep(); return null;
      case "log": OpenText(Setup.LogFile); return null;
      case "earslog": OpenText(Ears.LogFile); return null;
      case "miccopies": try { Directory.CreateDirectory(Mic.BackupDir); Process.Start("explorer.exe", "\"" + Mic.BackupDir + "\""); } catch { } return null;
      case "install":
        if (Installer.RunningInstalled) return "Already installed.";
        using (var f = new InstallForm()) {
          if (f.ShowDialog() != DialogResult.OK) return null;
          try { Installer.Install(f.Result); }
          catch (Exception e) { Log("Install failed: " + e.Message); return "Couldn't install: " + e.Message; }
        }
        Quit(); Installer.StartInstalled("--installed"); return null;
      case "uninstall": {
        if (!Installer.RunningInstalled) return "This copy isn't installed.";
        bool removeData;
        using (var f = new UninstallForm()) { if (f.ShowDialog() != DialogResult.OK) return null; removeData = f.RemoveData; }
        Quit();
        try { Installer.Uninstall(removeData); } catch (Exception e) { Log("Uninstall failed: " + e.Message); }
        return null;
      }
      case "quit": Quit(); return null;
    }
    return "Unknown action: " + what;
  }
  async Task CheckUpdateFromConfig() {
    await CheckUpdate(true);
    if (initia != null) await Ears.Ensure(settings.url, Setup.Unprotect(settings.deviceKey));
  }
  static void OpenText(string file) { try { Process.Start("notepad.exe", "\"" + file + "\""); } catch { } }

  Dictionary<string, object> ConfigState(string note) {
    var mic = Mic.Settings;
    List<string> ins, outs;
    try { ins = Audio.Devices(); } catch { ins = new List<string>(); }
    try { outs = Mic.OutputDevices(); } catch { outs = new List<string>(); }
    return Initia.D(
      "t", "config", "note", note,
      "version", Initia.Version, "installed", Installer.RunningInstalled, "device", settings != null ? settings.deviceName ?? "" : "",
      "autostart", Setup.Autostart, "deck", settings != null && settings.localApi, "deckRunning", DeckOn,
      "face", facePrefs != null && facePrefs.on, "faceRunning", FaceOn, "cuesPaused", pauseItem.Checked,
      "pbStatus", statusItem.Text,
      "mic", Initia.D("on", mic.on, "device", mic.device ?? "", "beepLocal", mic.beepLocal, "beepDevice", mic.beepDevice ?? "", "backup", mic.backup, "recordMuted", mic.recordMuted, "status", Mic.Status),
      "inputs", ins, "outputs", outs,
      "music", Initia.D("device", Audio.Chosen, "playing", Audio.InUse ?? ""));
  }
}
