// Lore's push link (initia src/bardpush.js): a WebSocket to Initia's /bard/push that says "a cue is waiting" the
// moment one is queued, so the app polls at once instead of on its next 2-second tick (~1 s average wait -> ~0.1 s).
// The message is only a nudge: the poll still takes the cue, so pause, "Pocket Bard closed" and expiry work as before.
// The 2 s poll keeps running underneath, so a dropped link changes nothing at the table: cues just arrive the old way
// until it reconnects (1, 2, 5, 10, then every 30 s). Keepalive: "ping" every 25 s, Initia answers "pong"; nothing
// heard for 70 s and the link is dropped and redialled. (Was C# 5 only for retired 1.0's csc; .NET 8 now.)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

public class PushLink {
  readonly string url, key;
  readonly SynchronizationContext ui;
  public Action<string> OnMessage;   // on the UI thread: each message's text (not "pong")
  public Action<bool> OnState;       // on the UI thread: link up (true) or down (false)
  public Action<string> Log;
  CancellationTokenSource cts;
  volatile bool connected;
  long lastHeardTicks;
  public bool Connected { get { return connected; } }
  public string Url { get { return url; } }
  public DateTime Since { get; private set; }
  public int Drops { get; private set; }
  static readonly int[] Waits = { 1, 2, 5, 10, 30 };

  public PushLink(string baseUrl, string deviceKey, SynchronizationContext uiContext) {
    var u = (baseUrl ?? "").TrimEnd('/');
    if (u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) u = "wss://" + u.Substring(8);
    else if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) u = "ws://" + u.Substring(7);
    url = u + "/bard/push"; key = deviceKey; ui = uiContext;
  }

  public void Start() {
    if (cts != null || key == null) return;
    cts = new CancellationTokenSource();
    var token = cts.Token;
    Task.Run(() => Run(token));
  }
  public void Stop() {
    var c = cts; cts = null;
    if (c != null) { try { c.Cancel(); } catch { } }
    connected = false;
  }

  void Post(Action a) { if (ui != null) ui.Post(delegate { try { a(); } catch (Exception e) { Say("Push link: " + e.Message); } }, null); else a(); }
  void Say(string m) { var l = Log; if (l != null) try { l(m); } catch { } }

  async Task Run(CancellationToken ct) {
    int fails = 0; string lastErr = null;
    while (!ct.IsCancellationRequested) {
      bool wasUp = false;
      using (var ws = new ClientWebSocket()) {
        try {
          ws.Options.SetRequestHeader("Authorization", "Bearer " + key);
          using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct)) {
            connectCts.CancelAfter(10000);
            await ws.ConnectAsync(new Uri(url), connectCts.Token);
          }
          connected = true; wasUp = true; fails = 0; lastErr = null; Since = DateTime.Now;
          Interlocked.Exchange(ref lastHeardTicks, DateTime.UtcNow.Ticks);
          Say("Push link up: cues arrive instantly (2 s poll stays as the fallback).");
          Post(delegate { var s = OnState; if (s != null) s(true); });
          using (var linkCts = CancellationTokenSource.CreateLinkedTokenSource(ct)) {
            var pinger = Pinger(ws, linkCts.Token);
            try { await Receive(ws, ct); }
            finally { try { linkCts.Cancel(); } catch { } }
          }
        } catch (Exception e) {
          if (!ct.IsCancellationRequested) {
            string m = e.InnerException != null ? e.InnerException.Message : e.Message;
            // Log the first failure and any change, not every retry.
            if (wasUp) Say("Push link dropped (" + m + "): polling every 2 s until it's back.");
            else if (m != lastErr) Say("Push link unavailable (" + m + "): polling every 2 s, retrying.");
            lastErr = m;
          }
        }
        if (connected || wasUp) { connected = false; Drops++; Post(delegate { var s = OnState; if (s != null) s(false); }); }
        try { ws.Abort(); } catch { }
      }
      if (ct.IsCancellationRequested) break;
      int wait = Waits[Math.Min(fails, Waits.Length - 1)];
      fails++;
      try { await Task.Delay(wait * 1000, ct); } catch { break; }
    }
    connected = false;
  }

  async Task Receive(ClientWebSocket ws, CancellationToken ct) {
    var buf = new byte[4096];
    var text = new StringBuilder();
    while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested) {
      var seg = new ArraySegment<byte>(buf);
      WebSocketReceiveResult r = await ws.ReceiveAsync(seg, ct);
      if (r.MessageType == WebSocketMessageType.Close) { Say("Push link closed by Initia (" + r.CloseStatus + ")."); return; }
      text.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
      if (!r.EndOfMessage) { if (text.Length > 65536) text.Clear(); continue; }
      Interlocked.Exchange(ref lastHeardTicks, DateTime.UtcNow.Ticks);
      string msg = text.ToString(); text.Clear();
      if (msg == "pong") continue;
      Post(delegate { var h = OnMessage; if (h != null) h(msg); });
    }
  }

  async Task Pinger(ClientWebSocket ws, CancellationToken ct) {
    var ping = new ArraySegment<byte>(Encoding.UTF8.GetBytes("ping"));
    while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open) {
      try { await Task.Delay(25000, ct); } catch { return; }
      if (ws.State != WebSocketState.Open) return;
      if (DateTime.UtcNow - new DateTime(Interlocked.Read(ref lastHeardTicks), DateTimeKind.Utc) > TimeSpan.FromSeconds(70)) {
        Say("Push link silent for 70 s: redialling.");
        try { ws.Abort(); } catch { }
        return;
      }
      try { await ws.SendAsync(ping, WebSocketMessageType.Text, true, ct); }
      catch { try { ws.Abort(); } catch { } return; }
    }
  }

  // "cue" messages: {"t":"cue","id":123,"at":...}. Kept dependency-free (both builds parse JSON differently).
  public static bool IsCue(string msg) { return msg != null && msg.IndexOf("\"t\":\"cue\"", StringComparison.Ordinal) >= 0; }
  public static long CueId(string msg) {
    var m = System.Text.RegularExpressions.Regex.Match(msg ?? "", "\"id\":\\s*(\\d+)"); long id;
    return m.Success && long.TryParse(m.Groups[1].Value, out id) ? id : 0;
  }
}

// The app's side: start with Begin(), stop on Quit(); a cue nudge runs the poll now (or right after the one running).
partial class BardApp {
  PushLink push;
  bool kickAgain, kickPending;
  DateTime pushKickAt = DateTime.MinValue;
  readonly Stopwatch nudgeSw = new Stopwatch(); long nudgeToPoll = -1; // nudge arrived -> poll sent (ms), for timing
  SynchronizationContext uiContext;

  void StartPush() {
    StopPush();
    var key = Setup.Unprotect(settings.deviceKey);
    if (key == null || string.IsNullOrEmpty(settings.url)) return;
    uiContext = SynchronizationContext.Current ?? new System.Windows.Forms.WindowsFormsSynchronizationContext();
    push = new PushLink(settings.url, key, uiContext) { Log = Log };
    push.OnMessage = delegate(string m) {
      if (!PushLink.IsCue(m)) return;
      // An order newer than the one being carried out: its ambience rows give way.
      if (cueRunning && PushLink.CueId(m) > runningCue) PocketBard.NewerWaiting = true;
      KickPoll();
    };
    push.OnState = delegate(bool up) { if (up) KickPoll(); }; // anything queued while the link was down
    push.Start();
  }
  void StopPush() { if (push != null) { push.Stop(); push = null; } }
  bool PushOn { get { return push != null && push.Connected; } }

  // Poll now. Only while the poll timer runs (not during Setup, after "not paired", or mid-update).
  void KickPoll() {
    if (initia == null || !timer.Enabled) return;
    pushKickAt = DateTime.UtcNow; kickPending = true; nudgeSw.Restart();
    if (busy) { kickAgain = true; return; }
    var t = Tick();
  }
  // After a Tick: a nudge that came in while it ran gets its own poll straight away.
  void AfterTick() {
    if (!kickAgain) return;
    kickAgain = false;
    var ctx = uiContext ?? SynchronizationContext.Current;
    if (ctx != null) ctx.Post(delegate { if (initia != null && timer.Enabled && !busy) { var t = Tick(); } }, null);
  }
  // How this cue reached Pocket Bard, for Initia's latency numbers (music_cues.timing).
  string CueVia() { return (DateTime.UtcNow - pushKickAt).TotalSeconds < 3 ? "push" : "poll"; }
}
