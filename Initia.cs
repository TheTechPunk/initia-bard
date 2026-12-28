// Talks to Initia's /bard/* endpoints. They sit behind a Cloudflare Access "Bypass" rule and accept
// only this computer's device key, which pairing (a 6-digit code approved in Initia) hands out once.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

public class InitiaException : Exception { public int Status; public InitiaException(int s, string m) : base(m) { Status = s; } }

public class Initia {
  readonly string baseUrl; readonly string key;
  public static readonly string Version = Brand.Version; // the build number comes from the release build (LoreBuild)
  static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
  static Initia() { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
  public Initia(string url, string deviceKey) { baseUrl = url.TrimEnd('/'); key = deviceKey; }

  Dictionary<string, object> Send(string method, string path, object body) {
    var req = (HttpWebRequest)WebRequest.Create(baseUrl + path);
    req.Method = method; req.Timeout = 30000; req.ReadWriteTimeout = 30000;
    req.AllowAutoRedirect = false; // Access answers a missing bypass rule with a redirect to its login page
    req.UserAgent = "InitiaBard/" + Version;
    req.Accept = "application/json";
    if (key != null) req.Headers["Authorization"] = "Bearer " + key;
    if (body != null) {
      var bytes = Encoding.UTF8.GetBytes(Json.Serialize(body));
      req.ContentType = "application/json"; req.ContentLength = bytes.Length;
      using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
    }
    HttpWebResponse res;
    try { res = (HttpWebResponse)req.GetResponse(); }
    catch (WebException e) {
      res = e.Response as HttpWebResponse;
      if (res == null) throw new InitiaException(0, "Can't reach Initia (" + e.Message + ")");
    }
    using (res) {
      int code = (int)res.StatusCode;
      string text; using (var r = new StreamReader(res.GetResponseStream(), Encoding.UTF8)) text = r.ReadToEnd();
      if (code >= 300 && code < 400 || (res.ContentType ?? "").Contains("text/html"))
        throw new InitiaException(code, "Cloudflare Access blocked Initia Bard. Add the Access rule for the path \"bard/*\" with Action Bypass (see the app's README).");
      Dictionary<string, object> obj = null;
      try { obj = Json.Deserialize<Dictionary<string, object>>(text); } catch { }
      if (code >= 400) throw new InitiaException(code, obj != null && obj.ContainsKey("error") ? Convert.ToString(obj["error"]) : "Initia answered " + code);
      return obj ?? new Dictionary<string, object>();
    }
  }
  Task<Dictionary<string, object>> SendAsync(string method, string path, object body) { return Task.Run(() => Send(method, path, body)); }

  public Task<Dictionary<string, object>> Ping() { return SendAsync("GET", "/bard/ping", null); }
  public Task<Dictionary<string, object>> PairStart(string name) { return SendAsync("POST", "/bard/pair/start", D("name", name, "version", Version)); }
  public Task<Dictionary<string, object>> PairCheck(string pairId) { return SendAsync("POST", "/bard/pair/check", D("pair_id", pairId)); }
  public Task<Dictionary<string, object>> Poll(Dictionary<string, object> body) { body["version"] = Version; return SendAsync("POST", "/bard/poll", body); }
  public Task<Dictionary<string, object>> Done(Dictionary<string, object> body) { body["version"] = Version; return SendAsync("POST", "/bard/done", body); }
  // How far a music change has got (fading, switching, queued, live, ambience), for the cockpit's live line.
  public Task<Dictionary<string, object>> CueStage(Dictionary<string, object> body) { return SendAsync("POST", "/bard/cue/stage", body); }
  public Task<Dictionary<string, object>> Errors(List<Dictionary<string, object>> reports) { return SendAsync("POST", "/bard/errors", D("version", Version, "reports", reports)); }
  public Task<Dictionary<string, object>> PortraitDone(Dictionary<string, object> body) { body["version"] = Version; return SendAsync("POST", "/bard/portrait/done", body); }
  public Task<Dictionary<string, object>> Sounds(Dictionary<string, object> body) { body["version"] = Version; return SendAsync("POST", "/bard/sounds", body); }
  public Task<Dictionary<string, object>> Catalog(Dictionary<string, object> body) { return SendAsync("POST", "/bard/catalog", body); }
  // Stream Deck keys (Deck.cs, LOCAL_API.md): silent music and combat (initia src/deck.js), marks and undo (src/lorenotes).
  public Task<Dictionary<string, object>> Deck(Dictionary<string, object> body) { body["version"] = Version; body["source"] = "deck"; return SendAsync("POST", "/bard/deck", body); }
  public Task<Dictionary<string, object>> LoreMark(Dictionary<string, object> body) { return SendAsync("POST", "/bard/lore/mark", body); }
  // Off the record (the same as /listen pause in Discord): {on: true|false} -> {ok, paused}.
  public Task<Dictionary<string, object>> LorePause(bool on) { return SendAsync("POST", "/bard/lore/pause", D("on", on)); }
  public Task<Dictionary<string, object>> Diag(Dictionary<string, object> body) { return SendAsync("POST", "/bard/diag", body); }
  public Task<Dictionary<string, object>> LoreMarks() { return SendAsync("GET", "/bard/lore/marks", null); }
  // Lore's face (Face.cs): "the desktop app is running", every 30 s (initia src/desktop.js; fresh for 90 s).
  public Task<Dictionary<string, object>> Presence(Dictionary<string, object> body) { return SendAsync("POST", "/bard/lore/presence", body); }
  // What the face shows, including the server's pre-flight checks and the next game ("Ready for Friday?", Welcome.cs).
  public Task<Dictionary<string, object>> DesktopFeed() { return SendAsync("GET", "/bard/desktop/feed", null); }
  public Task<Dictionary<string, object>> UndoLast() { return SendAsync("POST", "/bard/lore/undo-last", D("source", "deck")); }

  // Claude's hands on a test computer (Hands.cs, initia src/hands.js): the next job, and how it went.
  public Task<Dictionary<string, object>> HandsNext(Dictionary<string, object> body) { return SendAsync("POST", "/bard/hands/next", body); }
  public Task<Dictionary<string, object>> HandsDone(Dictionary<string, object> body) { return SendAsync("POST", "/bard/hands/done", body); }
  public Task<Dictionary<string, object>> UpdateInfo() { return SendAsync("GET", "/bard/update", null); }
  // Streams the new Lore.exe to a file (no JSON on success).
  public Task DownloadUpdate(string file) { return Download("/bard/update/exe?file=" + Brand.ExeFile, file, "a program file"); }
  // A portrait the Director chose in Lore (Initia's src/portraits.js).
  public Task DownloadPortrait(string path, string file) { return Download(path, file, "an image"); }
  // The Initia Codex mod's newest Main.lua (CodexMod.cs), and how installing it went.
  public Task DownloadCodexMod(string file) { return Download("/bard/codex/mod", file, "the Codex mod"); }
  public Task<Dictionary<string, object>> CodexModInstalled(Dictionary<string, object> body) { body["bard"] = Version; return SendAsync("POST", "/bard/codex/installed", body); }

  Task Download(string path, string file, string what) {
    return Task.Run(() => {
      var req = (HttpWebRequest)WebRequest.Create(baseUrl + path);
      req.Timeout = 60000; req.ReadWriteTimeout = 120000; req.AllowAutoRedirect = false;
      req.UserAgent = "InitiaBard/" + Version; req.Headers["Authorization"] = "Bearer " + key;
      HttpWebResponse res;
      try { res = (HttpWebResponse)req.GetResponse(); }
      catch (WebException e) {
        res = e.Response as HttpWebResponse;
        if (res == null) throw new InitiaException(0, "Can't reach Initia (" + e.Message + ")");
        string text; using (res) using (var r = new StreamReader(res.GetResponseStream(), Encoding.UTF8)) text = r.ReadToEnd();
        Dictionary<string, object> obj = null; try { obj = Json.Deserialize<Dictionary<string, object>>(text); } catch { }
        throw new InitiaException((int)res.StatusCode, obj != null && obj.ContainsKey("error") ? Convert.ToString(obj["error"]) : "Initia answered " + (int)res.StatusCode);
      }
      using (res) {
        if ((res.ContentType ?? "").IndexOf("octet-stream", StringComparison.OrdinalIgnoreCase) < 0) throw new InitiaException((int)res.StatusCode, "Initia didn't send " + what);
        using (var s = res.GetResponseStream()) using (var f = File.Create(file)) s.CopyTo(f);
      }
    });
  }

  public static Dictionary<string, object> D(params object[] kv) {
    var d = new Dictionary<string, object>();
    for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
    return d;
  }
  public static string S(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : null; }
}
