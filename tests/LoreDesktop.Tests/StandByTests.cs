// StandBy.cs: what a poll reply says about who plays the music and records.
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace LoreDesktop.Tests {
  public class StandByTests {
    static Dictionary<string, object> R(string key, object v) { return new Dictionary<string, object> { { key, v } }; }

    [Fact]
    public void Standby_is_the_hosts_name_or_nothing() {
      Assert.Equal("INSTANCE-202612", BardApp.StandbyFrom(R("standby", "INSTANCE-202612")));
      Assert.Null(BardApp.StandbyFrom(R("standby", "")));
      Assert.Null(BardApp.StandbyFrom(R("standby", null)));
      Assert.Null(BardApp.StandbyFrom(R("cue", null))); // the host itself, or an older Initia
      Assert.Null(BardApp.StandbyFrom(null));
    }

    [Fact]
    public void Launch_names_the_app_to_open() {
      Assert.True(BardApp.Wants(R("launch", new object[] { "pb" }), "pb"));
      Assert.False(BardApp.Wants(R("launch", new object[] { "codex" }), "pb"));
      Assert.False(BardApp.Wants(R("launch", "pb"), "pb"));
      Assert.False(BardApp.Wants(R("cue", null), "pb"));
    }

    [Fact]
    public async Task Blocked_ears_never_install_or_start() {
      Ears.Blocked = true;
      try { await Ears.Ensure("http://127.0.0.1:1", "k"); Assert.False(Ears.Running); Assert.False(Ears.Installing); }
      finally { Ears.Blocked = false; }
    }
  }
}
