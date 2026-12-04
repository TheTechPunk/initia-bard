// Shared bits for the tests: a throwaway settings folder (Setup.Home) per test, and a fake Initia for Diag.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Xunit;

// Setup.Home and Diag's queue are static: one test at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

// BuildInfo is written by the build (build.cmd / LoreDesktop.csproj); the tests use 0.
public static class BuildInfo { public const int Build = 0; public const string Label = "dev"; }

namespace LoreDesktop.Tests {
  // Points Setup.Home at a new empty temp folder for the life of the test, then deletes it.
  public sealed class TempHome : IDisposable {
    public readonly string Dir;
    public TempHome(bool create = true) {
      Dir = Path.Combine(Path.GetTempPath(), "lore-tests", Guid.NewGuid().ToString("N"));
      if (create) Directory.CreateDirectory(Dir);
      Setup.UseHome(Dir);
    }
    public string PathOf(string name) { return Path.Combine(Dir, name); }
    public void Write(string name, string text) { File.WriteAllText(PathOf(name), text, new UTF8Encoding(false)); }
    public string Read(string name) { return File.ReadAllText(PathOf(name)); }
    public Dictionary<string, object> ReadJson(string name) { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Read(name)); }
    public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
  }

  // A tiny stand-in for Initia's POST /bard/diag: records each body, answers Status with "{}".
  public sealed class FakeInitia : IDisposable {
    readonly HttpListener listener = new HttpListener();
    readonly List<Dictionary<string, object>> bodies = new List<Dictionary<string, object>>();
    public readonly string Url;
    public volatile int Status = 200;
    public readonly ManualResetEventSlim Gate = new ManualResetEventSlim(true); // reset to hold answers back

    public FakeInitia() {
      var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start();
      int port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
      Url = "http://localhost:" + port;
      listener.Prefixes.Add(Url + "/");
      listener.Start();
      Task.Run(Loop);
    }

    async Task Loop() {
      while (listener.IsListening) {
        HttpListenerContext ctx;
        try { ctx = await listener.GetContextAsync(); } catch { return; }
        try {
          string text; using (var r = new StreamReader(ctx.Request.InputStream, Encoding.UTF8)) text = r.ReadToEnd();
          lock (bodies) bodies.Add(new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text) ?? new Dictionary<string, object>());
          Gate.Wait(TimeSpan.FromSeconds(30));
          var bytes = Encoding.UTF8.GetBytes(Status < 400 ? "{\"ok\":true}" : "{\"error\":\"nope\"}");
          ctx.Response.StatusCode = Status; ctx.Response.ContentType = "application/json";
          ctx.Response.OutputStream.Write(bytes, 0, bytes.Length); ctx.Response.Close();
        } catch { try { ctx.Response.Abort(); } catch { } }
      }
    }

    public Initia Client() { return new Initia(Url, "test-key"); }
    public int Requests { get { lock (bodies) return bodies.Count; } }
    public List<Dictionary<string, object>> Bodies { get { lock (bodies) return new List<Dictionary<string, object>>(bodies); } }

    // Every line text received so far, in the order received.
    public List<string> Lines() {
      var all = new List<string>();
      foreach (var b in Bodies) {
        if (!b.ContainsKey("lines")) continue;
        foreach (var o in (System.Collections.IEnumerable)b["lines"]) all.Add(Convert.ToString(((Dictionary<string, object>)o)["line"]));
      }
      return all;
    }

    // Flushes Diag until nothing more arrives; returns the lines this drain delivered.
    public List<string> Drain() {
      int before = Lines().Count;
      for (int i = 0; i < 100; i++) {
        int n = Requests;
        Diag.Flush(Client()).Wait();
        if (Requests == n) break;
      }
      var all = Lines(); return all.GetRange(before, all.Count - before);
    }

    public void Dispose() { Gate.Set(); try { listener.Stop(); listener.Close(); } catch { } }
  }
}
