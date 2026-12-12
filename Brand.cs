// Which app this is: Lore.exe ("Lore Desktop" 2.0), .NET 8, desktop/LoreDesktop.csproj, self-contained single file.
// Lore Desktop 1.0 (InitiaBard.exe, .NET Framework 4.8, build.cmd) was retired 2026-12-12 (Director's sprawl check):
// nothing builds it any more, and Lore Desktop removes an old 1.0 install it finds (Handover.RetireInitiaBard).
// The names it left behind stay fixed forever: %LOCALAPPDATA%\InitiaBard (settings, pairing, ears, Stream Deck
// token), the Local\InitiaBard mutex, DPAPI entropy and Initia's /bard/* routes.
using System;
using System.Windows.Forms;

public static class Brand {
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
  // Director, 2026-12-03: the app is Lore; "Initia Bard" is now only the name of its Pocket Bard music component.
  public const string MusicComponent = "Initia Bard";
  public const string MusicLabel = "Initia Bard music, powered by Lore";
  // What people call the retired .NET Framework app (InitiaBard.exe) when Lore Desktop talks about it.
  public const string OldApp = "Lore Desktop 1.0 (Initia Bard)";
  public static string Version { get { return Major + "." + Minor + "." + BuildInfo.Build; } }
  // Lore's release label (Director, 2026-12-04): v2.1 was the known-good point; each push to main after it is v2.2a,
  // v2.2b, ... (tools/lore-label.sh, stamped by the build). The build number above stays underneath for updates.
  public static string Label { get { return string.IsNullOrEmpty(BuildInfo.Label) ? "dev" : BuildInfo.Label; } }
  public static string LabelAndVersion { get { return Label + " (" + Version + ")"; } }
  // Retired 1.0's "Start with Windows" value: Lore Desktop removes it (Handover.RetireInitiaBard).
  public const string OtherRunValue = "Initia Bard";
}
