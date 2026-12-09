// Setup's settings file: defaults when missing or broken, round trip through Save/Load, and files written by
// Initia Bard (the .NET Framework build, real JavaScriptSerializer) still load.
using System;
using System.IO;
using Xunit;

namespace LoreDesktop.Tests {
  public class SetupTests {
    static void AssertDefaults(BardSettings s) {
      var d = new BardSettings();
      Assert.Equal("https://app.initia-ds.com", s.url);
      Assert.Equal(Environment.MachineName, s.deviceName);
      Assert.Null(s.deviceKey);
      Assert.Null(s.deviceId);
      Assert.Null(s.jabDir);
      Assert.Equal(2, s.pollSeconds);
      Assert.False(s.localApi);
      Assert.Equal(d.portraitsDir, s.portraitsDir);
      Assert.False(s.installDeclined);
      Assert.False(s.table);
    }

    [Fact]
    public void Table_display_survives_a_save_and_load() {
      using (new TempHome()) {
        var s = Setup.Load(); s.table = true; Setup.Save(s);
        Assert.True(Setup.Load().table);
      }
    }

    [Fact]
    public void Load_without_a_file_gives_defaults() {
      using (new TempHome()) AssertDefaults(Setup.Load());
    }

    [Fact]
    public void Load_of_a_broken_file_gives_defaults() {
      using (var h = new TempHome()) { h.Write("settings.json", "{not json"); AssertDefaults(Setup.Load()); }
    }

    [Fact]
    public void Load_of_an_empty_file_gives_defaults() {
      using (var h = new TempHome()) { h.Write("settings.json", ""); AssertDefaults(Setup.Load()); }
    }

    [Fact]
    public void Load_keeps_defaults_for_missing_values_and_skips_unknown_ones() {
      using (var h = new TempHome()) {
        h.Write("settings.json", "{\"localApi\":true,\"someFutureSetting\":[1,2],\"pollSeconds\":5}");
        var s = Setup.Load();
        Assert.True(s.localApi);
        Assert.Equal(5, s.pollSeconds);
        Assert.Equal("https://app.initia-ds.com", s.url);
        Assert.Equal(Environment.MachineName, s.deviceName);
      }
    }

    [Fact]
    public void Load_reads_a_file_written_by_Initia_Bard() {
      // What .NET Framework's JavaScriptSerializer writes for BardSettings: every field, nulls included.
      using (var h = new TempHome()) {
        h.Write("settings.json", "{\"url\":\"https://example.test\",\"deviceName\":\"GAME-PC\",\"deviceKey\":null,\"deviceId\":\"d1\",\"jabDir\":null,\"pollSeconds\":2,\"localApi\":true,\"portraitsDir\":\"D:\\\\Draw Steel\\\\Portraits\",\"installDeclined\":true}");
        var s = Setup.Load();
        Assert.Equal("https://example.test", s.url);
        Assert.Equal("GAME-PC", s.deviceName);
        Assert.Null(s.deviceKey);
        Assert.Equal("d1", s.deviceId);
        Assert.True(s.localApi);
        Assert.True(s.installDeclined);
        Assert.Equal(@"D:\Draw Steel\Portraits", s.portraitsDir);
      }
    }

    [Fact]
    public void Save_then_Load_round_trips() {
      using (var h = new TempHome(create: false)) { // Save makes the folder
        var s = new BardSettings { url = "https://example.test/", deviceName = "Café PC", deviceKey = "abc+/=", deviceId = "dev9", jabDir = @"C:\j", pollSeconds = 7, localApi = true, portraitsDir = @"E:\P <1>", installDeclined = true };
        Setup.Save(s);
        Assert.True(File.Exists(h.PathOf("settings.json")));
        var back = Setup.Load();
        Assert.Equal(s.url, back.url);
        Assert.Equal(s.deviceName, back.deviceName);
        Assert.Equal(s.deviceKey, back.deviceKey);
        Assert.Equal(s.deviceId, back.deviceId);
        Assert.Equal(s.jabDir, back.jabDir);
        Assert.Equal(s.pollSeconds, back.pollSeconds);
        Assert.Equal(s.localApi, back.localApi);
        Assert.Equal(s.portraitsDir, back.portraitsDir);
        Assert.Equal(s.installDeclined, back.installDeclined);
      }
    }

    [Fact]
    public void Save_writes_utf8_without_a_byte_order_mark() {
      using (var h = new TempHome()) {
        Setup.Save(new BardSettings { deviceName = "Café" });
        var bytes = File.ReadAllBytes(h.PathOf("settings.json"));
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal((byte)'{', bytes[0]);
      }
    }

    [Fact]
    public void Paths_follow_the_settings_folder() {
      using (var h = new TempHome()) {
        Assert.Equal(h.Dir, Setup.Home);
        Assert.Equal(Path.Combine(h.Dir, Brand.LogName), Setup.LogFile);
        Assert.Equal(Path.Combine(h.Dir, "jab"), Setup.JabDir);
      }
    }

    [Fact]
    public void Protect_round_trips_and_bad_input_gives_null() {
      string p = Setup.Protect("device-key-123");
      Assert.NotEqual("device-key-123", p);
      Assert.Equal("device-key-123", Setup.Unprotect(p));
      Assert.Null(Setup.Unprotect(null));
      Assert.Null(Setup.Unprotect(""));
      Assert.Null(Setup.Unprotect("not base64!"));
      Assert.Null(Setup.Unprotect(Convert.ToBase64String(new byte[] { 1, 2, 3 })));
    }

    [Fact]
    public void Log_writes_to_the_settings_folder() {
      using (var h = new TempHome()) {
        BardApp.Log("hello from the tests");
        Assert.Contains("hello from the tests", File.ReadAllText(Setup.LogFile));
      }
    }
  }
}
