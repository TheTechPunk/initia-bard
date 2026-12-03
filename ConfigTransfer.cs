// Moving a setup to a new install or PC: "Export config..." writes one .loreconfig file, "Import config..." (or
// double-clicking the file, or Lore Desktop's first run) reads it back. Both apps have both.
//
// A .loreconfig is a zip: manifest.json plus the small settings files from %LOCALAPPDATA%\InitiaBard (Initia address,
// device name, polling, Stream Deck keys on/off, portraits folder; Lore's face; mic and headset; Lore's music device;
// Pocket Bard's saved library scan). It never holds the device key: that stays encrypted on its PC, so the same PC
// keeps its pairing and a new PC pairs once with a code. Importing keeps this PC's own pairing and Java bridge folder.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

public static class ConfigTransfer {
  public const string Extension = ".loreconfig";
  // File in %LOCALAPPDATA%\InitiaBard -> what it is (for the manifest and the import summary).
  static readonly string[][] Files = {
    new[] { "settings.json", "Initia address, device name, Stream Deck keys, portraits folder" },
    new[] { "face.json", "Lore's face: on/off, position, chat window" },
    new[] { "mic-settings.json", "Lore's mic, headset beep, backup" },
    new[] { "music-device.json", "Lore's music device" },
    new[] { "pb-catalog.json", "Pocket Bard's saved library scan" },
  };
  // Never leave the PC: the DPAPI-encrypted key only opens on this Windows user anyway, and the rest is this PC's.
  static readonly string[] PcOnly = { "deviceKey", "deviceId", "jabDir" };
  static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };

  public static string DefaultFolder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Lore"); } }

  // Writes the file. Returns the list of what went in.
  public static List<string> Export(string path) {
    var what = new List<string>();
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
    string tmp = path + ".tmp";
    if (File.Exists(tmp)) File.Delete(tmp);
    using (var z = ZipFile.Open(tmp, ZipArchiveMode.Create)) {
      foreach (var f in Files) {
        string src = Path.Combine(Setup.Home, f[0]);
        if (!File.Exists(src)) continue;
        string text = File.ReadAllText(src);
        if (f[0] == "settings.json") {
          var d = Json.Deserialize<Dictionary<string, object>>(text) ?? new Dictionary<string, object>();
          foreach (var k in PcOnly) d.Remove(k);
          text = Json.Serialize(d);
        }
        Add(z, f[0], text);
        what.Add(f[1]);
      }
      Add(z, "manifest.json", Json.Serialize(new Dictionary<string, object> {
        { "kind", "loreconfig" }, { "v", 1 }, { "app", Brand.Name }, { "version", Brand.Version },
        { "machine", Environment.MachineName }, { "at", DateTime.UtcNow.ToString("o") }, { "files", what },
      }));
    }
    if (File.Exists(path)) File.Delete(path);
    File.Move(tmp, path);
    BardApp.Log("Exported config to " + path + " (" + what.Count + " parts).");
    return what;
  }

  // Reads a .loreconfig into %LOCALAPPDATA%\InitiaBard. Keeps this PC's pairing. Returns what was imported.
  public static List<string> Import(string path) {
    var what = new List<string>();
    using (var z = ZipFile.OpenRead(path)) {
      var m = z.GetEntry("manifest.json");
      if (m == null) throw new Exception("this isn't a Lore config file");
      var man = Json.Deserialize<Dictionary<string, object>>(Read(m));
      if (Initia.S(man, "kind") != "loreconfig") throw new Exception("this isn't a Lore config file");
      Directory.CreateDirectory(Setup.Home);
      foreach (var f in Files) {
        var e = z.GetEntry(f[0]);
        if (e == null || e.Length > 64L * 1024 * 1024) continue;
        string text = Read(e), target = Path.Combine(Setup.Home, f[0]);
        var incoming = Json.Deserialize<Dictionary<string, object>>(text); // must be JSON
        if (f[0] == "settings.json") {
          var mine = File.Exists(target) ? Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(target)) ?? new Dictionary<string, object>() : new Dictionary<string, object>();
          foreach (var k in PcOnly) incoming.Remove(k);
          foreach (var k in PcOnly) if (mine.ContainsKey(k)) incoming[k] = mine[k];
          if (!incoming.ContainsKey("deviceName") || Initia.S(man, "machine") != Environment.MachineName) incoming["deviceName"] = Environment.MachineName;
          text = Json.Serialize(incoming);
        }
        if (File.Exists(target)) File.Copy(target, target + ".before-import", true);
        File.WriteAllText(target, text, new UTF8Encoding(false));
        what.Add(f[1]);
      }
    }
    BardApp.Log("Imported config from " + path + " (" + what.Count + " parts).");
    return what;
  }

  static void Add(ZipArchive z, string name, string text) {
    var e = z.CreateEntry(name, CompressionLevel.Optimal);
    using (var w = new StreamWriter(e.Open(), new UTF8Encoding(false))) w.Write(text);
  }
  static string Read(ZipArchiveEntry e) { using (var r = new StreamReader(e.Open(), Encoding.UTF8)) return r.ReadToEnd(); }

  /* ---------- the dialogs (tray, Config, first run) ---------- */
  public static void ExportWithDialog() {
    try {
      Directory.CreateDirectory(DefaultFolder);
      using (var d = new SaveFileDialog { Title = "Export config for Lore Desktop", Filter = "Lore config (*" + Extension + ")|*" + Extension, InitialDirectory = DefaultFolder, FileName = Environment.MachineName + Extension, OverwritePrompt = true }) {
        if (d.ShowDialog() != DialogResult.OK) return;
        var what = Export(d.FileName);
        MessageBox.Show("Saved " + Path.GetFileName(d.FileName) + ":\n\n- " + string.Join("\n- ", what) + "\n\nYour device key isn't in the file: on another PC, pair once with a code.", Brand.Name);
      }
    } catch (Exception e) { BardApp.Log("Export failed: " + e.Message); MessageBox.Show("Couldn't export: " + e.Message, Brand.Name); }
  }

  // true when something was imported (the caller restarts or reloads).
  public static bool ImportWithDialog(string path) {
    try {
      if (path == null) {
        using (var d = new OpenFileDialog { Title = "Import a Lore config", Filter = "Lore config (*" + Extension + ")|*" + Extension, InitialDirectory = Directory.Exists(DefaultFolder) ? DefaultFolder : null }) {
          if (d.ShowDialog() != DialogResult.OK) return false;
          path = d.FileName;
        }
      }
      var what = Import(path);
      MessageBox.Show("Imported:\n\n- " + string.Join("\n- ", what) + (Setup.Unprotect(Setup.Load().deviceKey) == null ? "\n\nNext: pair this PC with Initia (Setup opens)." : ""), Brand.Name);
      return true;
    } catch (Exception e) { BardApp.Log("Import failed: " + e.Message); MessageBox.Show("Couldn't import: " + e.Message, Brand.Name); return false; }
  }

  // Double-clicking a .loreconfig opens it with this app (HKCU, no admin). Lore Desktop registers it at install.
  public static void RegisterFileType(string exe) {
    using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + Extension)) k.SetValue("", "LoreDesktop.Config");
    using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\LoreDesktop.Config")) k.SetValue("", "Lore config");
    using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\LoreDesktop.Config\DefaultIcon")) k.SetValue("", "\"" + exe + "\",0");
    using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\LoreDesktop.Config\shell\open\command")) k.SetValue("", "\"" + exe + "\" --import \"%1\"");
  }
  public static void UnregisterFileType() {
    try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\LoreDesktop.Config", false); } catch { }
    try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + Extension)) if (k == null || Convert.ToString(k.GetValue("")) != "LoreDesktop.Config") return; Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + Extension, false); } catch { }
  }
}
