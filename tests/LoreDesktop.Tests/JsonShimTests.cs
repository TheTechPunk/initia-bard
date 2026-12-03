// desktop/Json.cs stands in for System.Web.Extensions' JavaScriptSerializer on .NET 8. Two kinds of test:
//   - fixed expectations for what the shared code relies on (number types, ArrayList, escaping, typed objects);
//   - parity: the same inputs through the real JavaScriptSerializer in Windows PowerShell (.NET Framework), compared
//     value by value and type by type, and byte for byte on Serialize.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Xunit;
using Xunit.Abstractions;

namespace LoreDesktop.Tests {
  public class JsonShimTests {
    static readonly JavaScriptSerializer J = new JavaScriptSerializer();
    readonly ITestOutputHelper output;
    public JsonShimTests(ITestOutputHelper output) { this.output = output; }

    static Dictionary<string, object> Obj(string json) { return J.Deserialize<Dictionary<string, object>>(json); }

    [Fact]
    public void Whole_numbers_are_int_then_long_then_decimal() {
      var d = Obj("{\"a\":1,\"b\":-7,\"c\":2147483647,\"d\":2147483648,\"e\":-2147483649,\"f\":12345678901234567890}");
      Assert.IsType<int>(d["a"]); Assert.Equal(1, d["a"]);
      Assert.IsType<int>(d["b"]); Assert.Equal(-7, d["b"]);
      Assert.IsType<int>(d["c"]);
      Assert.IsType<long>(d["d"]); Assert.Equal(2147483648L, d["d"]);
      Assert.IsType<long>(d["e"]);
      Assert.IsType<decimal>(d["f"]); Assert.Equal(12345678901234567890m, d["f"]);
    }

    [Fact]
    public void Fractions_are_decimal_and_exponents_double() {
      var d = Obj("{\"x\":1.5,\"y\":0.1,\"z\":-2.25,\"e\":1e3}");
      Assert.Equal(1.5m, d["x"]);
      Assert.Equal(0.1m, d["y"]); // decimal, so no 0.1000000000000000055
      Assert.Equal(-2.25m, d["z"]);
      Assert.IsType<double>(d["e"]); Assert.Equal(1000.0, d["e"]); // the real one reads exponents as double
    }

    [Fact]
    public void Arrays_are_ArrayLists_and_objects_are_dictionaries() {
      var d = Obj("{\"tags\":[\"combat\",\"boss\"],\"rects\":[[0,0,10,10]],\"empty\":[],\"o\":{\"inner\":{\"k\":[{\"n\":1}]}}}");
      var tags = Assert.IsType<ArrayList>(d["tags"]);
      Assert.Equal(new object[] { "combat", "boss" }, tags.ToArray());
      Assert.IsType<ArrayList>(((ArrayList)d["rects"])[0]);
      Assert.Empty(Assert.IsType<ArrayList>(d["empty"]));
      var inner = Assert.IsType<Dictionary<string, object>>(Assert.IsType<Dictionary<string, object>>(d["o"])["inner"]);
      var k = Assert.IsType<ArrayList>(inner["k"]);
      Assert.Equal(1, Assert.IsType<Dictionary<string, object>>(k[0])["n"]);
    }

    [Fact]
    public void Literals_strings_and_escapes_read_back() {
      var d = Obj("{\"t\":true,\"f\":false,\"n\":null,\"s\":\"say \\\"hi\\\"\\n\\u00e9\",'q':'single'}");
      Assert.Equal(true, d["t"]);
      Assert.Equal(false, d["f"]);
      Assert.Null(d["n"]);
      Assert.Equal("say \"hi\"\né", d["s"]);
      Assert.Equal("single", d["q"]);
    }

    [Fact]
    public void Serialize_writes_what_Initia_expects() {
      var d = new Dictionary<string, object> {
        { "i", 3 }, { "l", 5000000000L }, { "m", 1.5m }, { "dbl", 0.25 }, { "b", true }, { "n", null },
        { "s", "Tom & Jerry's <b>\"x\"</b>\\\n" }, { "list", new List<string> { "a", "b" } }, { "arr", new[] { 1, 2 } },
        { "nested", new Dictionary<string, object> { { "k", new ArrayList { 1, "x", null } } } },
      };
      Assert.Equal(
        "{\"i\":3,\"l\":5000000000,\"m\":1.5,\"dbl\":0.25,\"b\":true,\"n\":null," +
        "\"s\":\"Tom \\u0026 Jerry\\u0027s \\u003cb\\u003e\\\"x\\\"\\u003c/b\\u003e\\\\\\n\",\"list\":[\"a\",\"b\"],\"arr\":[1,2]," +
        "\"nested\":{\"k\":[1,\"x\",null]}}",
        J.Serialize(d));
    }

    [Fact]
    public void Serialize_then_Deserialize_round_trips() {
      const string json = "{\"a\":1,\"b\":[1,2.5,\"three\",null,true],\"c\":{\"d\":\"\\u003cé\\u003e\"},\"e\":[]}";
      Assert.Equal(json, J.Serialize(J.DeserializeObject(json)));
    }

    [Fact]
    public void Typed_objects_fill_fields_and_properties_by_name_any_case() {
      var f = J.Deserialize<FacePrefs>("{\"ON\":true,\"right\":1200,\"Bottom\":800,\"chatPinned\":true,\"pbExe\":\"C:\\\\pb.exe\",\"unknown\":5}");
      Assert.True(f.on);
      Assert.Equal(1200, f.right);
      Assert.Equal(800, f.bottom);
      Assert.True(f.chatPinned);
      Assert.Equal(@"C:\pb.exe", f.pbExe);
      Assert.Equal(-1, f.chatX); // untouched default
      var lists = J.Deserialize<Holder>("{\"Names\":[\"a\",\"b\"],\"Nums\":[1,2,3],\"Map\":{\"x\":1},\"Count\":\"4\",\"Ratio\":0.5}");
      Assert.Equal(new List<string> { "a", "b" }, lists.Names);
      Assert.Equal(new[] { 1, 2, 3 }, lists.Nums);
      Assert.Equal(1, lists.Map["x"]);
      Assert.Equal(4, lists.Count);
      Assert.Equal(0.5, lists.Ratio);
    }
    public class Holder { public List<string> Names; public int[] Nums; public Dictionary<string, int> Map; public int Count { get; set; } public double Ratio; }

    [Fact]
    public void Bad_json_throws_ArgumentException_and_empty_is_null() {
      Assert.Throws<ArgumentException>(() => J.DeserializeObject("{\"a\":"));
      Assert.Throws<ArgumentException>(() => J.DeserializeObject("{\"a\":1} trailing"));
      Assert.Throws<ArgumentException>(() => J.DeserializeObject("[1,2"));
      Assert.Throws<ArgumentException>(() => J.DeserializeObject("nope"));
      Assert.Null(J.DeserializeObject(""));
      Assert.Null(J.DeserializeObject("   "));
    }

    /* ---------- parity with the real JavaScriptSerializer (.NET Framework, via Windows PowerShell) ---------- */

    static readonly string[] Cases = {
      "{\"a\":1,\"b\":-7,\"c\":2147483647,\"d\":2147483648,\"e\":-2147483649,\"f\":9223372036854775807,\"g\":0,\"h\":-0}",
      "{\"big\":12345678901234567890}",
      "{\"x\":1.5,\"y\":0.1,\"z\":-2.25,\"w\":1.50,\"e\":1e3,\"E\":2.5E-3,\"pi\":3.14159265358979}",
      "{\"t\":true,\"f\":false,\"n\":null}",
      "{\"s\":\"plain\",\"q\":\"say \\\"hi\\\"\",\"bs\":\"C:\\\\Draw Steel\\\\Portraits\",\"nl\":\"line\\nbreak\\ttab\\r\",\"u\":\"caf\\u00e9\",\"html\":\"<b>Tom & Jerry's</b>\",\"emoji\":\"🎲 d20\",\"ctl\":\"\\u0001\\b\\f\",\"slash\":\"a\\/b\"}",
      "{\"arr\":[1,\"two\",3.5,null,true,[],{}],\"empty\":[],\"nested\":{\"inner\":{\"deep\":[{\"k\":1},{\"k\":[2,3]}]}}}",
      "{\"rects\":[[0,0,10,10],[5,5,20,20]],\"tags\":[\"combat\",\"boss\"],\"scenes\":[{\"name\":\"Tavern\",\"tags\":[\"calm\"]}]}",
      "[1,2,3]",
      "[]",
      "\"just a string\"",
      "42",
      "{'single':'quoted'}",
      "{\"url\":\"https://app.initia-ds.com\",\"deviceName\":\"CI-PC\",\"deviceKey\":null,\"pollSeconds\":2,\"localApi\":true,\"portraitsDir\":\"D:\\\\P\",\"installDeclined\":false}",
      "{ \"spaced\" : [ 1 , 2 ] ,\n \"x\" : { } }",
      "{\"on\":true,\"right\":1200,\"bottom\":-1,\"chatW\":0}",
      "{\"at\":1764781200000,\"line\":\"Pocket Bard: playing \\u0027Tavern\\u0027\"}",
    };

    static string B64(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s)); }

    // A type-and-value picture of a parsed value; the PowerShell script below draws the same picture.
    static string Describe(object o, bool arrayType) {
      if (o == null) return "null";
      if (o is IDictionary d) {
        var parts = new List<string>();
        foreach (DictionaryEntry kv in d) parts.Add(Convert.ToString(kv.Key, CultureInfo.InvariantCulture) + "=" + Describe(kv.Value, arrayType));
        return "{" + string.Join(",", parts) + "}";
      }
      if (o is string s) return "String:" + B64(s);
      if (o is IEnumerable e) {
        var parts = new List<string>();
        foreach (var x in e) parts.Add(Describe(x, arrayType));
        return "[" + (arrayType ? o.GetType().Name + ":" : "") + string.Join(",", parts) + "]";
      }
      return o.GetType().Name + ":" + Convert.ToString(o, CultureInfo.InvariantCulture);
    }

    // Per case: DeserializeObject picture, Serialize of it (base64), Deserialize<Dictionary<string, object>> picture
    // with array types (what the shared code uses: PocketBard.cs expects ArrayList there).
    static string[] Shim(string json) {
      try {
        var o = J.DeserializeObject(json);
        return new[] { Describe(o, false), B64(J.Serialize(o)), o is IDictionary ? Describe(J.Deserialize(json, typeof(Dictionary<string, object>)), true) : "-" };
      } catch { return new[] { "ERROR", "ERROR", "ERROR" }; }
    }

    const string Script = @"
param($in, $out)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Web.Extensions
$j = New-Object System.Web.Script.Serialization.JavaScriptSerializer
function B64([string]$s) { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($s)) }
function D($o, [bool]$arrType) {
  if ([object]::ReferenceEquals($o, $null)) { return 'null' }
  if ($o -is [System.Collections.IDictionary]) { $p = @(foreach ($k in $o.Keys) { [string]$k + '=' + (D $o[$k] $arrType) }); return '{' + ($p -join ',') + '}' }
  if ($o -is [string]) { return 'String:' + (B64 $o) }
  if ($o -is [System.Collections.IEnumerable]) { $p = @(foreach ($x in $o) { D $x $arrType }); $t = ''; if ($arrType) { $t = $o.GetType().Name + ':' }; return '[' + $t + ($p -join ',') + ']' }
  return $o.GetType().Name + ':' + [Convert]::ToString($o, [Globalization.CultureInfo]::InvariantCulture)
}
$res = New-Object System.Collections.Generic.List[string]
foreach ($l in [IO.File]::ReadAllLines($in)) {
  $s = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($l))
  try {
    $o = $j.DeserializeObject($s)
    $a = D $o $false
    $b = B64 ($j.Serialize($o))
    $c = '-'
    if ($o -is [System.Collections.IDictionary]) { $c = D ($j.Deserialize($s, [System.Collections.Generic.Dictionary[string,object]])) $true }
    $res.Add($a); $res.Add($b); $res.Add($c)
  } catch { $res.Add('ERROR'); $res.Add('ERROR'); $res.Add('ERROR') }
}
[IO.File]::WriteAllLines($out, $res)
";

    static string[] Real(string[] cases) {
      string dir = Path.Combine(Path.GetTempPath(), "lore-tests", "json-" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(dir);
      try {
        string ps1 = Path.Combine(dir, "real.ps1"), input = Path.Combine(dir, "in.txt"), outp = Path.Combine(dir, "out.txt");
        File.WriteAllText(ps1, Script, new UTF8Encoding(true));
        File.WriteAllLines(input, cases.Select(B64));
        var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + ps1 + "\" \"" + input + "\" \"" + outp + "\"") {
          UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        using (var p = Process.Start(psi)) {
          string so = p.StandardOutput.ReadToEnd(), se = p.StandardError.ReadToEnd();
          Assert.True(p.WaitForExit(120000), "Windows PowerShell didn't finish");
          Assert.True(p.ExitCode == 0 && File.Exists(outp), "Windows PowerShell failed (" + p.ExitCode + "): " + so + se);
        }
        return File.ReadAllLines(outp);
      } finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Shim_matches_the_real_JavaScriptSerializer() {
      if (!OperatingSystem.IsWindows()) return; // the real one only exists on Windows; CI runs there
      var real = Real(Cases);
      Assert.Equal(Cases.Length * 3, real.Length);
      string[] what = { "DeserializeObject", "Serialize", "Deserialize<Dictionary>" };
      var diffs = new List<string>();
      for (int i = 0; i < Cases.Length; i++) {
        var mine = Shim(Cases[i]);
        for (int k = 0; k < 3; k++) {
          string r = real[i * 3 + k], m = mine[k];
          if (r == m) continue;
          if (k == 1 && r != "ERROR" && m != "ERROR") { r = Encoding.UTF8.GetString(Convert.FromBase64String(r)); m = Encoding.UTF8.GetString(Convert.FromBase64String(m)); }
          diffs.Add("case " + i + " " + what[k] + "\n  json: " + Cases[i] + "\n  real: " + r + "\n  shim: " + m);
        }
      }
      foreach (var d in diffs) output.WriteLine(d);
      Assert.True(diffs.Count == 0, diffs.Count + " difference(s) from the real JavaScriptSerializer:\n" + string.Join("\n", diffs));
    }
  }
}
