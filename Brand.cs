// Which app this build is. One source, two builds:
//   - InitiaBard.exe: .NET Framework 4.8, build.cmd (csc that ships with Windows). The fallback, self-updating as before.
//   - Lore.exe ("Lore Desktop", LORE_DESKTOP defined): .NET 8, desktop/LoreDesktop.csproj, self-contained single file.
// They share %LOCALAPPDATA%\InitiaBard (settings, pairing, ears, Stream Deck token) and the single-instance mutex, so
// they never run at the same time and either one picks up where the other left off.
using System;
using System.Windows.Forms;

public static class Brand {
#if LORE_DESKTOP
  public const bool IsLore = true;
  public const string Name = "Lore Desktop";
  public const string ExeFile = "Lore.exe";
  public const int Major = 2, Minor = 0;
  public const string ReleaseTag = "lore-desktop-latest";
  public const string RunValue = "Lore Desktop";
  public const string InstallFolder = "Lore Desktop";
  public const string UninstallKey = "LoreDesktop";
  public const string ShortcutTitle = "Lore Desktop";
  public const string LogName = "lore-desktop.log";
  public static string ExePath { get { return Environment.ProcessPath; } }
#else
  public const bool IsLore = false;
  public const string Name = "Initia Bard";
  public const string ExeFile = "InitiaBard.exe";
  public const int Major = 2, Minor = 1;
  public const string ReleaseTag = "initia-bard-latest";
  public const string RunValue = "Initia Bard";
  public const string InstallFolder = "Initia Bard";
  public const string UninstallKey = "InitiaBard";
  public const string ShortcutTitle = "Lore (Initia Bard)";
  public const string LogName = "initia-bard.log";
  public static string ExePath { get { return Application.ExecutablePath; } }
#endif
  // Director, 2026-12-03: the app is Lore; "Initia Bard" is now only the name of its Pocket Bard music component.
  public const string MusicComponent = "Initia Bard";
  public const string MusicLabel = "Initia Bard music, powered by Lore";
  // What people call the old .NET Framework app (InitiaBard.exe) when Lore Desktop 2.0 talks about it.
  public const string OldApp = "Lore Desktop 1.0 (Initia Bard)";
  public static string Version { get { return Major + "." + Minor + "." + BuildInfo.Build; } }
  // Lore's release label (Director, 2026-12-04): v2.1 was the known-good point; each push to main after it is v2.2a,
  // v2.2b, ... (tools/lore-label.sh, stamped by the build). The build number above stays underneath for updates.
  public static string Label { get { return string.IsNullOrEmpty(BuildInfo.Label) ? "dev" : BuildInfo.Label; } }
  public static string LabelAndVersion { get { return Label + " (" + Version + ")"; } }
  // The other app's "Start with Windows" value: installing one hands Start with Windows over from the other.
  public const string OtherRunValue = IsLore ? "Initia Bard" : "Lore Desktop";
}
