// Error reports to Initia (POST /bard/errors): Lore reads them and tells the Director what to do.
// Reports are queued in %LOCALAPPDATA%\InitiaBard\errors-pending.json (at most 50, so offline spells and crashes
// aren't lost) and sent after the next successful poll, 20 at a time. A 429 means wait an hour.
// What goes in: the error's own message and stack, the app version, Windows version and Pocket Bard's scene/state.
// Never the device key, tokens, file contents or paths from the user profile (Clean() strips the profile path).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

public static class Reports {
  static readonly string File_ = Path.Combine(Setup.Home, "errors-pending.json");
  static readonly object gate = new object();
  static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
  static DateTime holdUntil = DateTime.MinValue;
  static bool sending;
  const int MaxQueued = 50;

  static string Clean(string s, int n) {
    if (string.IsNullOrEmpty(s)) return s;
    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    if (!string.IsNullOrEmpty(home)) s = s.Replace(home, "%USERPROFILE%");
    return s.Length <= n ? s : s.Substring(0, n);
  }

  static List<Dictionary<string, object>> Load() {
    try { if (File.Exists(File_)) return Json.Deserialize<List<Dictionary<string, object>>>(File.ReadAllText(File_)) ?? new List<Dictionary<string, object>>(); } catch { }
    return new List<Dictionary<string, object>>();
  }
  static void Store(List<Dictionary<string, object>> q) {
    try { Directory.CreateDirectory(Setup.Home); File.WriteAllText(File_, Json.Serialize(q)); } catch { }
  }

  // Queue one report. Safe from any thread, and from a crash handler (writes straight to disk).
  public static void Add(string level, string kind, string message, string stack = null, Dictionary<string, string> context = null) {
    try {
      var ctx = new Dictionary<string, object> { { "os", Environment.OSVersion.VersionString }, { "when", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") } };
      if (context != null) foreach (var kv in context) if (kv.Value != null && ctx.Count < 12) ctx[kv.Key] = Clean(kv.Value, 200);
      var r = new Dictionary<string, object> {
        { "version", Initia.Version }, { "level", level == "warn" ? "warn" : "error" }, { "kind", kind },
        { "message", Clean(message ?? "", 600) }, { "context", ctx },
      };
      if (!string.IsNullOrEmpty(stack)) r["stack"] = Clean(stack, 4000);
      lock (gate) {
        var q = Load();
        q.Add(r);
        if (q.Count > MaxQueued) q = q.Skip(q.Count - MaxQueued).ToList();
        Store(q);
      }
    } catch { }
  }
  public static void Add(string kind, Exception e, Dictionary<string, string> context = null) {
    Add("error", kind, e.GetType().Name + ": " + e.Message, e.ToString(), context);
  }

  // Called after a successful poll: send what's queued.
  public static async Task Flush(Initia initia) {
    if (sending || DateTime.Now < holdUntil) return;
    List<Dictionary<string, object>> batch;
    lock (gate) { var q = Load(); if (q.Count == 0) return; batch = q.Take(20).ToList(); }
    sending = true;
    try {
      await initia.Errors(batch);
      lock (gate) { var q = Load(); Store(q.Skip(Math.Min(batch.Count, q.Count)).ToList()); }
    } catch (InitiaException e) {
      if (e.Status == 429) holdUntil = DateTime.Now.AddHours(1);
      else if (e.Status == 400) lock (gate) { var q = Load(); Store(q.Skip(Math.Min(batch.Count, q.Count)).ToList()); } // malformed: drop, don't loop
      else holdUntil = DateTime.Now.AddMinutes(5);
    } catch { holdUntil = DateTime.Now.AddMinutes(5); }
    finally { sending = false; }
  }
}
