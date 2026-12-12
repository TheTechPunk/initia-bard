// Installing Lore Desktop properly, for the current Windows user only (no admin rights):
//   - the exe goes to %LOCALAPPDATA%\Programs\Lore Desktop\Lore.exe (a folder the user owns, so it can still
//     update itself in place, Updater.cs),
//   - a Start menu shortcut and (optionally) a desktop shortcut named "Lore Desktop",
//   - "Start with Windows" (HKCU Run Brand.RunValue) pointing at the installed copy,
//   - an entry in Settings › Apps (HKCU ...\Uninstall\LoreDesktop) whose Uninstall runs "Lore.exe --uninstall",
//   - retired Lore Desktop 1.0 (Initia Bard) removed if it is still installed (Handover.RetireInitiaBard),
//   - Lore's face switched on (face.json), unless the Director unticks it.
// Settings, pairing, Lore's ears and logs stay in %LOCALAPPDATA%\InitiaBard as before; uninstalling keeps them
// unless "also delete settings" is ticked. The Java Access Bridge setting is left alone (Setup › Turn off undoes it).
//
// How it starts: a copy run from anywhere else (Downloads, say) offers to install itself the first time
// (InstallForm). Once installed, any other copy just starts the installed one, after copying itself over it if
// it is a newer build. "--here" skips all of that (for testing a build in place).
// Build check (release.yml): "--install --quiet" and "--uninstall --quiet" do it all without any windows.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

public static class Installer {
  public const string Title = Brand.ShortcutTitle;
  const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Brand.UninstallKey;
  static readonly string Lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
  public static readonly string Dir = Path.Combine(Lad, "Programs", Brand.InstallFolder);
  public static readonly string Exe = Path.Combine(Dir, Brand.ExeFile);
  public static string StartMenuLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Title + ".lnk"); } }
  public static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Title + ".lnk"); } }

  public static string Self { get { return Path.GetFullPath(Brand.ExePath); } }
  public static bool Installed { get { return File.Exists(Exe); } }
  public static bool RunningInstalled { get { return string.Equals(Self, Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase); } }

  // The build number of this app's exe on disk, from its file version (<major>.<minor>.<build>.0); -1 if unknown.
  public static int BuildOf(string exe) {
    try { var v = FileVersionInfo.GetVersionInfo(exe); return v.FileMajorPart == Brand.Major ? v.FileBuildPart : -1; } catch { return -1; }
  }

  public class Choices { public bool startMenu = true, desktop = true, autostart = true, face = true; }

  // Copies this exe into place (unless it is the installed one already) and sets everything up. Throws on failure.
  public static void Install(Choices c) {
    Directory.CreateDirectory(Dir);
    if (!RunningInstalled) {
      string tmp = Exe + ".new";
      File.Copy(Self, tmp, true);
      if (File.Exists(Exe)) File.Delete(Exe); // fails while the installed copy runs: the caller says so
      File.Move(tmp, Exe);
    }
    Link(StartMenuLink, c.startMenu);
    Link(DesktopLink, c.desktop);
    Register();
    Setup.SetAutostart(c.autostart, Exe);
    // Lore Desktop replaces retired 1.0 (Initia Bard): its install, shortcuts and Start with Windows go.
    Handover.RetireInitiaBard();
    try { ConfigTransfer.RegisterFileType(Exe); } catch (Exception e) { BardApp.Log("Couldn't register .loreconfig: " + e.Message); }
    var fp = FacePrefs.Load(); fp.on = c.face; fp.Save();
    BardApp.Log("Installed " + Initia.Version + " to " + Dir + (c.startMenu ? ", Start menu" : "") + (c.desktop ? ", desktop" : "") + (c.autostart ? ", starts with Windows" : "") + (c.face ? ", face on" : "") + ".");
  }

  // Settings › Apps entry. Also refreshed by the installed copy on every start, so the version shown stays current.
  public static void Register() {
    using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey)) {
      k.SetValue("DisplayName", Title);
      k.SetValue("DisplayVersion", Initia.Version);
      k.SetValue("Publisher", "Initia");
      k.SetValue("DisplayIcon", Exe + ",0");
      k.SetValue("InstallLocation", Dir);
      k.SetValue("UninstallString", "\"" + Exe + "\" --uninstall");
      k.SetValue("QuietUninstallString", "\"" + Exe + "\" --uninstall --quiet");
      k.SetValue("URLInfoAbout", "https://github.com/TheTechPunk/initia-bard");
      k.SetValue("NoModify", 1, RegistryValueKind.DWord);
      k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
      try { k.SetValue("EstimatedSize", (int)(new FileInfo(Exe).Length / 1024), RegistryValueKind.DWord); } catch { }
    }
  }
  public static bool Registered { get { using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey)) return k != null; } }

  // Ends any running copy (and Lore's ears), then removes everything Install added. The program folder is deleted
  // a few seconds later by a hidden cmd, because this exe may be running from it.
  public static void Uninstall(bool removeData) {
    int me = Process.GetCurrentProcess().Id;
    foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Brand.ExeFile))) {
      try { if (p.Id != me) { p.Kill(); p.WaitForExit(5000); } } catch { }
    }
    Ears.KillStale();
    try { if (File.Exists(StartMenuLink)) File.Delete(StartMenuLink); } catch { }
    try { if (File.Exists(DesktopLink)) File.Delete(DesktopLink); } catch { }
    try { Setup.SetAutostart(false, null); } catch { }
    ConfigTransfer.UnregisterFileType();
    try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
    string cmd = "ping -n 3 127.0.0.1 >nul & rmdir /s /q \"" + Dir + "\"";
    if (removeData) cmd += " & rmdir /s /q \"" + Setup.Home + "\"";
    else BardApp.Log("Uninstalled; settings kept in " + Setup.Home + ".");
    Process.Start(new ProcessStartInfo("cmd.exe", "/c " + cmd) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() });
  }

  // A shortcut to the installed exe (WScript.Shell, late bound: no extra references).
  static void Link(string path, bool want) {
    if (!want) { try { if (File.Exists(path)) File.Delete(path); } catch { } return; }
    Directory.CreateDirectory(Path.GetDirectoryName(path));
    var t = Type.GetTypeFromProgID("WScript.Shell");
    object shell = Activator.CreateInstance(t), lnk = null;
    try {
      lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
      var lt = lnk.GetType();
      lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { Exe });
      lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { Dir });
      lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lnk, new object[] { Exe + ",0" });
      lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { "Lore's face, quick bar and chat, and Initia's music in Pocket Bard" });
      lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
    } finally {
      if (lnk != null) Marshal.ReleaseComObject(lnk);
      Marshal.ReleaseComObject(shell);
    }
  }

  // Starts the installed copy. "--handover" makes it wait for this copy to let go of the single-instance mutex.
  public static void StartInstalled(string extra) {
    Process.Start(new ProcessStartInfo(Exe, "--handover" + (string.IsNullOrEmpty(extra) ? "" : " " + extra)) { UseShellExecute = false, WorkingDirectory = Dir });
  }

  /* ---------- command line and first run (Program.Main) ---------- */

  // "--install [--quiet]" / "--uninstall [--quiet] [--remove-data]". Returns the process exit code.
  public static int RunCommand(string[] args) {
    bool quiet = Array.IndexOf(args, "--quiet") >= 0;
    // Build check and scripting: "--export-config <file>" / "--import-config <file>", no windows.
    int ex = Array.IndexOf(args, "--export-config"), im = Array.IndexOf(args, "--import-config");
    if (ex >= 0 && ex + 1 < args.Length) { try { ConfigTransfer.Export(args[ex + 1]); return 0; } catch (Exception e) { BardApp.Log("Export failed: " + e); return 2; } }
    if (im >= 0 && im + 1 < args.Length) { try { ConfigTransfer.Import(args[im + 1]); return 0; } catch (Exception e) { BardApp.Log("Import failed: " + e); return 2; } }
    if (Array.IndexOf(args, "--uninstall") >= 0) {
      bool removeData = Array.IndexOf(args, "--remove-data") >= 0;
      if (!quiet) {
        using (var f = new UninstallForm()) { if (f.ShowDialog() != DialogResult.OK) return 1; removeData = f.RemoveData; }
      }
      try { Uninstall(removeData); } catch (Exception e) { if (!quiet) MessageBox.Show("Couldn't uninstall: " + e.Message, Title); return 2; }
      if (!quiet) MessageBox.Show(Title + " is uninstalled." + (removeData ? "" : "\n\nYour settings and pairing are kept in " + Setup.Home + ", so installing it again picks up where you left off."), Title);
      return 0;
    }
    // --install
    var c = new Choices();
    if (!quiet) {
      using (var f = new InstallForm()) { if (f.ShowDialog() != DialogResult.OK) return 1; c = f.Result; }
    }
    try { Install(c); } catch (Exception e) { if (!quiet) MessageBox.Show("Couldn't install: " + e.Message, Title); return 2; }
    if (!quiet) StartInstalled("--installed");
    return 0;
  }

  // On a normal start of a copy that isn't the installed one. true: the installed copy takes over, so quit now.
  public static bool OfferOrForward(bool alreadyRunning) {
    if (RunningInstalled) return false;
    if (Installed) {
      if (alreadyRunning) return false; // the usual "already running" message
      if (BuildInfo.Build > BuildOf(Exe)) {
        try { Install(new Choices { startMenu = File.Exists(StartMenuLink), desktop = File.Exists(DesktopLink), autostart = Setup.Autostart, face = FacePrefs.Load().on }); }
        catch (Exception e) { BardApp.Log("Couldn't update the installed copy from " + Self + ": " + e.Message); }
      }
      StartInstalled(null);
      return true;
    }
    if (alreadyRunning || Setup.Load().installDeclined) return false;
    using (var f = new InstallForm()) {
      var r = f.ShowDialog();
      if (r == DialogResult.Ignore) { var s = Setup.Load(); s.installDeclined = true; Setup.Save(s); return false; }
      if (r != DialogResult.OK) return false;
      try { Install(f.Result); }
      catch (Exception e) { MessageBox.Show("Couldn't install, so this copy runs as before: " + e.Message, Title); return false; }
    }
    StartInstalled("--installed");
    return true;
  }
}

class InstallForm : Form {
  readonly CheckBox startMenu = new CheckBox(), desktop = new CheckBox(), autostart = new CheckBox(), face = new CheckBox();
  public Installer.Choices Result { get { return new Installer.Choices { startMenu = startMenu.Checked, desktop = desktop.Checked, autostart = autostart.Checked, face = face.Checked }; } }

  public InstallForm() {
    Text = "Install " + Installer.Title; Icon = BardApp.BardIcon("green", new Size(32, 32));
    Width = 500; Height = 330; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen;
    Font = new Font("Segoe UI", 9.5f);
    int y = 14;
    Controls.Add(new Label { Text = "Install Lore on this PC for your Windows user (no admin rights). It goes to\n" + Installer.Dir + "\nand keeps updating itself. Your settings and pairing come along.", Left = 14, Top = y, Width = 460, Height = 58 });
    y += 66;
    y = Box(startMenu, "Start menu shortcut (" + Installer.Title + ")", true, y);
    y = Box(desktop, "Desktop shortcut", true, y);
    y = Box(autostart, "Start when I sign in to Windows", true, y);
    y = Box(face, "Show Lore's face (Ctrl+Space to ask or note, click it to chat)", !File.Exists(FacePrefs.File) || FacePrefs.Load().on, y);
    if (Brand.IsLore) {
      bool found = File.Exists(Path.Combine(Setup.Home, "settings.json"));
      var info = new LinkLabel { Left = 18, Top = y + 4, Width = 450, Height = 22 };
      info.Text = found ? "Found your " + Brand.OldApp + " setup: pairing, face, mic and Stream Deck come along." : "New PC? Import a .loreconfig from your other PC first...";
      if (!found) info.LinkClicked += delegate { if (ConfigTransfer.ImportWithDialog(null)) { info.Text = "Imported. Pair this PC after installing (Setup opens)."; face.Checked = FacePrefs.Load().on; } };
      else info.LinkArea = new LinkArea(0, 0);
      Controls.Add(info); y += 28; Height += 28;
    }
    y += 14;
    var ok = new Button { Text = "Install", Left = 380, Top = y, Width = 90, DialogResult = DialogResult.OK };
    var later = new Button { Text = "Not now", Left = 284, Top = y, Width = 90, DialogResult = DialogResult.Cancel };
    var never = new Button { Text = "Don't ask again", Left = 14, Top = y, Width = 130, DialogResult = DialogResult.Ignore };
    Controls.Add(ok); Controls.Add(later); Controls.Add(never);
    AcceptButton = ok; CancelButton = later;
    Controls.Add(new Label { Text = "\"Don't ask again\" keeps running this copy where it is. Right-click the tray icon › Install on this PC... any time.", Left = 14, Top = y + 34, Width = 460, Height = 36, ForeColor = SystemColors.GrayText });
  }
  int Box(CheckBox b, string text, bool on, int y) {
    b.Text = text; b.Checked = on; b.Left = 18; b.Top = y; b.Width = 450; Controls.Add(b);
    return y + 28;
  }
}

class UninstallForm : Form {
  readonly CheckBox data = new CheckBox();
  public bool RemoveData { get { return data.Checked; } }
  public UninstallForm() {
    Text = "Uninstall " + Installer.Title; Icon = BardApp.BardIcon("grey", new Size(32, 32));
    Width = 500; Height = 230; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen;
    Font = new Font("Segoe UI", 9.5f);
    Controls.Add(new Label { Text = "This quits Lore, then removes it, its shortcuts and Start with Windows. The Java Access Bridge setting stays (Setup › Turn off undoes it).", Left = 14, Top = 14, Width = 460, Height = 44 });
    data.Text = "Also delete settings, pairing and Lore's local files"; data.Left = 18; data.Top = 70; data.Width = 450; Controls.Add(data);
    Controls.Add(new Label { Text = Setup.Home, Left = 36, Top = 96, Width = 440, ForeColor = SystemColors.GrayText });
    var ok = new Button { Text = "Uninstall", Left = 380, Top = 132, Width = 90, DialogResult = DialogResult.OK };
    var no = new Button { Text = "Cancel", Left = 284, Top = 132, Width = 90, DialogResult = DialogResult.Cancel };
    Controls.Add(ok); Controls.Add(no); CancelButton = no;
  }
}

// Lore Desktop 1.0 (Initia Bard, InitiaBard.exe) was retired 2026-12-12 (Director's sprawl check). Lore Desktop takes
// over Start with Windows from it and removes an old 1.0 install it finds: program folder, shortcuts, Settings › Apps
// entry, Start with Windows. The shared settings folder (%LOCALAPPDATA%\InitiaBard) is Lore's own and stays.
public static class Handover {
  const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
  const string OldUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\InitiaBard";
  static string Lad { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }
  static string OldDir { get { return Path.Combine(Lad, "Programs", "Initia Bard"); } }
  static string File_ { get { return Path.Combine(Setup.Home, "handover.json"); } }
  // The installed 1.0 exe, or null. (Welcome.cs: "Welcome back, sir." on a PC 1.0 had set up.)
  public static string InitiaBardExe {
    get {
      string p = Path.Combine(OldDir, "InitiaBard.exe");
      if (File.Exists(p)) return p;
      string saved = Saved(); if (saved != null) { saved = saved.Trim('"'); if (File.Exists(saved)) return saved; }
      return null;
    }
  }
  static string Saved() { try { return File.Exists(File_) ? File.ReadAllText(File_).Trim() : null; } catch { return null; } }
  // 1.0 stops starting with Windows.
  public static void TakeStartup() {
    using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) {
      var v = k.GetValue(Brand.OtherRunValue) as string;
      if (v == null) return;
      k.DeleteValue(Brand.OtherRunValue);
      BardApp.Log("Start with Windows moved from " + Brand.OldApp + " (" + v + ").");
    }
  }
  // Removes what 1.0's installer added. Safe to call on every start: it does nothing once 1.0 is gone, and nothing
  // while 1.0 is running. Returns what it removed (for the log and the build check), or null.
  public static string RetireInitiaBard() {
    try {
      if (Process.GetProcessesByName("InitiaBard").Length > 0) return null;
      // Never the folder this copy runs from.
      if (Installer.Self.StartsWith(OldDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
      var gone = new System.Collections.Generic.List<string>();
      try { TakeStartup(); } catch { }
      try { if (File.Exists(File_)) { File.Delete(File_); gone.Add("handover.json"); } } catch { }
      try { using (var k = Registry.CurrentUser.OpenSubKey(OldUninstallKey)) if (k != null) gone.Add("Settings › Apps entry"); Registry.CurrentUser.DeleteSubKeyTree(OldUninstallKey, false); } catch { }
      foreach (var lnk in new[] {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Lore (Initia Bard).lnk"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Lore (Initia Bard).lnk") })
        try { if (File.Exists(lnk)) { File.Delete(lnk); gone.Add(Path.GetFileName(lnk)); } } catch { }
      try { if (Directory.Exists(OldDir)) { Directory.Delete(OldDir, true); gone.Add(OldDir); } } catch (Exception e) { BardApp.Log("Couldn't remove " + OldDir + ": " + e.Message); }
      if (gone.Count == 0) return null;
      string what = string.Join(", ", gone);
      BardApp.Log("Retired " + Brand.OldApp + ": removed " + what + ".");
      return what;
    } catch (Exception e) { BardApp.Log("Retiring " + Brand.OldApp + " failed: " + e.Message); return null; }
  }
}
