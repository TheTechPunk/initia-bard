// Lore's face on the PC (Lore desktop app, workstream W5): the windows. Face.cs has the behaviour.
//
// Each window is a WinForms Form holding a WebView2 that shows one of Initia's pages under /bard/desktop/ (initia
// public/desktop/). The pages come from Initia, so the face can change without a new Initia Bard. Bard adds its device
// key to every request those pages make to /bard/*; nothing else may load in them, and links open in the browser.
//
//   face   48 px, borderless, always on top, never takes the keyboard. The window is exactly the size of what's
//          showing (the page reports its shapes) and clipped to them, so the rest of the screen stays click-through.
//   quick  the Ctrl+Space bar: borderless, on top, takes the keyboard and hands it back on Enter or Esc.
//   chat   a normal window (dark title bar), hidden rather than closed.
// All three are hidden from screen capture (SetWindowDisplayAffinity, Windows 10 2004+) and are per-monitor DPI
// aware, so the face is sharp at 125-200 % even though the rest of Initia Bard is not.
//
// WebView2: the SDK's two .NET DLLs and WebView2Loader.dll are embedded in the exe (build.cmd fetches the NuGet
// package) and written to %LOCALAPPDATA%\InitiaBard\wv2\<build>\ on first use. The WebView2 Runtime itself ships with
// Windows 10 and 11. Its profile lives in %LOCALAPPDATA%\InitiaBard\face-profile.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

// No WebView2 types in here: this runs before the WebView2 assemblies can be found.
public static class WebView2Setup {
  public const string SdkVersion = "1.0.2903.40";
  static string dir; static bool hooked;
  public static string Dir { get { return dir; } }
#if LORE_DESKTOP
  // .NET 8: the managed WebView2 DLLs come from NuGet inside the single file; only the native loader is written out.
  static readonly string[] Files = { "WebView2Loader.dll" };
#else
  static readonly string[] Files = { "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll", "WebView2Loader.dll" };
#endif

  // Writes the embedded DLLs (once per build) and lets .NET find them. Returns null, or why it couldn't.
  public static string Prepare() {
    try {
      if (dir == null) {
        string d = Path.Combine(Setup.Home, "wv2", SdkVersion + "-" + BuildInfo.Build);
        Directory.CreateDirectory(d);
        var asm = Assembly.GetExecutingAssembly();
        foreach (var f in Files) {
          string target = Path.Combine(d, f);
          using (var s = asm.GetManifestResourceStream("wv2." + f)) {
            if (s == null) return "this build of Initia Bard has no WebView2 files";
            if (File.Exists(target) && new FileInfo(target).Length == s.Length) continue;
            string tmp = target + ".tmp";
            using (var o = File.Create(tmp)) s.CopyTo(o);
            if (File.Exists(target)) File.Delete(target);
            File.Move(tmp, target);
          }
        }
        dir = d;
      }
      if (!hooked && !Brand.IsLore) {
        hooked = true;
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
          var name = new AssemblyName(e.Name).Name;
          if (dir == null || !name.StartsWith("Microsoft.Web.WebView2", StringComparison.OrdinalIgnoreCase)) return null;
          string p = Path.Combine(dir, name + ".dll");
          return File.Exists(p) ? Assembly.LoadFrom(p) : null;
        };
      }
      return null;
    } catch (Exception e) { return e.Message; }
  }
}

static class Native {
  [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
  [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
  [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);
  [DllImport("user32.dll")] public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
  [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
  [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT p, uint flags);
  [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO info);
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
  [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
  [DllImport("gdi32.dll")] public static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);
  [DllImport("gdi32.dll")] public static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
  [DllImport("gdi32.dll")] public static extern int CombineRgn(IntPtr dest, IntPtr a, IntPtr b, int mode);
  [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
  [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hWnd, int attr, ref int value, int size);
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
  [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
  public static readonly IntPtr TOPMOST = new IntPtr(-1), NOTOPMOST = new IntPtr(-2);
  public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
  public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
  public const int WM_HOTKEY = 0x0312, RGN_OR = 2;
  public const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_NOREPEAT = 0x4000;
  public static uint ProcessOf(IntPtr h) { uint pid; GetWindowThreadProcessId(h, out pid); return pid; }
  public static Rectangle WorkArea(Point near) {
    using (new DpiScope()) {
      var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
      var m = MonitorFromPoint(new POINT { X = near.X, Y = near.Y }, 2 /* nearest */);
      if (m != IntPtr.Zero && GetMonitorInfo(m, ref mi)) return Rectangle.FromLTRB(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
    }
    return Screen.PrimaryScreen.WorkingArea;
  }
  public static Point Cursor() { POINT p; using (new DpiScope()) GetCursorPos(out p); return new Point(p.X, p.Y); }
}

// Per-monitor DPI v2 for this thread while it lives (Windows 10 1703+; earlier Windows: no change).
sealed class DpiScope : IDisposable {
  readonly IntPtr old; readonly bool ok;
  public DpiScope() { try { old = Native.SetThreadDpiAwarenessContext(new IntPtr(-4)); ok = old != IntPtr.Zero; } catch { ok = false; } }
  public void Dispose() { if (ok) try { Native.SetThreadDpiAwarenessContext(old); } catch { } }
}

// Global hotkeys (RegisterHotKey: no keyboard hook, which antivirus dislikes).
sealed class Hotkeys : NativeWindow, IDisposable {
  readonly Dictionary<int, Action> map = new Dictionary<int, Action>();
  public Hotkeys() { CreateHandle(new CreateParams()); }
  public bool Add(int id, uint mods, Keys key, Action run) {
    Native.UnregisterHotKey(Handle, id);
    if (!Native.RegisterHotKey(Handle, id, mods | Native.MOD_NOREPEAT, (uint)key)) return false;
    map[id] = run; return true;
  }
  public void Clear() { foreach (var id in map.Keys.ToList()) Native.UnregisterHotKey(Handle, id); map.Clear(); }
  protected override void WndProc(ref System.Windows.Forms.Message m) {
    Action a;
    if (m.Msg == Native.WM_HOTKEY && map.TryGetValue(m.WParam.ToInt32(), out a)) { try { a(); } catch (Exception e) { BardApp.Log("Hotkey: " + e.Message); } return; }
    base.WndProc(ref m);
  }
  public void Dispose() { Clear(); DestroyHandle(); }
}

public enum FaceKind { Face, Quick, Chat }
// One shape the face page keeps clickable: offsets from the window's bottom-right corner, size, corner radius (CSS px).
public struct FaceShape { public float X, Y, W, H, R; }

public class FaceWindow : Form {
  public readonly FaceKind Kind;
  readonly string url, key, origin;
  readonly WebView2 web = new WebView2();
  bool loaded, pageReady;
  readonly List<string> queue = new List<string>();
  public event Action<FaceWindow, Dictionary<string, object>> Message;
  public bool Quitting;
  public bool PageReady { get { return pageReady; } }
  public int Crashes; // WebView2 process failures (each one reloads the page)
  static Task<CoreWebView2Environment> env;
  static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };

  public FaceWindow(FaceKind kind, string baseUrl, string deviceKey, string page) {
    Kind = kind; key = deviceKey; origin = baseUrl.TrimEnd('/'); url = origin + "/bard/desktop/" + page;
    Text = "Lore";
    StartPosition = FormStartPosition.Manual;
    AutoScaleMode = AutoScaleMode.None;
    ShowInTaskbar = false;
    BackColor = Color.FromArgb(9, 17, 13);
    if (kind == FaceKind.Chat) {
      // No Windows title bar (Director, 2026-12-03): the page draws Lore's own (drag, pin, minimize, close). A thin
      // frame round the page stays ours so the edges still resize the window (WndProc's hit test).
      FormBorderStyle = FormBorderStyle.None; MinimumSize = new Size(320, 360); Size = new Size(440, 640);
      Padding = new Padding(ResizeEdge);
      try { Icon = Icon.ExtractAssociatedIcon(Brand.ExePath); } catch { }
    } else {
      FormBorderStyle = FormBorderStyle.None; TopMost = true;
      Size = kind == FaceKind.Face ? new Size(56, 56) : new Size(560, 56);
    }
    web.Dock = DockStyle.Fill;
    web.DefaultBackgroundColor = kind == FaceKind.Face ? Color.Transparent : Color.FromArgb(7, 16, 11);
    Controls.Add(web);
  }

  // Face and quick bar never show in Alt+Tab; the face never takes the keyboard.
  protected override CreateParams CreateParams {
    get {
      var cp = base.CreateParams;
      if (Kind != FaceKind.Chat) cp.ExStyle |= 0x80 /* TOOLWINDOW */ | 0x8 /* TOPMOST */;
      if (Kind == FaceKind.Face) cp.ExStyle |= 0x08000000 /* NOACTIVATE */;
      return cp;
    }
  }
  protected override bool ShowWithoutActivation { get { return Kind == FaceKind.Face; } }

  // ---- the chat window without a Windows title bar ----
  const int ResizeEdge = 4;
  [DllImport("user32.dll")] static extern bool ReleaseCapture();
  [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
  // The page's title bar was pressed: hand Windows the drag, exactly as if the title bar were its own.
  public void DragMove() {
    if (Kind != FaceKind.Chat || !IsHandleCreated) return;
    ReleaseCapture(); SendMessage(Handle, 0xA1 /* WM_NCLBUTTONDOWN */, (IntPtr)2 /* HTCAPTION */, IntPtr.Zero);
  }
  protected override void WndProc(ref System.Windows.Forms.Message m) {
    if (Kind == FaceKind.Chat && m.Msg == 0x84 /* WM_NCHITTEST */) {
      base.WndProc(ref m);
      long lp = m.LParam.ToInt64();
      var p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
      int e = (int)Math.Ceiling(ResizeEdge * DpiScale) + 2;
      bool l = p.X < e, r = p.X >= ClientSize.Width - e, t = p.Y < e, b = p.Y >= ClientSize.Height - e;
      int hit = t && l ? 13 : t && r ? 14 : b && l ? 16 : b && r ? 17 : l ? 10 : r ? 11 : t ? 12 : b ? 15 : 0;
      if (hit != 0) m.Result = (IntPtr)hit;
      return;
    }
    base.WndProc(ref m);
  }

  protected override void OnHandleCreated(EventArgs e) {
    base.OnHandleCreated(e);
    try { Native.SetWindowDisplayAffinity(Handle, Native.WDA_EXCLUDEFROMCAPTURE); } catch { }
    if (Kind == FaceKind.Chat) {
      int on = 1; try { Native.DwmSetWindowAttribute(Handle, 20 /* immersive dark mode */, ref on, 4); } catch { }
      // Windows 11: rounded corners and a thin Lore-green outline on the borderless window (ignored on Windows 10).
      int round = 2; try { Native.DwmSetWindowAttribute(Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, 4); } catch { }
      int border = 0x00375A2A; /* #2a5a37 as COLORREF */ try { Native.DwmSetWindowAttribute(Handle, 34 /* DWMWA_BORDER_COLOR */, ref border, 4); } catch { }
    }
  }
  protected override void OnFormClosing(FormClosingEventArgs e) {
    if (!Quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
    base.OnFormClosing(e);
  }

  public float DpiScale { get { try { return IsHandleCreated ? Native.GetDpiForWindow(Handle) / 96f : 1f; } catch { return 1f; } } }

  // Creates the window per-monitor aware and starts the page. Call once, on the UI thread.
  public async Task Start(string userData) {
    using (new DpiScope()) { CreateHandle(); web.CreateControl(); }
    if (env == null) {
      CoreWebView2Environment.SetLoaderDllFolderPath(WebView2Setup.Dir);
      env = CoreWebView2Environment.CreateAsync(null, userData, new CoreWebView2EnvironmentOptions());
    }
    await web.EnsureCoreWebView2Async(await env);
    var core = web.CoreWebView2;
    var s = core.Settings;
    s.AreDefaultContextMenusEnabled = false; s.AreDevToolsEnabled = false; s.IsStatusBarEnabled = false;
    s.IsZoomControlEnabled = false; s.AreBrowserAcceleratorKeysEnabled = false; s.IsPasswordAutosaveEnabled = false; s.IsGeneralAutofillEnabled = false;
    // The device key goes only to Initia's /bard/ routes.
    core.AddWebResourceRequestedFilter(origin + "/bard/*", CoreWebView2WebResourceContext.All);
    core.WebResourceRequested += (o, a) => { try { if (a.Request.Uri.StartsWith(origin + "/bard/", StringComparison.Ordinal)) a.Request.Headers.SetHeader("Authorization", "Bearer " + key); } catch { } };
    core.NavigationStarting += (o, a) => {
      if (a.Uri.StartsWith(origin + "/bard/desktop/", StringComparison.Ordinal)) return;
      a.Cancel = true; OpenOutside(a.Uri);
    };
    core.NewWindowRequested += (o, a) => { a.Handled = true; OpenOutside(a.Uri); };
    core.WebMessageReceived += (o, a) => {
      Dictionary<string, object> m = null;
      try { m = Json.Deserialize<Dictionary<string, object>>(a.WebMessageAsJson); } catch { }
      if (m == null) return;
      if (Initia.S(m, "t") == "ready") { pageReady = true; Flush(); }
      var h = Message; if (h != null) h(this, m);
    };
    core.NavigationCompleted += (o, a) => { if (!a.IsSuccess) BardApp.Log("Lore's face: the " + Kind + " page didn't load (" + a.WebErrorStatus + ")."); };
    core.ProcessFailed += (o, a) => { Crashes++; BardApp.Log("Lore's face: WebView2 " + a.ProcessFailedKind + "; reloading."); pageReady = false; var t = new Timer { Interval = 2000 }; t.Tick += delegate { t.Stop(); t.Dispose(); try { web.CoreWebView2.Reload(); } catch { } }; t.Start(); };
    loaded = true;
    core.Navigate(url);
  }
  public void Reload() { if (loaded) { pageReady = false; web.CoreWebView2.Navigate(url); } }

  static void OpenOutside(string uri) {
    if (uri != null && uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) try { System.Diagnostics.Process.Start(uri); } catch { }
  }

  // Sends a message to the page (held until the page says it's ready).
  public void Post(object msg) {
    string json = Json.Serialize(msg);
    if (!pageReady) { if (queue.Count < 20) queue.Add(json); return; }
    try { web.CoreWebView2.PostWebMessageAsJson(json); } catch { }
  }
  void Flush() { foreach (var j in queue) try { web.CoreWebView2.PostWebMessageAsJson(j); } catch { } queue.Clear(); }
  public void FocusPage() { try { web.Focus(); } catch { } }

  // Physical-pixel placement (per-monitor aware), keeping the window on top unless it's the chat.
  public void Place(Rectangle r, bool show) {
    using (new DpiScope())
      Native.SetWindowPos(Handle, Kind == FaceKind.Chat && !TopMost ? IntPtr.Zero : Native.TOPMOST, r.X, r.Y, r.Width, r.Height,
        Native.SWP_NOACTIVATE | (show ? Native.SWP_SHOWWINDOW : 0) | (Kind == FaceKind.Chat && !TopMost ? Native.SWP_NOZORDER : 0));
  }
  // Clip the window to a rounded rectangle (the quick bar's CSS border-radius), so its corners show the desktop rather
  // than dark squares. radius in physical px.
  public void RoundCorners(int width, int height, int radius) {
    int d = Math.Max(0, 2 * radius);
    IntPtr rgn = d > 0 ? Native.CreateRoundRectRgn(0, 0, width + 1, height + 1, d, d) : Native.CreateRectRgn(0, 0, width, height);
    using (new DpiScope()) Native.SetWindowRgn(Handle, rgn, true); // the system owns the region now
  }
  public Rectangle ScreenRect() { Native.RECT r; using (new DpiScope()) Native.GetWindowRect(Handle, out r); return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom); }
  public void KeepOnTop() { if (Visible && Kind != FaceKind.Chat) using (new DpiScope()) Native.SetWindowPos(Handle, Native.TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); }

  // The face: size the window to the page's shapes and clip it to them. Each shape: offsets from the window's
  // bottom-right corner, size and corner radius, in CSS px.
  // allowEmpty: Bard draws the face itself (FaceGlyph.cs), so with no pill or card this window shows nothing at all.
  public Rectangle Shape(List<FaceShape> rects, Point anchor, out IntPtr region, float pageScale = 0, bool allowEmpty = false) {
    float s = pageScale > 0 ? pageScale : DpiScale;
    if (rects.Count == 0 && allowEmpty) { region = Native.CreateRectRgn(0, 0, 0, 0); return new Rectangle(anchor.X - 1, anchor.Y - 1, 1, 1); }
    if (rects.Count == 0) rects.Add(new FaceShape { X = 4, Y = 4, W = 48, H = 48, R = 24 });
    int W = (int)Math.Ceiling(rects.Max(r => r.X + r.W) * s), H = (int)Math.Ceiling(rects.Max(r => r.Y + r.H) * s);
    region = Native.CreateRectRgn(0, 0, 0, 0);
    foreach (var r in rects) {
      int left = (int)Math.Floor(W - (r.X + r.W) * s), top = (int)Math.Floor(H - (r.Y + r.H) * s);
      int right = (int)Math.Ceiling(W - r.X * s), bottom = (int)Math.Ceiling(H - r.Y * s);
      int d = Math.Max(0, (int)Math.Round(2 * Math.Min(r.R, Math.Min(r.W, r.H) / 2) * s));
      var part = d > 0 ? Native.CreateRoundRectRgn(left, top, right + 1, bottom + 1, d, d) : Native.CreateRectRgn(left, top, right, bottom);
      Native.CombineRgn(region, region, part, Native.RGN_OR);
      Native.DeleteObject(part);
    }
    return new Rectangle(anchor.X - W, anchor.Y - H, W, H);
  }
  public void ApplyShape(Rectangle bounds, IntPtr region) {
    using (new DpiScope()) {
      Native.SetWindowPos(Handle, Native.TOPMOST, bounds.X, bounds.Y, bounds.Width, bounds.Height, Native.SWP_NOACTIVATE);
      Native.SetWindowRgn(Handle, region, true); // the system owns the region now
    }
  }
}
