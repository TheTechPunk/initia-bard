// Claude's hands on a test computer (the Director, 2026-12-16). On the cloud test box only, the box's owner ticks
// Settings > "Let Claude drive this computer"; then Lore Desktop asks Initia for jobs every few seconds
// (POST /bard/hands/next, initia src/hands.js), does each one as the signed-in user and posts the result
// (POST /bard/hands/done). Claude threads queue the jobs with the coaching key; nothing here ever runs unless the tick
// is on, and it is off by default (hands.json in %LOCALAPPDATA%\InitiaBard). Never tick it on the Director's own PCs.
//
// Jobs (coordinates are full-resolution screen pixels of the primary monitor):
//   screenshot {scale 0.1-1 (0.6), quality 30-95 (70)}  -> JPEG + {width, height, scale, imgWidth, imgHeight}
//   click {x, y, button left|right|middle, double}      move {x, y}      drag {x, y, x2, y2}
//   scroll {x, y, delta (120 = one notch up)}           type {text}      key {keys "ctrl+shift+s"}
//   run {cmd (PowerShell), timeout s (120, max 1800), cwd} -> {exit, stdout, stderr, timedOut}
//   read {path, tail bytes} -> {text, size, truncated}   write {path, text | b64}   list {path}
//   windows -> [{title, process, pid, rect, foreground, minimized}]   focus {title part}   ping
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

public static partial class Hands {
  public static readonly string[] Ops = { "screenshot", "click", "move", "drag", "scroll", "type", "key", "run", "read", "write", "list", "windows", "focus", "ping", "restart", "pbtree", "pb" };
  // Lore's UI thread (the Java Access Bridge only answers there): pb jobs run on it. Set by AddHandsMenu.
  public static System.Threading.SynchronizationContext Ui;
  static object OnUi(Func<object> f) {
    if (Ui == null) return f();
    object res = null; Exception err = null;
    Ui.Send(_ => { try { res = f(); } catch (Exception e) { err = e; } }, null);
    if (err != null) throw err;
    return res;
  }
  // Real input for Pocket Bard on the box (PocketBard.RealInput): physical screen pixels.
  public static void ClickAt(int x, int y, bool dbl = false) {
    using (new HandsDpi()) {
      Native.SetCursorPos(x, y); Thread.Sleep(40);
      for (int i = 0; i < (dbl ? 2 : 1); i++) { Mouse("left", true); Thread.Sleep(30); Mouse("left", false); Thread.Sleep(60); }
    }
  }
  public static void DragTo(int x, int y, int x2, int y2) {
    using (new HandsDpi()) {
      Native.SetCursorPos(x, y); Thread.Sleep(40); Mouse("left", true);
      for (int i = 1; i <= 10; i++) { Native.SetCursorPos(x + (x2 - x) * i / 10, y + (y2 - y) * i / 10); Thread.Sleep(20); }
      Thread.Sleep(40); Mouse("left", false);
    }
  }
  public static void TypeText(string t) { foreach (char c in t) { Send(Unicode(c, true), Unicode(c, false)); Thread.Sleep(8); } }
  public static void PressKeys(string combo) { Press(combo); }
  // Bring a window to the front (Alt tap first so Windows allows it), restore it, and put it at a fixed place.
  public static void Place(IntPtr h, int x, int y, int w, int hgt) {
    using (new HandsDpi()) {
      if (Native.IsIconic(h)) Native.ShowWindow(h, 9);
      Native.ShowWindow(h, 1);
      Native.SetWindowPos(h, IntPtr.Zero, x, y, w, hgt, 0x0040 /* SHOWWINDOW */ | 0x0004 /* NOZORDER */);
      if (Native.GetForegroundWindow() != h) { Key(0x12, true); Key(0x12, false); Native.SetForegroundWindow(h); Thread.Sleep(120); }
    }
  }
  public static bool Inside(IntPtr h, int x, int y) {
    using (new HandsDpi()) { Native.RECT r; if (!Native.GetWindowRect(h, out r)) return false; return x > r.Left && x < r.Right && y > r.Top && y < r.Bottom; }
  }
    public static double Scale(IntPtr h) { try { var d = Native.GetDpiForWindow(h); return d > 0 ? d / 96.0 : 1; } catch { return 1; } }
  // Set by BardApp: restarts Lore Desktop the supported way (Restart(), --handover), after the job's answer is sent.
  public static Action RestartLore;
  static string File_ { get { return Path.Combine(Setup.Home, "hands.json"); } }
  const int TextMax = 64 * 1024, ReadMax = 200 * 1024;

  public static bool On {
    get { try { return File.Exists(File_) && File.ReadAllText(File_).Contains("\"on\":true"); } catch { return false; } }
    set { try { Directory.CreateDirectory(Setup.Home); File.WriteAllText(File_, value ? "{\"on\":true}" : "{\"on\":false}"); } catch { } }
  }

  static double Num(Dictionary<string, object> a, string k, double def) {
    if (a == null || !a.ContainsKey(k) || a[k] == null) return def;
    try { return Convert.ToDouble(a[k], System.Globalization.CultureInfo.InvariantCulture); } catch { return def; }
  }
  static string Str(Dictionary<string, object> a, string k) { return a != null && a.ContainsKey(k) && a[k] != null ? Convert.ToString(a[k], System.Globalization.CultureInfo.InvariantCulture) : null; }
  static bool Bool(Dictionary<string, object> a, string k) { return a != null && a.ContainsKey(k) && a[k] is bool && (bool)a[k]; }
  static string Tail(string s, int max) { return s == null || s.Length <= max ? s : "...(cut)...\n" + s.Substring(s.Length - max); }

  // One job -> (result, image base64 or null). Throws with a plain message when it can't be done.
  public static Tuple<object, string> Do(string op, Dictionary<string, object> a) {
    using (new HandsDpi()) {
      switch (op) {
        case "restart": if (RestartLore == null) throw new Exception("restart isn't wired up"); return R(Initia.D("restarting", true));
        case "ping": return R(Initia.D("version", Initia.Version, "machine", Environment.MachineName, "user", Environment.UserName, "screen", ScreenSize(), "foreground", Foreground()));
        case "screenshot": return Shot(Math.Max(0.1, Math.Min(1, Num(a, "scale", 0.6))), (long)Math.Max(30, Math.Min(95, Num(a, "quality", 70))));
        case "move": Native.SetCursorPos((int)Num(a, "x", 0), (int)Num(a, "y", 0)); return R(Initia.D("ok", true));
        case "click": {
          int x = (int)Num(a, "x", -1), y = (int)Num(a, "y", -1);
          if (x < 0 || y < 0) throw new Exception("click needs x and y");
          string b = (Str(a, "button") ?? "left").ToLowerInvariant();
          Native.SetCursorPos(x, y); Thread.Sleep(40);
          int n = Bool(a, "double") ? 2 : 1;
          for (int i = 0; i < n; i++) { Mouse(b, true); Thread.Sleep(30); Mouse(b, false); Thread.Sleep(60); }
          return R(Initia.D("ok", true, "foreground", Foreground()));
        }
        case "drag": {
          int x = (int)Num(a, "x", 0), y = (int)Num(a, "y", 0), x2 = (int)Num(a, "x2", 0), y2 = (int)Num(a, "y2", 0);
          Native.SetCursorPos(x, y); Thread.Sleep(40); Mouse("left", true);
          for (int i = 1; i <= 12; i++) { Native.SetCursorPos(x + (x2 - x) * i / 12, y + (y2 - y) * i / 12); Thread.Sleep(25); }
          Mouse("left", false);
          return R(Initia.D("ok", true));
        }
        case "scroll": {
          Native.SetCursorPos((int)Num(a, "x", 0), (int)Num(a, "y", 0)); Thread.Sleep(30);
          Send(MouseInput(0x0800 /* WHEEL */, (int)Num(a, "delta", -120)));
          return R(Initia.D("ok", true));
        }
        case "type": {
          string t = Str(a, "text") ?? "";
          foreach (char c in t.Replace("\r\n", "\n")) {
            if (c == '\n') { Key(0x0D, true); Key(0x0D, false); }
            else { Send(Unicode(c, true), Unicode(c, false)); }
            Thread.Sleep(8);
          }
          return R(Initia.D("ok", true, "typed", t.Length));
        }
        case "key": return R(Initia.D("ok", true, "keys", Press(Str(a, "keys") ?? "")));
        case "run": return R(Run(Str(a, "cmd") ?? "", (int)Math.Max(1, Math.Min(1800, Num(a, "timeout", 120))), Str(a, "cwd")));
        case "read": return R(Read(Str(a, "path"), (long)Num(a, "tail", 0)));
        case "write": {
          string p = Str(a, "path"); if (string.IsNullOrEmpty(p)) throw new Exception("write needs path");
          byte[] data = Str(a, "b64") != null ? Convert.FromBase64String(Str(a, "b64")) : Encoding.UTF8.GetBytes(Str(a, "text") ?? "");
          Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(p)));
          string tmp = p + ".claude-tmp"; File.WriteAllBytes(tmp, data);
          if (File.Exists(p)) File.Replace(tmp, p, null); else File.Move(tmp, p);
          return R(Initia.D("ok", true, "bytes", data.Length));
        }
        case "list": {
          string p = Str(a, "path"); if (string.IsNullOrEmpty(p) || !Directory.Exists(p)) throw new Exception("no such folder: " + p);
          var items = new DirectoryInfo(p).GetFileSystemInfos().OrderBy(i => i.Name).Take(500).Select(i => (object)Initia.D(
            "name", i.Name, "dir", (i.Attributes & FileAttributes.Directory) != 0, "size", i is FileInfo ? ((FileInfo)i).Length : 0L,
            "modified", i.LastWriteTimeUtc.ToString("o"))).ToList();
          return R(items);
        }
        case "windows": return R(Windows());
        // Pocket Bard's accessibility tree (role, name, actions, states, value, bounds): the map to click by.
        case "pbtree": return R(OnUi(() => PocketBard.Tree(Bool(a, "place"))));
        // A Pocket Bard action as Lore does it ({action: read|place|switch|intensity|pause|play|scroll, ...}).
        case "pb": return R(OnUi(() => PocketBard.Job(a)));
        case "focus": return R(Focus(Str(a, "title") ?? ""));
      }
    }
    throw new Exception("unknown op " + op);
  }
  static Tuple<object, string> R(object r) { return Tuple.Create(r, (string)null); }

  // Seconds since the last keyboard or mouse input in this session (Remote Desktop input counts): Initia's idle stop for
  // the cloud box (initia src/lorebox.js) keeps the box on while someone is using it. -1 when Windows won't say.
  static Dictionary<string, object> IdleInfo() {
    var d = Initia.D("screen", ScreenSize(), "version", Initia.Version, "machine", Environment.MachineName);
    long idle = IdleSeconds();
    if (idle >= 0) d["idleSec"] = idle;
    return d;
  }
  static long IdleSeconds() {
    try {
      var li = new Native.LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(Native.LASTINPUTINFO)) };
      if (!Native.GetLastInputInfo(ref li)) return -1;
      return Math.Max(0, unchecked((uint)Environment.TickCount - li.dwTime) / 1000);
    } catch { return -1; }
  }
  static Dictionary<string, object> ScreenSize() { return Initia.D("width", Native.GetSystemMetrics(0), "height", Native.GetSystemMetrics(1)); }
  static string Foreground() { var sb = new StringBuilder(512); Native.GetWindowText(Native.GetForegroundWindow(), sb, sb.Capacity); return sb.ToString(); }

  static Tuple<object, string> Shot(double scale, long quality) {
    int w = Native.GetSystemMetrics(0), h = Native.GetSystemMetrics(1);
    if (w <= 0 || h <= 0) throw new Exception("no screen (is the desktop session locked or disconnected?)");
    using (var full = new Bitmap(w, h, PixelFormat.Format24bppRgb)) {
      using (var g = Graphics.FromImage(full)) g.CopyFromScreen(0, 0, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
      int iw = Math.Max(1, (int)Math.Round(w * scale)), ih = Math.Max(1, (int)Math.Round(h * scale));
      using (var small = new Bitmap(iw, ih, PixelFormat.Format24bppRgb)) {
        using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(full, 0, 0, iw, ih); }
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
        var ps = new EncoderParameters(1); ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        using (var ms = new MemoryStream()) {
          small.Save(ms, codec, ps);
          var cur = new Native.POINT(); Native.GetCursorPos(out cur);
          return Tuple.Create((object)Initia.D("width", w, "height", h, "scale", scale, "imgWidth", iw, "imgHeight", ih, "bytes", ms.Length,
            "cursor", Initia.D("x", cur.X, "y", cur.Y), "foreground", Foreground()), Convert.ToBase64String(ms.ToArray()));
        }
      }
    }
  }

  static Dictionary<string, object> Run(string cmd, int timeout, string cwd) {
    if (string.IsNullOrWhiteSpace(cmd)) throw new Exception("run needs cmd");
    string script = Path.Combine(Path.GetTempPath(), "claude-hands-" + Guid.NewGuid().ToString("N") + ".ps1");
    File.WriteAllText(script, cmd, new UTF8Encoding(true));
    try {
      var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script + "\"") {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        WorkingDirectory = !string.IsNullOrEmpty(cwd) && Directory.Exists(cwd) ? cwd : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
      var o = new StringBuilder(); var e = new StringBuilder();
      using (var p = new Process { StartInfo = psi }) {
        p.OutputDataReceived += (s, d) => { if (d.Data != null) lock (o) { o.AppendLine(d.Data); if (o.Length > TextMax * 4) o.Remove(0, o.Length - TextMax * 2); } };
        p.ErrorDataReceived += (s, d) => { if (d.Data != null) lock (e) { e.AppendLine(d.Data); if (e.Length > TextMax * 4) e.Remove(0, e.Length - TextMax * 2); } };
        p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
        bool done = p.WaitForExit(timeout * 1000);
        if (!done) { try { p.Kill(true); } catch { } }
        // Bounded: an app the script started (Spotify, Pocket Bard) inherits the output pipes and keeps them open, so the
        // no-argument WaitForExit (it waits for the pipes to close) never returned and the job stuck at "taken".
        else p.WaitForExit(3000);
        string so, se; lock (o) so = o.ToString(); lock (e) se = e.ToString();
        return Initia.D("exit", done ? p.ExitCode : -1, "timedOut", !done, "stdout", Tail(so, TextMax), "stderr", Tail(se, TextMax));
      }
    } finally { try { File.Delete(script); } catch { } }
  }

  static Dictionary<string, object> Read(string path, long tail) {
    if (string.IsNullOrEmpty(path) || !File.Exists(path)) throw new Exception("no such file: " + path);
    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
      long size = fs.Length, want = tail > 0 ? Math.Min(tail, ReadMax) : Math.Min(size, ReadMax);
      long start = tail > 0 ? Math.Max(0, size - want) : 0;
      fs.Seek(start, SeekOrigin.Begin);
      var buf = new byte[want]; int n = 0, k;
      while (n < want && (k = fs.Read(buf, n, (int)(want - n))) > 0) n += k;
      return Initia.D("text", Encoding.UTF8.GetString(buf, 0, n), "size", size, "from", start, "truncated", tail > 0 ? start > 0 : size > want);
    }
  }

  static List<object> Windows() {
    var list = new List<object>(); IntPtr fg = Native.GetForegroundWindow();
    Native.EnumWindows((h, l) => {
      if (!Native.IsWindowVisible(h)) return true;
      var sb = new StringBuilder(512); Native.GetWindowText(h, sb, sb.Capacity);
      if (sb.Length == 0) return true;
      Native.RECT r; Native.GetWindowRect(h, out r);
      uint pid; Native.GetWindowThreadProcessId(h, out pid);
      string proc = ""; try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { }
      list.Add(Initia.D("title", sb.ToString(), "process", proc, "pid", (long)pid, "foreground", h == fg, "minimized", Native.IsIconic(h),
        "rect", Initia.D("x", r.Left, "y", r.Top, "w", r.Right - r.Left, "h", r.Bottom - r.Top)));
      return list.Count < 200;
    }, IntPtr.Zero);
    return list;
  }

  static Dictionary<string, object> Focus(string part) {
    if (part == "") throw new Exception("focus needs title");
    IntPtr found = IntPtr.Zero; string title = null;
    Native.EnumWindows((h, l) => {
      if (!Native.IsWindowVisible(h) && !Native.IsIconic(h)) return true;
      var sb = new StringBuilder(512); Native.GetWindowText(h, sb, sb.Capacity);
      if (sb.ToString().IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) { found = h; title = sb.ToString(); return false; }
      return true;
    }, IntPtr.Zero);
    if (found == IntPtr.Zero) throw new Exception("no window title contains \"" + part + "\"");
    if (Native.IsIconic(found)) Native.ShowWindow(found, 9 /* SW_RESTORE */);
    // Windows lets a process take the foreground right after it sent input: a tap of Alt first.
    Key(0x12, true); Key(0x12, false);
    bool ok = Native.SetForegroundWindow(found);
    Thread.Sleep(150);
    return Initia.D("ok", ok && Native.GetForegroundWindow() == found, "title", title, "foreground", Foreground());
  }

  /* ---------------- input ---------------- */
  static void Mouse(string button, bool down) {
    uint f = button == "right" ? (down ? 0x0008u : 0x0010u) : button == "middle" ? (down ? 0x0020u : 0x0040u) : (down ? 0x0002u : 0x0004u);
    Send(MouseInput(f, 0));
  }
  static Native.INPUT MouseInput(uint flags, int data) {
    var i = new Native.INPUT { type = 0 }; i.u.mi = new Native.MOUSEINPUT { dwFlags = flags, mouseData = data }; return i;
  }
  static Native.INPUT Unicode(char c, bool down) {
    var i = new Native.INPUT { type = 1 }; i.u.ki = new Native.KEYBDINPUT { wScan = c, dwFlags = 0x0004 /* UNICODE */ | (down ? 0u : 0x0002u) }; return i;
  }
  static void Key(ushort vk, bool down) {
    var i = new Native.INPUT { type = 1 };
    uint ext = (vk >= 0x21 && vk <= 0x2E) || vk == 0x5B ? 0x0001u : 0u; // arrows, home/end, page keys, insert/delete, Win
    i.u.ki = new Native.KEYBDINPUT { wVk = vk, dwFlags = ext | (down ? 0u : 0x0002u) };
    Send(i);
  }
  static void Send(params Native.INPUT[] inputs) {
    uint n = Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Native.INPUT)));
    if (n != inputs.Length) throw new Exception("Windows refused the input (error " + Marshal.GetLastWin32Error() + "; is the session locked or a higher-rights window in front?)");
  }

  static readonly Dictionary<string, ushort> Names = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase) {
    { "ctrl", 0x11 }, { "control", 0x11 }, { "alt", 0x12 }, { "shift", 0x10 }, { "win", 0x5B }, { "enter", 0x0D }, { "return", 0x0D },
    { "tab", 0x09 }, { "esc", 0x1B }, { "escape", 0x1B }, { "space", 0x20 }, { "backspace", 0x08 }, { "delete", 0x2E }, { "del", 0x2E },
    { "insert", 0x2D }, { "home", 0x24 }, { "end", 0x23 }, { "pageup", 0x21 }, { "pagedown", 0x22 }, { "up", 0x26 }, { "down", 0x28 },
    { "left", 0x25 }, { "right", 0x27 }, { "printscreen", 0x2C }, { "apps", 0x5D }, { "menu", 0x5D },
  };
  public static ushort KeyCode(string name) {
    name = name.Trim();
    ushort v; if (Names.TryGetValue(name, out v)) return v;
    if (name.Length == 1) { char c = char.ToUpperInvariant(name[0]); if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return c; }
    if (name.Length >= 2 && (name[0] == 'f' || name[0] == 'F')) { int n; if (int.TryParse(name.Substring(1), out n) && n >= 1 && n <= 24) return (ushort)(0x70 + n - 1); }
    Keys k; if (Enum.TryParse(name, true, out k)) return (ushort)k;
    throw new Exception("unknown key \"" + name + "\"");
  }
  // "ctrl+shift+s": holds the first keys, taps the last, lets go in reverse.
  static string Press(string combo) {
    var parts = combo.Split('+').Select(p => p.Trim()).Where(p => p != "").ToList();
    if (parts.Count == 0) throw new Exception("key needs keys, e.g. \"ctrl+s\"");
    var codes = parts.Select(KeyCode).ToList();
    for (int i = 0; i < codes.Count; i++) { Key(codes[i], true); Thread.Sleep(20); }
    for (int i = codes.Count - 1; i >= 0; i--) { Key(codes[i], false); Thread.Sleep(20); }
    return string.Join("+", parts);
  }

  /* ---------------- the loop ---------------- */
  static int running;
  public static void Start(Func<Initia> initia) {
    if (Interlocked.Exchange(ref running, 1) == 1) return;
    var t = new Thread(() => Loop(initia)) { IsBackground = true, Name = "Claude's hands" };
    t.SetApartmentState(ApartmentState.STA);
    t.Start();
  }
  static void Loop(Func<Initia> getInitia) {
    int fails = 0;
    while (true) {
      try {
        var ini = On ? getInitia() : null;
        if (ini == null) { Thread.Sleep(5000); continue; }
        var r = ini.HandsNext(Initia.D("ops", Ops.ToList<object>(), "info", IdleInfo())).Result;
        fails = 0;
        var job = r.ContainsKey("job") ? r["job"] as Dictionary<string, object> : null;
        if (job == null) { Thread.Sleep(2500); continue; }
        string id = Initia.S(job, "id"), op = Initia.S(job, "op");
        var args = job.ContainsKey("args") ? job["args"] as Dictionary<string, object> : null;
        BardApp.Log("Claude's hands: " + op + (op == "run" ? " (" + (Str(args, "cmd") ?? "").Split('\n')[0].Trim() + ")" : op == "click" ? " at " + Num(args, "x", 0) + "," + Num(args, "y", 0) : ""));
        Dictionary<string, object> done;
        try {
          var res = Do(op, args ?? new Dictionary<string, object>());
          done = Initia.D("id", id, "ok", true, "result", res.Item1);
          if (res.Item2 != null) done["image"] = res.Item2;
        } catch (Exception e) {
          done = Initia.D("id", id, "ok", false, "error", e.Message);
          BardApp.Log("Claude's hands: " + op + " failed: " + e.Message);
        }
        ini.HandsDone(done).Wait();
        if (op == "restart" && RestartLore != null && done.ContainsKey("ok") && (bool)done["ok"]) { BardApp.Log("Claude's hands: restarting Lore Desktop."); RestartLore(); return; }
      } catch (Exception e) {
        fails++;
        if (fails == 1 || fails % 20 == 0) BardApp.Log("Claude's hands: can't reach Initia (" + (e.InnerException ?? e).Message + ")");
        Thread.Sleep(Math.Min(30000, 3000 * fails));
      }
    }
  }
}

// Per-monitor DPI for the hands thread, so screenshots and clicks use real pixels.
sealed class HandsDpi : IDisposable {
  readonly IntPtr old; readonly bool ok;
  public HandsDpi() { try { old = Hands.Native.SetThreadDpiAwarenessContext(new IntPtr(-4)); ok = old != IntPtr.Zero; } catch { ok = false; } }
  public void Dispose() { if (ok) try { Hands.Native.SetThreadDpiAwarenessContext(old); } catch { } }
}

public static partial class Hands {
  public static class Native {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)] public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; [FieldOffset(0)] public HARDWAREINPUT hi; }
    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public int mouseData; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct HARDWAREINPUT { public uint uMsg; public ushort wParamL, wParamH; }
  }
}

partial class BardApp {
  // Settings > "Let Claude drive this computer": only for the cloud test box.
  void AddHandsMenu(ToolStripDropDown sm) {
    var item = new ToolStripMenuItem("Let Claude drive this computer (test box only)") { Checked = Hands.On,
      ToolTipText = "Claude can see the screen, click, type and run commands here, for testing the Codex. Never on your own PC." };
    item.Click += delegate {
      if (!Hands.On) {
        var a = MessageBox.Show("Let Claude drive this computer?\n\nClaude will be able to see this screen, click, type, read and write files and run " +
          "PowerShell as you, whenever this computer is on.\n\nOnly turn this on for the cloud test computer, never on your own PC.",
          Brand.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (a != DialogResult.Yes) return;
      }
      Hands.On = !Hands.On; item.Checked = Hands.On;
      Log(Hands.On ? "Claude's hands: on (Claude can drive this computer)." : "Claude's hands: off.");
    };
    sm.Items.Add(item);
    // Before Lore has begun (setup not finished, e.g. Pocket Bard's bridge not found yet), the hands still work
    // from the saved pairing key, so Claude can finish the setup itself.
    var ui = System.Threading.SynchronizationContext.Current;
    Hands.Ui = ui;
    Hands.RestartLore = () => { if (ui != null) ui.Post(_ => Restart(), null); else Restart(); };
    Initia own = null; string ownKey = null;
    Hands.Start(() => {
      if (initia != null) return initia;
      var s = Setup.Load(); var k = Setup.Unprotect(s.deviceKey);
      if (k == null) return null;
      if (own == null || k != ownKey) { own = new Initia(s.url, k); ownKey = k; }
      return own;
    });
  }
}
