// Push.cs: the push link that makes music cues instant. Against a real loopback WebSocket server (HttpListener).
using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace LoreDesktop.Tests {
  public class PushTests {
    [Fact]
    public void Url_is_the_websocket_form_of_initia() {
      Assert.Equal("wss://app.initia-ds.com/bard/push", new PushLink("https://app.initia-ds.com/", "k", null).Url);
      Assert.Equal("ws://localhost:8787/bard/push", new PushLink("http://localhost:8787", "k", null).Url);
    }

    [Fact]
    public void Only_cue_messages_count() {
      Assert.True(PushLink.IsCue("{\"t\":\"cue\",\"id\":7,\"at\":1}"));
      Assert.False(PushLink.IsCue("{\"t\":\"hello\",\"at\":1}"));
      Assert.False(PushLink.IsCue("pong"));
      Assert.False(PushLink.IsCue(null));
      Assert.Equal(7, PushLink.CueId("{\"t\":\"cue\",\"id\":7,\"at\":1}"));
      Assert.Equal(0, PushLink.CueId("pong"));
      Assert.Equal(0, PushLink.CueId(null));
    }

    static int FreePort() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }

    // Accepts sockets; each gets the device key checked, a cue sent, then (first one only) is dropped.
    static async Task Serve(HttpListener http, ConcurrentQueue<string> auths, int[] accepted, CancellationToken ct) {
      while (!ct.IsCancellationRequested) {
        HttpListenerContext c;
        try { c = await http.GetContextAsync(); } catch { return; }
        auths.Enqueue(c.Request.Headers["Authorization"]);
        if (!c.Request.IsWebSocketRequest) { c.Response.StatusCode = 426; c.Response.Close(); continue; }
        var wsc = await c.AcceptWebSocketAsync(null);
        int n = Interlocked.Increment(ref accepted[0]);
        var ws = wsc.WebSocket;
        var msg = Encoding.UTF8.GetBytes("{\"t\":\"cue\",\"id\":" + n + ",\"at\":0}");
        await ws.SendAsync(new ArraySegment<byte>(msg), WebSocketMessageType.Text, true, CancellationToken.None);
        if (n == 1) { await Task.Delay(200); ws.Abort(); }
      }
    }

    [Fact]
    public async Task Delivers_cues_and_redials_after_a_drop() {
      int port = FreePort();
      var http = new HttpListener(); http.Prefixes.Add("http://127.0.0.1:" + port + "/"); http.Start();
      var auths = new ConcurrentQueue<string>(); var accepted = new int[1];
      var stop = new CancellationTokenSource();
      var server = Serve(http, auths, accepted, stop.Token);
      var got = new ConcurrentQueue<string>(); int ups = 0, downs = 0;
      var link = new PushLink("http://127.0.0.1:" + port, "devkey123", null);
      link.OnMessage = m => got.Enqueue(m);
      link.OnState = up => { if (up) Interlocked.Increment(ref ups); else Interlocked.Increment(ref downs); };
      try {
        link.Start();
        // First cue, then the server drops the link; the link redials (1 s) and gets the second cue.
        var until = DateTime.UtcNow.AddSeconds(15);
        while (got.Count < 2 && DateTime.UtcNow < until) await Task.Delay(50);
        Assert.True(got.Count >= 2, "cues received: " + got.Count);
        string first; Assert.True(got.TryDequeue(out first)); Assert.True(PushLink.IsCue(first));
        Assert.True(ups >= 2 && downs >= 1, "ups " + ups + ", downs " + downs);
        Assert.True(link.Drops >= 1);
        string a; Assert.True(auths.TryDequeue(out a)); Assert.Equal("Bearer devkey123", a);
      } finally { link.Stop(); stop.Cancel(); http.Stop(); }
    }
  }
}
