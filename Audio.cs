// Lore's music in the voice channel: Initia Bard records the PC's virtual audio device (the one Pocket Bard plays
// into, e.g. "CABLE Output") and pipes it to Lore's ears, which play it into the Discord voice channel as Lore.
// Plain waveIn (winmm): Windows converts whatever the device runs at to 48 kHz stereo 16-bit, which is what Discord
// wants, so no extra libraries. Started and stopped by the ears ("@bard {...}" lines on their output, Ears.cs).
// The ears read Audio.StateFile to show the device list and what's playing in Initia.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

public static class Audio {
  public const int Rate = 48000, Channels = 2, FrameBytes = Rate / 50 * Channels * 2; // one 20 ms frame
  const int Buffers = 10;
  public static string StateFile { get { return Path.Combine(Ears.DataDir, "audio.json"); } }

  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  struct WAVEINCAPS { public ushort wMid, wPid; public uint vDriverVersion; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname; public uint dwFormats; public ushort wChannels, wReserved1; }
  [StructLayout(LayoutKind.Sequential, Pack = 2)]
  struct WAVEFORMATEX { public ushort wFormatTag, nChannels; public uint nSamplesPerSec, nAvgBytesPerSec; public ushort nBlockAlign, wBitsPerSample, cbSize; }
  // WAVEHDR (x64): lpData 0, dwBufferLength 8, dwBytesRecorded 12, dwUser 16, dwFlags 24, dwLoops 28, lpNext 32, reserved 40.
  const int HdrSize = 48, OffLen = 8, OffRecorded = 12, OffFlags = 24, WHDR_DONE = 1, CALLBACK_EVENT = 0x50000;

  [DllImport("winmm.dll")] static extern uint waveInGetNumDevs();
  [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveInGetDevCapsW(UIntPtr id, ref WAVEINCAPS caps, uint size);
  [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, uint id, ref WAVEFORMATEX fmt, IntPtr callback, IntPtr inst, uint flags);
  [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, uint size);
  [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, uint size);
  [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, uint size);
  [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
  [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
  [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);

  static readonly object gate = new object();
  static Thread worker; static volatile bool running; static string using_, error; static Stream sink;

  // The device choice is saved in its own file (music-device.json), so it survives restarts and updates and no other
  // settings save can overwrite it. "" = automatic. ChosenAt changes only when it's picked in the tray menu, which is
  // how the ears know to tell Initia (Lore > Listening shows the same choice).
  static string ChoiceFile { get { return Path.Combine(Setup.Home, "music-device.json"); } }
  static string chosen; static long chosenAt; static bool loaded;
  public static string Chosen { get { Load(); return chosen ?? ""; } }
  static void Load() {
    if (loaded) return; loaded = true;
    try {
      if (!File.Exists(ChoiceFile)) return;
      var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(ChoiceFile));
      chosen = Initia.S(d, "device") ?? ""; long.TryParse(Initia.S(d, "at") ?? "0", out chosenAt);
    } catch { }
  }
  // fromTray: picked in Initia Bard's menu (Initia gets told); otherwise it came from Initia.
  // Newest choice wins, wherever it was made: `at` is when Initia's page set it (Unix ms).
  public static void Choose(string device, bool fromTray, long at = 0) {
    lock (gate) {
      Load();
      device = (device ?? "").Trim();
      if (!fromTray && at < chosenAt) return; // picked in the tray after Initia's choice: the ears tell Initia instead
      long when = fromTray ? (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds : at;
      bool same = device == (chosen ?? "");
      if (same && when == chosenAt) { WriteState(null); return; }
      chosen = device; chosenAt = when;
      try {
        Directory.CreateDirectory(Setup.Home);
        File.WriteAllText(ChoiceFile, new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "device", chosen }, { "at", chosenAt.ToString() } }), new UTF8Encoding(false));
      } catch (Exception e) { BardApp.Log("Lore's music: couldn't save the device choice (" + e.Message + ")."); }
      ProcLoop.ApplyListen(); // listen off only quiets Pocket Bard while the direct capture is in use
      if (!same) BardApp.Log("Lore's music: device set to " + (chosen == "" ? "automatic" : "\"" + chosen + "\"") + (fromTray ? " (tray)." : " (Initia)."));
      // Already playing: switch now.
      if (running && sink != null && !same) Start(chosen, sink); else WriteState(null);
    }
  }
  public static string InUse { get { return using_; } }

  // Recording devices, in Windows' order. Names are cut at 31 characters by waveIn ("CABLE Output (VB-Audio Virtual").
  public static List<string> Devices() {
    var list = new List<string>();
    uint n = 0; try { n = waveInGetNumDevs(); } catch { }
    for (uint i = 0; i < n; i++) {
      var c = new WAVEINCAPS();
      list.Add(waveInGetDevCapsW(new UIntPtr(i), ref c, (uint)Marshal.SizeOf(typeof(WAVEINCAPS))) == 0 ? c.szPname : "Device " + i);
    }
    // No cable needed: Lore records Pocket Bard itself (ProcLoop.cs, Windows 10 2004+).
    if (ProcLoop.Supported) list.Add(ProcLoop.DeviceName);
    return list;
  }

  // The device to use: the one named (exact, then by start, then contains), else the first virtual cable we know.
  public static int Pick(List<string> devs, string want) {
    if (!string.IsNullOrEmpty(want)) {
      string w = want.Trim();
      int i = devs.FindIndex(d => string.Equals(d, w, StringComparison.OrdinalIgnoreCase));
      if (i < 0) i = devs.FindIndex(d => w.StartsWith(d, StringComparison.OrdinalIgnoreCase) || d.StartsWith(w, StringComparison.OrdinalIgnoreCase));
      if (i < 0) i = devs.FindIndex(d => d.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
      return i;
    }
    string[] guesses = { "CABLE Output", "VoiceMeeter Out", "VoiceMeeter Aux Out", "Voicemeeter", "Virtual", "VB-Audio", "Line 1" };
    foreach (var g in guesses) { int i = devs.FindIndex(d => d.IndexOf(g, StringComparison.OrdinalIgnoreCase) >= 0 && d != ProcLoop.DeviceName); if (i >= 0) return i; }
    // No virtual cable on this computer: record Pocket Bard directly.
    return devs.IndexOf(ProcLoop.DeviceName);
  }

  // Start recording `device` into `to` (the ears' input). Replaces any capture already running.
  public static void Start(string device, Stream to) {
    lock (gate) {
      Stop();
      if (string.IsNullOrEmpty(device)) device = Chosen;
      var devs = Devices();
      int id = Pick(devs, device);
      // The pick is shared by every computer (Initia's Listening page): one that lacks the named device (the cloud box
      // has no Wave Link mix) records its own automatic choice instead of nothing.
      if (id < 0 && !string.IsNullOrEmpty(device)) {
        id = Pick(devs, "");
        if (id >= 0) BardApp.Log("Lore's music: no \"" + device + "\" on this computer, so using \"" + devs[id] + "\".");
      }
      if (id < 0) { error = string.IsNullOrEmpty(device) ? "No virtual audio device found: pick the one Pocket Bard plays into" : "No recording device called \"" + device + "\""; using_ = null; WriteState(devs); BardApp.Log("Lore's music: " + error + "."); return; }
      sink = to; running = true; error = null; using_ = devs[id];
      int idCopy = id; string name = devs[id];
      worker = new Thread(() => { if (name == ProcLoop.DeviceName) RunDirect(); else Run(idCopy, name); }) { IsBackground = true, Name = "Lore music capture", Priority = ThreadPriority.AboveNormal };
      worker.Start();
      WriteState(devs);
      BardApp.Log("Lore's music: recording \"" + name + "\" for the voice channel.");
    }
  }

  public static void Stop() {
    lock (gate) {
      running = false;
      var w = worker; worker = null;
      if (w != null && w != Thread.CurrentThread) w.Join(2000);
      if (using_ != null) BardApp.Log("Lore's music: stopped.");
      using_ = null; sink = null;
      WriteState(null);
    }
  }

  // Whether Lore's music comes straight from Pocket Bard (picked, or Automatic with no virtual cable).
  public static bool DirectSelected() {
    try { var devs = Devices(); int i = Pick(devs, Chosen); return i >= 0 && devs[i] == ProcLoop.DeviceName; } catch { return false; }
  }

  // Pocket Bard and Spotify straight from Windows (ProcLoop.cs), mixed: same pipe, same format.
  static void RunDirect() {
    try {
      ProcLoop.Capture(() => running, (buf, n) => { var s = sink; if (s != null) { s.Write(buf, 0, n); s.Flush(); } },
        (msg) => { error = msg; WriteState(null); });
    } catch (Exception e) {
      error = "The ears stopped taking audio (" + e.Message + ")"; running = false; BardApp.Log("Lore's music: " + error + ".");
      using_ = null; WriteState(null);
    }
  }

  static void Run(int id, string name) {
    IntPtr h = IntPtr.Zero; var hdrs = new IntPtr[Buffers];
    using (var ev = new AutoResetEvent(false)) {
      try {
        var fmt = new WAVEFORMATEX { wFormatTag = 1, nChannels = Channels, nSamplesPerSec = Rate, nAvgBytesPerSec = Rate * Channels * 2, nBlockAlign = Channels * 2, wBitsPerSample = 16, cbSize = 0 };
        int r = waveInOpen(out h, (uint)id, ref fmt, ev.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
        if (r != 0) throw new Exception("Windows wouldn't open \"" + name + "\" (waveIn error " + r + ")");
        for (int i = 0; i < Buffers; i++) {
          hdrs[i] = Marshal.AllocHGlobal(HdrSize);
          for (int b = 0; b < HdrSize; b++) Marshal.WriteByte(hdrs[i], b, 0);
          Marshal.WriteIntPtr(hdrs[i], 0, Marshal.AllocHGlobal(FrameBytes));
          Marshal.WriteInt32(hdrs[i], OffLen, FrameBytes);
          waveInPrepareHeader(h, hdrs[i], HdrSize);
          waveInAddBuffer(h, hdrs[i], HdrSize);
        }
        waveInStart(h);
        var buf = new byte[FrameBytes]; int next = 0;
        while (running) {
          ev.WaitOne(200);
          // Buffers finish in the order they were added.
          while (running && (Marshal.ReadInt32(hdrs[next], OffFlags) & WHDR_DONE) != 0) {
            int n = Marshal.ReadInt32(hdrs[next], OffRecorded);
            if (n > 0) {
              Marshal.Copy(Marshal.ReadIntPtr(hdrs[next], 0), buf, 0, n);
              ProcLoop.Pb.Fade.Apply16(buf, n);
              var s = sink;
              try { if (s != null) { s.Write(buf, 0, n); s.Flush(); } }
              catch (Exception e) { error = "The ears stopped taking audio (" + e.Message + ")"; running = false; break; }
            }
            Marshal.WriteInt32(hdrs[next], OffFlags, Marshal.ReadInt32(hdrs[next], OffFlags) & ~WHDR_DONE);
            waveInAddBuffer(h, hdrs[next], HdrSize);
            next = (next + 1) % Buffers;
          }
        }
      } catch (Exception e) {
        error = e.Message; BardApp.Log("Lore's music: " + e.Message);
      } finally {
        if (h != IntPtr.Zero) {
          waveInReset(h);
          foreach (var p in hdrs) if (p != IntPtr.Zero) waveInUnprepareHeader(h, p, HdrSize);
          waveInClose(h);
        }
        foreach (var p in hdrs) if (p != IntPtr.Zero) { Marshal.FreeHGlobal(Marshal.ReadIntPtr(p, 0)); Marshal.FreeHGlobal(p); }
        if (error != null) { using_ = null; WriteState(null); }
      }
    }
  }

  // Each app the direct capture can send (ProcLoop.Sources): its switches, and whether it's open and recording.
  static Dictionary<string, object> SourcesState() {
    var o = new Dictionary<string, object>();
    foreach (var s in ProcLoop.Sources)
      o[s.Key] = new Dictionary<string, object> { { "label", s.Label }, { "capture", s.Capture }, { "listen", s.Listen }, { "at", s.At }, { "problem", s.Problem } };
    return o;
  }

  // What the ears show Initia: the device list, what's recording, and the last problem.
  public static void WriteState(List<string> devs) {
    try {
      Directory.CreateDirectory(Ears.DataDir);
      var o = new Dictionary<string, object> { { "devices", devs ?? Devices() }, { "using", using_ }, { "error", error }, { "chosen", Chosen }, { "chosenAt", chosenAt },
        { "direct", ProcLoop.Supported }, { "listen", ProcLoop.Listen }, { "listenAt", ProcLoop.ListenAt }, { "sources", SourcesState() }, { "at", DateTime.UtcNow.ToString("o") } };
      File.WriteAllText(StateFile, new JavaScriptSerializer().Serialize(o), new UTF8Encoding(false));
    } catch { }
  }
}
