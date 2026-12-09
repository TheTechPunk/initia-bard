// Everything Initia Bard changes on a computer, all for the current Windows user only (no admin rights):
//   - Java Access Bridge on: HKCU\...\Accessibility "Configuration" gets "oracle_javaaccessbridge", and
//     %USERPROFILE%\.accessibility.properties names the bridge. Both are undone by TurnOffBridge().
//   - A copy of Pocket Bard's own windowsaccessbridge-64.dll (and the VC runtime DLLs beside it) in
//     %LOCALAPPDATA%\InitiaBard\jab: Windows refuses to load it straight from the Store app's folder.
//   - Settings (Initia address, this computer's device key encrypted with DPAPI) in %LOCALAPPDATA%\InitiaBard.
//   - Optional "Start with Windows": HKCU\...\Run "Initia Bard".
//   - Installed (Install.cs): %LOCALAPPDATA%\Programs\Initia Bard, shortcuts, and a Settings › Apps entry.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

public class BardSettings {
  public string url = "https://app.initia-ds.com";
  public string deviceName = Environment.MachineName;
  public string deviceKey;        // DPAPI (CurrentUser), base64
  public string deviceId;
  public string jabDir;
  public int pollSeconds = 2;
  public bool localApi;           // Stream Deck keys (LocalApi.cs): off until ticked in the tray menu
  public string portraitsDir = @"D:\Draw Steel\Portraits"; // Lore's portrait drafts are saved here (the Filen-synced folder)
  public bool installDeclined;    // "Don't ask again" on the install offer (Install.cs)
  public bool table;              // Table display (Table.cs): Initia paired this PC for music + recording only
}

public static class Setup {
  static string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InitiaBard");
  public static string Home { get { return home; } }
  // Test seam (tests/LoreDesktop.Tests): point the settings folder somewhere else. The app never calls it.
  internal static void UseHome(string dir) { home = dir; }
  static string SettingsFile { get { return Path.Combine(Home, "settings.json"); } }
  public static string LogFile { get { return Path.Combine(Home, Brand.LogName); } }
  public static string JabDir { get { return Path.Combine(Home, "jab"); } }
  const string AccKey = @"Software\Microsoft\Windows NT\CurrentVersion\Accessibility";
  const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
  const string BridgeName = "oracle_javaaccessbridge";
  static readonly string PropsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".accessibility.properties");

  public static BardSettings Load() {
    try { if (File.Exists(SettingsFile)) return new JavaScriptSerializer().Deserialize<BardSettings>(File.ReadAllText(SettingsFile)) ?? new BardSettings(); } catch { }
    return new BardSettings();
  }
  public static void Save(BardSettings s) {
    Directory.CreateDirectory(Home);
    File.WriteAllText(SettingsFile, new JavaScriptSerializer().Serialize(s), new UTF8Encoding(false));
  }

  public static string Protect(string plain) {
    return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Encoding.UTF8.GetBytes("InitiaBard"), DataProtectionScope.CurrentUser));
  }
  public static string Unprotect(string b64) {
    if (string.IsNullOrEmpty(b64)) return null;
    try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(b64), Encoding.UTF8.GetBytes("InitiaBard"), DataProtectionScope.CurrentUser)); } catch { return null; }
  }

  /* ---------- Java Access Bridge ---------- */
  public static bool BridgeOn() {
    using (var k = Registry.CurrentUser.OpenSubKey(AccKey)) {
      var v = k == null ? null : k.GetValue("Configuration") as string;
      return v != null && v.Split(',').Any(x => x.Trim() == BridgeName) && File.Exists(PropsFile);
    }
  }
  public static void TurnOnBridge() {
    using (var k = Registry.CurrentUser.CreateSubKey(AccKey)) {
      var v = (k.GetValue("Configuration") as string) ?? "";
      var parts = v.Split(',').Select(x => x.Trim()).Where(x => x != "").ToList();
      if (!parts.Contains(BridgeName)) parts.Add(BridgeName);
      k.SetValue("Configuration", string.Join(",", parts));
    }
    if (!File.Exists(PropsFile))
      File.WriteAllText(PropsFile, "assistive_technologies=com.sun.java.accessibility.AccessBridge\nscreen_magnifier_present=true\n", new UTF8Encoding(false));
  }
  public static void TurnOffBridge() {
    using (var k = Registry.CurrentUser.OpenSubKey(AccKey, true)) {
      if (k != null) {
        var v = (k.GetValue("Configuration") as string) ?? "";
        k.SetValue("Configuration", string.Join(",", v.Split(',').Select(x => x.Trim()).Where(x => x != "" && x != BridgeName)));
      }
    }
    try { if (File.Exists(PropsFile) && File.ReadAllText(PropsFile).Contains("com.sun.java.accessibility.AccessBridge")) File.Delete(PropsFile); } catch { }
  }

  // The folder holding a usable bridge DLL, or null.
  public static string BridgeDllFolder(BardSettings s) {
    foreach (var d in new[] { s.jabDir, JabDir }) if (!string.IsNullOrEmpty(d) && File.Exists(Path.Combine(d, "windowsaccessbridge-64.dll"))) return d;
    return null;
  }
  // Copy the bridge DLL (and the VC runtime DLLs next to it) from Pocket Bard's bundled Java runtime.
  public static string CopyBridgeDll(string pocketBardFolder) {
    if (string.IsNullOrEmpty(pocketBardFolder)) throw new Exception("Open Pocket Bard first, so Initia Bard can find its folder.");
    string dll = null;
    // The package folder (one or two levels up from the exe) holds the bundled runtime.
    foreach (var root in new[] { pocketBardFolder, Path.GetDirectoryName(pocketBardFolder) }.Where(x => x != null)) {
      try { dll = Directory.EnumerateFiles(root, "windowsaccessbridge-64.dll", SearchOption.AllDirectories).FirstOrDefault(); } catch { }
      if (dll != null) break;
    }
    if (dll == null) throw new Exception("Couldn't find windowsaccessbridge-64.dll in Pocket Bard's folder (" + pocketBardFolder + ").");
    Directory.CreateDirectory(JabDir);
    var src = Path.GetDirectoryName(dll);
    foreach (var f in Directory.GetFiles(src, "*.dll")) {
      var n = Path.GetFileName(f).ToLowerInvariant();
      if (n == "windowsaccessbridge-64.dll" || n.StartsWith("vcruntime") || n.StartsWith("msvcp") || n.StartsWith("api-ms-win") || n == "ucrtbase.dll")
        File.Copy(f, Path.Combine(JabDir, Path.GetFileName(f)), true);
    }
    return JabDir;
  }

  /* ---------- start with Windows ---------- */
  public static bool Autostart {
    get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(Brand.RunValue) != null; }
    set { SetAutostart(value, Brand.ExePath); }
  }
  // exe: the copy Windows starts (Install.cs points it at the installed one).
  public static void SetAutostart(bool on, string exe) {
    using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) {
      if (on) k.SetValue(Brand.RunValue, "\"" + exe + "\"");
      else if (k.GetValue(Brand.RunValue) != null) k.DeleteValue(Brand.RunValue);
    }
  }
}
