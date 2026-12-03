// Which app this build is. One source, two builds per release (build.cmd, BARD_NAME):
//   - Lore.exe (assembly "Lore"): the Lore desktop app, the new name.
//   - InitiaBard.exe (assembly "InitiaBard"): the same code under the old name. Installed copies of Initia Bard only
//     ever download InitiaBard.exe and only accept a program whose assembly is named InitiaBard (Updater.Verify in
//     every release so far), so this build is the bridge that carries them over (Migration.cs, MIGRATION.md).
// Names people see come from here. Things that must never change across the rename stay fixed on purpose:
//   - the single-instance mutex (Local\InitiaBard), so Initia Bard and Lore can never run side by side;
//   - the DPAPI entropy "InitiaBard" (Setup.Protect), or the saved device key (the pairing) could not be read;
//   - Initia's /bard/* routes (Cloudflare Access bypasses bard/* for the device key).
using System;
using System.IO;

public static class Brand {
  public static readonly string Assembly = typeof(Brand).Assembly.GetName().Name;
  public static bool IsLore { get { return Assembly == "Lore"; } }
  public static string Name { get { return IsLore ? "Lore" : "Initia Bard"; } }
  public static string ExeFile { get { return Assembly + ".exe"; } }
  // HKCU Run value for "Start with Windows".
  public static string RunValue { get { return Name; } }
  public static string UserAgent { get { return Assembly + "/" + Initia.Version; } }
  public const string Mutex = @"Local\InitiaBard";
  public const string DpapiEntropy = "InitiaBard";

  public static string LocalAppData { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }
  public static string OldHome { get { return Path.Combine(LocalAppData, Migration.OldDirName); } }
  public static string LoreHome { get { return Path.Combine(LocalAppData, Migration.LoreDirName); } }

  // Where settings, logs, ears and the Local API file live. After the move %LOCALAPPDATA%\InitiaBard is a junction to
  // %LOCALAPPDATA%\Lore, so both names reach the same files (old tools, the Stream Deck plugin, a rollback).
  // Lore uses its own folder once it exists; the InitiaBard build always uses the old name.
  public static string Home {
    get {
      if (IsLore && (Directory.Exists(LoreHome) || !Directory.Exists(OldHome))) return LoreHome;
      return OldHome;
    }
  }
  public static string LogName { get { return IsLore ? "lore.log" : "initia-bard.log"; } }
}
