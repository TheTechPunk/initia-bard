// Claude's hands (Hands.cs): off unless ticked on this computer, key names, files and PowerShell jobs.
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace LoreDesktop.Tests {
  public class HandsTests : IDisposable {
    readonly TempHome home = new TempHome();
    public void Dispose() { home.Dispose(); }

    [Fact]
    public void Off_until_ticked_and_the_tick_sticks() {
      Assert.False(Hands.On);
      Hands.On = true; Assert.True(Hands.On);
      Hands.On = false; Assert.False(Hands.On);
    }

    [Fact]
    public void Key_names() {
      Assert.Equal((ushort)0x11, Hands.KeyCode("ctrl"));
      Assert.Equal((ushort)0x0D, Hands.KeyCode("Enter"));
      Assert.Equal((ushort)'S', Hands.KeyCode("s"));
      Assert.Equal((ushort)'7', Hands.KeyCode("7"));
      Assert.Equal((ushort)0x74, Hands.KeyCode("F5"));
      Assert.Throws<Exception>(() => Hands.KeyCode("nonsense-key"));
    }

    [Fact]
    public void Write_then_read_and_tail_a_file() {
      string f = Path.Combine(home.Dir, "sub", "note.txt");
      Hands.Do("write", new Dictionary<string, object> { { "path", f }, { "text", "hello world" } });
      var all = (Dictionary<string, object>)Hands.Do("read", new Dictionary<string, object> { { "path", f } }).Item1;
      Assert.Equal("hello world", all["text"]);
      var tail = (Dictionary<string, object>)Hands.Do("read", new Dictionary<string, object> { { "path", f }, { "tail", 5 } }).Item1;
      Assert.Equal("world", tail["text"]); Assert.Equal(true, tail["truncated"]);
      var b64 = Convert.ToBase64String(new byte[] { 1, 2, 3 });
      Hands.Do("write", new Dictionary<string, object> { { "path", f }, { "b64", b64 } });
      Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(f));
      var list = (List<object>)Hands.Do("list", new Dictionary<string, object> { { "path", Path.Combine(home.Dir, "sub") } }).Item1;
      Assert.Single(list);
    }

    [Fact]
    public void Run_powershell_returns_exit_and_output() {
      var r = (Dictionary<string, object>)Hands.Do("run", new Dictionary<string, object> { { "cmd", "Write-Output 'hi'; [Console]::Error.WriteLine('oops'); exit 3" }, { "timeout", 60 } }).Item1;
      Assert.Equal(3, r["exit"]); Assert.Contains("hi", (string)r["stdout"]); Assert.Contains("oops", (string)r["stderr"]);
    }

    [Fact]
    public void Unknown_ops_and_missing_files_fail_plainly() {
      Assert.Throws<Exception>(() => Hands.Do("format", new Dictionary<string, object>()));
      var e = Assert.Throws<Exception>(() => Hands.Do("read", new Dictionary<string, object> { { "path", Path.Combine(home.Dir, "nope.txt") } }));
      Assert.Contains("no such file", e.Message);
    }
  }
}
