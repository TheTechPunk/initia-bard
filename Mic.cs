// Lore hears the Director's own mic on this PC (W4 of the Lore desktop app), and beeps "ready" in their headset only.
//
//   - Off until the Director ticks "Lore hears my mic" in the tray (Lore's mic submenu). Discord-based listening is
//     untouched while it's off, and whenever the mic stops flowing the ears go back to the Discord track by themselves.
//   - Capture: plain waveIn (winmm) at 48 kHz mono 16-bit, the same way Audio.cs records Lore's music (Windows converts
//     whatever the mic runs at). Only while Lore's ears are connected to the pipe, and they connect only while Lore is
//     recording a session (not paused) and the Director is opted in. Nothing is recorded otherwise.
//   - The audio goes to the ears through a named pipe that only this Windows user can open, with a new random name each
//     start. It never leaves the PC from here; the ears decide what goes to Initia (ears/mic.mjs).
//   - mic.json in the ears' data folder tells the ears what's ticked (they read it every second).
//   - The ready beep: the ears print "@bard {"beep":"ready"}" (Ears.cs) and we play it on the chosen output (the
//     Director's headset), with waveOut, never into the voice channel. Lore's spoken lines stay in the channel.
//   - Settings live in their own file (mic-settings.json), like Lore's music device, so nothing else overwrites them.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

public class MicSettings {
  public bool on;                 // Lore hears my mic (instead of my Discord track)
  public string device = "";      // "" = Windows' default recording device
  public bool beepLocal;          // the ready beep in my headset only
  public string beepDevice = "";  // "" = Windows' default playback device
  public bool backup = true;      // keep a copy of my track on this PC (ears-data\mic-backup, 30 days)
  public bool recordMuted;        // record my mic for the transcript even while Discord has me muted (off: Discord decides)
  public bool desk = true;        // "Hey Lore" at my desk while Lore's face is up and nobody's in a voice channel (orders only)
}

public static class Mic {
  public const int Rate = 48000, FrameBytes = Rate / 50 * 2; // 20 ms of mono 16-bit
  const int Buffers = 10;
  static string SettingsFile { get { return Path.Combine(Setup.Home, "mic-settings.json"); } }
  static string EarsFile { get { return Path.Combine(Ears.DataDir, "mic.json"); } }
  public static string BackupDir { get { return Path.Combine(Ears.DataDir, "mic-backup"); } }
  static readonly object gate = new object();
  static MicSettings s;
  static string pipeName;
  static Thread server; static volatile bool serving; static NamedPipeServerStream current;
  public static string Status = "off";

  public static MicSettings Settings { get { lock (gate) { if (s == null) Load(); return s; } } }
  static void Load() {
    try { s = File.Exists(SettingsFile) ? new JavaScriptSerializer().Deserialize<MicSettings>(File.ReadAllText(SettingsFile)) : null; } catch { s = null; }
    if (s == null) s = new MicSettings();
  }
  public static void Change(Action<MicSettings> edit) {
    lock (gate) {
      if (s == null) Load();
      edit(s);
      try { Directory.CreateDirectory(Setup.Home); File.WriteAllText(SettingsFile, new JavaScriptSerializer().Serialize(s), new UTF8Encoding(false)); }
      catch (Exception e) { BardApp.Log("Lore's mic: couldn't save the settings (" + e.Message + ")."); }
    }
    Apply();
  }

  // Start or stop the pipe to match the settings, and tell the ears.
  // Table display (Table.cs): this PC hears the room, not the Director, so the local mic never runs here.
  public static volatile bool Blocked;
  public static bool On { get { return Settings.on && !Blocked; } }
  public static void Apply() {
    var cfg = Settings;
    bool on = cfg.on && !Blocked;
    if (on && !serving) StartServer();
    else if (!on && serving) StopServer();
    WriteEarsFile();
  }
  // For the supervisor (module "mic"): the pipe thread is alive, and a full stop before it starts again.
  public static bool Alive { get { var t = server; return serving && t != null && t.IsAlive; } }
  public static void Restart() { StopServer(); var t = server; if (t != null) try { t.Join(3000); } catch { } }
  public static void Shutdown() { StopServer(); var cfg = Settings; if (cfg.on) { pipeName = null; WriteEarsFile(); } }

  // Lore's face is on screen (Face.cs): with "desk" ticked, the ears listen for "Hey Lore" outside a voice channel too.
  static volatile bool faceUp;
  public static void SetFaceUp(bool up) { if (up == faceUp) return; faceUp = up; WriteEarsFile(); }

  static void WriteEarsFile() {
    var cfg = Settings;
    try {
      Directory.CreateDirectory(Ears.DataDir);
      var o = new Dictionary<string, object> {
        { "on", cfg.on && !Blocked && pipeName != null }, { "pipe", cfg.on && !Blocked && pipeName != null ? @"\\.\pipe\" + pipeName : null },
        { "beepLocal", cfg.beepLocal }, { "backup", cfg.backup }, { "recordMuted", cfg.recordMuted }, { "desk", cfg.desk && faceUp && !Blocked }, { "at", DateTime.UtcNow.ToString("o") },
      };
      File.WriteAllText(EarsFile, new JavaScriptSerializer().Serialize(o), new UTF8Encoding(false));
    } catch { }
  }

  /* ---------------- the pipe and the capture ---------------- */
  static void StartServer() {
    lock (gate) {
      if (serving) return;
      var rnd = new byte[8]; using (var r = System.Security.Cryptography.RandomNumberGenerator.Create()) r.GetBytes(rnd);
      pipeName = "InitiaLoreMic-" + BitConverter.ToString(rnd).Replace("-", "").ToLowerInvariant();
      serving = true;
      server = new Thread(Serve) { IsBackground = true, Name = "Lore mic pipe" };
      server.Start();
      Status = "waiting for Lore's ears";
      BardApp.Log("Lore's mic: on (the ears use it while Lore records a session).");
    }
  }
  static void StopServer() {
    lock (gate) {
      if (!serving) return;
      serving = false; pipeName = null;
      var c = current; current = null;
      if (c != null) try { c.Dispose(); } catch { }
      Status = "off";
      BardApp.Log("Lore's mic: off.");
    }
    WriteEarsFile();
  }

  static PipeSecurity OnlyMe() {
    var ps = new PipeSecurity();
    var me = WindowsIdentity.GetCurrent().User;
    ps.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.FullControl, AccessControlType.Allow));
    ps.SetOwner(me);
    return ps;
  }

  static void Serve() {
    while (serving) {
      string name = pipeName;
      if (name == null) break;
      NamedPipeServerStream pipe = null;
      try {
#if LORE_DESKTOP
        pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 16, OnlyMe());
#else
        pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 16, OnlyMe());
#endif
        current = pipe;
        var wait = pipe.BeginWaitForConnection(null, null);
        while (serving && !wait.AsyncWaitHandle.WaitOne(500)) { }
        if (!serving) break;
        pipe.EndWaitForConnection(wait);
        Capture(pipe);
      } catch (Exception e) {
        if (serving) { BardApp.Log("Lore's mic: " + e.Message); Thread.Sleep(2000); }
      } finally {
        if (pipe != null) try { pipe.Dispose(); } catch { }
        if (current == pipe) current = null;
      }
    }
  }

  // Record the chosen mic into the pipe until the ears hang up or the mic is turned off.
  static void Capture(Stream to) {
    var devs = Audio.Devices();
    string want = Settings.device;
    int id = string.IsNullOrEmpty(want) ? -1 : Audio.Pick(devs, want);
    uint dev = id >= 0 ? (uint)id : WAVE_MAPPER;
    string name = id >= 0 ? devs[id] : "Windows' default mic";
    if (!string.IsNullOrEmpty(want) && id < 0) BardApp.Log("Lore's mic: \"" + want + "\" isn't plugged in; using Windows' default mic.");
    IntPtr h = IntPtr.Zero; var hdrs = new IntPtr[Buffers]; long bytes = 0; var sw = Stopwatch.StartNew(); bool warned = false;
    using (var ev = new AutoResetEvent(false)) {
      try {
        var fmt = new WAVEFORMATEX { wFormatTag = 1, nChannels = 1, nSamplesPerSec = Rate, nAvgBytesPerSec = Rate * 2, nBlockAlign = 2, wBitsPerSample = 16, cbSize = 0 };
        int r = waveInOpen(out h, dev, ref fmt, ev.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
        if (r != 0) throw new Exception("Windows wouldn't open " + name + " (waveIn error " + r + "). Check Settings > Privacy > Microphone > Let desktop apps access your microphone.");
        for (int i = 0; i < Buffers; i++) {
          hdrs[i] = Marshal.AllocHGlobal(HdrSize);
          for (int b = 0; b < HdrSize; b++) Marshal.WriteByte(hdrs[i], b, 0);
          Marshal.WriteIntPtr(hdrs[i], 0, Marshal.AllocHGlobal(FrameBytes));
          Marshal.WriteInt32(hdrs[i], OffLen, FrameBytes);
          waveInPrepareHeader(h, hdrs[i], HdrSize);
          waveInAddBuffer(h, hdrs[i], HdrSize);
        }
        waveInStart(h);
        Status = "hearing " + name; BardApp.Log("Lore's mic: Lore's ears are listening to " + name + ".");
        var buf = new byte[FrameBytes]; int next = 0;
        while (serving) {
          ev.WaitOne(200);
          while (serving && (Marshal.ReadInt32(hdrs[next], OffFlags) & WHDR_DONE) != 0) {
            int n = Marshal.ReadInt32(hdrs[next], OffRecorded);
            if (n > 0) {
              Marshal.Copy(Marshal.ReadIntPtr(hdrs[next], 0), buf, 0, n);
              to.Write(buf, 0, n); to.Flush(); // throws when the ears hang up: that ends this capture
              bytes += n;
            }
            Marshal.WriteInt32(hdrs[next], OffFlags, Marshal.ReadInt32(hdrs[next], OffFlags) & ~WHDR_DONE);
            waveInAddBuffer(h, hdrs[next], HdrSize);
            next = (next + 1) % Buffers;
          }
          // Windows' mic privacy switch gives an open device that records nothing.
          if (!warned && sw.ElapsedMilliseconds > 3000 && bytes == 0) { warned = true; BardApp.Log("Lore's mic: no sound from " + name + " after 3 s. Is the mic allowed for desktop apps (Settings > Privacy > Microphone)?"); }
        }
      } catch (IOException) {
        // The ears hung up (paused, the session ended, or they restarted).
      } catch (Exception e) {
        Status = "error: " + e.Message; BardApp.Log("Lore's mic: " + e.Message);
        Thread.Sleep(2000);
      } finally {
        if (h != IntPtr.Zero) {
          waveInReset(h);
          foreach (var p in hdrs) if (p != IntPtr.Zero) waveInUnprepareHeader(h, p, HdrSize);
          waveInClose(h);
        }
        foreach (var p in hdrs) if (p != IntPtr.Zero) { Marshal.FreeHGlobal(Marshal.ReadIntPtr(p, 0)); Marshal.FreeHGlobal(p); }
        if (serving && !Status.StartsWith("error")) Status = "waiting for Lore's ears";
        BardApp.Log("Lore's mic: stopped listening (" + (bytes / (Rate * 2)) + " s heard).");
      }
    }
  }

  /* ---------------- the ready beep, in the headset ---------------- */
  // One short rising chirp, the same as the ears' readyBeep() (speech.mjs): 90 ms, 740 -> 1180 Hz.
  static byte[] chirp;
  static byte[] Chirp() {
    if (chirp != null) return chirp;
    int rate = 24000, len = (int)(rate * 0.09), fade = (int)(rate * 0.006);
    var b = new byte[len * 2]; double ph = 0;
    for (int j = 0; j < len; j++) {
      double f = 740 + (1180 - 740) * ((double)j / len); ph += 2 * Math.PI * f / rate;
      double env = Math.Min(1.0, Math.Min((double)j / fade, (double)(len - j) / fade));
      short v = (short)Math.Round(Math.Sin(ph) * 0.2 * 32767 * env);
      b[j * 2] = (byte)(v & 0xff); b[j * 2 + 1] = (byte)((v >> 8) & 0xff);
    }
    return chirp = b;
  }
  public static void Beep() { var t = new Thread(() => Play(Chirp(), 24000, Settings.beepDevice)) { IsBackground = true, Name = "Lore beep" }; t.Start(); }

  /* ---------------- Lore's voice at the desk ---------------- */
  // No voice channel (desk mode, ears 1.8.0): the ears save Lore's line as a WAV and ask us to play it on the headset
  // (Windows' default output unless one is picked). One at a time, in order; "hush" cuts the one playing.
  static readonly object sayLock = new object();
  static volatile IntPtr playing = IntPtr.Zero;
  public static void PlayFile(string file) {
    var t = new Thread(() => {
      try {
        byte[] pcm; int rate, ch;
        if (!ReadWav(File.ReadAllBytes(file), out pcm, out rate, out ch)) { BardApp.Log("Lore's voice: not a plain 16-bit WAV."); return; }
        lock (sayLock) Play(pcm, rate, Settings.beepDevice, ch);
      } catch (Exception e) { BardApp.Log("Lore's voice: " + e.Message); }
      finally { try { File.Delete(file); } catch { } }
    }) { IsBackground = true, Name = "Lore says" };
    t.Start();
  }
  public static void Hush() { StopStream(); var h = playing; if (h != IntPtr.Zero) try { waveOutReset(h); } catch { } }

  /* ---------------- Lore's voice at the desk, streamed (ears 1.11.0) ---------------- */
  // A Hey Lore answer is said while Initia writes it: the ears pass the audio in pieces ("@bard {"pcm":...}", Ears.cs)
  // and they're queued on one waveOut, back to back, so he starts at the first sentence instead of after the whole
  // answer. A newer line or "hush" stops it. Waits its turn behind a line already playing ("Processing.").
  static readonly object streamLock = new object();
  static PcmStream curStream;
  public static void StreamPcm(long n, string what, int rate, int ch) {
    lock (streamLock) {
      if (what == "start") { if (curStream != null) curStream.Stop(); curStream = new PcmStream(n, rate > 0 ? rate : 24000, ch == 2 ? 2 : 1); return; }
      var st = curStream;
      if (st == null || st.N != n) return;
      if (what == "end") { st.End(); return; }
      byte[] b;
      try { b = Convert.FromBase64String(what); } catch { return; }
      st.Add(b);
    }
  }
  static void StopStream() { lock (streamLock) { if (curStream != null) curStream.Stop(); } }

  sealed class PcmStream {
    public readonly long N;
    readonly int rate, ch;
    readonly Queue<byte[]> q = new Queue<byte[]>();
    readonly object k = new object();
    volatile bool stopped;
    bool ended;
    IntPtr h = IntPtr.Zero;
    public PcmStream(long n, int rate, int ch) {
      N = n; this.rate = rate; this.ch = ch;
      var t = new Thread(Run) { IsBackground = true, Name = "Lore says (streamed)" };
      t.Start();
    }
    public void Add(byte[] b) { lock (k) { q.Enqueue(b); Monitor.PulseAll(k); } }
    public void End() { lock (k) { ended = true; Monitor.PulseAll(k); } }
    public void Stop() {
      lock (k) { stopped = true; Monitor.PulseAll(k); }
      var x = h; if (x != IntPtr.Zero) try { waveOutReset(x); } catch { }
    }
    void Run() {
      var hdrs = new List<IntPtr>(); var datas = new List<IntPtr>();
      long queuedBytes = 0;
      try {
        lock (sayLock) {
          if (stopped) return;
          var outs = OutputDevices();
          string device = Settings.beepDevice;
          int id = string.IsNullOrEmpty(device) ? -1 : Audio.Pick(outs, device);
          var fmt = new WAVEFORMATEX { wFormatTag = 1, nChannels = (ushort)ch, nSamplesPerSec = (uint)rate, nAvgBytesPerSec = (uint)(rate * 2 * ch), nBlockAlign = (ushort)(2 * ch), wBitsPerSample = 16, cbSize = 0 };
          IntPtr hh;
          int r = waveOutOpen(out hh, id >= 0 ? (uint)id : WAVE_MAPPER, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
          if (r != 0) { BardApp.Log("Lore's voice: Windows wouldn't open the headset (waveOut error " + r + ")."); return; }
          h = hh; playing = hh;
          var sw = Stopwatch.StartNew();
          for (;;) {
            byte[] b = null;
            lock (k) {
              while (q.Count == 0 && !ended && !stopped) Monitor.Wait(k, 100);
              if (stopped) break;
              if (q.Count > 0) b = q.Dequeue();
              else if (ended) break;
            }
            Reap(hdrs, datas);
            if (b == null || b.Length == 0) continue;
            IntPtr data = Marshal.AllocHGlobal(b.Length); Marshal.Copy(b, 0, data, b.Length);
            IntPtr hdr = Marshal.AllocHGlobal(HdrSize);
            for (int i = 0; i < HdrSize; i++) Marshal.WriteByte(hdr, i, 0);
            Marshal.WriteIntPtr(hdr, 0, data); Marshal.WriteInt32(hdr, OffLen, b.Length);
            waveOutPrepareHeader(hh, hdr, HdrSize);
            waveOutWrite(hh, hdr, HdrSize);
            hdrs.Add(hdr); datas.Add(data); queuedBytes += b.Length;
          }
          // All of it queued: wait until it has been played (or hushed).
          long ms = 1000L * queuedBytes / Math.Max(1, rate * 2 * ch) + 1500;
          while (!stopped && sw.ElapsedMilliseconds < ms + 60000) { Reap(hdrs, datas); if (hdrs.Count == 0) break; Thread.Sleep(10); }
        }
      } catch (Exception e) { BardApp.Log("Lore's voice (streamed): " + e.Message); }
      finally {
        var hh = h; h = IntPtr.Zero;
        if (hh != IntPtr.Zero) {
          if (playing == hh) playing = IntPtr.Zero;
          try { waveOutReset(hh); } catch { }
          for (int i = 0; i < hdrs.Count; i++) { try { waveOutUnprepareHeader(hh, hdrs[i], HdrSize); } catch { } Marshal.FreeHGlobal(hdrs[i]); Marshal.FreeHGlobal(datas[i]); }
          try { waveOutClose(hh); } catch { }
        }
      }
    }
    // Pieces Windows has finished playing: give their memory back.
    void Reap(List<IntPtr> hdrs, List<IntPtr> datas) {
      for (int i = hdrs.Count - 1; i >= 0; i--) {
        if ((Marshal.ReadInt32(hdrs[i], OffFlags) & WHDR_DONE) == 0) continue;
        waveOutUnprepareHeader(h, hdrs[i], HdrSize);
        Marshal.FreeHGlobal(hdrs[i]); Marshal.FreeHGlobal(datas[i]);
        hdrs.RemoveAt(i); datas.RemoveAt(i);
      }
    }
  }
  // RIFF/WAVE, PCM 16-bit: the "fmt " and "data" chunks, wherever they are.
  public static bool ReadWav(byte[] b, out byte[] pcm, out int rate, out int ch) {
    pcm = null; rate = 0; ch = 0; int bits = 0;
    if (b.Length < 12 || Encoding.ASCII.GetString(b, 0, 4) != "RIFF" || Encoding.ASCII.GetString(b, 8, 4) != "WAVE") return false;
    for (int i = 12; i + 8 <= b.Length;) {
      string id = Encoding.ASCII.GetString(b, i, 4); int len = BitConverter.ToInt32(b, i + 4);
      if (len < 0 || i + 8 + len > b.Length) len = b.Length - i - 8;
      if (id == "fmt " && len >= 16) { if (BitConverter.ToInt16(b, i + 8) != 1) return false; ch = BitConverter.ToInt16(b, i + 10); rate = BitConverter.ToInt32(b, i + 12); bits = BitConverter.ToInt16(b, i + 22); }
      else if (id == "data") { pcm = new byte[len]; Buffer.BlockCopy(b, i + 8, pcm, 0, len); }
      i += 8 + len + (len & 1);
    }
    return pcm != null && bits == 16 && rate > 0 && (ch == 1 || ch == 2);
  }

  static void Play(byte[] pcm, int rate, string device, int channels = 1) {
    IntPtr h = IntPtr.Zero, hdr = IntPtr.Zero, data = IntPtr.Zero;
    try {
      var outs = OutputDevices();
      int id = string.IsNullOrEmpty(device) ? -1 : Audio.Pick(outs, device);
      var fmt = new WAVEFORMATEX { wFormatTag = 1, nChannels = (ushort)channels, nSamplesPerSec = (uint)rate, nAvgBytesPerSec = (uint)(rate * 2 * channels), nBlockAlign = (ushort)(2 * channels), wBitsPerSample = 16, cbSize = 0 };
      int r = waveOutOpen(out h, id >= 0 ? (uint)id : WAVE_MAPPER, ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
      if (r != 0) { BardApp.Log("Lore's beep: Windows wouldn't open the headset (waveOut error " + r + ")."); return; }
      data = Marshal.AllocHGlobal(pcm.Length); Marshal.Copy(pcm, 0, data, pcm.Length);
      hdr = Marshal.AllocHGlobal(HdrSize);
      for (int b = 0; b < HdrSize; b++) Marshal.WriteByte(hdr, b, 0);
      Marshal.WriteIntPtr(hdr, 0, data); Marshal.WriteInt32(hdr, OffLen, pcm.Length);
      waveOutPrepareHeader(h, hdr, HdrSize);
      waveOutWrite(h, hdr, HdrSize);
      playing = h;
      var sw = Stopwatch.StartNew();
      long ms = 1000L * pcm.Length / Math.Max(1, rate * 2 * channels) + 1500;
      while ((Marshal.ReadInt32(hdr, OffFlags) & WHDR_DONE) == 0 && sw.ElapsedMilliseconds < ms) Thread.Sleep(10);
      playing = IntPtr.Zero;
    } catch (Exception e) { BardApp.Log("Lore's beep: " + e.Message); }
    finally {
      if (h != IntPtr.Zero) { waveOutReset(h); if (hdr != IntPtr.Zero) waveOutUnprepareHeader(h, hdr, HdrSize); waveOutClose(h); }
      if (hdr != IntPtr.Zero) Marshal.FreeHGlobal(hdr);
      if (data != IntPtr.Zero) Marshal.FreeHGlobal(data);
    }
  }

  public static List<string> OutputDevices() {
    var list = new List<string>();
    uint n = 0; try { n = waveOutGetNumDevs(); } catch { }
    for (uint i = 0; i < n; i++) {
      var c = new WAVEOUTCAPS();
      list.Add(waveOutGetDevCapsW(new UIntPtr(i), ref c, (uint)Marshal.SizeOf(typeof(WAVEOUTCAPS))) == 0 ? c.szPname : "Device " + i);
    }
    return list;
  }

  /* ---------------- winmm ---------------- */
  const uint WAVE_MAPPER = 0xFFFFFFFF;
  [StructLayout(LayoutKind.Sequential, Pack = 2)]
  struct WAVEFORMATEX { public ushort wFormatTag, nChannels; public uint nSamplesPerSec, nAvgBytesPerSec; public ushort nBlockAlign, wBitsPerSample, cbSize; }
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  struct WAVEOUTCAPS { public ushort wMid, wPid; public uint vDriverVersion; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname; public uint dwFormats; public ushort wChannels, wReserved1; public uint dwSupport; }
  // WAVEHDR (x64): lpData 0, dwBufferLength 8, dwBytesRecorded 12, dwUser 16, dwFlags 24, dwLoops 28, lpNext 32, reserved 40.
  const int HdrSize = 48, OffLen = 8, OffRecorded = 12, OffFlags = 24, WHDR_DONE = 1, CALLBACK_EVENT = 0x50000;
  [DllImport("winmm.dll")] static extern int waveInOpen(out IntPtr h, uint id, ref WAVEFORMATEX fmt, IntPtr callback, IntPtr inst, uint flags);
  [DllImport("winmm.dll")] static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, uint size);
  [DllImport("winmm.dll")] static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, uint size);
  [DllImport("winmm.dll")] static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, uint size);
  [DllImport("winmm.dll")] static extern int waveInStart(IntPtr h);
  [DllImport("winmm.dll")] static extern int waveInReset(IntPtr h);
  [DllImport("winmm.dll")] static extern int waveInClose(IntPtr h);
  [DllImport("winmm.dll")] static extern uint waveOutGetNumDevs();
  [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveOutGetDevCapsW(UIntPtr id, ref WAVEOUTCAPS caps, uint size);
  [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, uint id, ref WAVEFORMATEX fmt, IntPtr callback, IntPtr inst, uint flags);
  [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, uint size);
  [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, uint size);
  [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, uint size);
  [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
  [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);
}

// The tray: Lore's mic submenu (next to "Lore's music device").
partial class BardApp {
  void AddMicMenu(ToolStrip menu) {
    var root = new ToolStripMenuItem("Lore's mic (local listening)");
    root.ToolTipText = "Lore hears you on this PC's mic instead of through Discord: faster Hey Lore, tap to talk with Discord muted.";
    root.DropDownItems.Add("(loading)");
    root.DropDownOpening += delegate { FillMicMenu(root); };
    menu.Items.Add(root);
    Application.ApplicationExit += delegate { Mic.Shutdown(); };
    Mic.Apply();
  }

  static void FillMicMenu(ToolStripMenuItem root) {
    var cfg = Mic.Settings;
    root.DropDownItems.Clear();
    var on = new ToolStripMenuItem("Lore hears my mic (instead of my Discord track)") { Checked = cfg.on };
    on.Click += delegate { Mic.Change(c => c.on = !c.on); };
    root.DropDownItems.Add(on);
    root.DropDownItems.Add(new ToolStripMenuItem("   " + (cfg.on ? Mic.Status : "off: Lore hears you through Discord")) { Enabled = false });
    var mic = new ToolStripMenuItem("Mic");
    var ins = new List<string>(); try { ins = Audio.Devices(); } catch { }
    AddPick(mic, "Windows' default mic", ins, cfg.device, v => Mic.Change(c => c.device = v));
    root.DropDownItems.Add(mic);
    root.DropDownItems.Add(new ToolStripSeparator());
    var beep = new ToolStripMenuItem("Ready beep in my headset only") { Checked = cfg.beepLocal };
    beep.Click += delegate { Mic.Change(c => c.beepLocal = !c.beepLocal); };
    root.DropDownItems.Add(beep);
    var head = new ToolStripMenuItem("Headset");
    List<string> outs; try { outs = Mic.OutputDevices(); } catch { outs = new List<string>(); }
    AddPick(head, "Windows' default output", outs, cfg.beepDevice, v => Mic.Change(c => c.beepDevice = v));
    head.DropDownItems.Add(new ToolStripSeparator());
    head.DropDownItems.Add("Play the beep", null, delegate { Mic.Beep(); });
    root.DropDownItems.Add(head);
    root.DropDownItems.Add(new ToolStripSeparator());
    var bk = new ToolStripMenuItem("Keep a copy of my track on this PC (30 days)") { Checked = cfg.backup };
    bk.Click += delegate { Mic.Change(c => c.backup = !c.backup); };
    root.DropDownItems.Add(bk);
    var muted = new ToolStripMenuItem("Record me even while Discord has me muted") { Checked = cfg.recordMuted, ToolTipText = "Off: plain table talk is on the record only when Discord also hears you. \"Hey Lore\" and the Lore key work either way." };
    muted.Click += delegate { Mic.Change(c => c.recordMuted = !c.recordMuted); };
    root.DropDownItems.Add(muted);
    var desk = new ToolStripMenuItem("Hey Lore at my desk (face up, no voice channel)") { Checked = cfg.desk, ToolTipText = "While Lore's face is on screen and he isn't in a Discord voice channel, \"Hey Lore\" still works on this mic, for you only. Only orders go to Initia; nothing is recorded. He answers in your headset." };
    desk.Click += delegate { Mic.Change(c => c.desk = !c.desk); };
    root.DropDownItems.Add(desk);
    root.DropDownItems.Add("Open my mic copies", null, delegate { try { Directory.CreateDirectory(Mic.BackupDir); Process.Start("explorer.exe", "\"" + Mic.BackupDir + "\""); } catch { } });
  }

  static void AddPick(ToolStripMenuItem parent, string auto, List<string> devs, string chosen, Action<string> pick) {
    var a = new ToolStripMenuItem(auto) { Checked = string.IsNullOrEmpty(chosen) };
    a.Click += delegate { pick(""); };
    parent.DropDownItems.Add(a);
    parent.DropDownItems.Add(new ToolStripSeparator());
    foreach (var d in devs) {
      string name = d;
      var it = new ToolStripMenuItem(name) { Checked = !string.IsNullOrEmpty(chosen) && Audio.Pick(new List<string> { name }, chosen) == 0 };
      it.Click += delegate { pick(name); };
      parent.DropDownItems.Add(it);
    }
    if (devs.Count == 0) parent.DropDownItems.Add(new ToolStripMenuItem("No devices found") { Enabled = false });
    if (!string.IsNullOrEmpty(chosen) && !devs.Any(d => Audio.Pick(new List<string> { d }, chosen) == 0))
      parent.DropDownItems.Add(new ToolStripMenuItem("Saved: " + chosen + " (not plugged in)") { Checked = true, Enabled = false });
  }
}
