// Lore Desktop's start-up splash: Lore powering on like an old monitor while the modules come up.
//   1. CRT power-on: a bright line opens into the screen.
//   2. Booting: the green d20 spins (eyes shut) with a light running round its rim; a facet lights per module that reports in.
//   3. Ready: the spin settles facing front, eyes open, the waveform mouth moves, the glow breathes; "Ready, sir." Then it fades.
// One console line per module ("> Pocket Bard ...... ok"). Closes after Done(), or on its own after 15 s.
// Drawn with GDI+ on its own thread (no WebView2), so it shows at once and keeps moving while the UI thread is busy
// starting the bridge. Everything is a no-op in the Initia Bard build. Thread-safe: call from anywhere.
// Module names match Supervisor (Crew B): pb, ears, face, api, mic; plus "initia" (first good poll).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

public static class Splash {
  internal class Row { public string name, label; public int state; public DateTime at; } // state: 0 pending, 1 ok, 2 fault, 3 late
  static readonly object gate = new object();
  internal static readonly List<Row> rows = new List<Row>();
  internal static bool done; internal static string finalLine; internal static DateTime doneAt;
  static SplashForm form; static bool shown;
  public const int TimeoutSeconds = 15;
  internal static Func<DateTime> Clock = delegate { return DateTime.Now; }; // the CI demo swaps in a simulated clock

  static string Label(string name) {
    switch (name) {
      case "pb": return "Pocket Bard";
      case "ears": return "ears";
      case "face": return "face";
      case "api": return "local link";
      case "mic": return "mic";
      case "initia": return "Initia";
      default: return name;
    }
  }

  // Shows the splash (Lore build only). Call after Application.SetCompatibleTextRenderingDefault.
  public static void Show() {
    if (!Brand.IsLore) return;
    lock (gate) { if (shown) return; shown = true; }
    var t = new Thread(delegate () {
      try {
        var f = new SplashForm();
        lock (gate) form = f;
        Application.Run(f);
      } catch (Exception e) { BardApp.Log("Splash: " + e.Message); }
      finally { lock (gate) form = null; }
    });
    t.IsBackground = true; t.Name = "Lore splash";
    t.SetApartmentState(ApartmentState.STA);
    t.Start();
  }

  // A module the splash should wait for (adds a pending line).
  public static void Expect(string module) {
    if (!Brand.IsLore) return;
    lock (gate) { if (!done && Find(module) == null) rows.Add(new Row { name = module, label = Label(module) }); }
  }
  public static void Step(string module) { Step(module, true); }
  // A module came up (ok) or failed (it keeps retrying; the splash only reports it). Unknown names add a line.
  public static void Step(string module, bool ok) {
    if (!Brand.IsLore) return;
    lock (gate) {
      if (done) return;
      var r = Find(module);
      if (r == null) { r = new Row { name = module, label = Label(module) }; rows.Add(r); }
      if (r.state == 1) return; // already up: a later blip is Supervisor's business, not the splash's
      r.state = ok ? 1 : 2; r.at = Clock();
      if (rows.TrueForAll(x => x.state != 0)) Finish(null);
    }
  }
  public static void Done() { Done(null); }
  // Everything that's coming has come (or never will): settle, say the last line, fade.
  public static void Done(string line) {
    if (!Brand.IsLore) return;
    lock (gate) { if (!done) Finish(line); }
  }
  // Called under the lock.
  internal static void Finish(string line) {
    done = true; doneAt = Clock();
    bool fault = false, late = false;
    foreach (var r in rows) { if (r.state == 0) { r.state = 3; late = true; } if (r.state == 2) fault = true; }
    finalLine = line ?? (fault ? "Operational, sir. Mostly." : late ? "Proceeding without them, sir." : "Ready, sir.");
  }
  // About box › "Replay start-up": the same splash again, modules reporting in on a timer (nothing restarts).
  public static void Replay() {
    if (!Brand.IsLore) return;
    lock (gate) { if (form != null) return; rows.Clear(); done = false; finalLine = null; shown = false; }
    Show();
    var t = new Thread(delegate () {
      foreach (var n in DemoModules) { Expect(n); }
      for (int i = 0; i < DemoModules.Length; i++) { Thread.Sleep(i == 0 ? 900 : 420); Step(DemoModules[i], true); }
    });
    t.IsBackground = true; t.Start();
  }
  static readonly string[] DemoModules = { "initia", "pb", "ears", "api", "face", "mic" };

  // Build check (release.yml): renders the splash off screen on a simulated clock and saves frames
  // (frame-000.png ... at 25 fps) so a person can see it without running Lore. Returns 0 when it drew.
  public static int Demo(string dir) {
    Directory.CreateDirectory(dir);
    var t0 = new DateTime(2026, 1, 1); double now = 0;
    Clock = delegate { return t0.AddSeconds(now); };
    lock (gate) { rows.Clear(); done = false; finalLine = null; }
    double[] at = { 0.9, 1.3, 1.8, 2.2, 2.7, 3.1 };
    int frame = 0, next = 0;
    using (var f = new SplashForm { demo = true })
      for (; now <= 5.4; now += 0.04, frame++) {
        if (now >= 0.6 && rows.Count == 0) foreach (var n in DemoModules) Expect(n);
        while (next < at.Length && now >= at[next]) { Step(DemoModules[next], true); next++; }
        f.Advance();
        using (var bmp = new Bitmap(SplashForm.LogicalSize.Width, SplashForm.LogicalSize.Height))
        using (var g = Graphics.FromImage(bmp)) { f.Render(g); bmp.Save(Path.Combine(dir, "frame-" + frame.ToString("000") + ".png"), System.Drawing.Imaging.ImageFormat.Png); }
      }
    Clock = delegate { return DateTime.Now; };
    return frame > 0 ? 0 : 1;
  }

  static Row Find(string name) { foreach (var r in rows) if (r.name == name) return r; return null; }

  // A copy for drawing, so the paint never holds the lock for long.
  internal static List<Row> Snapshot(out bool isDone, out string line, out DateTime at) {
    lock (gate) {
      isDone = done; line = finalLine; at = doneAt;
      var copy = new List<Row>();
      foreach (var r in rows) copy.Add(new Row { name = r.name, label = r.label, state = r.state, at = r.at });
      return copy;
    }
  }
}

class SplashForm : Form {
  const int W = 420, H = 360;           // logical size (96 dpi); scaled by the monitor's DPI
  internal static readonly Size LogicalSize = new Size(W, H);
  const float LogoX = 210, LogoY = 112, LogoScale = 2.7f;
  static readonly Color Line = Color.FromArgb(0x4d, 0xff, 0x7c), Eye = Color.FromArgb(0xb8, 0xff, 0xc9),
    Dim = Color.FromArgb(0x1d, 0x6b, 0x35), Amber = Color.FromArgb(0xff, 0xb3, 0x47), Bg0 = Color.FromArgb(0x0f, 0x3a, 0x1c), Bg1 = Color.FromArgb(0x03, 0x0a, 0x05);
  static readonly PointF[] Hex = P(32, 5.5f, 55, 18.75f, 55, 45.25f, 32, 58.5f, 9, 45.25f, 9, 18.75f);
  // The ten facets of lore-final.svg, lit one by one as modules report in.
  static readonly PointF[][] Facets = {
    P(32, 14, 12.5f, 45.5f, 51.5f, 45.5f), P(32, 5.5f, 9, 18.75f, 32, 14), P(32, 5.5f, 32, 14, 55, 18.75f), P(9, 18.75f, 32, 14, 12.5f, 45.5f),
    P(55, 18.75f, 51.5f, 45.5f, 32, 14), P(12.5f, 45.5f, 51.5f, 45.5f, 32, 58.5f), P(9, 18.75f, 12.5f, 45.5f, 9, 45.25f),
    P(55, 18.75f, 55, 45.25f, 51.5f, 45.5f), P(9, 45.25f, 12.5f, 45.5f, 32, 58.5f), P(55, 45.25f, 32, 58.5f, 51.5f, 45.5f) };
  readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
  readonly DateTime start = Splash.Clock();
  readonly Font mono, title;
  float k = 1, spin; double lastT; bool closing;
  internal bool demo; // CI frames: no timers, no fading, no closing

  public SplashForm() {
    FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.CenterScreen;
    ShowInTaskbar = false; TopMost = true; BackColor = Bg1; Text = Brand.Name;
    SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    mono = new Font("Consolas", 10f, FontStyle.Regular, GraphicsUnit.Pixel); // pixels in 96-dpi units; OnPaint scales everything by the DPI
    title = new Font("Consolas", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
    ClientSize = new Size(W, H);
    tick.Interval = 16; tick.Tick += delegate { Advance(); Invalidate(); };
    try { Icon = BardApp.BardIcon("lore-ready", new Size(32, 32)); } catch { }
  }
  protected override bool ShowWithoutActivation { get { return true; } } // never steals focus from a game in progress
  protected override CreateParams CreateParams { get { var c = base.CreateParams; c.ExStyle |= 0x80; return c; } } // WS_EX_TOOLWINDOW: no Alt+Tab

  protected override void OnHandleCreated(EventArgs e) {
    base.OnHandleCreated(e);
    if (demo) return;
    try { k = DeviceDpi / 96f; } catch { k = 1; }
    if (k < 1) k = 1;
    ClientSize = new Size((int)(W * k), (int)(H * k));
    var wa = Screen.PrimaryScreen.WorkingArea;
    Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
    try { int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { } // Windows 11 rounded corners
    tick.Start();
  }

  // Spin while booting (eases to rest facing front every turn, so it reads as a swirl, not a blur); settles when done.
  internal void Advance() {
    bool isDone; string line; DateTime at;
    Splash.Snapshot(out isDone, out line, out at);
    double t = (Splash.Clock() - start).TotalSeconds, dt = Math.Min(0.1, t - lastT); lastT = t;
    if (!isDone && t > Splash.TimeoutSeconds) { Splash.Done(); return; }
    if (!isDone) spin += (float)(dt / 1.5);
    else if (spin % 1f > 0.001f) { float next = spin + (float)(dt / 0.9); spin = Math.Floor(next) > Math.Floor(spin) ? (float)Math.Floor(next) : next; }
    if (isDone && !closing && !demo) {
      double since = (Splash.Clock() - at).TotalSeconds;
      if (since > 1.6) Opacity = Math.Max(0, 1 - (since - 1.6) / 0.45);
      if (since > 2.1) { closing = true; tick.Stop(); Close(); }
    }
  }

  protected override void OnPaint(PaintEventArgs e) { Render(e.Graphics); }
  internal void Render(Graphics g) {
    g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    g.ScaleTransform(k, k);
    bool isDone; string line; DateTime at;
    var rows = Splash.Snapshot(out isDone, out line, out at);
    double t = (Splash.Clock() - start).TotalSeconds, since = isDone ? (Splash.Clock() - at).TotalSeconds : 0;

    // CRT background, then the power-on: a line that widens (0-0.25 s) and opens into the screen (0.25-0.55 s).
    using (var path = new GraphicsPath()) {
      path.AddEllipse(-W * 0.3f, -H * 0.35f, W * 1.6f, H * 1.6f);
      using (var b = new PathGradientBrush(path) { CenterColor = Bg0, SurroundColors = new[] { Bg1 }, CenterPoint = new PointF(W / 2f, H * 0.33f) }) g.FillRectangle(b, 0, 0, W, H);
    }
    float open = (float)Clamp((t - 0.25) / 0.3);
    if (open < 1) {
      float lw = (float)(W * Ease(Clamp(t / 0.25))), lh = Math.Max(2f, H * open);
      g.SetClip(new RectangleF((W - lw) / 2, (H - lh) / 2, lw, lh));
    }

    // Lore's face.
    float sx = (float)Math.Cos(spin * 2 * Math.PI); // 3D spin about the vertical axis
    if (Math.Abs(sx) < 0.04f) sx = sx < 0 ? -0.04f : 0.04f;
    double breathe = isDone ? 0.5 + 0.5 * Math.Sin(since * 2 * Math.PI / 2.5) : 0.3;
    var st = g.Save();
    g.TranslateTransform(LogoX, LogoY); g.ScaleTransform(LogoScale * sx, LogoScale); g.TranslateTransform(-32, -32);
    using (var tile = Rounded(0, 0, 64, 64, 14)) {
      using (var b = new SolidBrush(Color.FromArgb(150, 3, 10, 5))) g.FillPath(b, tile);
      using (var p = new Pen(Color.FromArgb(60, Line), 0.6f)) g.DrawPath(p, tile);
    }
    using (var b = new SolidBrush(Color.FromArgb(140, 0x0a, 0x24, 0x12))) g.FillPolygon(b, Hex);
    int lit = isDone ? Facets.Length : rows.Count == 0 ? 0 : (int)Math.Round(Facets.Length * Count(rows) / (double)Math.Max(rows.Count, 1));
    for (int i = 0; i < Facets.Length; i++) Glow(g, Facets[i], i < lit ? Line : Dim, 1.7f, i < lit ? 0.75 + 0.25 * breathe : 0.35);
    Glow(g, Hex, Line, 2.6f, 0.7 + 0.3 * breathe);
    if (!isDone) Comet(g, t);
    Features(g, isDone, since, t);
    g.Restore(st);

    // Title and the console.
    float y = 205;
    using (var b = new SolidBrush(Color.FromArgb(210, Eye))) Center(g, "L O R E   D E S K T O P   2 . 0", title, b, y);
    y += 28;
    using (var dim = new SolidBrush(Color.FromArgb(150, Line))) using (var ok = new SolidBrush(Eye)) using (var bad = new SolidBrush(Amber)) {
      int shown = Math.Min(rows.Count, 6);
      for (int i = rows.Count - shown; i < rows.Count; i++) {
        var r = rows[i];
        string status = r.state == 1 ? "ok" : r.state == 2 ? "FAULT" : r.state == 3 ? "late" : new string('.', 1 + (int)(t * 3) % 3);
        string left = "> " + r.label + " ";
        g.DrawString(left + new string('.', Math.Max(2, 30 - left.Length - 5)), mono, dim, 70, y);
        g.DrawString(status, mono, r.state == 1 ? ok : r.state == 0 ? dim : bad, 300, y);
        y += 16;
      }
      if (rows.Count == 0 && !isDone) g.DrawString("> waking" + new string('.', 1 + (int)(t * 3) % 3), mono, dim, 70, y);
      if (isDone && line != null) {
        y = Math.Max(y + 4, 233);
        string typed = line.Substring(0, Math.Min(line.Length, (int)(since * 28)));
        bool cursor = (int)(t * 2.5) % 2 == 0;
        g.DrawString("> " + typed + (cursor ? "_" : ""), title, ok, 70, y);
      }
    }

    // Scanlines and a slow bright sweep down the glass, like the logo.
    g.ResetClip(); g.ResetTransform(); g.ScaleTransform(k, k);
    using (var p = new Pen(Color.FromArgb(70, 0, 0, 0), 1.1f)) for (float sy = 0; sy < H; sy += 2.6f) g.DrawLine(p, 0, sy, W, sy);
    float band = (float)((t % 2.4) / 2.4 * (H + 80) - 40);
    using (var b = new LinearGradientBrush(new RectangleF(0, band - 30, W, 60), Color.Transparent, Color.Transparent, 90f)) {
      var blend = new ColorBlend(3) { Colors = new[] { Color.FromArgb(0, Line), Color.FromArgb(22, Line), Color.FromArgb(0, Line) }, Positions = new[] { 0f, 0.5f, 1f } };
      b.InterpolationColors = blend; g.FillRectangle(b, 0, band - 30, W, 60);
    }
    if (open < 1) { // the power-on line itself
      float lw = (float)(W * Ease(Clamp(t / 0.25)));
      using (var b = new SolidBrush(Color.FromArgb((int)(255 * (1 - open)), 0xe6, 0xff, 0xf0))) g.FillRectangle(b, (W - lw) / 2, H / 2f - 1.5f, lw, 3);
    }
    using (var p = new Pen(Color.FromArgb(90, Line), 1f)) g.DrawRectangle(p, 0.5f, 0.5f, W - 1, H - 1);
  }

  // Eyes shut (a thin line) while booting; they open as it settles. The mouth is the logo's oscilloscope wave, moving.
  void Features(Graphics g, bool isDone, double since, double t) {
    float eyeH = isDone ? (float)(0.6 + 3.0 * Ease(Clamp(since / 0.35))) : 0.6f;
    using (var b = new SolidBrush(Eye)) {
      using (var r = Rounded(23.4f, 31.4f - eyeH / 2, 7, eyeH, Math.Min(1.5f, eyeH / 2))) { GlowFill(g, r); g.FillPath(b, r); }
      using (var r = Rounded(33.6f, 31.4f - eyeH / 2, 7, eyeH, Math.Min(1.5f, eyeH / 2))) { GlowFill(g, r); g.FillPath(b, r); }
    }
    double amp = isDone ? 3.0 * Ease(Clamp(since / 0.5)) : 0.6, phase = t * 5;
    var pts = new PointF[33];
    for (int i = 0; i < pts.Length; i++) {
      double u = i / (double)(pts.Length - 1);
      pts[i] = new PointF((float)(20.5 + 23 * u), (float)(39.2 + Math.Sin(u * Math.PI * 4 + phase) * amp * Math.Sin(Math.PI * u)));
    }
    using (var p = new Pen(Color.FromArgb(50, Eye), 5f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLines(p, pts);
    using (var p = new Pen(Eye, 2.3f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLines(p, pts);
  }

  // A light running round the die's rim with a fading tail: the "loading" swirl.
  static void Comet(Graphics g, double t) {
    const int Steps = 18; double head = (t / 1.1) % 1.0;
    for (int i = Steps; i >= 0; i--) {
      double a = head - i * 0.012; if (a < 0) a += 1;
      var p = OnRim(a); float r = 2.6f - i * 0.11f;
      using (var b = new SolidBrush(Color.FromArgb((int)(230 * (1 - i / (double)(Steps + 1))), i == 0 ? Color.White : Eye)))
        g.FillEllipse(b, p.X - r / 2, p.Y - r / 2, r, r);
    }
  }
  static PointF OnRim(double u) {
    double f = u * Hex.Length; int i = (int)f % Hex.Length; float s = (float)(f - Math.Floor(f));
    var a = Hex[i]; var b = Hex[(i + 1) % Hex.Length];
    return new PointF(a.X + (b.X - a.X) * s, a.Y + (b.Y - a.Y) * s);
  }

  // GDI+ has no blur: a glow is the same stroke drawn wide and faint, then narrow and bright.
  static void Glow(Graphics g, PointF[] poly, Color c, float w, double strength) {
    using (var p = new Pen(Color.FromArgb((int)(28 * strength), c), w * 3.2f) { LineJoin = LineJoin.Round }) g.DrawPolygon(p, poly);
    using (var p = new Pen(Color.FromArgb((int)(60 * strength), c), w * 1.9f) { LineJoin = LineJoin.Round }) g.DrawPolygon(p, poly);
    using (var p = new Pen(Color.FromArgb((int)(255 * Math.Min(1, strength)), c), w) { LineJoin = LineJoin.Round }) g.DrawPolygon(p, poly);
  }
  static void GlowFill(Graphics g, GraphicsPath path) { using (var p = new Pen(Color.FromArgb(45, Eye), 2.4f)) g.DrawPath(p, path); }

  static int Count(List<Splash.Row> rows) { int n = 0; foreach (var r in rows) if (r.state != 0) n++; return n; }
  void Center(Graphics g, string s, Font f, Brush b, float y) { var sz = g.MeasureString(s, f); g.DrawString(s, f, b, (W - sz.Width) / 2, y); }
  static double Clamp(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
  static double Ease(double v) { return 1 - Math.Pow(1 - v, 3); }
  static PointF[] P(params float[] xy) { var r = new PointF[xy.Length / 2]; for (int i = 0; i < r.Length; i++) r[i] = new PointF(xy[i * 2], xy[i * 2 + 1]); return r; }
  static GraphicsPath Rounded(float x, float y, float w, float h, float r) {
    var p = new GraphicsPath(); r = Math.Max(0.01f, Math.Min(r, Math.Min(w, h) / 2)); float d = r * 2;
    p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90); p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90);
    p.CloseFigure(); return p;
  }
  protected override void Dispose(bool disposing) { if (disposing) { tick.Dispose(); mono.Dispose(); title.Dispose(); } base.Dispose(disposing); }
  [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}

// Tray › About Lore Desktop...: name, version, where it lives, and a replay of the start-up.
class AboutForm : Form {
  public AboutForm() {
    var bg = Color.FromArgb(0x07, 0x14, 0x0b); var green = Color.FromArgb(0x4d, 0xff, 0x7c); var pale = Color.FromArgb(0xb8, 0xff, 0xc9);
    Text = "About " + Brand.Name; BackColor = bg; ForeColor = pale;
    FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen;
    AutoScaleMode = AutoScaleMode.Dpi; AutoScaleDimensions = new SizeF(96, 96); ClientSize = new Size(440, 250);
    try { Icon = BardApp.BardIcon("lore-ready", new Size(32, 32)); } catch { }
    var pic = new PictureBox { Left = 20, Top = 20, Width = 96, Height = 96, SizeMode = PictureBoxSizeMode.Zoom };
    try { pic.Image = BardApp.BardIcon("lore-ready", new Size(128, 128)).ToBitmap(); } catch { }
    Controls.Add(pic);
    var mono = new Font("Consolas", 9.5f);
    Controls.Add(new Label { Text = Brand.Name + " " + Brand.Major + "." + Brand.Minor, Left = 132, Top = 22, Width = 290, Height = 30, ForeColor = green, Font = new Font("Segoe UI Semibold", 15f) });
    Controls.Add(new Label { Text = "Lore " + Brand.LabelAndVersion + "  ·  .NET " + Environment.Version, Left = 134, Top = 56, Width = 290, Height = 18, Font = mono });
    Controls.Add(new Label { Text = "Lore, at your service, sir.", Left = 134, Top = 78, Width = 290, Height = 18, Font = mono, ForeColor = Color.FromArgb(150, 0x4d, 0xff, 0x7c) });
    Controls.Add(new Label { Text = "App:  " + Brand.ExePath + "\r\nData: " + Setup.Home, Left = 20, Top = 132, Width = 400, Height = 40, Font = mono, AutoEllipsis = true });
    var replay = new Button { Text = "Replay start-up", Left = 20, Top = 200, Width = 130, Height = 30, FlatStyle = FlatStyle.Flat, ForeColor = green };
    replay.Click += delegate { Splash.Replay(); };
    var copy = new Button { Text = "Copy version", Left = 160, Top = 200, Width = 110, Height = 30, FlatStyle = FlatStyle.Flat, ForeColor = pale };
    copy.Click += delegate { try { Clipboard.SetText(Brand.Name + " " + Brand.LabelAndVersion + " (.NET " + Environment.Version + ")"); } catch { } };
    var ok = new Button { Text = "OK", Left = 340, Top = 200, Width = 80, Height = 30, FlatStyle = FlatStyle.Flat, ForeColor = pale, DialogResult = DialogResult.OK };
    Controls.Add(replay); Controls.Add(copy); Controls.Add(ok); AcceptButton = ok; CancelButton = ok;
  }
}
