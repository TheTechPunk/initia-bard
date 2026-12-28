// ProcLoop.cs Meter: how loud an app has been, so a finished music change can say whether anything is really playing.
using System;
using Xunit;

namespace LoreDesktop.Tests {
  public class MeterTests {
    [Fact]
    public void Nothing_captured_is_unknown_not_silent() {
      var m = new Meter();
      Assert.False(m.Running); Assert.Null(m.Loudest(1000)); Assert.Empty(m.History(1000));
    }

    [Fact]
    public void Reports_the_loudest_recent_frame() {
      var m = new Meter();
      m.Add(0, 0); Assert.Equal(0f, m.Loudest(1000));
      m.Add(0.25 * 100, 100); m.Add(0, 100);
      Assert.InRange(m.Loudest(1000).Value, 0.49f, 0.51f);
      for (int i = 0; i < 5; i++) m.Add(1, 100);
      Assert.NotEmpty(m.History(5000));
    }

    [Fact]
    public void Reads_16_bit_sound_and_a_source_measures_what_it_plays() {
      var m = new Meter();
      m.Add16(new byte[] { 0x00, 0x40, 0x00, 0xC0 }, 4);        // 16384, -16384
      Assert.InRange(m.Loudest(1000).Value, 0.49f, 0.51f);
      var s = new LoopSource("spotify", "Spotify", "Spotify", "t-sp.json");
      int prime = Audio.Rate / 10 * Audio.Channels; var loud = new float[prime];
      Array.Fill(loud, 0.5f); s.Push(loud, prime);
      var frame = new float[ProcLoop.FrameSamples]; s.PullInto(frame);
      Assert.Equal(0.5f, frame[0]);
      Assert.InRange(s.Level.Loudest(1000).Value, 0.49f, 0.51f);
    }
  }
}
