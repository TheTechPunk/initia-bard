// Tests for Migration.cs (MIGRATION.md): the Initia Bard -> Lore move on one PC, and the way back.
// Windows (CI, tests\run.cmd): real directory junctions and a test registry key (never the real Run key), plus a held-open
// file and the DPAPI device key. Linux (mono, tests/run.sh): symbolic links stand in for junctions.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

class MemRunKey : IRunKey {
  public readonly Dictionary<string, string> V = new Dictionary<string, string>();
  public string Get(string n) { string v; return V.TryGetValue(n, out v) ? v : null; }
  public void Set(string n, string v) { V[n] = v; }
  public void Delete(string n) { V.Remove(n); }
}
class FakeLinks : ILinks { // POSIX: symlinks
  public bool IsLink(string d) { try { return Directory.Exists(d) && (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0; } catch { return false; } }
  public void MakeJunction(string link, string target) { Run("ln", "-s \"" + target + "\" \"" + link + "\""); if (!IsLink(link)) throw new IOException("ln -s failed"); }
  public void RemoveLink(string link) { Run("rm", "\"" + link + "\""); }
  static void Run(string f, string a) { using (var p = Process.Start(new ProcessStartInfo(f, a) { UseShellExecute = false })) p.WaitForExit(); }
}

static class T {
  static int pass, fail; static bool win = Path.DirectorySeparatorChar == '\\';
  static readonly List<string> log = new List<string>();
  static void Ok(bool c, string what) { if (c) pass++; else { fail++; Console.WriteLine("FAIL: " + what); } }

  static string NewLad() {
    string d = Path.Combine(Path.GetTempPath(), "lore-mig-" + Guid.NewGuid().ToString("N").Substring(0, 8));
    Directory.CreateDirectory(d); return d;
  }
  // An Initia Bard install: exe in a Downloads-like folder, settings/ears/local-api in %LOCALAPPDATA%\InitiaBard.
  static string Install(string lad, out string bardExe, out string loreDownload) {
    string old = Migration.OldHome(lad);
    Directory.CreateDirectory(Path.Combine(old, "ears")); Directory.CreateDirectory(Path.Combine(old, "ears-data"));
    File.WriteAllText(Path.Combine(old, "settings.json"), "{\"url\":\"https://app.example\",\"deviceKey\":\"SECRET-BLOB\",\"localApi\":true}");
    File.WriteAllText(Path.Combine(old, "local-api.json"), "{\"port\":47615,\"token\":\"t\"}");
    File.WriteAllText(Path.Combine(old, "ears", "installed.txt"), "abc");
    File.WriteAllText(Path.Combine(old, "initia-bard.log"), "old log\n");
    string apps = Path.Combine(lad, "Downloads"); Directory.CreateDirectory(apps);
    bardExe = Path.Combine(apps, "InitiaBard.exe"); File.WriteAllText(bardExe, "bard");
    string upd = Path.Combine(old, "update"); Directory.CreateDirectory(upd);
    loreDownload = Path.Combine(upd, "Lore-300.exe"); File.WriteAllText(loreDownload, "lore");
    return old;
  }

  static void Setup(bool real) {
    Migration.Run = new MemRunKey();
    if (real && win) Migration.Run = new HkcuRunKey(@"Software\LoreMigrationTest\Run");
    Migration.Links = win ? (ILinks)new WindowsLinks() : new FakeLinks();
    Migration.KillUnder = d => { };
    Migration.MoveTries = 2; Migration.MoveWaitMs = 50;
    foreach (var n in new[] { Migration.OldRunValue, Migration.LoreRunValue }) Migration.Run.Delete(n);
  }

  static void Main(string[] args) {
    Action<string> L = s => log.Add(s);

    // 1. The whole move, with Start with Windows on (real registry on Windows, under a test key).
    {
      Setup(true); string lad = NewLad(), bard, dl; string old = Install(lad, out bard, out dl);
      Migration.Run.Set(Migration.OldRunValue, "\"" + bard + "\"");
      string lore = Migration.Begin(dl, bard, 250, "2.1.250", lad);
      Ok(lore == Path.Combine(Path.GetDirectoryName(bard), "Lore.exe") && File.ReadAllText(lore) == "lore", "Begin puts Lore.exe next to InitiaBard.exe");
      Ok(File.Exists(bard), "Begin leaves InitiaBard.exe");
      Ok(Directory.Exists(old) && !Migration.Links.IsLink(old), "Begin doesn't touch the folder");
      var r0 = Migration.ReadRecord(old); Ok(r0 != null && r0.autostart && r0.oldExe == bard && r0.fromBuild == 250, "Begin records the hand-off");
      string home = Migration.Finish(lad, lore, L);
      string lh = Migration.LoreHome(lad);
      Ok(home == lh, "Finish returns Lore's folder");
      Ok(File.ReadAllText(Path.Combine(lh, "settings.json")).Contains("SECRET-BLOB"), "settings (pairing) moved");
      Ok(File.Exists(Path.Combine(lh, "ears", "installed.txt")) && File.Exists(Path.Combine(lh, "local-api.json")), "ears and Local API file moved");
      Ok(Migration.Links.IsLink(old), "old folder is now a link");
      Ok(File.ReadAllText(Path.Combine(old, "local-api.json")).Contains("47615"), "old path still reaches the files (Stream Deck plugin, ears)");
      Ok(Migration.Run.Get(Migration.OldRunValue) == null && Migration.Run.Get(Migration.LoreRunValue) == "\"" + lore + "\"", "Start with Windows now starts Lore");
      var r1 = Migration.ReadRecord(lh); Ok(r1 != null && r1.moved && r1.loreExe == lore && r1.oldExe == bard, "record kept in Lore's folder");
      Ok(Migration.Moved(lad) && Migration.ForwardTarget(lad) == lore, "InitiaBard.exe forwards to Lore");
      // Lore starting again (no --migrated): nothing changes.
      Ok(Migration.Finish(lad, lore, L) == lh && Migration.Links.IsLink(old) && File.Exists(Path.Combine(lh, "settings.json")), "Finish again is harmless");

      // 5. Back to Initia Bard.
      string back = Migration.Rollback(lad, L);
      Ok(back == bard, "Rollback returns InitiaBard.exe");
      Ok(Directory.Exists(old) && !Migration.Links.IsLink(old) && !Directory.Exists(lh), "folder back under the old name");
      Ok(File.ReadAllText(Path.Combine(old, "settings.json")).Contains("SECRET-BLOB"), "settings back");
      Ok(Migration.Run.Get(Migration.LoreRunValue) == null && Migration.Run.Get(Migration.OldRunValue) == "\"" + bard + "\"", "Start with Windows back to Initia Bard");
      Ok(Migration.StayPut(lad) && Migration.ForwardTarget(lad) == null, "PC stays on Initia Bard");
      // And forward again by hand (--migrate-to-lore): Begin clears the stay marker.
      File.WriteAllText(dl, "lore2");
      Migration.Begin(dl, bard, 251, "2.1.251", lad);
      Ok(!Migration.StayPut(lad), "--migrate-to-lore clears the stay marker");
      Ok(Migration.Finish(lad, lore, L) == lh && Migration.Run.Get(Migration.LoreRunValue) != null, "second move works and keeps autostart");
      Migration.Rollback(lad, L);
      foreach (var n in new[] { Migration.OldRunValue, Migration.LoreRunValue }) Migration.Run.Delete(n);
    }

    // 2. Start with Windows off stays off.
    {
      Setup(false); string lad = NewLad(), bard, dl; Install(lad, out bard, out dl);
      string lore = Migration.Begin(dl, bard, 250, "2.1.250", lad);
      Migration.Finish(lad, lore, L);
      Ok(Migration.Run.Get(Migration.LoreRunValue) == null && Migration.Run.Get(Migration.OldRunValue) == null, "autostart off stays off");
      Migration.Rollback(lad, L);
      Ok(Migration.Run.Get(Migration.OldRunValue) == null, "rollback doesn't turn autostart on");
    }

    // 3. A Lore folder already there is kept aside, not merged or lost.
    {
      Setup(false); string lad = NewLad(), bard, dl; Install(lad, out bard, out dl);
      string lh = Migration.LoreHome(lad); Directory.CreateDirectory(lh); File.WriteAllText(Path.Combine(lh, "settings.json"), "{\"fresh\":1}");
      string lore = Migration.Begin(dl, bard, 250, "2.1.250", lad);
      Migration.Finish(lad, lore, L);
      Ok(File.ReadAllText(Path.Combine(lh, "settings.json")).Contains("SECRET-BLOB"), "Initia Bard's settings win");
      Ok(Directory.GetDirectories(lad, "Lore.before-migration-*").Length == 1, "the earlier Lore folder is kept aside");
    }

    // 4. Lore.exe run on a PC with Initia Bard's folder but no hand-off (downloaded by hand): still moves cleanly.
    {
      Setup(false); string lad = NewLad(), bard, dl; Install(lad, out bard, out dl);
      Migration.Run.Set(Migration.OldRunValue, "\"" + bard + "\"");
      string lore = Path.Combine(lad, "Downloads", "Lore.exe"); File.WriteAllText(lore, "lore");
      Ok(Migration.Finish(lad, lore, L) == Migration.LoreHome(lad) && Migration.Run.Get(Migration.LoreRunValue) != null, "move without a hand-off record");
      Ok(Migration.Rollback(lad, L) == null && Migration.StayPut(lad), "rollback without a known InitiaBard.exe");
    }

    // 6. Windows: a file held open in the folder (Directory.Move fails) -> keep using the old folder, move next start.
    if (win) {
      Setup(false); string lad = NewLad(), bard, dl; string old = Install(lad, out bard, out dl);
      string lore = Migration.Begin(dl, bard, 250, "2.1.250", lad);
      string home;
      using (var held = new FileStream(Path.Combine(old, "ears-data", "held.log"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        home = Migration.Finish(lad, lore, L);
      Ok(home == old && !Migration.Links.IsLink(old) && File.Exists(Path.Combine(old, "settings.json")), "locked: stays in the old folder, nothing lost");
      Ok(Migration.ReadRecord(old) != null && !Migration.ReadRecord(old).moved, "locked: record says not moved yet");
      home = Migration.Finish(lad, lore, L);
      Ok(home == Migration.LoreHome(lad) && Migration.Links.IsLink(old), "next start moves it");
      Migration.Rollback(lad, L);
    }

    // 7. Windows: the DPAPI device key written by Initia Bard still opens after the move (same entropy, same user).
    if (win) {
      Setup(false); string lad = NewLad(), bard, dl; string old = Install(lad, out bard, out dl);
      byte[] ent = Encoding.UTF8.GetBytes("InitiaBard");
      string blob = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes("device-key-123"), ent, DataProtectionScope.CurrentUser));
      File.WriteAllText(Path.Combine(old, "key.txt"), blob);
      Migration.Finish(lad, Migration.Begin(dl, bard, 250, "2.1.250", lad), L);
      string again = File.ReadAllText(Path.Combine(Migration.LoreHome(lad), "key.txt"));
      Ok(Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(again), ent, DataProtectionScope.CurrentUser)) == "device-key-123", "pairing key decrypts after the move");
      Migration.Rollback(lad, L);
    }

    // 8. The two release programs carry the names the updaters check (Updater.Verify): args are their paths.
    foreach (var a in args) {
      string want = Path.GetFileNameWithoutExtension(a);
      Ok(AssemblyName.GetAssemblyName(a).Name == want, a + " is assembly " + want);
    }

    Console.WriteLine("migration tests: " + pass + " passed, " + fail + " failed");
    if (fail > 0) { foreach (var s in log) Console.WriteLine("  log: " + s); Environment.Exit(1); }
  }
}
