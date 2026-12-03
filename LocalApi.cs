// Lore Local API v1 (LOCAL_API.md): a websocket on 127.0.0.1 for the Stream Deck plugin, Lore's ears and later the
// face. Off unless the Director ticks "Stream Deck keys" in the tray menu (settings.localApi).
//
// A small hand-rolled RFC 6455 server on a TcpListener: HttpListener would need a URL reservation (admin) on some
// PCs, and loopback TCP needs nothing. Text frames only, 64 KB at most, one thread per client (there are two or three).
// The token in local-api.json is new on every start; a connection without it gets 401 and no upgrade.
// Commands are handed to BardApp on the UI thread (Pocket Bard's bridge needs it); each gets one "ack".
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

public class LocalApi {
  public const int Version = 1, FirstPort = 47615, LastPort = 47634, MaxFrame = 64 * 1024;
  public static string File { get { return Path.Combine(Setup.Home, "local-api.json"); } }
  static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

  public class Client {
    public TcpClient tcp; public Stream stream; public string name = "client"; public readonly object sendLock = new object();
    public bool IsEars { get { return name == "ears"; } }
  }

  // cmd, args, client -> the ack's fields (ok, error, result). Runs on the UI thread (BardApp posts it there).
  public Func<string, Dictionary<string, object>, Client, Task<Dictionary<string, object>>> OnCommand;
  public Action<Dictionary<string, object>, Client> OnEars; // {t:"ears", face?, rec?} from Lore's ears
  public Action<string> Log = delegate { };
  public Func<Dictionary<string, object>> Snapshot; // the whole state, for a new client
  // GET /health?token=... and {t:"health"}: the supervisor's health document (Supervisor.cs), as JSON.
  public Func<Dictionary<string, object>> Health = Supervisor.Health;

  TcpListener listener; Thread acceptThread; volatile bool running;
  int acceptFails; string acceptError;
  readonly List<Client> clients = new List<Client>();
  readonly SynchronizationContext ui;
  public string Token { get; private set; }
  public int Port { get; private set; }
  public bool Running { get { return running; } }
  public int Count { get { lock (clients) return clients.Count; } }
  public bool EarsConnected { get { lock (clients) return clients.Any(c => c.IsEars); } }
  // For the supervisor (module "api"): null while it accepts connections, else what's wrong.
  public string Problem {
    get {
      if (!running) return "not running";
      var t = acceptThread;
      if (t == null || !t.IsAlive) return "the listener thread stopped";
      if (acceptFails >= 10) return "can't accept connections (" + acceptError + ")";
      return null;
    }
  }

  public LocalApi(SynchronizationContext uiContext) { ui = uiContext; }

  public void Start() {
    if (running) return;
    var bytes = new byte[32]; using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
    Token = string.Concat(bytes.Select(b => b.ToString("x2")));
    for (int p = FirstPort; p <= LastPort && listener == null; p++) {
      try { var l = new TcpListener(IPAddress.Loopback, p); l.ExclusiveAddressUse = true; l.Start(); listener = l; Port = p; }
      catch (SocketException) { }
    }
    if (listener == null) throw new Exception("No free port between " + FirstPort + " and " + LastPort + ".");
    running = true;
    Directory.CreateDirectory(Setup.Home);
    System.IO.File.WriteAllText(File, Json.Serialize(Initia.D("v", Version, "port", Port, "token", Token, "pid", System.Diagnostics.Process.GetCurrentProcess().Id, "bard", Initia.Version)));
    acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "LocalApi" };
    acceptThread.Start();
    Log("Stream Deck keys: local API on 127.0.0.1:" + Port + ".");
  }

  public void Stop() {
    if (!running) return;
    running = false;
    try { listener.Stop(); } catch { }
    listener = null;
    lock (clients) { foreach (var c in clients) try { c.tcp.Close(); } catch { } clients.Clear(); }
    try { System.IO.File.Delete(File); } catch { }
    Log("Stream Deck keys: local API off.");
  }

  void AcceptLoop() {
    var l = listener;
    while (running) {
      TcpClient tcp;
      try { tcp = l.AcceptTcpClient(); acceptFails = 0; }
      catch (Exception e) { if (!running) return; acceptFails++; acceptError = e.Message; Thread.Sleep(200); continue; }
      new Thread(() => Serve(tcp)) { IsBackground = true, Name = "LocalApiClient" }.Start();
    }
  }

  // ---- one connection ----
  void Serve(TcpClient tcp) {
    var c = new Client { tcp = tcp };
    try {
      tcp.NoDelay = true;
      c.stream = tcp.GetStream();
      c.stream.ReadTimeout = 10000;
      if (!Handshake(c.stream)) { tcp.Close(); return; }
      c.stream.ReadTimeout = Timeout.Infinite;
      lock (clients) clients.Add(c);
      Send(c, Initia.D("t", "welcome", "v", Version, "bard", Initia.Version));
      if (Snapshot != null) { var s = OnUi(() => Snapshot()); if (s != null) Send(c, s); }
      string text;
      while (running && (text = ReadMessage(c)) != null) Handle(c, text);
    } catch (Exception e) {
      if (running && !(e is IOException) && !(e is ObjectDisposedException)) Log("Local API: " + e.Message);
    } finally {
      lock (clients) clients.Remove(c);
      try { tcp.Close(); } catch { }
      if (c.name != "client") Log("Local API: " + c.name + " left.");
    }
  }

  // Reads the HTTP upgrade request; answers 101 with the right token, 401 without, 400 for anything else.
  bool Handshake(Stream s) {
    var head = new StringBuilder(); var one = new byte[1];
    while (head.Length < 8192) {
      if (s.Read(one, 0, 1) != 1) return false;
      head.Append((char)one[0]);
      if (head.Length >= 4 && head.ToString(head.Length - 4, 4) == "\r\n\r\n") break;
    }
    var lines = head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None);
    var first = lines[0].Split(' ');
    var hdr = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var line in lines.Skip(1)) { int i = line.IndexOf(':'); if (i > 0) hdr[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim(); }
    string key; hdr.TryGetValue("Sec-WebSocket-Key", out key);
    string upgrade; hdr.TryGetValue("Upgrade", out upgrade);
    // Plain HTTP GET /health?token=... (no upgrade): the health document, then close. Same token as the websocket.
    if (first.Length >= 2 && first[0] == "GET" && key == null && (first[1] == "/health" || first[1].StartsWith("/health?"))) {
      if (!TokenOk(QueryToken(first[1]), Token)) { Reply(s, "401 Unauthorized"); return false; }
      string body;
      try { body = Json.Serialize(Health != null ? Health() : Initia.D("v", 1, "error", "no health yet")); }
      catch (Exception e) { body = Json.Serialize(Initia.D("v", 1, "error", e.Message)); }
      var b = Encoding.UTF8.GetBytes(body);
      var h = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nCache-Control: no-store\r\nContent-Length: " + b.Length + "\r\nConnection: close\r\n\r\n");
      try { s.Write(h, 0, h.Length); s.Write(b, 0, b.Length); } catch { }
      return false;
    }
    if (first.Length < 2 || first[0] != "GET" || key == null || !"websocket".Equals(upgrade, StringComparison.OrdinalIgnoreCase)) { Reply(s, "400 Bad Request"); return false; }
    if (!TokenOk(QueryToken(first[1]), Token)) { Reply(s, "401 Unauthorized"); return false; }
    string accept;
    using (var sha = SHA1.Create()) accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
    var res = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
    s.Write(res, 0, res.Length);
    return true;
  }
  static void Reply(Stream s, string status) { try { var b = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"); s.Write(b, 0, b.Length); } catch { } }

  public static string QueryToken(string target) {
    int q = target.IndexOf('?'); if (q < 0) return null;
    foreach (var kv in target.Substring(q + 1).Split('&')) { int e = kv.IndexOf('='); if (e > 0 && kv.Substring(0, e) == "token") return Uri.UnescapeDataString(kv.Substring(e + 1)); }
    return null;
  }
  // Constant-time compare, so the token can't be guessed a character at a time.
  public static bool TokenOk(string got, string want) {
    if (got == null || want == null || got.Length != want.Length) return false;
    int d = 0; for (int i = 0; i < want.Length; i++) d |= got[i] ^ want[i];
    return d == 0;
  }

  void Handle(Client c, string text) {
    Dictionary<string, object> m;
    try { m = Json.Deserialize<Dictionary<string, object>>(text); } catch { return; }
    if (m == null) return;
    string t = Initia.S(m, "t");
    if (t == "hello") {
      string n = (Initia.S(m, "client") ?? "client").Trim();
      c.name = n.Length > 20 ? n.Substring(0, 20) : n;
      Log("Local API: " + c.name + " connected.");
      if (c.IsEars && OnEars != null) OnUi(() => { OnEars(null, c); return true; });
    } else if (t == "ping") Send(c, Initia.D("t", "pong"));
    else if (t == "health") {
      Dictionary<string, object> h;
      // Straight from this thread (not the UI thread), so a frozen UI still answers: see "uiTickAgoMs".
      try { h = (Health != null ? Health() : null) ?? new Dictionary<string, object>(); } catch (Exception e) { h = Initia.D("error", e.Message); }
      h["t"] = "health"; Send(c, h);
    }
    else if (t == "ears" && OnEars != null) { c.name = "ears"; OnUi(() => { OnEars(m, c); return true; }); }
    else if (t == "cmd") {
      string id = Initia.S(m, "id"), cmd = Initia.S(m, "cmd");
      var args = m.ContainsKey("args") ? m["args"] as Dictionary<string, object> : null;
      ui.Post(async delegate {
        Dictionary<string, object> r;
        try { r = OnCommand != null ? await OnCommand(cmd, args ?? new Dictionary<string, object>(), c) : Initia.D("ok", false, "error", "Not ready."); }
        catch (Exception e) { r = Initia.D("ok", false, "error", e.Message); }
        r["t"] = "ack"; r["id"] = id; r["cmd"] = cmd;
        Send(c, r);
      }, null);
    }
  }

  T OnUi<T>(Func<T> f) {
    T result = default(T); Exception err = null;
    try { ui.Send(delegate { try { result = f(); } catch (Exception e) { err = e; } }, null); } catch (Exception e) { err = e; }
    if (err != null) Log("Local API: " + err.Message);
    return result;
  }

  // ---- sending ----
  public void Broadcast(Dictionary<string, object> msg) { List<Client> all; lock (clients) all = clients.ToList(); foreach (var c in all) Send(c, msg); }
  public bool SendToEars(Dictionary<string, object> msg) {
    List<Client> ears; lock (clients) ears = clients.Where(c => c.IsEars).ToList();
    foreach (var c in ears) Send(c, msg);
    return ears.Count > 0;
  }
  public void Send(Client c, Dictionary<string, object> msg) {
    var data = Encoding.UTF8.GetBytes(Json.Serialize(msg));
    var frame = Frame(data);
    // Off the caller's thread: a stuck client never blocks the UI.
    Task.Run(() => { try { lock (c.sendLock) c.stream.Write(frame, 0, frame.Length); } catch { try { c.tcp.Close(); } catch { } } });
  }

  // A server frame: FIN + text, never masked.
  public static byte[] Frame(byte[] data, int opcode = 1) {
    var ms = new MemoryStream();
    ms.WriteByte((byte)(0x80 | opcode));
    if (data.Length < 126) ms.WriteByte((byte)data.Length);
    else if (data.Length <= 0xFFFF) { ms.WriteByte(126); ms.WriteByte((byte)(data.Length >> 8)); ms.WriteByte((byte)data.Length); }
    else { ms.WriteByte(127); for (int i = 7; i >= 0; i--) ms.WriteByte((byte)((long)data.Length >> (8 * i))); }
    ms.Write(data, 0, data.Length);
    return ms.ToArray();
  }

  // Next complete text message, or null when the client closed. Handles ping, close and fragmented frames.
  string ReadMessage(Client c) {
    var msg = new MemoryStream();
    while (true) {
      var h = ReadExact(c.stream, 2); if (h == null) return null;
      bool fin = (h[0] & 0x80) != 0; int op = h[0] & 0x0F; bool masked = (h[1] & 0x80) != 0; long len = h[1] & 0x7F;
      if (len == 126) { var b = ReadExact(c.stream, 2); if (b == null) return null; len = (b[0] << 8) | b[1]; }
      else if (len == 127) { var b = ReadExact(c.stream, 8); if (b == null) return null; len = 0; for (int i = 0; i < 8; i++) len = (len << 8) | b[i]; }
      if (len > MaxFrame || msg.Length + len > MaxFrame || !masked) return null; // clients must mask (RFC 6455 5.1)
      var mask = ReadExact(c.stream, 4); if (mask == null) return null;
      var payload = len > 0 ? ReadExact(c.stream, (int)len) : new byte[0]; if (payload == null) return null;
      for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i % 4];
      if (op == 8) { try { lock (c.sendLock) { var f = Frame(new byte[0], 8); c.stream.Write(f, 0, f.Length); } } catch { } return null; }
      if (op == 9) { try { lock (c.sendLock) { var f = Frame(payload, 10); c.stream.Write(f, 0, f.Length); } } catch { } continue; }
      if (op == 10) continue;
      if (op == 1 || op == 0) msg.Write(payload, 0, payload.Length);
      else if (op == 2) { if (fin) { msg.SetLength(0); continue; } } // binary: not used, dropped
      if (fin) return Encoding.UTF8.GetString(msg.ToArray());
    }
  }
  static byte[] ReadExact(Stream s, int n) {
    var buf = new byte[n]; int got = 0;
    while (got < n) { int r = s.Read(buf, got, n - got); if (r <= 0) return null; got += r; }
    return buf;
  }
}
