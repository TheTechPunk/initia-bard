// Live diagnostics (Diag.cs): lines wait in memory (at most 5,000, oldest dropped), go to Initia in batches of up to
// 500, one send at a time, and nothing is lost when a send fails.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace LoreDesktop.Tests {
  public class DiagTests : IDisposable {
    readonly FakeInitia initia = new FakeInitia();
    readonly TempHome home = new TempHome();

    public DiagTests() {
      Diag.On = true;
      initia.Drain(); // whatever other tests logged
    }
    public void Dispose() { Diag.On = true; initia.Drain(); initia.Dispose(); home.Dispose(); }

    static int LinesIn(Dictionary<string, object> body) { return ((System.Collections.ICollection)body["lines"]).Count; }

    [Fact]
    public async Task Sends_in_batches_of_500_in_order() {
      for (int i = 0; i < 1200; i++) Diag.Add("b" + i);
      int before = initia.Requests;
      await Diag.Flush(initia.Client());
      await Diag.Flush(initia.Client());
      await Diag.Flush(initia.Client());
      await Diag.Flush(initia.Client()); // nothing left: no request
      var bodies = initia.Bodies.Skip(before).ToList();
      Assert.Equal(new[] { 500, 500, 200 }, bodies.Select(LinesIn).ToArray());
      Assert.Equal(Enumerable.Range(0, 1200).Select(i => "b" + i), initia.Lines().Skip(initia.Lines().Count - 1200));
      Assert.Equal(Brand.Name, bodies[0]["app"]);
      Assert.Equal(Brand.Version, bodies[0]["version"]);
      var first = (Dictionary<string, object>)((System.Collections.IList)bodies[0]["lines"])[0];
      long at = Convert.ToInt64(first["at"]);
      long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
      Assert.InRange(at, now - 60000, now + 1000); // Unix ms
    }

    [Fact]
    public void Keeps_at_most_5000_lines_dropping_the_oldest() {
      for (int i = 0; i < 5100; i++) Diag.Add("c" + i);
      var got = initia.Drain();
      Assert.Equal(5000, got.Count);
      Assert.Equal("c100", got.First());
      Assert.Equal("c5099", got.Last());
    }

    [Fact]
    public async Task A_failed_send_keeps_the_lines() {
      Diag.Add("keep 1"); Diag.Add("keep 2"); Diag.Add("keep 3");
      initia.Status = 500;
      int before = initia.Requests;
      await Diag.Flush(initia.Client());
      Assert.Equal(before + 1, initia.Requests); // it tried
      initia.Status = 200;
      var got = initia.Drain();
      Assert.Equal(new[] { "keep 1", "keep 2", "keep 3" }, got.OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Initia_out_of_reach_keeps_the_lines() {
      Diag.Add("offline 1"); Diag.Add("offline 2");
      await Diag.Flush(new Initia("http://localhost:1", "k")); // nothing listens there
      var got = initia.Drain();
      Assert.Equal(new[] { "offline 1", "offline 2" }, got.OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task One_send_at_a_time() {
      for (int i = 0; i < 10; i++) Diag.Add("first " + i);
      initia.Gate.Reset(); // Initia holds its answer
      int before = initia.Requests;
      var slow = Task.Run(() => Diag.Flush(initia.Client()));
      var sw = Stopwatch.StartNew();
      while (initia.Requests == before && sw.Elapsed < TimeSpan.FromSeconds(20)) Thread.Sleep(20);
      Assert.Equal(before + 1, initia.Requests);
      Diag.Add("second");
      await Diag.Flush(initia.Client()); // returns at once: a send is already going
      Assert.Equal(before + 1, initia.Requests);
      initia.Gate.Set();
      await slow;
      Assert.Equal(new[] { "second" }, initia.Drain().ToArray());
    }

    [Fact]
    public async Task Off_empty_and_long_lines() {
      Diag.On = false;
      Diag.Add("not sent");
      Diag.On = true;
      Diag.Add(""); Diag.Add(null);
      Diag.Add(new string('x', 5000));
      int before = initia.Requests;
      await Diag.Flush(null); // no Initia yet: nothing happens
      Assert.Equal(before, initia.Requests);
      var got = initia.Drain();
      Assert.Single(got);
      Assert.Equal(2000, got[0].Length);
    }

    [Fact]
    public void Log_lines_go_to_Diag_too() {
      BardApp.Log("logged line for Initia");
      Assert.Equal(new[] { "logged line for Initia" }, initia.Drain().ToArray());
    }
  }
}
