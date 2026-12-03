// Initia Bard -> Lore, on one PC, without losing anything (plan and tests: MIGRATION.md, tests/MigrationTests.cs).
//
// Who starts it: the InitiaBard.exe build (Brand.cs), when the release's version.json says "migrate": true (the
// repository variable LORE_MIGRATE, the Director's switch), or by hand with "InitiaBard.exe --migrate-to-lore".
//   1. Updater downloads Lore.exe from the same release and checks it (size, SHA-256, assembly named Lore).
//   2. Hand-off (Begin): Lore.exe is put next to InitiaBard.exe, started with --migrated, and Initia Bard quits.
//   3. Lore takes the single-instance mutex once Initia Bard has let go (it's the same mutex), then Finish:
//      - %LOCALAPPDATA%\InitiaBard moves to %LOCALAPPDATA%\Lore, and InitiaBard becomes a junction to it, so the
//        settings (pairing, DPAPI device key), ears, Local API token file, logs and Codex backups all come along
//        and anything still looking under the old name finds them. If the folder can't be moved (a file is held
//        open), Lore keeps using the old folder and tries again on its next start.
//      - "Start with Windows": the HKCU Run value "Initia Bard" is replaced by "Lore" (only if it was on).
//      - migration.json records what was done, for the rollback and for InitiaBard.exe's hand-off.
//   4. InitiaBard.exe stays where it was as a forwarder: started by an old shortcut, it starts Lore and quits.
// Rollback ("Lore.exe --back-to-initia-bard", or Lore's tray "Go back to Initia Bard"): undoes 3, leaves a
// stay-initia-bard.json marker so the switch doesn't migrate this PC again, and starts InitiaBard.exe.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

// Registry and junctions behind small seams so the steps can be tested on any machine.
public interface IRunKey { string Get(string name); void Set(string name, string value); void Delete(string name); }
public interface ILinks { bool IsLink(string dir); void MakeJunction(string link, string target); void RemoveLink(string link); }

public class HkcuRunKey : IRunKey {
  readonly string path;
  public HkcuRunKey(string path) { this.path = path; }
  public HkcuRunKey() : this(@"Software\Microsoft\Windows\CurrentVersion\Run") { }
  public string Get(string name) { using (var k = Registry.CurrentUser.OpenSubKey(path)) return k == null ? null : k.GetValue(name) as string; }
  public void Set(string name, string value) { using (var k = Registry.CurrentUser.CreateSubKey(path)) k.SetValue(name, value); }
  public void Delete(string name) { using (var k = Registry.CurrentUser.OpenSubKey(path, true)) if (k != null && k.GetValue(name) != null) k.DeleteValue(name); }
}

public class WindowsLinks : ILinks {
  public bool IsLink(string dir) {
    try { return Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0; } catch { return false; }
  }
  // A directory junction needs no admin rights and no Developer Mode (unlike a symbolic link).
  public void MakeJunction(string link, string target) {
    var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
    using (var p = Process.Start(psi)) {
      string err = p.StandardError.ReadToEnd(); p.StandardOutput.ReadToEnd(); p.WaitForExit(10000);
      if (p.ExitCode != 0 || !IsLink(link)) throw new IOException("mklink /J failed: " + err.Trim());
    }
  }
  // Deleting a junction (not recursively) removes only the link, never the files it points at.
  public void RemoveLink(string link) { if (IsLink(link)) Directory.Delete(link, false); }
}

public class MigrationRecord {
  public string at, fromVersion, oldExe, loreExe, home;
  public bool autostart, moved;
  public int fromBuild;
}

public static class Migration {
  public const string OldDirName = "InitiaBard", LoreDirName = "Lore";
  public const string OldRunValue = "Initia Bard", LoreRunValue = "Lore";
  public const string RecordFile = "migration.json", StayFile = "stay-initia-bard.json";

  // Seams (the app uses the real ones; tests swap them).
  public static IRunKey Run = new HkcuRunKey();
  public static ILinks Links = new WindowsLinks();
  public static Action<string> KillUnder = KillProcessesUnder;
  public static int MoveTries = 5, MoveWaitMs = 1000;
  // Set by "--migrate-to-lore": migrate on the next update check even if the switch is off.
  public static bool Forced;

  static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

  /* ---------- where things are ---------- */
  public static string OldHome(string lad) { return Path.Combine(lad, OldDirName); }
  public static string LoreHome(string lad) { return Path.Combine(lad, LoreDirName); }

  // Done on this PC: the old folder is a junction and Lore's folder holds the files.
  public static bool Moved(string lad) { return Links.IsLink(OldHome(lad)) && Directory.Exists(LoreHome(lad)); }

  public static MigrationRecord ReadRecord(string home) {
    try { var f = Path.Combine(home, RecordFile); if (File.Exists(f)) return Json.Deserialize<MigrationRecord>(File.ReadAllText(f)); } catch { }
    return null;
  }
  static void WriteRecord(string home, MigrationRecord r) {
    Directory.CreateDirectory(home);
    File.WriteAllText(Path.Combine(home, RecordFile), Json.Serialize(r), new UTF8Encoding(false));
  }

  // The Director went back to Initia Bard on this PC: the switch leaves it alone until "--migrate-to-lore".
  public static bool StayPut(string lad) { return File.Exists(Path.Combine(OldHome(lad), StayFile)); }
  public static void ClearStayPut(string lad) { try { File.Delete(Path.Combine(OldHome(lad), StayFile)); } catch { } }

  /* ---------- step 2: Initia Bard hands off to Lore ---------- */
  // Puts the verified Lore.exe next to this exe, records the hand-off and starts Lore. On success the caller quits.
  // Returns Lore.exe's path. Nothing on this PC has changed yet if this throws.
  public static string Begin(string verifiedLoreFile, string thisExe, int fromBuild, string fromVersion, string lad) {
    string dir = Path.GetDirectoryName(thisExe);
    string loreExe = Path.Combine(dir, "Lore.exe");
    string staged = loreExe + ".new";
    if (File.Exists(staged)) File.Delete(staged);
    File.Copy(verifiedLoreFile, staged);
    if (File.Exists(loreExe)) File.Delete(loreExe); // an older Lore.exe from an earlier try (never running: same mutex)
    File.Move(staged, loreExe);
    ClearStayPut(lad);
    WriteRecord(OldHome(lad), new MigrationRecord {
      at = DateTime.UtcNow.ToString("o"), fromVersion = fromVersion, fromBuild = fromBuild,
      oldExe = thisExe, loreExe = loreExe, autostart = Run.Get(OldRunValue) != null
    });
    return loreExe;
  }

  /* ---------- step 3: Lore finishes, before anything opens files ---------- */
  // Moves the folder (or leaves it, if it can't yet), switches "Start with Windows", and returns the folder to use.
  public static string Finish(string lad, string loreExe, Action<string> log) {
    string oldH = OldHome(lad), loreH = LoreHome(lad);
    var rec = ReadRecord(Links.IsLink(oldH) ? loreH : oldH) ?? new MigrationRecord { at = DateTime.UtcNow.ToString("o") };
    rec.loreExe = loreExe;

    if (!Links.IsLink(oldH) && Directory.Exists(oldH)) {
      // A Lore folder that is already there (a fresh Lore run earlier on this PC) is kept aside, not merged.
      if (Directory.Exists(loreH) && !Links.IsLink(loreH)) {
        string aside = loreH + ".before-migration-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        Directory.Move(loreH, aside);
        log("Kept the Lore folder that was already there as " + Path.GetFileName(aside) + ".");
      }
      KillUnder(oldH); // a recorder left over from Initia Bard holds files in ears\
      Exception last = null;
      for (int i = 0; i < Math.Max(1, MoveTries) && !Directory.Exists(loreH); i++) {
        try { Directory.Move(oldH, loreH); last = null; }
        catch (Exception e) { last = e; Thread.Sleep(MoveWaitMs); }
      }
      if (last != null || !Directory.Exists(loreH)) {
        log("Couldn't move " + oldH + " to " + loreH + " yet (" + (last != null ? last.Message : "unknown") + "); using the old folder for now.");
        rec.moved = false; rec.home = oldH;
        SwitchAutostart(rec, loreExe, log);
        WriteRecord(oldH, rec);
        return oldH;
      }
      try { Links.MakeJunction(oldH, loreH); }
      catch (Exception e) { log("Moved to " + loreH + ", but couldn't leave a link at the old name (" + e.Message + ")."); }
      log("Moved " + oldH + " to " + loreH + ".");
    } else if (!Directory.Exists(loreH)) {
      Directory.CreateDirectory(loreH);
    }
    rec.moved = true; rec.home = loreH;
    try { File.Delete(Path.Combine(loreH, StayFile)); } catch { } // running Lore by hand after a rollback = choosing Lore
    SwitchAutostart(rec, loreExe, log);
    WriteRecord(loreH, rec);
    return loreH;
  }

  static void SwitchAutostart(MigrationRecord rec, string loreExe, Action<string> log) {
    bool on = Run.Get(OldRunValue) != null || Run.Get(LoreRunValue) != null || rec.autostart;
    rec.autostart = on;
    Run.Delete(OldRunValue);
    if (on) { Run.Set(LoreRunValue, "\"" + loreExe + "\""); log("Start with Windows now starts Lore."); }
  }

  /* ---------- rollback ---------- */
  // Puts the folder back under its old name, gives "Start with Windows" back to Initia Bard, and marks this PC to
  // stay. Returns InitiaBard.exe's path when it is known and still there (the caller starts it), else null.
  public static string Rollback(string lad, Action<string> log) {
    string oldH = OldHome(lad), loreH = LoreHome(lad);
    var rec = ReadRecord(loreH) ?? ReadRecord(oldH) ?? new MigrationRecord();
    if (Links.IsLink(oldH)) {
      KillUnder(loreH);
      Links.RemoveLink(oldH);
      Directory.Move(loreH, oldH);
      log("Moved " + loreH + " back to " + oldH + ".");
    }
    bool on = Run.Get(LoreRunValue) != null || rec.autostart;
    Run.Delete(LoreRunValue);
    string oldExe = !string.IsNullOrEmpty(rec.oldExe) && File.Exists(rec.oldExe) ? rec.oldExe : null;
    if (on && oldExe != null) { Run.Set(OldRunValue, "\"" + oldExe + "\""); log("Start with Windows starts Initia Bard again."); }
    Directory.CreateDirectory(oldH);
    File.WriteAllText(Path.Combine(oldH, StayFile), Json.Serialize(new Dictionary<string, object> { { "at", DateTime.UtcNow.ToString("o") } }), new UTF8Encoding(false));
    try { File.Delete(Path.Combine(oldH, RecordFile)); } catch { }
    return oldExe;
  }

  /* ---------- step 4: InitiaBard.exe as a forwarder ---------- */
  // For the InitiaBard build at start: Lore.exe to start instead, or null to run as Initia Bard.
  public static string ForwardTarget(string lad) {
    if (StayPut(lad) || !Moved(lad)) return null;
    var rec = ReadRecord(LoreHome(lad));
    return rec != null && !string.IsNullOrEmpty(rec.loreExe) && File.Exists(rec.loreExe) ? rec.loreExe : null;
  }

  static void KillProcessesUnder(string dir) {
    string root = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
    foreach (var name in new[] { "node" }) {
      foreach (var p in Process.GetProcessesByName(name)) {
        try { if (p.MainModule.FileName.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(3000); } } catch { }
      }
    }
  }

  // Lines for the log before the app's own log is open (the folder may be moving).
  public static readonly List<string> Notes = new List<string>();
  public static void Note(string s) { lock (Notes) Notes.Add(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s); }
}
