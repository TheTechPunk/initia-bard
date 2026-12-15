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
  }
}
