// Lore's face itself, drawn straight onto the desktop (Director, 2026-12-03: "render the Lore face directly onto the
// desktop without a backdrop that needs to be centered or cut out"). A layered window with per-pixel alpha
// (UpdateLayeredWindow): the face page renders each frame (the bare d20 plus the REC dot while recording) as a PNG,
// Face.cs hands it here, and Windows blends it with whatever is behind. Fully transparent pixels are click-through.
// No WebView2 types here, so this class is safe to touch before WebView2 loads.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

sealed class FaceGlyph : Form {
  public event Action Clicked, DragStarted, MenuWanted;
  // A click outside the face (on a toast the page drew into the frame): the point in frame px, from the top-left.
  public event Action<Point> ClickedAt;
  // The wheel outside the face (on a card the page drew into the frame): the point in frame px and the wheel delta.
  public event Action<Point, int> WheeledAt;
  Bitmap frame;
  // The face's own box in the frame (frame px). Empty: the whole frame is the face (older pages, face only).
  Rectangle hot = Rectangle.Empty;
  Point downAt, downIn; bool down, downOnFace;
  public bool HasFrame { get { return frame != null; } }

  public FaceGlyph() {
    Text = "Lore";
    FormBorderStyle = FormBorderStyle.None;
    ShowInTaskbar = false;
    StartPosition = FormStartPosition.Manual;
    AutoScaleMode = AutoScaleMode.None;
    Cursor = Cursors.Hand;
  }
  protected override CreateParams CreateParams {
    get {
      var cp = base.CreateParams;
      cp.ExStyle |= 0x80000 /* LAYERED */ | 0x80 /* TOOLWINDOW */ | 0x8 /* TOPMOST */ | 0x08000000 /* NOACTIVATE */;
      return cp;
    }
  }
  protected override bool ShowWithoutActivation { get { return true; } }
  protected override void OnHandleCreated(EventArgs e) {
    base.OnHandleCreated(e);
    try { Native.SetWindowDisplayAffinity(Handle, Native.WDA_EXCLUDEFROMCAPTURE); } catch { }
  }
  // Per-monitor aware, like the face's other windows (FaceHost.cs DpiScope).
  public void Create() { using (new DpiScope()) CreateHandle(); }

  // A new frame (PNG bytes), its bottom-right corner at `br` on screen (physical px).
  public void SetFrame(byte[] png, Point br) { SetFrame(png, br, Rectangle.Empty); }
  public void SetFrame(byte[] png, Point br, Rectangle face) {
    hot = face;
    Bitmap next;
    using (var ms = new MemoryStream(png)) using (var raw = new Bitmap(ms)) {
      next = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppArgb);
      using (var g = Graphics.FromImage(next)) { g.Clear(Color.Transparent); g.DrawImageUnscaled(raw, 0, 0); }
    }
    var old = frame; frame = next;
    if (old != null) old.Dispose();
    Paint(br);
  }
  public void MoveTo(Point br) { if (frame != null) Paint(br); }

  Point lastBr;
  // The top-left of what the face shows on screen (physical px), for placing the chat and quick bar next to it.
  // With a toast drawn beside the face, still just the face's own box.
  public Rectangle Box {
    get {
      if (frame == null) return Rectangle.Empty;
      int left = lastBr.X - frame.Width, top = lastBr.Y - frame.Height;
      return hot.IsEmpty ? new Rectangle(left, top, frame.Width, frame.Height) : new Rectangle(left + hot.X, top + hot.Y, hot.Width, hot.Height);
    }
  }
  bool OnFace(Point inFrame) { return hot.IsEmpty || hot.Contains(inFrame); }
  void Paint(Point br) {
    if (!IsHandleCreated || frame == null) return;
    lastBr = br;
    IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), hbmp = IntPtr.Zero, old = IntPtr.Zero;
    try {
      hbmp = frame.GetHbitmap(Color.FromArgb(0)); // premultiplied 32-bit DIB, as UpdateLayeredWindow wants
      old = SelectObject(mem, hbmp);
      var size = new SIZE { cx = frame.Width, cy = frame.Height };
      var src = new Native.POINT { X = 0, Y = 0 };
      var dst = new Native.POINT { X = br.X - frame.Width, Y = br.Y - frame.Height };
      var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 /* AC_SRC_ALPHA */ };
      using (new DpiScope()) UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2 /* ULW_ALPHA */);
    } catch { }
    finally {
      if (old != IntPtr.Zero) SelectObject(mem, old);
      if (hbmp != IntPtr.Zero) Native.DeleteObject(hbmp);
      DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
    }
  }
  public void KeepOnTop() { if (Visible) using (new DpiScope()) Native.SetWindowPos(Handle, Native.TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); }
  public void ShowGlyph() { if (Visible) return; using (new DpiScope()) Show(); Paint(lastBr); }

  // Click: the chat. Press and move 4 px: drag. Right-click: the menu. (The same as the page's face did.)
  // On a toast drawn beside the face: a click goes back to the page (ClickedAt), and it never drags.
  protected override void OnMouseDown(MouseEventArgs e) {
    base.OnMouseDown(e);
    if (e.Button == MouseButtons.Left) { down = true; downAt = Control.MousePosition; downIn = e.Location; downOnFace = OnFace(e.Location); }
  }
  protected override void OnMouseMove(MouseEventArgs e) {
    base.OnMouseMove(e);
    Cursor = OnFace(e.Location) ? Cursors.Hand : Cursors.Default;
    if (!down || !downOnFace) return;
    var p = Control.MousePosition;
    if (Math.Abs(p.X - downAt.X) + Math.Abs(p.Y - downAt.Y) > 4) { down = false; Capture = false; var h = DragStarted; if (h != null) h(); }
  }
  protected override void OnMouseUp(MouseEventArgs e) {
    base.OnMouseUp(e);
    if (e.Button == MouseButtons.Left && down) {
      down = false;
      if (downOnFace) { var h = Clicked; if (h != null) h(); }
      else { var h = ClickedAt; if (h != null) h(downIn); }
    }
    else if (e.Button == MouseButtons.Right) { var h = MenuWanted; if (h != null) h(); }
  }
  // Windows sends the wheel to the window under the pointer (no focus needed), so a long card scrolls in place.
  protected override void OnMouseWheel(MouseEventArgs e) {
    base.OnMouseWheel(e);
    if (OnFace(e.Location)) return;
    var h = WheeledAt; if (h != null) h(e.Location, e.Delta);
  }
  protected override void Dispose(bool disposing) { if (disposing && frame != null) { frame.Dispose(); frame = null; } base.Dispose(disposing); }

  [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
  [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
  [DllImport("user32.dll", SetLastError = true)] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref Native.POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref Native.POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
  [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
  [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
  [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
  [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
  [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
}
