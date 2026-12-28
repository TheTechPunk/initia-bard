// Lore's music straight from Pocket Bard, no virtual cable (Director, 2026-12-15: "make it work on any laptop").
// Windows 10 2004+ / 11 can record one app's own sound ("process loopback", ActivateAudioInterfaceAsync with
// VAD\Process_Loopback), so Lore taps Pocket Bard itself and pipes it to the ears like the cable recording (Audio.cs).
// It shows up as the recording "device" "Pocket Bard (direct)", and Automatic uses it when there's no virtual cable.
// Spotify comes along the same way (Director, 2026-12-15: "Hey Lore, pump up the jam" plays on Spotify, and in person
// both the room and Discord must hear both apps): each app has its own capture thread and the two are mixed into
// 20 ms frames. Each app has two switches, "send to the voice channel" (capture) and "hear on this computer" (listen),
// both on by default.
//
// "Hear ... on this computer" (listen): Windows applies the app's volume-mixer level BEFORE the capture, so a
// plain mute would silence Discord too. Listen off sets the app's level near zero instead and the capture is
// captured as 32-bit float and turned back up by 1/level, so the voice channel keeps full quality. Listen only acts
// while Lore's music device is the direct one (a Wave Link or cable route would otherwise go quiet as well).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

public static class ProcLoop {
  public const string DeviceName = "Pocket Bard (direct)";
  public const float QuietLevel = 0.005f;   // listen off: about -46 dB at the speakers (the mixer shows 0 or 1)
  const float MaxGain = 400f;
  // Process loopback arrived in Windows 10 2004 (build 19041). .NET 8 reports the real build.
  public static bool Supported { get { return Environment.OSVersion.Platform == PlatformID.Win32NT && Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= 19041; } }

  // ---------------- Sources: which apps go to the voice channel ----------------
  // Pocket Bard and Spotify ("Hey Lore, pump up the jam" plays on Spotify). Each can be sent to the channel or not
  // (capture) and heard on this computer or not (listen). Pocket Bard keeps its old settings file.
  public static readonly LoopSource Pb = new LoopSource("pb", "Pocket Bard", "Pocket Bard", "music-listen.json");
  public static readonly LoopSource Spotify = new LoopSource("spotify", "Spotify", "Spotify", "music-spotify.json");
  public static readonly LoopSource[] Sources = { Pb, Spotify };
  public static LoopSource Find(string key) { foreach (var s in Sources) if (string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)) return s; return null; }

  // ---------------- Capture ----------------

  // Runs until keepGoing() is false. write(buf, n) gets 48 kHz stereo 16-bit PCM (Audio.Rate/Channels) in 20 ms frames,
  // the sources mixed; a throw there ends the capture. status(msg) reports a problem (null = fine). Each source waits
  // for its app and follows it across restarts. Quiet stretches are silence, like a cable gives.
  public static void Capture(Func<bool> keepGoing, Action<byte[], int> write, Action<string> status) {
    string last = "";
    Action report = () => {
      var parts = new List<string>();
      foreach (var s in Sources) { var m = s.Problem; if (m != null) parts.Add(m); }
      string msg = parts.Count == 0 ? null : string.Join("; ", parts);
      if ((msg ?? "") != last) { last = msg ?? ""; status(msg); }
    };
    var threads = new List<Thread>();
    foreach (var s in Sources) {
      var src = s;
      src.Reset();
      var t = new Thread(() => Feed(src, keepGoing)) { IsBackground = true, Name = "Lore music: " + src.Label, Priority = ThreadPriority.Highest };
      threads.Add(t); t.Start();
    }
    // The mixer keeps time for the whole stream: it must not wait behind the speech model or the apps it records.
    try { Thread.CurrentThread.Priority = ThreadPriority.Highest; } catch { }
    try {
      var frame = new float[FrameSamples];
      var outBuf = new byte[Audio.FrameBytes];
      var clock = Stopwatch.StartNew(); long sent = 0, nextReport = 0, nextMinute = 60000;
      while (keepGoing()) {
        long due = clock.ElapsedMilliseconds / 20;
        if (due - sent > 50) sent = due - 1; // fell far behind (the PC slept): no burst of old frames. A late wake-up
                                             // under a second still sends every frame (the ears hold up to a second).
        while (sent < due && keepGoing()) {
          Array.Clear(frame, 0, frame.Length);
          foreach (var s in Sources) s.PullInto(frame);
          ToPcm16(frame, frame.Length, 1f, outBuf);
          write(outBuf, outBuf.Length);
          sent++;
        }
        if (clock.ElapsedMilliseconds >= nextReport) { nextReport = clock.ElapsedMilliseconds + 500; report(); }
        // Once a minute: gaps that came from the apps themselves (they delivered late), beside the ears' own count.
        if (clock.ElapsedMilliseconds >= nextMinute) {
          nextMinute = clock.ElapsedMilliseconds + 60000;
          var gaps = new List<string>();
          foreach (var s in Sources) { int n = s.TakeShort(); if (n > 0) gaps.Add(s.Label + " " + n * 20 + " ms"); }
          BardApp.Log("Lore's music minute: " + (gaps.Count == 0 ? "the apps delivered every frame" : "gaps from " + string.Join(", ", gaps)) + ".");
        }
        Thread.Sleep(4);
      }
    } finally {
      foreach (var t in threads) t.Join(2000);
    }
  }
  public const int FrameSamples = Audio.Rate / 50 * Audio.Channels; // one 20 ms frame, both channels

  // One app's capture loop: records it while its switch is on, else waits.
  static void Feed(LoopSource src, Func<bool> keepGoing) {
    while (keepGoing()) {
      if (!src.Capture) { src.Problem = null; src.Reset(); Thread.Sleep(200); continue; }
      var p = MainProcess(src.ProcessName);
      if (p == null) {
        // Pocket Bard is the music, so its absence is worth a word; Spotify is only there for the odd song.
        src.Problem = src.Key == "pb" ? "Pocket Bard isn't open: Lore starts playing it as soon as it is" : null;
        for (int i = 0; i < 10 && keepGoing(); i++) Thread.Sleep(100);
        continue;
      }
      try {
        RunOne(src, p, keepGoing);
      } catch (Exception e) {
        src.Problem = "Couldn't record " + src.Label + " (" + e.Message + ")";
        BardApp.Log("Lore's music: " + src.Problem + ".");
        for (int i = 0; i < 30 && keepGoing(); i++) Thread.Sleep(100);
      } finally { src.Reset(); try { p.Dispose(); } catch { } }
    }
  }

  // The app's main process (the one with the window), else any. Process loopback includes its child processes
  // (Spotify plays from a helper process).
  static Process MainProcess(string name) {
    Process any = null, main = null;
    foreach (var p in Process.GetProcessesByName(name)) {
      bool keep = false;
      try { if (main == null && p.MainWindowHandle != IntPtr.Zero) { main = p; keep = true; } } catch { }
      if (!keep && any == null) { any = p; keep = true; }
      if (!keep) p.Dispose();
    }
    if (main != null) { if (any != null) any.Dispose(); return main; }
    return any;
  }

  static void RunOne(LoopSource src, Process app, Func<bool> keepGoing) {
    IAudioClient client = Activate((uint)app.Id);
    IAudioCaptureClient cap = null;
    var ev = new AutoResetEvent(false);
    try {
      bool isFloat = true;
      int hr = Init(client, true);
      if (hr != 0) {
        // Some builds may refuse float here: 16-bit still works, but listen off would cost quality.
        Marshal.ReleaseComObject(client); client = Activate((uint)app.Id);
        hr = Init(client, false); isFloat = false;
        if (hr != 0) throw new Exception("Windows refused the capture format (0x" + hr.ToString("X8") + ")");
        BardApp.Log("Lore's music: " + src.Label + " captured as 16-bit (float refused).");
      }
      Check(client.SetEventHandle(ev.SafeWaitHandle.DangerousGetHandle()), "SetEventHandle");
      object o; Guid iid = typeof(IAudioCaptureClient).GUID;
      Check(client.GetService(ref iid, out o), "GetService");
      cap = (IAudioCaptureClient)o;
      Check(client.Start(), "Start");
      BardApp.Log("Lore's music: recording " + src.Label + " directly (process " + app.Id + (isFloat ? ", float" : "") + ").");
      src.Problem = null;
      float[] fl = new float[0]; short[] sh = new short[0];
      var clock = Stopwatch.StartNew(); float gain = src.Gain(); long nextCheck = 1000;
      while (keepGoing() && src.Capture) {
        ev.WaitOne(100);
        if (clock.ElapsedMilliseconds >= nextCheck) {
          nextCheck = clock.ElapsedMilliseconds + 1000;
          if (app.HasExited) return; // reopened: the outer loop finds the new one
          gain = src.Gain();
        }
        uint packet;
        while (keepGoing() && cap.GetNextPacketSize(out packet) == 0 && packet > 0) {
          IntPtr data; uint frames, flags; ulong pos, qpc;
          Check(cap.GetBuffer(out data, out frames, out flags, out pos, out qpc), "GetBuffer");
          int samples = (int)frames * Audio.Channels;
          if (fl.Length < samples) fl = new float[samples];
          if ((flags & 0x2) != 0 || data == IntPtr.Zero) Array.Clear(fl, 0, samples); // AUDCLNT_BUFFERFLAGS_SILENT
          else if (isFloat) {
            Marshal.Copy(data, fl, 0, samples);
            for (int i = 0; i < samples; i++) fl[i] *= gain;
          } else {
            if (sh.Length < samples) sh = new short[samples];
            Marshal.Copy(data, sh, 0, samples);
            for (int i = 0; i < samples; i++) fl[i] = sh[i] / 32768f;
          }
          cap.ReleaseBuffer(frames);
          src.Push(fl, samples);
        }
      }
    } finally {
      try { client.Stop(); } catch { }
      if (cap != null) try { Marshal.ReleaseComObject(cap); } catch { }
      try { Marshal.ReleaseComObject(client); } catch { }
      ev.Dispose();
    }
  }

  // Float samples -> 16-bit with gain, clipped. Public for the tests.
  public static void ToPcm16(float[] src, int samples, float gain, byte[] dst) {
    for (int i = 0; i < samples; i++) {
      float v = src[i] * gain * 32767f;
      int s = v >= 32767f ? 32767 : v <= -32768f ? -32768 : (int)Math.Round(v);
      dst[2 * i] = (byte)s; dst[2 * i + 1] = (byte)(s >> 8);
    }
  }

  // What brings an app's own volume-mixer level back to full in the voice channel.
  public static float GainFor(float level) {
    if (level <= 0f) return 1f; // muted on purpose (or unknown): nothing to turn up
    return Math.Min(MaxGain, 1f / Math.Max(level, 1f / MaxGain));
  }

  static int Init(IAudioClient c, bool isFloat) {
    var fmt = new WAVEFORMATEX { wFormatTag = (ushort)(isFloat ? 3 : 1), nChannels = Audio.Channels, nSamplesPerSec = Audio.Rate,
      wBitsPerSample = (ushort)(isFloat ? 32 : 16), cbSize = 0 };
    fmt.nBlockAlign = (ushort)(fmt.nChannels * fmt.wBitsPerSample / 8); fmt.nAvgBytesPerSec = fmt.nSamplesPerSec * fmt.nBlockAlign;
    IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WAVEFORMATEX)));
    try {
      Marshal.StructureToPtr(fmt, p, false);
      const uint LOOPBACK = 0x00020000, EVENTCALLBACK = 0x00040000, AUTOCONVERTPCM = 0x80000000, SRC_DEFAULT_QUALITY = 0x08000000;
      return c.Initialize(0, LOOPBACK | EVENTCALLBACK | AUTOCONVERTPCM | SRC_DEFAULT_QUALITY, 2000000, 0, p, IntPtr.Zero);
    } finally { Marshal.FreeHGlobal(p); }
  }

  static IAudioClient Activate(uint pid) {
    var prm = new AUDIOCLIENT_ACTIVATION_PARAMS { ActivationType = 1 /* PROCESS_LOOPBACK */, TargetProcessId = pid, ProcessLoopbackMode = 0 /* include tree */ };
    int prmSize = Marshal.SizeOf(typeof(AUDIOCLIENT_ACTIVATION_PARAMS));
    IntPtr pPrm = Marshal.AllocHGlobal(prmSize), pVar = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(PROPVARIANT_BLOB)));
    var done = new Activated();
    try {
      Marshal.StructureToPtr(prm, pPrm, false);
      Marshal.StructureToPtr(new PROPVARIANT_BLOB { vt = 65 /* VT_BLOB */, cbSize = (uint)prmSize, pBlobData = pPrm }, pVar, false);
      Guid iid = typeof(IAudioClient).GUID;
      IActivateAudioInterfaceAsyncOperation op;
      Check(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref iid, pVar, done, out op), "ActivateAudioInterfaceAsync");
      if (!done.Wait(5000)) throw new Exception("Windows didn't answer the capture request");
      int hr; object unk;
      Check(op.GetActivateResult(out hr, out unk), "GetActivateResult");
      Check(hr, "activate");
      GC.KeepAlive(done);
      return (IAudioClient)unk;
    } finally { Marshal.FreeHGlobal(pPrm); Marshal.FreeHGlobal(pVar); }
  }

  static void Check(int hr, string what) { if (hr != 0) throw new Exception(what + " failed (0x" + hr.ToString("X8") + ")"); }

  // ---------------- Listen: hear each app on this computer or not ----------------

  static readonly object lgate = new object();
  static Timer keeper;

  // Pocket Bard's settings under their old names (the tray, audio.json and Initia's page used these first).
  public static bool Listen { get { return Pb.Listen; } }
  public static long ListenAt { get { return Pb.At; } }
  public static void SetListen(bool on, bool fromTray, long at = 0) { Set(Pb, null, on, fromTray, at); }

  // capture/listen null = leave as is. fromTray: changed in Lore's tray (Initia hears about it through audio.json);
  // else Initia's page sent it at `at` (Unix ms). Newest wins, like the device pick.
  public static void Set(LoopSource src, bool? capture, bool? listen, bool fromTray, long at = 0) {
    if (src == null) return;
    string said = src.Set(capture, listen, fromTray, at);
    if (said != null) BardApp.Log("Lore's music: " + said + (fromTray ? " (tray)." : " (Initia)."));
    ApplyListen();
    Audio.WriteState(null);
  }

  // Puts each app's level where its listen setting wants it. Off acts only while the direct capture is Lore's music
  // device and that app is being sent; anything else gets the level back. Runs on a pool thread.
  public static void ApplyListen() {
    if (!Supported) return;
    ThreadPool.QueueUserWorkItem(_ => {
      bool direct = Audio.DirectSelected();
      foreach (var src in Sources) {
        try {
          lock (lgate) {
            bool quiet = !src.Listen && src.Capture && direct;
            float lv = Level(src.ProcessName);
            if (lv < 0) continue; // the app isn't making a sound session yet: the keeper tries again
            if (quiet && lv > QuietLevel * 1.5f) {
              src.Restore = Math.Min(1f, lv);
              SetLevel(src.ProcessName, QuietLevel);
            } else if (!quiet && lv <= QuietLevel * 1.5f && lv > 0f) {
              SetLevel(src.ProcessName, src.Restore);
            }
          }
        } catch (Exception e) { BardApp.Log("Lore's music: couldn't set " + src.Label + "'s volume (" + e.Message + ")."); }
      }
    });
  }

  // Keeps the levels right when an app (re)starts or a device changes; every 3 s.
  public static void StartKeeper() { if (Supported && keeper == null) keeper = new Timer(_ => ApplyListen(), null, 2000, 3000); }

  // Quitting Lore: give each app its sound back (nobody else will turn it up again).
  public static void Shutdown() {
    var k = keeper; keeper = null; if (k != null) k.Dispose();
    if (!Supported) return;
    foreach (var src in Sources) {
      try { lock (lgate) { float lv = Level(src.ProcessName); if (lv >= 0 && lv <= QuietLevel * 1.5f && lv > 0f) SetLevel(src.ProcessName, src.Restore); } } catch { }
    }
  }

  // Pocket Bard's volume-mixer level (0-1); see Level.
  public static float PbLevel() { return Level(Pb.ProcessName); }

  // An app's volume-mixer level (0-1), the loudest of its sessions on any playback device; -1 = no session yet.
  public static float Level(string process) {
    float best = -1f;
    foreach (var v in Volumes(process)) { try { float x; if (v.GetMasterVolume(out x) == 0) best = Math.Max(best, x); } catch { } finally { Marshal.ReleaseComObject(v); } }
    return best;
  }
  static void SetLevel(string process, float level) {
    Guid ctx = Guid.Empty;
    foreach (var v in Volumes(process)) { try { v.SetMasterVolume(level, ref ctx); } catch { } finally { Marshal.ReleaseComObject(v); } }
  }

  static List<ISimpleAudioVolume> Volumes(string process) {
    var list = new List<ISimpleAudioVolume>();
    var pids = new HashSet<uint>();
    foreach (var p in Process.GetProcessesByName(process)) { try { pids.Add((uint)p.Id); } catch { } p.Dispose(); }
    if (pids.Count == 0) return list;
    var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
    try {
      IMMDeviceCollection devs;
      if (en.EnumAudioEndpoints(0 /* eRender */, 1 /* ACTIVE */, out devs) != 0) return list;
      uint n; devs.GetCount(out n);
      for (uint i = 0; i < n; i++) {
        IMMDevice dev; if (devs.Item(i, out dev) != 0) continue;
        try {
          Guid iid = typeof(IAudioSessionManager2).GUID; object o;
          if (dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out o) != 0) continue;
          var mgr = (IAudioSessionManager2)o;
          IAudioSessionEnumerator se;
          if (mgr.GetSessionEnumerator(out se) == 0) {
            int c; se.GetCount(out c);
            for (int k = 0; k < c; k++) {
              object so; if (se.GetSession(k, out so) != 0 || so == null) continue;
              bool keep = false;
              try { uint pid; if (((IAudioSessionControl2)so).GetProcessId(out pid) == 0 && pids.Contains(pid)) { list.Add((ISimpleAudioVolume)so); keep = true; } } catch { }
              if (!keep) Marshal.ReleaseComObject(so);
            }
            Marshal.ReleaseComObject(se);
          }
          Marshal.ReleaseComObject(mgr);
        } finally { Marshal.ReleaseComObject(dev); }
      }
      Marshal.ReleaseComObject(devs);
    } finally { Marshal.ReleaseComObject(en); }
    return list;
  }

  // ---------------- Interop ----------------

  [StructLayout(LayoutKind.Sequential, Pack = 2)]
  struct WAVEFORMATEX { public ushort wFormatTag, nChannels; public uint nSamplesPerSec, nAvgBytesPerSec; public ushort nBlockAlign, wBitsPerSample, cbSize; }
  [StructLayout(LayoutKind.Sequential)]
  struct AUDIOCLIENT_ACTIVATION_PARAMS { public int ActivationType; public uint TargetProcessId; public int ProcessLoopbackMode; }
  // PROPVARIANT holding a BLOB (x64: vt + 3 reserved = 8 bytes, cbSize at 8, pointer at 16).
  [StructLayout(LayoutKind.Sequential)]
  struct PROPVARIANT_BLOB { public ushort vt, r1, r2, r3; public uint cbSize; public IntPtr pBlobData; }

  [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
  static extern int ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid riid, IntPtr activationParams,
    IActivateAudioInterfaceCompletionHandler handler, out IActivateAudioInterfaceAsyncOperation op);

  [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IAgileObject { }

  [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IActivateAudioInterfaceCompletionHandler { [PreserveSig] int ActivateCompleted(IActivateAudioInterfaceAsyncOperation op); }

  [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IActivateAudioInterfaceAsyncOperation { [PreserveSig] int GetActivateResult(out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object iface); }

  // The completion handler must be agile (Windows calls it on its own thread).
  [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
  sealed class Activated : IActivateAudioInterfaceCompletionHandler, IAgileObject {
    readonly ManualResetEventSlim done = new ManualResetEventSlim(false);
    public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation op) { done.Set(); return 0; }
    public bool Wait(int ms) { return done.Wait(ms); }
  }

  [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IAudioClient {
    [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
    [PreserveSig] int GetMixFormat(out IntPtr format);
    [PreserveSig] int GetDevicePeriod(out long def, out long min);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr handle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
  }

  [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IAudioCaptureClient {
    [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
    [PreserveSig] int ReleaseBuffer(uint frames);
    [PreserveSig] int GetNextPacketSize(out uint frames);
  }

  [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }

  [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IMMDeviceEnumerator {
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
  }
  [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IMMDeviceCollection {
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, out IMMDevice device);
  }
  [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IMMDevice {
    [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
  }
  [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IAudioSessionManager2 {
    [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
    [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
    [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
  }
  [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IAudioSessionEnumerator {
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
  }
  // IAudioSessionControl's nine methods first (unused here, slots only), then IAudioSessionControl2's.
  [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IAudioSessionControl2 {
    [PreserveSig] int GetState(out int state);
    [PreserveSig] int GetDisplayName(out IntPtr name);
    [PreserveSig] int SetDisplayName(IntPtr name, IntPtr ctx);
    [PreserveSig] int GetIconPath(out IntPtr path);
    [PreserveSig] int SetIconPath(IntPtr path, IntPtr ctx);
    [PreserveSig] int GetGroupingParam(out Guid g);
    [PreserveSig] int SetGroupingParam(IntPtr g, IntPtr ctx);
    [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
    [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
    [PreserveSig] int GetSessionIdentifier(out IntPtr id);
    [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
    [PreserveSig] int GetProcessId(out uint pid);
  }
  [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface ISimpleAudioVolume {
    [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
    [PreserveSig] int GetMasterVolume(out float level);
  }
}

// One app Lore can send to the voice channel straight from Windows (ProcLoop.cs): its two switches, saved in its own
// file, and a short buffer between its capture thread and the mixer.
public sealed class LoopSource {
  public readonly string Key, ProcessName, Label;
  readonly string file;
  public LoopSource(string key, string process, string label, string file) { Key = key; ProcessName = process; Label = label; this.file = file; }

  // ---- settings: both on by default (in person, the room hears the speakers and Discord hears Lore) ----
  readonly object g = new object();
  bool loaded, capture = true, listen = true; long at; float restore = 1f;
  public volatile string Problem;
  string Path_ { get { return Path.Combine(Setup.Home, file); } }
  public bool Capture { get { lock (g) { Load(); return capture; } } }
  public bool Listen { get { lock (g) { Load(); return listen; } } }
  public long At { get { lock (g) { Load(); return at; } } }
  public float Restore { get { lock (g) { Load(); return restore; } } set { lock (g) { Load(); if (value > ProcLoop.QuietLevel * 2 && value <= 1f && Math.Abs(value - restore) > 0.001f) { restore = value; Save(); } } } }

  void Load() {
    if (loaded) return; loaded = true;
    try {
      if (!File.Exists(Path_)) return;
      var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(Path_));
      capture = (Initia.S(d, "capture") ?? "true") != "false";
      listen = (Initia.S(d, "listen") ?? "true") != "false";
      long.TryParse(Initia.S(d, "at") ?? "0", out at);
      float r; if (float.TryParse(Initia.S(d, "restore") ?? "1", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out r) && r > ProcLoop.QuietLevel * 2 && r <= 1f) restore = r;
    } catch { }
  }
  void Save() {
    try {
      Directory.CreateDirectory(Setup.Home);
      File.WriteAllText(Path_, new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
        { "capture", capture ? "true" : "false" }, { "listen", listen ? "true" : "false" }, { "at", at.ToString() },
        { "restore", restore.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) } }), new UTF8Encoding(false));
    } catch (Exception e) { BardApp.Log("Lore's music: couldn't save the " + Label + " settings (" + e.Message + ")."); }
  }

  // Returns what changed, for the log (null = nothing). Initia's older picks lose to a newer one from anywhere.
  public string Set(bool? cap, bool? lis, bool fromTray, long when) {
    lock (g) {
      Load();
      if (!fromTray && when < at) return null;
      at = fromTray ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : when;
      var said = new List<string>();
      if (cap.HasValue && cap.Value != capture) { capture = cap.Value; said.Add(capture ? Label + " goes to the voice channel" : Label + " kept out of the voice channel"); }
      if (lis.HasValue && lis.Value != listen) { listen = lis.Value; said.Add(listen ? Label + " plays on this computer too" : Label + " quiet on this computer (still in the voice channel)"); }
      Save();
      return said.Count == 0 ? null : string.Join(", ", said);
    }
  }

  public float Gain() { float lv = ProcLoop.Level(ProcessName); return lv < 0 ? 1f : ProcLoop.GainFor(lv); }

  // ---- buffer: the capture pushes, the mixer pulls 20 ms at a time ----
  const int Cap = Audio.Rate * Audio.Channels;                 // 1 s of room
  // Cloud box, live game 2026-12-18: with 200 ms the mixer's late wake-ups on a busy VM threw audio away (skips).
  const int Keep = Audio.Rate * 3 / 5 * Audio.Channels;        // more than 600 ms waiting: drop the oldest
  const int Prime = Audio.Rate / 10 * Audio.Channels;          // start (again) with 100 ms in hand, so jitters don't click
  readonly float[] ring = new float[Cap];
  int head, count; bool primed;
  readonly object rg = new object();

  // Lore's fade around a scene change, and a short record of how loud this app was (before and after the fade).
  public readonly Fader Fade = new Fader();

  bool wasPlaying; int lastPush;
  // A gap only counts while the app is playing (it delivered in the last 2 s): a paused app isn't skipping.
  bool Live { get { return wasPlaying && unchecked(Environment.TickCount - lastPush) < 2000; } }
  public void Reset() { lock (rg) { head = 0; count = 0; primed = false; wasPlaying = false; shortFrames = 0; } }
  public int Buffered { get { lock (rg) return count; } }

  public void Push(float[] s, int n) {
    lock (rg) {
      lastPush = Environment.TickCount;
      for (int i = 0; i < n; i++) { ring[(head + count) % Cap] = s[i]; if (count < Cap) count++; else head = (head + 1) % Cap; }
      if (count > Keep) { int drop = count - Keep; drop -= drop % Audio.Channels; head = (head + drop) % Cap; count -= drop; }
      if (!primed && count >= Prime) primed = true;
    }
  }

  // Adds up to acc.Length samples into acc (the mix). Short of a frame: plays what's there and waits to prime again.
  // Frames the mixer asked for and this app hadn't delivered (heard as a gap), since the last TakeShort().
  int shortFrames;
  public int TakeShort() { lock (rg) { int n = shortFrames; shortFrames = 0; return n; } }
  public void PullInto(float[] acc) {
    lock (rg) {
      if (!primed) { if (Live) shortFrames++; Fade.Skip(acc.Length / Audio.Channels); return; }
      int n = Math.Min(acc.Length, count);
      Fade.Begin();
      for (int i = 0; i < n; i++) { float v = ring[(head + i) % Cap]; acc[i] += Fade.Apply(v, i % Audio.Channels == Audio.Channels - 1); }
      Fade.End(n);
      head = (head + n) % Cap; count -= n;
      wasPlaying = true;
      if (n < acc.Length && Live) shortFrames++;
      if (count == 0 && n < acc.Length) primed = false;
    }
  }
}

// Lore's fade on the way to the voice channel: the old scene goes down before Pocket Bard switches, the new one comes up
// after (Director, 2026-12-28). Only the copy Lore sends is faded: Pocket Bard's own sliders never move. The capture thread
// runs it sample by sample; To() and WaitDown() are called from the thread that drives Pocket Bard.
public sealed class Fader {
  public const int OutMs = 900, InMs = 1300;
  const int StuckMs = 15000;                      // a fade-out nobody ended (a crash mid-switch) lets go by itself
  readonly object g = new object();
  double level = 1, target = 1, step; int asked, lastRun = Environment.TickCount - 100000;
  // What went by, one entry per 20 ms frame: when, how loud the app was, how loud it went out (RMS, 0-1).
  const int Keep = 1500;
  readonly int[] at = new int[Keep]; readonly float[] pre = new float[Keep], post = new float[Keep]; int used;
  double sumPre, sumPost;

  // Is sound being captured right now? If not there is nothing to fade and nobody to hear it.
  public bool Running { get { lock (g) return unchecked(Environment.TickCount - lastRun) < 400; } }
  public double Level { get { lock (g) return level; } }
  public void To(double t, int ms) {
    lock (g) {
      target = Math.Max(0, Math.Min(1, t)); asked = Environment.TickCount;
      if (unchecked(Environment.TickCount - lastRun) >= 400 || ms <= 0) { level = target; step = 0; }
      else step = 1000.0 / ms / Audio.Rate;       // per sample frame, full range in `ms`
    }
  }
  public bool Down { get { lock (g) return level <= 0.0001 || unchecked(Environment.TickCount - lastRun) >= 400; } }

  public void Begin() {
    System.Threading.Monitor.Enter(g);
    lastRun = Environment.TickCount; sumPre = 0; sumPost = 0;
    if (target < 1 && unchecked(Environment.TickCount - asked) > StuckMs) { target = 1; step = 1000.0 / InMs / Audio.Rate; }
  }
  // The square of a straight line sounds like an even fade; a straight line seems to stay loud and then drop away.
  public float Apply(float v, bool lastChannel) {
    float o = (float)(v * level * level);
    sumPre += v * v; sumPost += o * o;
    if (lastChannel && level != target) level = level < target ? Math.Min(target, level + step) : Math.Max(target, level - step);
    return o;
  }
  public void End(int samples) {
    int i = used++ % Keep; at[i] = Environment.TickCount;
    pre[i] = samples > 0 ? (float)Math.Sqrt(sumPre / samples) : 0; post[i] = samples > 0 ? (float)Math.Sqrt(sumPost / samples) : 0;
    System.Threading.Monitor.Exit(g);
  }
  // No sound this frame (the app is silent or between scenes): the fade still moves on.
  public void Skip(int frames) {
    lock (g) {
      lastRun = Environment.TickCount;
      double d = step * frames; if (level < target) level = Math.Min(target, level + d); else if (level > target) level = Math.Max(target, level - d);
      int i = used++ % Keep; at[i] = lastRun; pre[i] = 0; post[i] = 0;
    }
  }
  // 16-bit sound from a virtual cable: the whole recording is faded.
  public void Apply16(byte[] b, int n) {
    Begin();
    int samples = n / 2;
    for (int i = 0; i < samples; i++) {
      short v = (short)(b[2 * i] | b[2 * i + 1] << 8);
      int o = (int)Math.Round(Apply(v / 32768f, i % Audio.Channels == Audio.Channels - 1) * 32768f);
      o = Math.Max(-32768, Math.Min(32767, o)); b[2 * i] = (byte)o; b[2 * i + 1] = (byte)(o >> 8);
    }
    End(samples);
  }
  // The loudest the app itself was in the last `ms`; null when nothing is being captured.
  public float? Loudest(int ms) {
    if (!Running) return null;
    lock (g) {
      float m = 0; int now = Environment.TickCount;
      for (int k = 0; k < Math.Min(used, Keep); k++) if (unchecked(now - at[k]) <= ms) m = Math.Max(m, pre[k]);
      return m;
    }
  }
  // For checking a change by ear's numbers: [ms ago, app level, sent level] every 100 ms, newest last.
  public List<object> History(int ms) {
    var r = new List<object>();
    lock (g) {
      int now = Environment.TickCount, n = Math.Min(used, Keep);
      float a = 0, b = 0; int c = 0;
      for (int k = n; k >= 1; k--) {
        int i = (used - k) % Keep; int ago = unchecked(now - at[i]);
        if (ago > ms) continue;
        a = Math.Max(a, pre[i]); b = Math.Max(b, post[i]);
        if (++c == 5) { r.Add(new object[] { ago, Math.Round(a, 4), Math.Round(b, 4) }); a = b = 0; c = 0; }
      }
    }
    return r;
  }
}
