// Lore's ears: the recorder for "Lore at the table" (Initia's src/voice.js). A small Node program (ears/ in this
// repository) that joins the Discord voice channel when the Director starts listening and sends each burst of
// speech to Initia. Initia Bard keeps it installed and running:
//   - LoreEars.zip (node.exe + the program) comes from this repository's release, checked against version.json's
//     earsSize and earsSha256, and is unpacked to %LOCALAPPDATA%\InitiaBard\ears.
//   - It runs hidden with this computer's Initia key in its environment (never written to disk by it), restarts if
//     it stops, and is stopped when Initia Bard quits. Its log is %LOCALAPPDATA%\InitiaBard\ears-data\ears.log.
//   - It holds no Discord token: Lore's own Discord connection, inside Initia, does the talking to Discord.
//   - Lore's music: when the ears print "@bard {"music":"start","device":"..."}", Initia Bard records that audio device
//     (Audio.cs) into the ears' input, and they play it into the voice channel. "@bard {"music":"stop"}" ends it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

public static class Ears {
  public static readonly string Dir = Path.Combine(Setup.Home, "ears");
  public static readonly string DataDir = Path.Combine(Setup.Home, "ears-data");
  public static string LogFile { get { return Path.Combine(DataDir, "ears.log"); } }
  static string Marker { get { return Path.Combine(Dir, "installed.txt"); } }
  static Process proc; static bool stopping; static string url, key; static DateTime lastStart = DateTime.MinValue; static int quickExits;
  public static string State = "not started";
  public static volatile bool Blocked; // StandBy.cs: another computer records, so the ears never run here
  static int installing;
  public static bool Installing { get { return installing == 1; } }
  public static bool Running { get { var p = proc; try { return p != null && !p.HasExited; } catch { return false; } } }

  // Install or update from the release, then (re)start. Safe to call again: does nothing when current and running.
  public static async Task Ensure(string initiaUrl, string deviceKey) {
    url = initiaUrl; key = deviceKey;
    if (Blocked) return;
    // One install at a time (the supervisor and the hourly update check can both ask).
    if (System.Threading.Interlocked.Exchange(ref installing, 1) == 1) return;
    try {
      bool changed = await Task.Run(() => InstallIfNeeded());
      if (changed) Stop();
    } catch (Exception e) {
      BardApp.Log("Lore's ears: couldn't install or update (" + e.Message + ").");
      if (!File.Exists(Path.Combine(Dir, "node.exe"))) { State = "not installed: " + e.Message; return; }
    } finally { System.Threading.Interlocked.Exchange(ref installing, 0); }
    if (!Blocked && (proc == null || proc.HasExited)) Start();
  }

  static bool InstallIfNeeded() {
    Dictionary<string, object> info;
    var req = (HttpWebRequest)WebRequest.Create(Updater.Release + "version.json");
    req.UserAgent = "InitiaBard/" + Initia.Version; req.Timeout = 30000;
    using (var res = (HttpWebResponse)req.GetResponse()) using (var r = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
      info = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(r.ReadToEnd());
    string sha = (Initia.S(info, "earsSha256") ?? "").ToLowerInvariant();
    long size; long.TryParse(Initia.S(info, "earsSize"), out size);
    if (sha.Length != 64 || size <= 0) throw new Exception("this release has no recorder yet");
    if (File.Exists(Marker) && File.ReadAllText(Marker).Trim() == sha && File.Exists(Path.Combine(Dir, "node.exe"))) return false;
    Directory.CreateDirectory(Updater.Dir);
    string zip = Path.Combine(Updater.Dir, "LoreEars.zip");
    var dl = (HttpWebRequest)WebRequest.Create(Updater.Release + "LoreEars.zip");
    dl.UserAgent = "InitiaBard/" + Initia.Version; dl.Timeout = 60000; dl.ReadWriteTimeout = 300000;
    using (var res = (HttpWebResponse)dl.GetResponse()) using (var s = res.GetResponseStream()) using (var f = File.Create(zip)) s.CopyTo(f);
    string bad = Updater.Check(zip, size, sha);
    if (bad != null) { try { File.Delete(zip); } catch { } throw new Exception("the download failed its check (" + bad + ")"); }
    string fresh = Dir + ".new";
    if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
    ZipFile.ExtractToDirectory(zip, fresh);
    File.WriteAllText(Path.Combine(fresh, "installed.txt"), sha);
    try { File.Delete(zip); } catch { }
    Stop();
    KillStale();
    if (Directory.Exists(Dir)) Directory.Delete(Dir, true);
    Directory.Move(fresh, Dir);
    BardApp.Log("Lore's ears: installed " + (Initia.S(info, "earsVersion") ?? "") + ".");
    return true;
  }

  static void Start() {
    string node = Path.Combine(Dir, "node.exe");
    if (!File.Exists(node) || string.IsNullOrEmpty(key)) return;
    KillStale();
    stopping = false;
    Directory.CreateDirectory(DataDir);
    var psi = new ProcessStartInfo(node, "ears.mjs") { WorkingDirectory = Dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
    psi.EnvironmentVariables["INITIA_URL"] = url;
    psi.EnvironmentVariables["INITIA_KEY"] = key;
    psi.EnvironmentVariables["EARS_DIR"] = DataDir;
    var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
    // The ears write their own log; lines starting "@bard " are requests to Initia Bard.
    p.OutputDataReceived += (s, e) => { if (e.Data != null && e.Data.StartsWith("@bard ")) OnRequest(p, e.Data.Substring(6)); };
    p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) BardApp.Log("Lore's ears: " + e.Data); };
    p.Exited += delegate {
      if (proc == p || proc == null) Audio.Stop();
      if (stopping || proc != p) return;
      // The supervisor (Supervisor.cs, module "ears") restarts it, backing off 2 s -> 60 s if it keeps crashing.
      quickExits = (DateTime.Now - lastStart).TotalSeconds < 30 ? quickExits + 1 : 0;
      State = "stopped (exit " + p.ExitCode + (quickExits > 0 ? ", " + quickExits + " quick exits" : "") + ")";
      BardApp.Log("Lore's ears stopped (exit " + p.ExitCode + ").");
    };
    p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
    proc = p; lastStart = DateTime.Now; State = "running";
    Audio.WriteState(null);
    BardApp.Log("Lore's ears started.");
  }

  static void OnRequest(Process p, string json) {
    try {
      var m = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
      // The ready beep in the Director's headset (Mic.cs), not the voice channel.
      if (Initia.S(m, "beep") == "ready") { Mic.Beep(); return; }
      // Lore speaking at the desk (no voice channel): a WAV the ears saved in their data folder, played on the headset.
      string play = Initia.S(m, "play");
      if (!string.IsNullOrEmpty(play)) {
        string full = Path.GetFullPath(play), dir = Path.GetFullPath(DataDir) + Path.DirectorySeparatorChar;
        if (full.StartsWith(dir, StringComparison.OrdinalIgnoreCase) && full.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) Mic.PlayFile(full);
        return;
      }
      if (Initia.S(m, "say") == "hush") { Mic.Hush(); return; }
      // Lore's answer at the desk, streamed (ears 1.11.0): start, base64 pieces of 16-bit PCM, end; n ties them together.
      string pcm = Initia.S(m, "pcm");
      if (!string.IsNullOrEmpty(pcm)) {
        long n; int rate, ch;
        long.TryParse(Initia.S(m, "n") ?? "0", out n); int.TryParse(Initia.S(m, "rate") ?? "0", out rate); int.TryParse(Initia.S(m, "ch") ?? "1", out ch);
        Mic.StreamPcm(n, pcm, rate, ch);
        return;
      }
      string music = Initia.S(m, "music");
      long at; long.TryParse(Initia.S(m, "at") ?? "0", out at);
      if (music == "start") { Audio.Choose(Initia.S(m, "device"), false, at); Audio.Start(Audio.Chosen, p.StandardInput.BaseStream); }
      else if (music == "device") Audio.Choose(Initia.S(m, "device"), false, at);
      else if (music == "stop") Audio.Stop();
      else if (music == "devices") Audio.WriteState(null);
      else if (music == "listen") ProcLoop.SetListen(!string.Equals(Initia.S(m, "on"), "false", StringComparison.OrdinalIgnoreCase), false, at);
      else if (music == "source") {
        // One app's switches from Initia's page: {key:"pb"|"spotify", capture?, listen?} (ProcLoop.cs).
        Func<string, bool?> flag = (k) => { var v = Initia.S(m, k); return v == null ? (bool?)null : !string.Equals(v, "false", StringComparison.OrdinalIgnoreCase); };
        ProcLoop.Set(ProcLoop.Find(Initia.S(m, "key")), flag("capture"), flag("listen"), false, at);
      }
    } catch (Exception e) { BardApp.Log("Lore's ears: bad request (" + e.Message + ")."); }
  }

  public static void Stop() {
    Audio.Stop();
    stopping = true;
    var p = proc; proc = null;
    if (p != null) try { if (!p.HasExited) { p.Kill(); p.WaitForExit(3000); } } catch { }
    State = "stopped";
  }

  // An ears process left over from a crashed Initia Bard would hold an old key: end it.
  public static void KillStale() {
    string node = Path.Combine(Dir, "node.exe");
    foreach (var p in Process.GetProcessesByName("node")) {
      try { if (string.Equals(p.MainModule.FileName, node, StringComparison.OrdinalIgnoreCase) && (proc == null || p.Id != proc.Id)) { p.Kill(); p.WaitForExit(3000); } } catch { }
    }
  }
}
