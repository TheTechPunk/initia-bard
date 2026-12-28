// Read and click Pocket Bard's controls through the Java Access Bridge, nothing else.
// Pocket Bard (Compose Multiplatform on the JVM) exposes its buttons, tiles and radios to the bridge by name.
// This class calls the bridge's own "click" action on a named control; the one exception is Wheel(), a scroll message
// sent straight to Pocket Bard's own window when its library list must scroll. It sends no keys, no mouse
// input and never touches the foreground window, so it can't act on any other app.
// Struct offsets follow the bridge's AccessibleContextInfo / AccessibleActions layouts (verified on the Director's PC,
// Pocket Bard 3.2.4).
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public class PbNode {
  public int Index; public int Depth; public string Role; public string Name; public int Children;
  public string Actions; public string Value; public string States;
  public int X, Y, W, H;   // on-screen bounds from the bridge (Java's logical pixels)
  public string Key { get { return Role + "|" + Name; } }
  public bool Has(string action) { return ("," + Actions + ",").Contains("," + action + ","); }
  public override string ToString() { return string.Format("{0}{1} | {2} | '{3}' | children={4} | actions=[{5}]{6}", new string(' ', Depth * 2), Depth, Role, Name, Children, Actions, Value == null ? "" : " value=" + Value); }
}

public static class PbBridge {
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibrary(string p);
  [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr m, string n);
  static IntPtr Mod;
  static T F<T>(string n) where T : class { IntPtr p = GetProcAddress(Mod, n); if (p == IntPtr.Zero) throw new Exception("bridge is missing " + n); return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T; }
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void D_run();
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate bool D_isJ(IntPtr h);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate bool D_ctxH(IntPtr h, out int vm, out long ac);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate bool D_info(int vm, long ac, IntPtr info);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate long D_child(int vm, long ac, int i);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void D_rel(int vm, long o);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)] delegate bool D_val(int vm, long ac, StringBuilder v, short len);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate bool D_do(int vm, long ac, IntPtr todo, out int fail);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)] delegate bool D_setText(int vm, long ac, string text);
  static D_setText setText;
  static D_run windowsRun; static D_isJ isJavaWindow; static D_ctxH contextFromHwnd; static D_info contextInfo, actionsOf;
  static D_child childAt; static D_rel release; static D_val currentValue; static D_do doActions;

  [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint m; public IntPtr w; public IntPtr l; public uint t; public int x; public int y; }
  [DllImport("user32.dll")] static extern bool PeekMessage(out MSG m, IntPtr h, uint a, uint b, uint r);
  [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
  [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);

  const int INFO = 6188, ACTS = 4 + 256 * 512, TODO = 4 + 32 * 512, CAP = 3000, MAXDEPTH = 40;
  static IntPtr info, acts;
  public static bool Ready;
  public static List<PbNode> Nodes = new List<PbNode>();
  static List<long> refs = new List<long>(), Acs = new List<long>();
  static int vm;

  // Load the bridge from a local copy (loading it from Pocket Bard's WindowsApps folder is refused) and start it.
  public static void Start(string dllFolder) {
    if (Ready) return;
    Mod = LoadLibrary(dllFolder.TrimEnd('\\') + "\\windowsaccessbridge-64.dll");
    if (Mod == IntPtr.Zero) throw new Exception("Could not load windowsaccessbridge-64.dll from " + dllFolder + " (error " + Marshal.GetLastWin32Error() + ")");
    windowsRun = F<D_run>("Windows_run"); isJavaWindow = F<D_isJ>("isJavaWindow"); contextFromHwnd = F<D_ctxH>("getAccessibleContextFromHWND");
    contextInfo = F<D_info>("getAccessibleContextInfo"); actionsOf = F<D_info>("getAccessibleActions");
    childAt = F<D_child>("getAccessibleChildFromContext"); release = F<D_rel>("releaseJavaObject");
    currentValue = F<D_val>("getCurrentAccessibleValueFromContext"); doActions = F<D_do>("doAccessibleActions");
    try { setText = F<D_setText>("setTextContents"); } catch { setText = null; } // optional: library search only
    info = Marshal.AllocHGlobal(INFO); acts = Marshal.AllocHGlobal(ACTS);
    windowsRun(); Pump(2500);
    Ready = true;
  }

  // The bridge talks to the JVM through window messages: wait by pumping them, never by sleeping.
  public static void Pump(int ms) {
    var end = DateTime.Now.AddMilliseconds(ms); MSG m;
    do { while (PeekMessage(out m, IntPtr.Zero, 0, 0, 1)) { TranslateMessage(ref m); DispatchMessage(ref m); } System.Threading.Thread.Sleep(10); } while (DateTime.Now < end);
  }

  // Release the Java references of the previous walk so a session-long helper doesn't leak them.
  static void Clear() {
    foreach (var r in refs) release(vm, r);
    refs.Clear(); Nodes.Clear(); Acs.Clear();
  }

  // Walk Pocket Bard's whole accessibility tree. Returns an error text, or null when it worked.
  // stop: end the walk after the first control it says yes to (the top of a page is often all a check needs, and every
  // control costs several round trips to Java).
  static Func<PbNode, bool> stopAt; static bool stopped;
  public static string Walk(long hwnd, Func<PbNode, bool> stop = null) {
    Clear(); stopAt = stop; stopped = false;
    IntPtr h = new IntPtr(hwnd);
    if (!isJavaWindow(h)) return "Pocket Bard's window is not visible to the Java Access Bridge (is the bridge enabled?)";
    long root;
    if (!contextFromHwnd(h, out vm, out root)) return "Could not reach Pocket Bard through the Java Access Bridge";
    refs.Add(root);
    Visit(root, 0);
    return null;
  }

  static string W(IntPtr p, int off, int chars) { return Marshal.PtrToStringUni(IntPtr.Add(p, off), chars).Split('\0')[0]; }

  static void Visit(long ac, int depth) {
    if (Nodes.Count >= CAP || depth > MAXDEPTH) return;
    for (int i = 0; i < INFO; i++) Marshal.WriteByte(info, i, 0);
    if (!contextInfo(vm, ac, info)) return;
    var n = new PbNode { Index = Nodes.Count, Depth = depth };
    n.Name = W(info, 0, 1024).Replace("\n", " ");
    n.Role = W(info, 4096 + 512, 256);
    n.States = W(info, 4096 + 1536, 256);
    const int b = 6144;
    n.Children = Marshal.ReadInt32(info, b + 4);
    n.X = Marshal.ReadInt32(info, b + 8); n.Y = Marshal.ReadInt32(info, b + 12); n.W = Marshal.ReadInt32(info, b + 16); n.H = Marshal.ReadInt32(info, b + 20);
    bool hasAction = Marshal.ReadInt32(info, b + 28) != 0; int ifaces = Marshal.ReadInt32(info, b + 40);
    n.Actions = "";
    if (hasAction && actionsOf(vm, ac, acts)) {
      int count = Marshal.ReadInt32(acts, 0); var l = new List<string>();
      for (int i = 0; i < count && i < 256; i++) l.Add(W(acts, 4 + i * 512, 256));
      n.Actions = string.Join(",", l);
    }
    if ((ifaces & 1) != 0) { var s = new StringBuilder(256); currentValue(vm, ac, s, 256); n.Value = s.ToString(); }
    Nodes.Add(n); Acs.Add(ac);
    if (stopAt != null && stopAt(n)) { stopped = true; return; }
    for (int i = 0; i < n.Children && Nodes.Count < CAP && !stopped; i++) {
      long c = childAt(vm, ac, i);
      if (c == 0) continue;
      refs.Add(c);
      Visit(c, depth + 1);
    }
  }

  // Put text into one text field from the latest walk (the bridge's setTextContents: no keystrokes, no focus change).
  // Used only for Pocket Bard's library search, as a last resort (the Director approved it, 3 Dec 2026).
  public static bool SetText(int index, string text) {
    if (index < 0 || index >= Nodes.Count) return false;
    if (RealType != null && Nodes[index].W > 0) { try { if (RealType(index, text)) return true; } catch { } }
    if (setText == null) return false;
    try { return setText(vm, Acs[index], text); } catch { return false; }
  }

  // Scroll Pocket Bard's library list: a mouse-wheel message sent straight to Pocket Bard's own window under the
  // point (never the foreground, never the cursor), so it works while Codex is in front and can't reach another app.
  // x, y are the bridge's logical screen pixels; notches > 0 scrolls down. Used only when the search box won't take
  // text and the scene's tile is below the fold (CARDINAL game, 15 Dec 2026).
  [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr res);
  [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref PT p);
  [DllImport("user32.dll")] static extern IntPtr ChildWindowFromPointEx(IntPtr h, PT p, uint flags);
  [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
  [StructLayout(LayoutKind.Sequential)] struct PT { public int x, y; }
  public static bool Wheel(long hwnd, int x, int y, int notches) {
    try {
      IntPtr top = new IntPtr(hwnd);
      double scale = 1.0; try { uint dpi = GetDpiForWindow(top); if (dpi > 0) scale = dpi / 96.0; } catch { }
      int px = (int)Math.Round(x * scale), py = (int)Math.Round(y * scale);
      IntPtr target = top;
      for (int i = 0; i < 8; i++) {
        var c = new PT { x = px, y = py }; ScreenToClient(target, ref c);
        IntPtr child = ChildWindowFromPointEx(target, c, 1 | 2); // skip invisible + disabled
        if (child == IntPtr.Zero || child == target) break;
        target = child;
      }
      long w = ((long)(short)(-120 * notches)) << 16;
      long l = ((long)(py & 0xFFFF) << 16) | (long)(px & 0xFFFF);
      IntPtr res;
      bool ok = SendMessageTimeout(target, 0x020A, new IntPtr(w), new IntPtr(l), 2 /* abort if hung */, 1500, out res) != IntPtr.Zero;
      if (target != top && !ok) ok = SendMessageTimeout(top, 0x020A, new IntPtr(w), new IntPtr(l), 2, 1500, out res) != IntPtr.Zero;
      return ok;
    } catch { return false; }
  }

  // REAL INPUT (the cloud box only, PocketBard.RealInput): set while a Pocket Bard action runs there. A press becomes a
  // real mouse click at the control's on-screen centre, and text a real click + typing, so anything a person can do in
  // Pocket Bard works (sliders, tiles the bridge can't press, a search box that refuses the bridge's text). Null on the
  // Director's PCs: the bridge's own action, no input, no focus change.
  public static Func<int, bool> RealClick;
  public static Func<int, string, bool> RealType;
  // Press one control from the latest walk with the bridge's "click" action.
  public static bool Click(int index) {
    if (index < 0 || index >= Nodes.Count) return false;
    if (RealClick != null && Nodes[index].W > 0 && Nodes[index].H > 0) { try { if (RealClick(index)) return true; } catch { } }
    if (!Nodes[index].Has("click")) return false;
    IntPtr todo = Marshal.AllocHGlobal(TODO);
    try {
      for (int i = 0; i < TODO; i++) Marshal.WriteByte(todo, i, 0);
      Marshal.WriteInt32(todo, 0, 1);
      var bytes = Encoding.Unicode.GetBytes("click"); Marshal.Copy(bytes, 0, IntPtr.Add(todo, 4), bytes.Length);
      int fail; return doActions(vm, Acs[index], todo, out fail);
    } finally { Marshal.FreeHGlobal(todo); }
  }
}
