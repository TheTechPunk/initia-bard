// Live diagnostics (Director, 2026-12-03): every log line also goes to Initia (POST /bard/diag), batched every 5 s,
// so a Claude thread can read what the app is doing right now. Initia scrubs anything key-shaped and keeps 7 days.
// Lines wait in memory (at most 5,000) while Initia can't be reached; a failed send never writes to the log itself.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;

public static class Diag {
  static readonly ConcurrentQueue<Dictionary<string, object>> queue = new ConcurrentQueue<Dictionary<string, object>>();
  static int sending;
  public static bool On = true;
  public static int Queued { get { return queue.Count; } }

  static long Ms() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }

  public static void Add(string line) {
    if (!On || string.IsNullOrEmpty(line)) return;
    queue.Enqueue(new Dictionary<string, object> { { "at", Ms() }, { "line", line.Length > 2000 ? line.Substring(0, 2000) : line } });
    Dictionary<string, object> drop;
    while (queue.Count > 5000 && queue.TryDequeue(out drop)) { }
  }

  // Called from the app's timer. One send at a time; what doesn't go stays queued (up to the cap).
  public static async Task Flush(Initia initia) {
    if (initia == null || queue.IsEmpty || System.Threading.Interlocked.Exchange(ref sending, 1) == 1) return;
    var batch = new List<Dictionary<string, object>>();
    try {
      Dictionary<string, object> d;
      while (batch.Count < 500 && queue.TryDequeue(out d)) batch.Add(d);
      await initia.Diag(new Dictionary<string, object> { { "app", Brand.Name }, { "version", Brand.Version }, { "lines", batch } });
      batch.Clear();
    } catch {
      // Back in the queue (in order, ahead of newer lines is not guaranteed, but every line keeps its own time).
      foreach (var d in batch) queue.Enqueue(d);
    } finally { System.Threading.Interlocked.Exchange(ref sending, 0); }
  }
}
