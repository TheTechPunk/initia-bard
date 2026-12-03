// Installing Initia Bard (the Lore desktop app) properly, for the current Windows user only (no admin rights):
//   - the exe goes to %LOCALAPPDATA%\Programs\Initia Bard\InitiaBard.exe (a folder the user owns, so it can still
//     update itself in place, Updater.cs),
//   - a Start menu shortcut and (optionally) a desktop shortcut named "Lore (Initia Bard)",
//   - "Start with Windows" (HKCU Run "Initia Bard") pointing at the installed copy,
//   - an entry in Settings › Apps (HKCU ...\Uninstall\InitiaBard) whose Uninstall runs "InitiaBard.exe --uninstall",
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
  public const string Title = "Lore (Initia Bard)";
  const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\InitiaBard";
  static readonly string Lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
  public static readonly string Dir = Path.Combine(Lad, "Programs", "Initia Bard");
  public static readonly string Exe = Path.Combine(Dir, "InitiaBard.exe");
  public static string StartMenuLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Title + ".lnk"); } }
  public static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Title + ".lnk"); } }

  public static string Self { get { return Path.GetFullPath(Application.ExecutablePath); } }
  public static bool Installed { get { return File.Exists(Exe); } }
  public static bool RunningInstalled { get { return string.Equals(Self, Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase); } }

  // The build number of an InitiaBard.exe on disk (build.cmd stamps it as the assembly version 2.1.<build>.0).
  public static int BuildOf(string exe) {
    try { var v = AssemblyName.GetAssemblyName(exe).Version; return v.Major == 2 ? v.Build : -1; } catch { return -1; }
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
    foreach (var p in Process.GetProcessesByName("InitiaBard")) {
      try { if (p.Id != me) { p.Kill(); p.WaitForExit(5000); } } catch { }
    }
    Ears.KillStale();
    try { if (File.Exists(StartMenuLink)) File.Delete(StartMenuLink); } catch { }
    try { if (File.Exists(DesktopLink)) File.Delete(DesktopLink); } catch { }
    try { Setup.SetAutostart(false, null); } catch { }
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
