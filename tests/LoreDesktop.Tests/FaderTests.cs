// ProcLoop.cs Fader: Lore's fade around a scene change (the Director, 28 Dec 2026). It runs in the capture thread, so
// these drive it frame by frame the way the mixer does.
using System;
using Xunit;

namespace LoreDesktop.Tests {
  public class FaderTests {
    const int Frame = 960;                                  // 20 ms of stereo at 48 kHz is 960 sample frames
    static float Run(Fader f, float v) {                    // one 20 ms frame; returns the last sample that went out
      float o = 0; f.Begin();
      for (int i = 0; i < Frame; i++) for (int c = 0; c < Audio.Channels; c++) o = f.Apply(v, c == Audio.Channels - 1);
      f.End(Frame * Audio.Channels);
      return o;
    }

    [Fact]
    public void Leaves_the_sound_alone_until_a_fade_is_asked_for() {
      var f = new Fader();
      Assert.Equal(0.5f, Run(f, 0.5f)); Assert.False(f.Down);
    }

    [Fact]
    public void Fades_down_steadily_then_back_up() {
      var f = new Fader(); Run(f, 0.5f);
      f.To(0, 200); float last = 0.5f;
      for (int i = 0; i < 9; i++) { float v = Run(f, 0.5f); Assert.True(v < last, "frame " + i); last = v; }
      Assert.False(f.Down);
      Run(f, 0.5f); Run(f, 0.5f);
      Assert.True(f.Down); Assert.Equal(0f, Run(f, 0.5f));
      f.To(1, 100); last = 0;
      for (int i = 0; i < 4; i++) { float v = Run(f, 0.5f); Assert.True(v > last); last = v; }
      Run(f, 0.5f); Run(f, 0.5f);
      Assert.Equal(0.5f, Run(f, 0.5f));
    }

    [Fact]
    public void Nothing_captured_means_nothing_to_wait_for() {
      var f = new Fader();
      Assert.False(f.Running); Assert.Null(f.Loudest(1000));
      f.To(0, 900); Assert.True(f.Down);                    // no capture: down at once, the switch doesn't wait
      f.To(1, 900); Assert.Equal(1.0, f.Level);
    }

    [Fact]
    public void A_silent_app_still_moves_the_fade_on() {
      var f = new Fader(); Run(f, 0.5f); f.To(0, 100);
      for (int i = 0; i < 6; i++) f.Skip(Frame);
      Assert.True(f.Down);
    }

    [Fact]
    public void Knows_how_loud_the_app_was_even_while_faded_out() {
      var f = new Fader(); Run(f, 0.5f); f.To(0, 1); Run(f, 0.5f); Run(f, 0.5f);
      Assert.InRange(f.Loudest(2000).Value, 0.49f, 0.51f);
      for (int i = 0; i < 5; i++) Run(f, 0.5f);
      Assert.NotEmpty(f.History(2000));
    }

    [Fact]
    public void Sixteen_bit_sound_from_a_cable_fades_too() {
      var f = new Fader(); var b = new byte[] { 0x00, 0x40, 0x00, 0xC0 };  // 16384, -16384
      f.Apply16(b, 4); Assert.Equal(new byte[] { 0x00, 0x40, 0x00, 0xC0 }, b);
      f.To(0, 0); f.Apply16(b, 4); Assert.Equal(new byte[4], b);
    }
  }
}
