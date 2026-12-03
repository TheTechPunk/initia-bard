// Lore Desktop (.NET 8) only: .NET 8 has no System.Web.Extensions, so this is a small stand-in for the parts of
// JavaScriptSerializer the shared code uses, behaving the same way: objects -> Dictionary<string, object>, arrays ->
// ArrayList, whole numbers -> int (or long), other numbers -> decimal (double with an exponent); Deserialize<T> fills public fields and
// properties by name (any case); Serialize writes dictionaries, lists, plain objects' public fields and properties.
// The InitiaBard.exe build (.NET Framework, build.cmd) keeps the real one and never compiles this file.
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace System.Web.Script.Serialization {
  public class JavaScriptSerializer {
    public int MaxJsonLength { get; set; } = 2097152;
    public int RecursionLimit { get; set; } = 100;

    public object DeserializeObject(string input) { return new Parser(input).ParseTop(); }
    public T Deserialize<T>(string input) { return (T)ConvertTo(DeserializeObject(input), typeof(T)); }
    public object Deserialize(string input, Type t) { return ConvertTo(DeserializeObject(input), t); }

    public string Serialize(object o) { var sb = new StringBuilder(); Write(sb, o, 0); return sb.ToString(); }

    /* ---------- reading ---------- */
    sealed class Parser {
      readonly string s; int i;
      public Parser(string s) { this.s = s ?? ""; }
      public object ParseTop() {
        Ws(); if (i >= s.Length) return null;
        var v = Value(0); Ws();
        if (i < s.Length) throw Err("unexpected text after the value");
        return v;
      }
      Exception Err(string why) { return new ArgumentException("Invalid JSON primitive at " + i + ": " + why); }
      void Ws() { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
      object Value(int depth) {
        if (depth > 200) throw Err("too deep");
        Ws(); if (i >= s.Length) throw Err("unexpected end");
        char c = s[i];
        if (c == '{') return Obj(depth);
        if (c == '[') return Arr(depth);
        if (c == '"' || c == '\'') return Str();
        if (c == '-' || (c >= '0' && c <= '9')) return Num();
        if (Lit("true")) return true;
        if (Lit("false")) return false;
        if (Lit("null")) return null;
        throw Err("unexpected '" + c + "'");
      }
      bool Lit(string w) { if (string.CompareOrdinal(s, i, w, 0, w.Length) == 0) { i += w.Length; return true; } return false; }
      Dictionary<string, object> Obj(int depth) {
        var d = new Dictionary<string, object>(); i++; Ws();
        if (i < s.Length && s[i] == '}') { i++; return d; }
        while (true) {
          Ws(); if (i >= s.Length || (s[i] != '"' && s[i] != '\'')) throw Err("expected a name");
          string k = Str(); Ws();
          if (i >= s.Length || s[i] != ':') throw Err("expected ':'");
          i++; d[k] = Value(depth + 1); Ws();
          if (i < s.Length && s[i] == ',') { i++; continue; }
          if (i < s.Length && s[i] == '}') { i++; return d; }
          throw Err("expected ',' or '}'");
        }
      }
      ArrayList Arr(int depth) {
        var a = new ArrayList(); i++; Ws();
        if (i < s.Length && s[i] == ']') { i++; return a; }
        while (true) {
          a.Add(Value(depth + 1)); Ws();
          if (i < s.Length && s[i] == ',') { i++; continue; }
          if (i < s.Length && s[i] == ']') { i++; return a; }
          throw Err("expected ',' or ']'");
        }
      }
      string Str() {
        char q = s[i++]; var sb = new StringBuilder();
        while (i < s.Length) {
          char c = s[i++];
          if (c == q) return sb.ToString();
          if (c != '\\') { sb.Append(c); continue; }
          if (i >= s.Length) break;
          char e = s[i++];
          switch (e) {
            case 'b': sb.Append('\b'); break; case 'f': sb.Append('\f'); break; case 'n': sb.Append('\n'); break;
            case 'r': sb.Append('\r'); break; case 't': sb.Append('\t'); break;
            case 'u': if (i + 4 > s.Length) throw Err("bad \\u"); sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber)); i += 4; break;
            default: sb.Append(e); break;
          }
        }
        throw Err("unterminated string");
      }
      object Num() {
        int st = i; if (s[i] == '-') i++;
        while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.' || s[i] == 'e' || s[i] == 'E' || s[i] == '+' || s[i] == '-')) i++;
        string t = s.Substring(st, i - st);
        int n; if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return n;
        long l; if (long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) return l;
        double d;
        // Like the real one: an exponent (1e3, 2.5E-3) makes a double; other fractions are decimal.
        if (t.IndexOf('e') < 0 && t.IndexOf('E') < 0) { decimal m; if (decimal.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out m)) return m; }
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        throw Err("bad number " + t);
      }
    }

    static object ConvertTo(object v, Type t) {
      if (t == typeof(object)) return v;
      if (v == null) return t.IsValueType && Nullable.GetUnderlyingType(t) == null ? Activator.CreateInstance(t) : null;
      if (t.IsInstanceOfType(v)) return v;
      var u = Nullable.GetUnderlyingType(t); if (u != null) t = u;
      if (t.IsEnum) return v is string es ? Enum.Parse(t, es, true) : Enum.ToObject(t, v);
      if (t == typeof(string)) return Convert.ToString(v, CultureInfo.InvariantCulture);
      if (t.IsPrimitive || t == typeof(decimal)) return Convert.ChangeType(v, t, CultureInfo.InvariantCulture);
      if (t == typeof(DateTime)) return DateTime.Parse(Convert.ToString(v, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
      if (v is ArrayList list) {
        Type et = t.IsArray ? t.GetElementType() : (t.IsGenericType ? t.GetGenericArguments()[0] : typeof(object));
        if (t.IsArray) { var arr = Array.CreateInstance(et, list.Count); for (int k = 0; k < list.Count; k++) arr.SetValue(ConvertTo(list[k], et), k); return arr; }
        var target = (IList)Activator.CreateInstance(t.IsInterface ? typeof(List<>).MakeGenericType(et) : t);
        foreach (var x in list) target.Add(ConvertTo(x, et));
        return target;
      }
      if (v is Dictionary<string, object> d) {
        if (t.IsGenericType && typeof(IDictionary).IsAssignableFrom(t)) {
          var vt = t.GetGenericArguments()[1];
          var target = (IDictionary)Activator.CreateInstance(t);
          foreach (var kv in d) target[kv.Key] = ConvertTo(kv.Value, vt);
          return target;
        }
        var o = Activator.CreateInstance(t);
        const BindingFlags F = BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase;
        foreach (var kv in d) {
          var f = t.GetField(kv.Key, F);
          if (f != null && !f.IsInitOnly) { f.SetValue(o, ConvertTo(kv.Value, f.FieldType)); continue; }
          var p = t.GetProperty(kv.Key, F);
          if (p != null && p.CanWrite && p.GetIndexParameters().Length == 0) p.SetValue(o, ConvertTo(kv.Value, p.PropertyType));
        }
        return o;
      }
      return Convert.ChangeType(v, t, CultureInfo.InvariantCulture);
    }

    /* ---------- writing ---------- */
    void Write(StringBuilder sb, object o, int depth) {
      if (depth > RecursionLimit) throw new ArgumentException("RecursionLimit exceeded.");
      if (o == null) { sb.Append("null"); return; }
      switch (o) {
        case string str: Quote(sb, str); return;
        case char ch: Quote(sb, ch.ToString()); return;
        case bool b: sb.Append(b ? "true" : "false"); return;
        case Enum en: sb.Append(Convert.ToInt64(en).ToString(CultureInfo.InvariantCulture)); return;
        case DateTime dt: Quote(sb, dt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)); return;
        case Guid g: Quote(sb, g.ToString()); return;
        case float f: sb.Append(f.ToString("R", CultureInfo.InvariantCulture)); return;
        case double db: sb.Append(db.ToString("R", CultureInfo.InvariantCulture)); return;
        case IFormattable num when o.GetType().IsPrimitive || o is decimal: sb.Append(num.ToString(null, CultureInfo.InvariantCulture)); return;
        case IDictionary dict: {
          sb.Append('{'); bool first = true;
          foreach (DictionaryEntry kv in dict) { if (!first) sb.Append(','); first = false; Quote(sb, Convert.ToString(kv.Key, CultureInfo.InvariantCulture)); sb.Append(':'); Write(sb, kv.Value, depth + 1); }
          sb.Append('}'); return;
        }
        case IEnumerable seq: {
          sb.Append('['); bool first = true;
          foreach (var x in seq) { if (!first) sb.Append(','); first = false; Write(sb, x, depth + 1); }
          sb.Append(']'); return;
        }
      }
      var t = o.GetType(); bool firstMember = true;
      sb.Append('{');
      foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance)) {
        if (!firstMember) sb.Append(','); firstMember = false;
        Quote(sb, f.Name); sb.Append(':'); Write(sb, f.GetValue(o), depth + 1);
      }
      foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance)) {
        if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
        if (!firstMember) sb.Append(','); firstMember = false;
        Quote(sb, p.Name); sb.Append(':'); Write(sb, p.GetValue(o), depth + 1);
      }
      sb.Append('}');
    }

    static void Quote(StringBuilder sb, string s) {
      sb.Append('"');
      foreach (char c in s) {
        switch (c) {
          case '"': sb.Append("\\\""); break; case '\\': sb.Append("\\\\"); break;
          case '\n': sb.Append("\\n"); break; case '\r': sb.Append("\\r"); break; case '\t': sb.Append("\\t"); break;
          case '\b': sb.Append("\\b"); break; case '\f': sb.Append("\\f"); break;
          default:
            if (c < 0x20 || c == '<' || c == '>' || c == '\'' || c == '&') sb.Append("\\u").Append(((int)c).ToString("x4"));
            else sb.Append(c);
            break;
        }
      }
      sb.Append('"');
    }
  }
}
