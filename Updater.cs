// Auto-update from Initia Bard's public GitHub release (TheTechPunk/initia-bard, tag "initia-bard-latest").
// If GitHub can't be reached, the same release is fetched through Initia's /bard/update with the device key.
//   1. Check a minute after start, then every 6 hours, or from the tray's "Check for updates".
//   2. A newer build is downloaded to %LOCALAPPDATA%\InitiaBard\update and must match version.json's size and
//      SHA-256, and be a .NET program named InitiaBard. Otherwise it is deleted and nothing changes.
//   3. Between cues: the running exe is renamed to InitiaBard.exe.old (Windows allows that), the new one is put
//      in its place under the same name (so "Start with Windows" keeps working), started with --updated, and
//      this copy quits. If the new one can't start, the old one is put back.
//   4. The new copy waits for the old one to exit, says "Updated to ..." in the tray, and removes the .old
//      file once it has reached Initia.
// Two programs share the release (Brand.cs): InitiaBard.exe (version.json size/sha256) and Lore.exe (loreSize/
// loreSha256), same build number. Each updates to its own file and only accepts a program with its own name.
// The InitiaBard build moves to Lore instead (Migration.cs) when version.json says "migrate": true (the Director's
// switch, repository variable LORE_MIGRATE) or after "--migrate-to-lore", unless this PC went back (stay marker).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;

public static class Updater {
  public static readonly string Dir = Path.Combine(Setup.Home, "update");
  public static string ExePath { get { return Application.ExecutablePath; } }
  public static string OldPath { get { return ExePath + ".old"; } }

  public const string Release = "https://github.com/TheTechPunk/initia-bard/releases/download/initia-bard-latest/";
  public class Found { public string version; public int build; public string file; public bool migrate; }

  static HttpWebRequest Get(string url) {
    var req = (HttpWebRequest)WebRequest.Create(url);
    req.Timeout = 60000; req.ReadWriteTimeout = 120000; req.AllowAutoRedirect = true;
    req.UserAgent = Brand.UserAgent;
    return req;
  }
  static Task<Dictionary<string, object>> GitHubInfo() {
    return Task.Run(() => {
      using (var res = (HttpWebResponse)Get(Release + "version.json").GetResponse())
      using (var r = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
        return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(r.ReadToEnd());
    });
  }
  static Task GitHubDownload(string file, string name) {
    return Task.Run(() => {
      using (var res = (HttpWebResponse)Get(Release + name).GetResponse())
      using (var s = res.GetResponseStream()) using (var f = File.Create(file)) s.CopyTo(f);
    });
  }

  // Looks for a newer build and downloads and verifies it. Returns null when this one is current.
  public static async Task<Found> Fetch(Initia initia) {
    Dictionary<string, object> info = null; bool viaInitia = false;
    try { info = await GitHubInfo(); }
    catch (Exception e) { BardApp.Log("GitHub unreachable for updates (" + e.Message + "); asking Initia."); viaInitia = true; }
    if (viaInitia) info = await initia.UpdateInfo(); // C# 5: no await inside catch
    int build; int.TryParse(Initia.S(info, "build"), out build);
    string version = Initia.S(info, "version");
    // Initia Bard -> Lore: the switch, or by hand.
    if (!Brand.IsLore && (Migration.Forced || (Initia.S(info, "migrate") == "True" && !Migration.StayPut(Brand.LocalAppData)))) {
      string lsha = (Initia.S(info, "loreSha256") ?? "").ToLowerInvariant(); long lsize; long.TryParse(Initia.S(info, "loreSize"), out lsize);
      if (lsha.Length == 64 && lsize > 0) {
        var lf = await Download(initia, viaInitia, build, "Lore.exe", lsize, lsha, "Lore");
        Migration.Forced = false;
        return new Found { version = version, build = build, file = lf, migrate = true };
      }
      if (Migration.Forced) { Migration.Forced = false; throw new Exception("this release has no Lore.exe yet"); }
    }
    if (build <= BuildInfo.Build) return null;
    string sha = (Initia.S(info, Brand.IsLore ? "loreSha256" : "sha256") ?? "").ToLowerInvariant();
    long size; long.TryParse(Initia.S(info, Brand.IsLore ? "loreSize" : "size"), out size);
    if (sha.Length != 64 || size <= 0) throw new Exception("the release info is incomplete");
    var file = await Download(initia, viaInitia, build, Brand.ExeFile, size, sha, Brand.Assembly);
    return new Found { version = version, build = build, file = file };
  }

  static async Task<string> Download(Initia initia, bool viaInitia, int build, string name, long size, string sha, string assembly) {
    Directory.CreateDirectory(Dir);
    foreach (var f in Directory.GetFiles(Dir, "*.exe")) try { File.Delete(f); } catch { }
    var file = Path.Combine(Dir, Path.GetFileNameWithoutExtension(name) + "-" + build + ".exe");
    if (viaInitia) await initia.DownloadUpdate(file, name); else await GitHubDownload(file, name);
    string why = Verify(file, size, sha, assembly);
    if (why != null) { try { File.Delete(file); } catch { } throw new Exception("the download failed its check (" + why + "), so it was deleted"); }
    return file;
  }

  // Size and SHA-256 only (also used for the Codex mod, CodexMod.cs). null when it matches.
  public static string Check(string file, long size, string sha) {
    var fi = new FileInfo(file);
    if (fi.Length != size) return "size " + fi.Length + ", expected " + size;
    string got;
    using (var h = SHA256.Create()) using (var s = File.OpenRead(file)) got = BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
    return got != sha ? "SHA-256 mismatch" : null;
  }

  public static string Verify(string file, long size, string sha, string assembly) {
    string bad = Check(file, size, sha);
    if (bad != null) return bad;
    try { if (AssemblyName.GetAssemblyName(file).Name != assembly) return "not " + (assembly == "Lore" ? "Lore" : "Initia Bard"); }
    catch { return "not a .NET program"; }
    return null;
  }

  // Puts the verified build in place and starts it. On success the caller quits at once.
  public static void Install(Found u, int fromBuild) {
    if (u.migrate) {
      // Initia Bard -> Lore (Migration.cs): Lore.exe goes next to this exe; nothing else changes until Lore runs.
      string lore = Migration.Begin(u.file, ExePath, fromBuild, Initia.Version, Brand.LocalAppData);
      Process.Start(new ProcessStartInfo(lore, "--migrated " + fromBuild) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(lore) });
      try { File.Delete(u.file); } catch { }
      return;
    }
    if (File.Exists(OldPath)) File.Delete(OldPath);
    File.Move(ExePath, OldPath);
    try {
      File.Copy(u.file, ExePath);
      Process.Start(new ProcessStartInfo(ExePath, "--updated " + fromBuild) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(ExePath) });
    } catch {
      try { if (File.Exists(ExePath)) File.Delete(ExePath); File.Move(OldPath, ExePath); } catch { }
      throw;
    }
    try { File.Delete(u.file); } catch { }
  }

  // After an update: the old copy is no longer needed once this one has reached Initia.
  public static void Cleanup() {
    try { if (File.Exists(OldPath)) File.Delete(OldPath); } catch { }
  }
}
