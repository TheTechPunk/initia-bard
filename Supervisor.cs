// Lore Desktop 2.0: modules that heal themselves (Crew B, 2026-12-03).
// Pocket Bard's bridge (pb), Lore's face (face), the Local API (api), Lore's ears (ears) and the local mic (mic) each
// run under this supervisor. Once a second (on the UI thread) it asks every module "are you healthy?":
//   - null               healthy (green)
//   - Supervisor.Off     turned off in the settings (off): nothing to heal
//   - any other text     the problem. The module goes amber, and after a back-off (2 s, 4 s, 8 s ... 60 s) it is
//                        stopped and started again. Five failures in a row turn it red; it keeps trying every 60 s.
// A module that throws while starting, stopping or checking only fails itself: the others carry on.
// Two healthy minutes in a row forget the failures, so the next problem starts again at 2 s.
//
// What it publishes (no secrets: errors are scrubbed of anything key-shaped before they leave):
//   - Snapshot() / Health(): the registry, for Crew A's splash, Crew D's pre-flight, the Config tab and GET /health.
//   - Changed(name, state, error): raised on the UI thread on every state change.
//   - "[health] ..." log lines on every change, and an "@health {json}" line straight into the live diagnostics
//     stream (Diag.cs -> Initia's bard_diag) on every change and once a minute, so a Claude thread can read it:
//       SELECT at, line FROM bard_diag WHERE line LIKE '@health %' ORDER BY id DESC LIMIT 20
//   - health.json in the settings folder (same document as GET /health), rewritten on change and once a minute.
// C# 5 only (InitiaBard.exe is built with the csc that ships with Windows).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

public static class Supervisor {
  public const string Off = "(off)";
  public const int MinBackoffMs = 2000, MaxBackoffMs = 60000, RedAfter = 5, GraceSeconds = 15, SettleSeconds = 120, KeepEvents = 60;

  public class Module {
    public string Name, Label, Hint;
    public Action Start, Stop; public Func<string> Check;
    public string State = "starting", Error, Note;
    public int Restarts, Fails, Checks;
    public DateTime Since = DateTime.UtcNow, LastOk = DateTime.MinValue, NextTry = DateTime.MinValue, GraceUntil = DateTime.MinValue, LastStart = DateTime.MinValue;
    public long LastStartMs = -1;
    public bool Started;
  }

  static readonly object gate = new object();
  static readonly List<Module> modules = new List<Module>();
  static readonly List<Dictionary<string, object>> events = new List<Dictionary<string, object>>();
  static readonly DateTime startedAt = DateTime.UtcNow;
  static DateTime lastBeat = DateTime.MinValue, lastTick = DateTime.MinValue;
  static bool ticking, shuttingDown;

  public static event Action<string, string, string> Changed;
  public static Action<string> Log = delegate { };
  // App-level facts added to Health() under "app" (online, Pocket Bard's scene, clients...). Never secrets.
  public static Func<Dictionary<string, object>> Extra;

  public static void Register(string name, Action start, Action stop, Func<string> check) { Register(name, null, null, start, stop, check); }
  public static void Register(string name, string label, string hint, Action start, Action stop, Func<string> check) {
    lock (gate) {
      modules.RemoveAll(m => m.Name == name);
      modules.Add(new Module { Name = name, Label = label ?? name, Hint = hint, Start = start, Stop = stop, Check = check });
    }
  }

  public static List<string> Names { get { lock (gate) return modules.Select(m => m.Name).ToList(); } }
  static Module Find(string name) { lock (gate) return modules.FirstOrDefault(m => m.Name == name); }

  // A detail that isn't a fault (e.g. "Pocket Bard closed"), shown next to the state.
  public static void Note(string name, string note) { var m = Find(name); if (m != null) lock (gate) m.Note = Scrub(note); }

  // Start every module that is meant to run, in the order registered. Call once the app is set up.
  public static void StartAll() {
    shuttingDown = false;
    foreach (var m in All()) {
      string p = SafeCheck(m);
      if (p == Off) { Set(m, "off", null); continue; }
      if (m.Started && p == null) continue;
      Restart(m, m.Started ? p : null);
    }
  }

  // Try one module again right now (a "Fix" button): the back-off restarts from 2 s.
  public static void Retry(string name) { var m = Find(name); if (m != null) lock (gate) { m.NextTry = DateTime.UtcNow; m.GraceUntil = DateTime.MinValue; if (m.State == "green") m.State = "amber"; } }
  public static void RetryAll() { foreach (var m in All()) if (m.State != "green" && m.State != "off") Retry(m.Name); }

  // Quitting or updating: never restart anything again in this run.
  public static void Shutdown() { shuttingDown = true; }

  static List<Module> All() { lock (gate) return modules.ToList(); }

  static string SafeCheck(Module m) {
    try { var r = m.Check != null ? m.Check() : null; m.Checks++; return r; }
    catch (Exception e) { return "health check failed: " + e.Message; }
  }

  // Once a second, on the UI thread.
  public static void Tick() {
    if (ticking || shuttingDown) return;
    ticking = true;
    try {
      var now = DateTime.UtcNow; lastTick = now;
      foreach (var m in All()) {
        if (shuttingDown) break;
        string p = SafeCheck(m);
        if (p == Off) { if (m.State != "off") Set(m, "off", null); lock (gate) { m.Fails = 0; } continue; }
        if (p == null) {
          lock (gate) { m.LastOk = now; if (m.Fails > 0 && (now - m.Since).TotalSeconds >= SettleSeconds && m.State == "green") m.Fails = 0; }
          if (m.State != "green") Set(m, "green", null);
          continue;
        }
        if (!m.Started && m.LastStart == DateTime.MinValue) { Restart(m, null); continue; }  // turned on since StartAll
        if (now < m.GraceUntil) { if (m.State != "starting") Set(m, "starting", p); continue; } // still coming up
        if (m.State == "green" || m.State == "starting" || m.State == "off" || m.NextTry == DateTime.MinValue) {
          // A new failure: count it and wait the back-off before restarting.
          lock (gate) { m.Fails++; m.NextTry = now.AddMilliseconds(Backoff(m.Fails)); }
          Set(m, m.Fails >= RedAfter ? "red" : "amber", p);
          continue;
        }
        if (m.Error != Scrub(p)) Set(m, m.State, p); // the problem changed while waiting
        if (now >= m.NextTry) Restart(m, p);
      }
      if ((now - lastBeat).TotalSeconds >= 60) { lastBeat = now; Publish(); }
    } finally { ticking = false; }
  }

  public static int Backoff(int fails) {
    if (fails <= 1) return MinBackoffMs;
    double ms = MinBackoffMs * Math.Pow(2, Math.Min(fails - 1, 10));
    return (int)Math.Min(MaxBackoffMs, ms);
  }

  // Stop (if it ever started), start, and give it a grace period to come up.
  static void Restart(Module m, string why) {
    if (shuttingDown) return;
    bool again = m.Started;
    if (again) Log("[health] " + m.Name + ": restarting (" + Scrub(why) + "; try " + (m.Restarts + 1) + ").");
    if (again && m.Stop != null) { try { m.Stop(); } catch (Exception e) { Log("[health] " + m.Name + ": stop failed (" + Scrub(e.Message) + ")."); } }
    var sw = Stopwatch.StartNew();
    string failed = null;
    try { if (m.Start != null) m.Start(); } catch (Exception e) { failed = e.Message; }
    var now = DateTime.UtcNow;
    lock (gate) {
      m.LastStartMs = sw.ElapsedMilliseconds; m.LastStart = now; m.Started = true;
      if (again) m.Restarts++;
      if (failed == null) { m.GraceUntil = now.AddSeconds(GraceSeconds); m.NextTry = DateTime.MinValue; }
      else { m.Fails++; m.GraceUntil = DateTime.MinValue; m.NextTry = now.AddMilliseconds(Backoff(m.Fails)); }
    }
    if (failed != null) { Log("[health] " + m.Name + ": couldn't start (" + Scrub(failed) + ")."); Set(m, m.Fails >= RedAfter ? "red" : "amber", failed); }
    else if (m.State != "green") Set(m, "starting", null);
  }

  static void Set(Module m, string state, string error) {
    string from; error = Scrub(error);
    lock (gate) {
      from = m.State;
      if (from == state && m.Error == error) return;
      m.State = state; m.Error = error;
      if (from != state) m.Since = DateTime.UtcNow;
      events.Add(new Dictionary<string, object> { { "at", Iso(DateTime.UtcNow) }, { "name", m.Name }, { "from", from }, { "to", state }, { "error", error }, { "restarts", m.Restarts } });
      while (events.Count > KeepEvents) events.RemoveAt(0);
    }
    if (from != state || state == "amber" || state == "red") {
      string next = (state == "amber" || state == "red") && m.NextTry > DateTime.UtcNow ? ", next try in " + Math.Ceiling((m.NextTry - DateTime.UtcNow).TotalSeconds) + " s" : "";
      Log("[health] " + m.Name + " " + state + (error != null ? ": " + error : "") + (m.Restarts > 0 ? " (restarts " + m.Restarts + next + ")" : next != "" ? " (" + next.Substring(2) + ")" : "") + ".");
    }
    var h = Changed;
    if (h != null && from != state) { try { h(m.Name, state, error); } catch (Exception e) { Log("[health] a Changed handler failed: " + e.Message); } }
    Publish();
  }

  /* ---------------- what it publishes ---------------- */

  public static List<Dictionary<string, object>> Snapshot() {
    var now = DateTime.UtcNow;
    lock (gate) {
      return modules.Select(m => new Dictionary<string, object> {
        { "name", m.Name }, { "label", m.Label }, { "state", m.State }, { "error", m.Error }, { "note", m.Note },
        { "hint", m.State == "amber" || m.State == "red" ? m.Hint : null },
        { "restarts", m.Restarts }, { "fails", m.Fails },
        { "since", Iso(m.Since) }, { "forSec", (long)(now - m.Since).TotalSeconds },
        { "lastOk", m.LastOk == DateTime.MinValue ? null : Iso(m.LastOk) },
        { "nextRetrySec", (m.State == "amber" || m.State == "red") && m.NextTry > now ? (object)(int)Math.Ceiling((m.NextTry - now).TotalSeconds) : null },
        { "lastStartMs", m.LastStartMs >= 0 ? (object)m.LastStartMs : null }, { "checks", m.Checks },
      }).ToList();
    }
  }

  // worst of the modules that are meant to run: red > amber > starting > green ("off" ones don't count).
  public static string Overall() {
    var states = All().Select(m => m.State).Where(s => s != "off").ToList();
    if (states.Contains("red")) return "red";
    if (states.Contains("amber")) return "amber";
    if (states.Contains("starting")) return "starting";
    return "green";
  }

  // The whole document: GET /health, {t:"health"}, health.json, Copy diagnostics.
  public static Dictionary<string, object> Health() {
    var now = DateTime.UtcNow;
    var d = new Dictionary<string, object> {
      { "v", 1 }, { "app", Brand.Name }, { "version", Brand.Version }, { "label", Brand.Label }, { "build", BuildInfo.Build },
      { "runtime", Environment.Version.ToString() }, { "os", Environment.OSVersion.VersionString }, { "is64", Environment.Is64BitProcess },
      { "at", Iso(now) }, { "startedAt", Iso(startedAt) }, { "uptimeSec", (long)(now - startedAt).TotalSeconds },
      { "overall", Overall() }, { "modules", Snapshot() },
      // How long since the UI thread last ran the supervisor (about 1000 when all is well; large = the UI is frozen).
      { "uiTickAgoMs", lastTick == DateTime.MinValue ? null : (object)(long)(now - lastTick).TotalMilliseconds },
    };
    lock (gate) d["events"] = events.Skip(Math.Max(0, events.Count - 30)).Select(e => new Dictionary<string, object>(e)).ToList();
    d["process"] = ProcessFacts();
    var x = Extra;
    if (x != null) { try { d["app_state"] = x(); } catch (Exception e) { d["app_state"] = new Dictionary<string, object> { { "error", Scrub(e.Message) } }; } }
    return d;
  }
  public static string HealthJson() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(Health()); }

  static Dictionary<string, object> ProcessFacts() {
    var d = new Dictionary<string, object>();
    try {
      using (var p = Process.GetCurrentProcess()) {
        d["pid"] = p.Id; d["workingSetMB"] = p.WorkingSet64 / 1048576; d["privateMB"] = p.PrivateMemorySize64 / 1048576;
        d["threads"] = p.Threads.Count; d["handles"] = p.HandleCount;
        d["cpuSec"] = (long)p.TotalProcessorTime.TotalSeconds;
      }
      d["gcHeapMB"] = GC.GetTotalMemory(false) / 1048576;
    } catch (Exception e) { d["error"] = Scrub(e.Message); }
    return d;
  }

  // A few lines a person can read, for the top of Copy diagnostics.
  public static string Text() {
    var lines = new List<string> { "Health: " + Overall() };
    foreach (var m in All()) {
      string extra = (m.Error != null ? " - " + m.Error : "") + (m.Note != null ? " (" + m.Note + ")" : "") + (m.Restarts > 0 ? " [restarts " + m.Restarts + "]" : "");
      lines.Add("  " + m.Name.PadRight(5) + " " + m.State.PadRight(8) + " since " + m.Since.ToLocalTime().ToString("HH:mm:ss") + extra);
    }
    return string.Join("\r\n", lines);
  }

  // One compact line into the live diagnostics stream (at most 2,000 characters, Diag's cap), plus health.json.
  static void Publish() {
    try {
      var mods = new Dictionary<string, object>();
      foreach (var m in All()) {
        var o = new Dictionary<string, object> { { "s", m.State } };
        if (m.Error != null) o["e"] = Trim(m.Error, 160);
        if (m.Note != null) o["n"] = Trim(m.Note, 80);
        if (m.Restarts > 0) o["r"] = m.Restarts;
        if (m.Fails > 0) o["f"] = m.Fails;
        mods[m.Name] = o;
      }
      long ws = 0; try { using (var p = Process.GetCurrentProcess()) ws = p.WorkingSet64 / 1048576; } catch { }
      var line = new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
        { "v", 1 }, { "app", Brand.Name }, { "ver", Brand.Version }, { "up", (long)(DateTime.UtcNow - startedAt).TotalSeconds },
        { "overall", Overall() }, { "m", mods }, { "mb", ws },
      });
      Diag.Add("@health " + line);
    } catch { }
    try { Directory.CreateDirectory(Setup.Home); File.WriteAllText(Path.Combine(Setup.Home, "health.json"), HealthJson()); } catch { }
  }

  /* ---------------- helpers ---------------- */

  // Anything that looks like a key or token (24+ letters/digits in a row, or key=/token= values) never leaves.
  static readonly Regex KeyShaped = new Regex(@"(?i)((key|token|secret|password|bearer)[=: ]+)\S+|[A-Za-z0-9_\-+/]{24,}={0,2}", RegexOptions.Compiled);
  public static string Scrub(string s) {
    if (s == null) return null;
    s = KeyShaped.Replace(s, delegate(Match x) { return x.Groups[1].Success ? x.Groups[1].Value + "[hidden]" : "[hidden]"; });
    return Trim(s.Replace("\r", " ").Replace("\n", " "), 300);
  }
  static string Trim(string s, int n) { return s == null || s.Length <= n ? s : s.Substring(0, n - 1) + "…"; }
  static string Iso(DateTime utc) { return utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"); }
}
