// Lore's music straight from Pocket Bard, no virtual cable (Director, 2026-12-15: "make it work on any laptop").
// Windows 10 2004+ / 11 can record one app's own sound ("process loopback", ActivateAudioInterfaceAsync with
// VAD\Process_Loopback), so Lore taps Pocket Bard itself and pipes it to the ears like the cable recording (Audio.cs).
// It shows up as the recording "device" "Pocket Bard (direct)", and Automatic uses it when there's no virtual cable.
//
// "Hear Pocket Bard on this computer" (listen): Windows applies the app's volume-mixer level BEFORE the capture, so a
// plain mute would silence Discord too. Listen off sets Pocket Bard's level near zero instead and the capture is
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

  // ---------------- Capture ----------------

  // Runs until keepGoing() is false. write(buf, n) gets 48 kHz stereo 16-bit PCM (Audio.Rate/Channels); a throw there
  // ends the capture. status(msg) reports a problem (null = fine). Waits for Pocket Bard when it isn't open and follows
  // it across restarts. Quiet stretches are filled with silence, like a cable gives.
  public static void Capture(Func<bool> keepGoing, Action<byte[], int> write, Action<string> status) {
    string last = "";
    Action<string> say = (m) => { if ((m ?? "") != last) { last = m ?? ""; status(m); if (m != null) BardApp.Log("Lore's music: " + m + "."); } };
    var silence = new byte[Audio.FrameBytes * 5]; // 100 ms
    while (keepGoing()) {
      var pb = MainProcess();
      if (pb == null) {
        say("Pocket Bard isn't open: Lore starts playing it as soon as it is");
        for (int i = 0; i < 10 && keepGoing(); i++) { write(silence, silence.Length); Thread.Sleep(100); }
        continue;
      }
      try {
        RunOne(pb, keepGoing, write, () => say(null));
      } catch (Exception e) when (!(e is IOException) && !(e is ObjectDisposedException)) {
        say("Couldn't record Pocket Bard (" + e.Message + ")");
        for (int i = 0; i < 30 && keepGoing(); i++) { write(silence, silence.Length); Thread.Sleep(100); }
      } finally { try { pb.Dispose(); } catch { } }
    }
  }

  // Pocket Bard's main process (the one with the window), else any.
  static Process MainProcess() {
    Process any = null, main = null;
    foreach (var p in Process.GetProcessesByName("Pocket Bard")) {
      bool keep = false;
      try { if (main == null && p.MainWindowHandle != IntPtr.Zero) { main = p; keep = true; } } catch { }
      if (!keep && any == null) { any = p; keep = true; }
      if (!keep) p.Dispose();
    }
    if (main != null) { if (any != null) any.Dispose(); return main; }
    return any;
  }

  static void RunOne(Process pb, Func<bool> keepGoing, Action<byte[], int> write, Action ok) {
    IAudioClient client = Activate((uint)pb.Id);
    IAudioCaptureClient cap = null;
    var ev = new AutoResetEvent(false);
    try {
      bool isFloat = true;
      int hr = Init(client, true);
      if (hr != 0) {
        // Some builds may refuse float here: 16-bit still works, but listen off would cost quality.
        Marshal.ReleaseComObject(client); client = Activate((uint)pb.Id);
        hr = Init(client, false); isFloat = false;
        if (hr != 0) throw new Exception("Windows refused the capture format (0x" + hr.ToString("X8") + ")");
        BardApp.Log("Lore's music: Pocket Bard captured as 16-bit (float refused).");
      }
      Check(client.SetEventHandle(ev.SafeWaitHandle.DangerousGetHandle()), "SetEventHandle");
      object o; Guid iid = typeof(IAudioCaptureClient).GUID;
      Check(client.GetService(ref iid, out o), "GetService");
      cap = (IAudioCaptureClient)o;
      Check(client.Start(), "Start");
      BardApp.Log("Lore's music: recording Pocket Bard directly (process " + pb.Id + (isFloat ? ", float" : "") + ").");
      ok();
      var silence = new byte[Audio.FrameBytes * 5];
      byte[] outBuf = new byte[Audio.FrameBytes * 10];
      float[] fl = new float[0];
      var gainClock = Stopwatch.StartNew(); float gain = Gain(pb.Id); long nextExitCheck = 1000;
      while (keepGoing()) {
        if (!ev.WaitOne(100)) {
          write(silence, silence.Length); // nothing playing: keep the stream going like a cable would
        }
        if (gainClock.ElapsedMilliseconds >= nextExitCheck) {
          nextExitCheck = gainClock.ElapsedMilliseconds + 1000;
          if (pb.HasExited) return; // reopened Pocket Bard: the outer loop finds the new one
          gain = Gain(pb.Id);
        }
        uint packet;
        while (keepGoing() && cap.GetNextPacketSize(out packet) == 0 && packet > 0) {
          IntPtr data; uint frames, flags; ulong pos, qpc;
          Check(cap.GetBuffer(out data, out frames, out flags, out pos, out qpc), "GetBuffer");
          int samples = (int)frames * Audio.Channels, bytes = samples * 2;
          if (outBuf.Length < bytes) outBuf = new byte[bytes];
          if ((flags & 0x2) != 0 || data == IntPtr.Zero) Array.Clear(outBuf, 0, bytes); // AUDCLNT_BUFFERFLAGS_SILENT
          else if (isFloat) {
            if (fl.Length < samples) fl = new float[samples];
            Marshal.Copy(data, fl, 0, samples);
            ToPcm16(fl, samples, gain, outBuf);
          } else {
            Marshal.Copy(data, outBuf, 0, bytes);
          }
          cap.ReleaseBuffer(frames);
          write(outBuf, bytes);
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

  // What brings Pocket Bard's own volume-mixer level back to full in the voice channel.
  public static float GainFor(float level) {
    if (level <= 0f) return 1f; // muted on purpose (or unknown): nothing to turn up
    return Math.Min(MaxGain, 1f / Math.Max(level, 1f / MaxGain));
  }
  static float Gain(int pid) { float lv = PbLevel(); return lv < 0 ? 1f : GainFor(lv); }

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

  // ---------------- Listen: hear Pocket Bard on this computer or not ----------------

  static string ListenFile { get { return Path.Combine(Setup.Home, "music-listen.json"); } }
  static readonly object lgate = new object();
  static bool lLoaded, listen = true; static long listenAt; static float restoreLevel = 1f;
  static Timer keeper;

  public static bool Listen { get { LoadListen(); return listen; } }
  public static long ListenAt { get { LoadListen(); return listenAt; } }

  static void LoadListen() {
    if (lLoaded) return; lLoaded = true;
    try {
      if (!File.Exists(ListenFile)) return;
      var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(ListenFile));
      listen = (Initia.S(d, "listen") ?? "true") != "false";
      long.TryParse(Initia.S(d, "at") ?? "0", out listenAt);
      float r; if (float.TryParse(Initia.S(d, "restore") ?? "1", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out r) && r > QuietLevel * 2 && r <= 1f) restoreLevel = r;
    } catch { }
  }
  static void SaveListen() {
    try {
      Directory.CreateDirectory(Setup.Home);
      File.WriteAllText(ListenFile, new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
        { "listen", listen ? "true" : "false" }, { "at", listenAt.ToString() }, { "restore", restoreLevel.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) } }), new UTF8Encoding(false));
    } catch (Exception e) { BardApp.Log("Lore's music: couldn't save the listen setting (" + e.Message + ")."); }
  }

  // fromTray: ticked in Lore's tray (Initia hears about it through audio.json); else Initia's page sent it at `at` (Unix ms).
  // Newest wins, like the device pick.
  public static void SetListen(bool on, bool fromTray, long at = 0) {
    lock (lgate) {
      LoadListen();
      if (!fromTray && at < listenAt) return;
      long when = fromTray ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : at;
      bool changed = on != listen;
      listen = on; listenAt = when;
      SaveListen();
      if (changed) BardApp.Log("Lore's music: " + (on ? "Pocket Bard plays on this computer too" : "Pocket Bard quiet on this computer (still in the voice channel)") + (fromTray ? " (tray)." : " (Initia)."));
    }
    ApplyListen();
    Audio.WriteState(null);
  }

  // Puts Pocket Bard's level where the listen setting wants it. Off acts only while the direct capture is Lore's music
  // device; anything else gets the level back. Runs on a pool thread (Core Audio is happiest off the UI thread).
  public static void ApplyListen() {
    if (!Supported) return;
    ThreadPool.QueueUserWorkItem(_ => {
      try {
        lock (lgate) {
          LoadListen();
          bool quiet = !listen && Audio.DirectSelected();
          float lv = PbLevel();
          if (lv < 0) return; // Pocket Bard isn't making a sound session yet: the keeper tries again
          if (quiet && lv > QuietLevel * 1.5f) {
            restoreLevel = Math.Min(1f, lv); SaveListen();
            SetPbLevel(QuietLevel);
          } else if (!quiet && lv <= QuietLevel * 1.5f && lv > 0f) {
            SetPbLevel(restoreLevel);
          }
        }
      } catch (Exception e) { BardApp.Log("Lore's music: couldn't set Pocket Bard's volume (" + e.Message + ")."); }
    });
  }

  // Keeps the level right when Pocket Bard (re)starts or a device changes; every 3 s.
  public static void StartKeeper() { if (Supported && keeper == null) keeper = new Timer(_ => ApplyListen(), null, 2000, 3000); }

  // Quitting Lore: give Pocket Bard its sound back (nobody else will turn it up again).
  public static void Shutdown() {
    var k = keeper; keeper = null; if (k != null) k.Dispose();
    if (!Supported) return;
    try { lock (lgate) { LoadListen(); float lv = PbLevel(); if (lv >= 0 && lv <= QuietLevel * 1.5f && lv > 0f) SetPbLevel(restoreLevel); } } catch { }
  }

  // Pocket Bard's volume-mixer level (0-1), the loudest of its sessions on any playback device; -1 = no session yet.
  public static float PbLevel() {
    float best = -1f;
    foreach (var v in PbVolumes()) { try { float x; if (v.GetMasterVolume(out x) == 0) best = Math.Max(best, x); } catch { } finally { Marshal.ReleaseComObject(v); } }
    return best;
  }
  static void SetPbLevel(float level) {
    Guid ctx = Guid.Empty;
    foreach (var v in PbVolumes()) { try { v.SetMasterVolume(level, ref ctx); } catch { } finally { Marshal.ReleaseComObject(v); } }
  }

  static List<ISimpleAudioVolume> PbVolumes() {
    var list = new List<ISimpleAudioVolume>();
    var pids = new HashSet<uint>();
    foreach (var p in Process.GetProcessesByName("Pocket Bard")) { try { pids.Add((uint)p.Id); } catch { } p.Dispose(); }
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
