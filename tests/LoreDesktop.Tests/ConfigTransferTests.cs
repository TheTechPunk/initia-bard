// .loreconfig export/import: the device key, device id and Java bridge folder never leave a PC, and importing keeps
// this PC's own pairing.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Xunit;

namespace LoreDesktop.Tests {
  public class ConfigTransferTests : IDisposable {
    readonly List<TempHome> homes = new List<TempHome>();
    readonly string files = Path.Combine(Path.GetTempPath(), "lore-tests", "cfg-" + Guid.NewGuid().ToString("N"));
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    public ConfigTransferTests() { Directory.CreateDirectory(files); }
    public void Dispose() { foreach (var h in homes) h.Dispose(); try { Directory.Delete(files, true); } catch { } }

    TempHome NewHome() { var h = new TempHome(); homes.Add(h); return h; }

    const string SourceSettings = "{\"url\":\"https://app.initia-ds.com\",\"deviceName\":\"GAME-PC\",\"deviceKey\":\"SECRET-ENCRYPTED\",\"deviceId\":\"dev1\",\"jabDir\":\"C:\\\\jab\",\"pollSeconds\":3,\"localApi\":true,\"portraitsDir\":\"D:\\\\P\"}";

    // A source PC with settings (including its pairing), Lore's face and mic; exported to a file.
    string ExportFromSourcePc() {
      var h = NewHome();
      h.Write("settings.json", SourceSettings);
      h.Write("face.json", "{\"on\":true,\"right\":1200,\"bottom\":800}");
      h.Write("mic-settings.json", "{\"on\":true,\"device\":\"Elgato Wave:3\",\"beepLocal\":true}");
      string f = Path.Combine(files, "source" + ConfigTransfer.Extension);
      ConfigTransfer.Export(f);
      return f;
    }

    static Dictionary<string, string> Entries(string zip) {
      var d = new Dictionary<string, string>();
      using (var z = ZipFile.OpenRead(zip))
        foreach (var e in z.Entries) using (var r = new StreamReader(e.Open(), Encoding.UTF8)) d[e.FullName] = r.ReadToEnd();
      return d;
    }

    static string MakeZip(string path, Dictionary<string, string> entries) {
      if (File.Exists(path)) File.Delete(path);
      using (var z = ZipFile.Open(path, ZipArchiveMode.Create))
        foreach (var kv in entries) using (var w = new StreamWriter(z.CreateEntry(kv.Key).Open(), new UTF8Encoding(false))) w.Write(kv.Value);
      return path;
    }

    static string Manifest(string machine) {
      return Json.Serialize(new Dictionary<string, object> { { "kind", "loreconfig" }, { "v", 1 }, { "app", Brand.Name }, { "machine", machine } });
    }

    [Fact]
    public void Export_never_holds_pc_only_values() {
      string f = ExportFromSourcePc();
      var e = Entries(f);
      Assert.Contains("settings.json", e.Keys);
      var s = Json.Deserialize<Dictionary<string, object>>(e["settings.json"]);
      Assert.False(s.ContainsKey("deviceKey"));
      Assert.False(s.ContainsKey("deviceId"));
      Assert.False(s.ContainsKey("jabDir"));
      Assert.DoesNotContain("SECRET", e["settings.json"]);
      Assert.DoesNotContain("dev1", e["settings.json"]);
      // The rest travels.
      Assert.Equal("https://app.initia-ds.com", s["url"]);
      Assert.Equal(true, s["localApi"]);
      Assert.Equal(3, s["pollSeconds"]);
      Assert.Equal("D:\\P", s["portraitsDir"]);
    }

    [Fact]
    public void Export_writes_manifest_and_only_files_that_exist() {
      string f = ExportFromSourcePc();
      var e = Entries(f);
      Assert.Equal(new[] { "face.json", "manifest.json", "mic-settings.json", "settings.json" }, e.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
      var m = Json.Deserialize<Dictionary<string, object>>(e["manifest.json"]);
      Assert.Equal("loreconfig", m["kind"]);
      Assert.Equal(1, m["v"]);
      Assert.Equal(Brand.Name, m["app"]);
      Assert.Equal(Brand.Version, m["version"]);
      Assert.Equal(Environment.MachineName, m["machine"]);
      Assert.Equal(3, ((System.Collections.ICollection)m["files"]).Count);
      Assert.False(File.Exists(f + ".tmp"));
      // Face and mic go as they are.
      Assert.Equal("{\"on\":true,\"right\":1200,\"bottom\":800}", e["face.json"]);
    }

    [Fact]
    public void Export_replaces_an_existing_file() {
      string f = Path.Combine(files, "again" + ConfigTransfer.Extension);
      File.WriteAllText(f, "old");
      var h = NewHome(); h.Write("face.json", "{\"on\":false}");
      var what = ConfigTransfer.Export(f);
      Assert.Single(what);
      Assert.Equal("{\"on\":false}", Entries(f)["face.json"]);
    }

    [Fact]
    public void Round_trip_keeps_this_pcs_pairing() {
      string f = ExportFromSourcePc();
      var target = NewHome();
      target.Write("settings.json", "{\"deviceKey\":\"THIS-PC-KEY\",\"deviceId\":\"dev2\",\"jabDir\":\"D:\\\\myjab\",\"localApi\":false}");
      var what = ConfigTransfer.Import(f);
      Assert.Equal(3, what.Count);
      var s = target.ReadJson("settings.json");
      Assert.Equal("THIS-PC-KEY", s["deviceKey"]);
      Assert.Equal("dev2", s["deviceId"]);
      Assert.Equal("D:\\myjab", s["jabDir"]);
      Assert.Equal(true, s["localApi"]);           // from the file
      Assert.Equal("D:\\P", s["portraitsDir"]);
      Assert.Equal(3, s["pollSeconds"]);
      Assert.Equal("{\"on\":true,\"right\":1200,\"bottom\":800}", target.Read("face.json"));
      Assert.Contains("Elgato", target.Read("mic-settings.json"));
      // The old settings are kept beside the new ones.
      Assert.Contains("THIS-PC-KEY", target.Read("settings.json.before-import"));
      Assert.Contains("\"localApi\":false", target.Read("settings.json.before-import"));
      // And the app reads the result.
      var b = Setup.Load();
      Assert.Equal("THIS-PC-KEY", b.deviceKey);
      Assert.True(b.localApi);
      Assert.Equal(3, b.pollSeconds);
    }

    [Fact]
    public void Import_on_a_new_pc_brings_no_key() {
      string f = ExportFromSourcePc();
      var target = NewHome();
      ConfigTransfer.Import(f);
      var s = target.ReadJson("settings.json");
      Assert.False(s.ContainsKey("deviceKey"));
      Assert.False(s.ContainsKey("deviceId"));
      Assert.False(s.ContainsKey("jabDir"));
      Assert.False(File.Exists(target.PathOf("settings.json.before-import")));
      var b = Setup.Load();
      Assert.Null(b.deviceKey);
      Assert.Equal("https://app.initia-ds.com", b.url);
    }

    [Fact]
    public void Import_drops_a_key_smuggled_into_the_file() {
      var target = NewHome();
      string f = MakeZip(Path.Combine(files, "smuggled" + ConfigTransfer.Extension), new Dictionary<string, string> {
        { "manifest.json", Manifest(Environment.MachineName) },
        { "settings.json", "{\"deviceKey\":\"EVIL\",\"deviceId\":\"evil\",\"jabDir\":\"C:\\\\evil\",\"localApi\":true}" },
      });
      ConfigTransfer.Import(f);
      var text = target.Read("settings.json");
      Assert.DoesNotContain("EVIL", text, StringComparison.OrdinalIgnoreCase);
      Assert.Contains("\"localApi\":true", text);
    }

    [Fact]
    public void Import_from_another_pc_takes_this_pcs_name() {
      var target = NewHome();
      string f = MakeZip(Path.Combine(files, "other" + ConfigTransfer.Extension), new Dictionary<string, string> {
        { "manifest.json", Manifest("SOME-OTHER-PC") },
        { "settings.json", "{\"deviceName\":\"SOME-OTHER-PC\"}" },
      });
      ConfigTransfer.Import(f);
      Assert.Equal(Environment.MachineName, target.ReadJson("settings.json")["deviceName"]);
    }

    [Fact]
    public void Import_from_this_pc_keeps_a_chosen_name() {
      var target = NewHome();
      string f = MakeZip(Path.Combine(files, "same" + ConfigTransfer.Extension), new Dictionary<string, string> {
        { "manifest.json", Manifest(Environment.MachineName) },
        { "settings.json", "{\"deviceName\":\"Director's PC\"}" },
      });
      ConfigTransfer.Import(f);
      Assert.Equal("Director's PC", target.ReadJson("settings.json")["deviceName"]);
    }

    [Fact]
    public void Import_without_a_name_gets_this_pcs_name() {
      var target = NewHome();
      string f = MakeZip(Path.Combine(files, "noname" + ConfigTransfer.Extension), new Dictionary<string, string> {
        { "manifest.json", Manifest(Environment.MachineName) },
        { "settings.json", "{\"localApi\":true}" },
      });
      ConfigTransfer.Import(f);
      Assert.Equal(Environment.MachineName, target.ReadJson("settings.json")["deviceName"]);
    }

    [Fact]
    public void Import_refuses_files_that_are_not_lore_configs() {
      var target = NewHome();
      string noManifest = MakeZip(Path.Combine(files, "a.zip"), new Dictionary<string, string> { { "settings.json", "{\"localApi\":true}" } });
      string wrongKind = MakeZip(Path.Combine(files, "b.zip"), new Dictionary<string, string> {
        { "manifest.json", "{\"kind\":\"something-else\"}" }, { "settings.json", "{\"localApi\":true}" },
      });
      Assert.Contains("isn't a Lore config", Assert.ThrowsAny<Exception>(() => ConfigTransfer.Import(noManifest)).Message);
      Assert.Contains("isn't a Lore config", Assert.ThrowsAny<Exception>(() => ConfigTransfer.Import(wrongKind)).Message);
      Assert.False(File.Exists(target.PathOf("settings.json")));
    }

    [Fact]
    public void Import_refuses_a_part_that_is_not_json() {
      var target = NewHome();
      target.Write("face.json", "{\"on\":false}");
      string f = MakeZip(Path.Combine(files, "bad" + ConfigTransfer.Extension), new Dictionary<string, string> {
        { "manifest.json", Manifest(Environment.MachineName) }, { "face.json", "this is not json" },
      });
      Assert.ThrowsAny<Exception>(() => ConfigTransfer.Import(f));
      Assert.Equal("{\"on\":false}", target.Read("face.json"));
    }

    [Fact]
    public void Import_ignores_files_it_does_not_know() {
      var target = NewHome();
      string f = MakeZip(Path.Combine(files, "extra" + ConfigTransfer.Extension), new Dictionary<string, string> {
        { "manifest.json", Manifest(Environment.MachineName) }, { "face.json", "{\"on\":true}" }, { "evil.exe", "MZ" }, { "../escape.json", "{}" },
      });
      var what = ConfigTransfer.Import(f);
      Assert.Single(what);
      Assert.False(File.Exists(target.PathOf("evil.exe")));
      Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(target.Dir), "escape.json")));
    }
  }
}
