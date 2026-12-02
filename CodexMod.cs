// Keeps the Initia Codex mod up to date (Initia's src/codexmod.js and tools/codex-mod/Main.lua).
// The mod tells Initia the folder Codex keeps it in on this computer ("git-mapped" in Codex's mod editor). When a
// newer Main.lua is out, Initia's poll reply carries { version, sha256, size, folder, url } and this:
//   1. finds the mod's file in that folder: a .lua file (top level or one folder down) that starts with the mod's
//      header line, and whose VERSION is older than the new one. Nothing else is ever touched;
//   2. downloads the new file with the device key and checks its size, SHA-256, header and VERSION;
//   3. copies the old file to %LOCALAPPDATA%\InitiaBard\codex-backup, then swaps the new one in.
// Codex notices the change and reloads the mod, and the mod checks itself in so the Director's other computers get
// it too. The result goes back to Initia (/bard/codex/installed) either way.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

public static class CodexMod {
  public const string Header = "-- Initia link for Codex";
  static readonly Regex VersionLine = new Regex("^local VERSION = \"([0-9.]+)\"", RegexOptions.Multiline);
  public static readonly string BackupDir = Path.Combine(Setup.Home, "codex-backup");

  public static string VersionOf(string text) {
    if (text == null || !text.StartsWith(Header)) return null;
    var m = VersionLine.Match(text);
    return m.Success ? m.Groups[1].Value : null;
  }

  public static int Compare(string a, string b) {
    var x = (a ?? "").Split('.'); var y = (b ?? "").Split('.');
    for (int i = 0; i < Math.Max(x.Length, y.Length); i++) {
      int p = 0, q = 0;
      if (i < x.Length) int.TryParse(x[i], out p);
      if (i < y.Length) int.TryParse(y[i], out q);
      if (p != q) return p < q ? -1 : 1;
    }
    return 0;
  }

  // The mod's file in folder, or null. Reads only the first few KB of each .lua file.
  public static string Find(string folder) {
    var files = Directory.GetFiles(folder, "*.lua", SearchOption.TopDirectoryOnly)
      .Concat(Directory.GetDirectories(folder).SelectMany(d => { try { return Directory.GetFiles(d, "*.lua", SearchOption.TopDirectoryOnly); } catch { return new string[0]; } }));
    foreach (var f in files) {
      try {
        string head;
        using (var r = new StreamReader(f, Encoding.UTF8)) { var buf = new char[8192]; int n = r.ReadBlock(buf, 0, buf.Length); head = new string(buf, 0, n); }
        if (head.StartsWith(Header) && VersionLine.IsMatch(head)) return f;
      } catch { }
    }
    return null;
  }

  // Returns a result for /bard/codex/installed.
  public static async Task<Dictionary<string, object>> Install(Initia initia, Dictionary<string, object> job) {
    string version = Initia.S(job, "version"), folder = Initia.S(job, "folder"), url = Initia.S(job, "url"), sha = (Initia.S(job, "sha256") ?? "").ToLowerInvariant();
    long size; long.TryParse(Initia.S(job, "size"), out size);
    var done = Initia.D("version", version);
    string tmp = null;
    try {
      if (string.IsNullOrEmpty(version) || sha.Length != 64 || size <= 0) throw new Exception("the update info is incomplete");
      if (url == null || url != "/bard/codex/mod") throw new Exception("bad download link");
      if (string.IsNullOrEmpty(folder) || !Path.IsPathRooted(folder) || !Directory.Exists(folder))
        throw new Exception("Codex's mod folder isn't on this computer: " + folder);
      string target = Find(folder);
      if (target == null) throw new Exception("no Initia mod file (Main.lua) in " + folder);
      done["file"] = Path.GetFileName(target);
      string have = VersionOf(File.ReadAllText(target, Encoding.UTF8));
      done["from"] = have;
      if (Compare(have, version) >= 0) { done["ok"] = true; done["note"] = "already " + have; return done; }

      tmp = target + ".part";
      await initia.DownloadCodexMod(tmp);
      string why = Updater.Check(tmp, size, sha);
      if (why != null) throw new Exception("the download failed its check (" + why + ")");
      string text = File.ReadAllText(tmp, Encoding.UTF8);
      if (VersionOf(text) != version) throw new Exception("the download isn't the Initia mod " + version);

      Directory.CreateDirectory(BackupDir);
      File.Copy(target, Path.Combine(BackupDir, Path.GetFileNameWithoutExtension(target) + "-" + (have ?? "old") + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".lua"), true);
      // Same bytes as Initia's copy, written in place (Codex watches this file).
      File.Copy(tmp, target, true);
      File.Delete(tmp); tmp = null;
      if (Updater.Check(target, size, sha) != null) throw new Exception("the file on disk doesn't match after writing");
      done["ok"] = true;
    } catch (Exception e) {
      done["ok"] = false; done["error"] = e.Message;
    } finally {
      if (tmp != null) try { File.Delete(tmp); } catch { }
    }
    return done;
  }
}
