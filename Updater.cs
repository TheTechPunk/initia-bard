// Auto-update from Lore Desktop's public GitHub release (TheTechPunk/initia-bard, tag "lore-desktop-latest").
// If GitHub can't be reached, the same release is fetched through Initia's /bard/update with the device key.
//   1. Check a minute after start, then every 6 hours, or from the tray's "Check for updates".
//   2. A newer build is downloaded to %LOCALAPPDATA%\InitiaBard\update and must match version.json's size and
//      SHA-256, and be a program whose product name is Lore Desktop. Otherwise it is deleted and nothing changes.
//   3. Between cues: the running exe is renamed to Lore.exe.old (Windows allows that), the new one is put
//      in its place under the same name (so "Start with Windows" keeps working), started with --updated, and
//      this copy quits. If the new one can't start, the old one is put back.
//   4. The new copy waits for the old one to exit, says "Updated to ..." in the tray, and removes the .old
//      file once it has reached Initia.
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
  public static string ExePath { get { return Brand.ExePath; } }
  public static string OldPath { get { return ExePath + ".old"; } }

  // Lore Desktop's release (Brand.ReleaseTag): Lore.exe, Lore's ears (LoreEars.zip) and the Stream Deck plugin.
  // (Until 2026-12-12 the ears came from retired 1.0's "initia-bard-latest" release, which is left frozen.)
  public const string Release = "https://github.com/TheTechPunk/initia-bard/releases/download/" + Brand.ReleaseTag + "/";
  public class Found { public string version; public int build; public string file; }

  static HttpWebRequest Get(string url) {
    var req = (HttpWebRequest)WebRequest.Create(url);
    req.Timeout = 60000; req.ReadWriteTimeout = 120000; req.AllowAutoRedirect = true;
    req.UserAgent = "InitiaBard/" + Initia.Version;
    return req;
  }
  static Task<Dictionary<string, object>> GitHubInfo() {
    return Task.Run(() => {
      using (var res = (HttpWebResponse)Get(Release + "version.json").GetResponse())
      using (var r = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
        return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(r.ReadToEnd());
    });
  }
  static Task GitHubDownload(string file) {
    return Task.Run(() => {
      using (var res = (HttpWebResponse)Get(Release + Brand.ExeFile).GetResponse())
      using (var s = res.GetResponseStream()) using (var f = File.Create(file)) s.CopyTo(f);
    });
  }

  // Looks for a newer build and downloads and verifies it. Returns null when this one is current.
  public static async Task<Found> Fetch(Initia initia) {
    Dictionary<string, object> info = null; bool viaInitia = false;
    try { info = await GitHubInfo(); }
    catch (Exception e) { BardApp.Log("GitHub unreachable for updates (" + e.Message + "); asking Initia."); viaInitia = true; }
    if (viaInitia) info = await initia.UpdateInfo(); // Initia relays the same release (initia src/bardupdate.js)
    int build; int.TryParse(Initia.S(info, "build"), out build);
    string version = Initia.S(info, "version"), sha = (Initia.S(info, "sha256") ?? "").ToLowerInvariant();
    long size; long.TryParse(Initia.S(info, "size"), out size);
    if (build <= BuildInfo.Build) return null;
    if (sha.Length != 64 || size <= 0) throw new Exception("the release info is incomplete");
    Directory.CreateDirectory(Dir);
    foreach (var f in Directory.GetFiles(Dir, "*.exe")) try { File.Delete(f); } catch { }
    var file = Path.Combine(Dir, Path.GetFileNameWithoutExtension(Brand.ExeFile) + "-" + build + ".exe");
    if (viaInitia) await initia.DownloadUpdate(file); else await GitHubDownload(file);
    string why = Verify(file, size, sha);
    if (why != null) { try { File.Delete(file); } catch { } throw new Exception("the download failed its check (" + why + "), so it was deleted"); }
    return new Found { version = version, build = build, file = file };
  }

  // Size and SHA-256 only (also used for the Codex mod, CodexMod.cs). null when it matches.
  public static string Check(string file, long size, string sha) {
    var fi = new FileInfo(file);
    if (fi.Length != size) return "size " + fi.Length + ", expected " + size;
    string got;
    using (var h = SHA256.Create()) using (var s = File.OpenRead(file)) got = BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
    return got != sha ? "SHA-256 mismatch" : null;
  }

  public static string Verify(string file, long size, string sha) {
    string bad = Check(file, size, sha);
    if (bad != null) return bad;
    // A single-file .NET 8 app isn't a plain assembly: check its version resource instead.
    try { if (FileVersionInfo.GetVersionInfo(file).ProductName != Brand.Name) return "not " + Brand.Name; }
    catch { return "not a Windows program"; }
    return null;
  }

  // Puts the verified build in place and starts it. On success the caller quits at once.
  public static void Install(Found u, int fromBuild) {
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
