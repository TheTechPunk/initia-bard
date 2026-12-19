// ProcLoop.cs: Lore records Pocket Bard directly (no virtual cable). The Windows capture itself needs a real Pocket
// Bard, so these cover the parts that decide what goes to the voice channel: float -> 16-bit with the listen gain,
// the gain for a volume-mixer level, and where the direct "device" sits in the picker.
using System;
using System.Collections.Generic;
using Xunit;

namespace LoreDesktop.Tests {
  public class ProcLoopTests {
    static short At(byte[] b, int i) { return (short)(b[2 * i] | (b[2 * i + 1] << 8)); }

    [Fact]
    public void Float_becomes_16_bit_with_gain_and_clipping() {
      var src = new float[] { 0f, 0.5f, -0.5f, 1f, -1f, 0.004f };
      var dst = new byte[src.Length * 2];
      ProcLoop.ToPcm16(src, src.Length, 1f, dst);
      Assert.Equal(0, At(dst, 0)); Assert.Equal(16384, At(dst, 1)); Assert.Equal(-16384, At(dst, 2));
      Assert.Equal(32767, At(dst, 3)); Assert.Equal(-32767, At(dst, 4));
      // Listen off: Pocket Bard at 0.005 comes back to full.
      ProcLoop.ToPcm16(new[] { 0.5f * 0.005f, 2f }, 2, ProcLoop.GainFor(0.005f), dst);
      Assert.InRange(At(dst, 0), 16380, 16388);
      Assert.Equal(32767, At(dst, 1)); // clipped, not wrapped
    }

    [Fact]
    public void Gain_undoes_the_volume_mixer_level() {
      Assert.Equal(1f, ProcLoop.GainFor(1f));
      Assert.Equal(2f, ProcLoop.GainFor(0.5f));
      Assert.Equal(200f, ProcLoop.GainFor(ProcLoop.QuietLevel), 3);
      Assert.Equal(1f, ProcLoop.GainFor(0f));         // muted on purpose: nothing to turn up
      Assert.Equal(400f, ProcLoop.GainFor(0.0001f));  // capped
    }

    [Fact]
    public void Automatic_prefers_a_cable_then_Pocket_Bard_direct() {
      var withCable = new List<string> { "Microphone (Wave:3)", "CABLE Output (VB-Audio Virtual", ProcLoop.DeviceName };
      Assert.Equal(1, Audio.Pick(withCable, ""));
      var none = new List<string> { "Microphone (Wave:3)", ProcLoop.DeviceName };
      Assert.Equal(1, Audio.Pick(none, ""));
      Assert.Equal(1, Audio.Pick(none, ProcLoop.DeviceName));
      Assert.Equal(-1, Audio.Pick(new List<string> { "Microphone (Wave:3)" }, ""));
    }

    // Spotify rides along (pump up the jam): each app buffers its own capture and the mixer adds them.
    [Fact]
    public void Two_sources_mix_into_one_frame() {
      var pb = new LoopSource("pb", "Pocket Bard", "Pocket Bard", "t-pb.json");
      var sp = new LoopSource("spotify", "Spotify", "Spotify", "t-sp.json");
      int prime = Audio.Rate / 10 * Audio.Channels;
      pb.Push(Fill(prime, 0.25f), prime);
      sp.Push(Fill(prime, 0.5f), prime);
      var frame = new float[ProcLoop.FrameSamples];
      pb.PullInto(frame); sp.PullInto(frame);
      Assert.Equal(0.75f, frame[0], 4); Assert.Equal(0.75f, frame[frame.Length - 1], 4);
      var dst = new byte[frame.Length * 2];
      ProcLoop.ToPcm16(frame, frame.Length, 1f, dst);
      Assert.InRange(At(dst, 0), 24570, 24580);
    }

    [Fact]
    public void A_source_waits_for_100ms_before_playing_and_caps_its_backlog() {
      var s = new LoopSource("spotify", "Spotify", "Spotify", "t-sp.json");
      var frame = new float[ProcLoop.FrameSamples];
      s.Push(Fill(ProcLoop.FrameSamples, 1f), ProcLoop.FrameSamples); // 20 ms: not primed yet
      s.PullInto(frame);
      Assert.Equal(0f, frame[0]);
      s.Push(Fill(ProcLoop.FrameSamples * 50, 1f), ProcLoop.FrameSamples * 50); // 1 s at once (a stall)
      Assert.Equal(Audio.Rate * 3 / 5 * Audio.Channels, s.Buffered); // only the newest 600 ms kept
      s.PullInto(frame);
      Assert.Equal(1f, frame[0]);
      s.Reset(); Assert.Equal(0, s.Buffered);
    }

    [Fact]
    public void Source_switches_default_on_save_and_newest_wins() {
      using (var home = new TempHome()) {
        var s = new LoopSource("spotify", "Spotify", "Spotify", "music-spotify.json");
        Assert.True(s.Capture); Assert.True(s.Listen); // in person: the room and Discord both hear it
        Assert.NotNull(s.Set(false, null, false, 5000));
        Assert.False(s.Capture);
        Assert.Null(s.Set(true, null, false, 4000)); // older than the last pick: ignored
        Assert.False(s.Capture);
        s.Set(null, false, false, 6000);
        var again = new LoopSource("spotify", "Spotify", "Spotify", "music-spotify.json");
        Assert.False(again.Capture); Assert.False(again.Listen); Assert.Equal(6000, again.At);
      }
    }

    [Fact]
    public void Pocket_Bard_keeps_its_old_listen_file() {
      using (var home = new TempHome()) {
        home.Write("music-listen.json", "{\"listen\":\"false\",\"at\":\"7\",\"restore\":\"0.8\"}");
        var pb = new LoopSource("pb", "Pocket Bard", "Pocket Bard", "music-listen.json");
        Assert.False(pb.Listen); Assert.True(pb.Capture); Assert.Equal(7, pb.At); Assert.Equal(0.8f, pb.Restore, 3);
        Assert.Same(ProcLoop.Spotify, ProcLoop.Find("SPOTIFY"));
        Assert.Null(ProcLoop.Find("winamp"));
      }
    }

    static float[] Fill(int n, float v) { var a = new float[n]; for (int i = 0; i < n; i++) a[i] = v; return a; }
  }
}
