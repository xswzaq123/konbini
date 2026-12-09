using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Konbini.Notes
{
    public enum PropKind { Text, Multiline, Colour, Choice, Number, Bool, Image, List }

    /// <summary>One property of a block type: what it's called, what kind of editor it needs, and its default.</summary>
    public class PropDef
    {
        public string Key, Label; public PropKind Kind;
        public string Def = "";                       // default (bool: "true"/"false"; number: digits; colour/image: "" = none)
        public string[] Choices;                      // Choice
        public int Min, Max = 100;                    // Number
        public List<PropDef> Item;                    // List: the fields of one item
        public List<Dictionary<string, object>> DefItems = new List<Dictionary<string, object>>();
        public string ItemName = "item";
        public int MinItems, MaxItems = 12;

        public static PropDef T(string key, string label, string def) { return new PropDef { Key = key, Label = label, Kind = PropKind.Text, Def = def }; }
        public static PropDef M(string key, string label, string def) { return new PropDef { Key = key, Label = label, Kind = PropKind.Multiline, Def = def }; }
        public static PropDef C(string key, string label) { return new PropDef { Key = key, Label = label, Kind = PropKind.Colour, Def = "" }; }
        public static PropDef Ch(string key, string label, string def, params string[] choices) { return new PropDef { Key = key, Label = label, Kind = PropKind.Choice, Def = def, Choices = choices }; }
        public static PropDef N(string key, string label, int def, int min, int max) { return new PropDef { Key = key, Label = label, Kind = PropKind.Number, Def = def.ToString(CultureInfo.InvariantCulture), Min = min, Max = max }; }
        public static PropDef B(string key, string label, bool def) { return new PropDef { Key = key, Label = label, Kind = PropKind.Bool, Def = def ? "true" : "false" }; }
        public static PropDef Im(string key, string label) { return new PropDef { Key = key, Label = label, Kind = PropKind.Image, Def = "" }; }

        /// <summary>A list of items; each row of <paramref name="rows"/> gives the default values in the order of the item fields.</summary>
        public static PropDef L(string key, string label, string itemName, int min, int max, PropDef[] fields, params string[][] rows)
        {
            var p = new PropDef { Key = key, Label = label, Kind = PropKind.List, Item = fields.ToList(), ItemName = itemName, MinItems = min, MaxItems = max };
            foreach (var r in rows)
            {
                var d = new Dictionary<string, object>();
                for (int i = 0; i < fields.Length; i++) d[fields[i].Key] = i < r.Length ? Value(fields[i], r[i]) : Default(fields[i]);
                p.DefItems.Add(d);
            }
            return p;
        }

        static object Value(PropDef f, string s)
        {
            if (f.Kind == PropKind.Bool) return s == "true";
            if (f.Kind == PropKind.Number) { int n; return int.TryParse(s, out n) ? n : 0; }
            return s;
        }

        public static object Default(PropDef f)
        {
            switch (f.Kind)
            {
                case PropKind.Bool: return f.Def == "true";
                case PropKind.Number: { int n; return int.TryParse(f.Def, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : 0; }
                case PropKind.List: return f.DefItems.Select(CloneItem).ToList();
                default: return f.Def ?? "";
            }
        }

        public static Dictionary<string, object> CloneItem(Dictionary<string, object> d)
        {
            return d.ToDictionary(kv => kv.Key, kv => kv.Value);
        }
    }

    public delegate RNode BuildFn(BlockData d, RCtx c);

    /// <summary>A kind of block (banner, callout, …): a name, a property schema with defaults, and how it draws.</summary>
    public class BlockType
    {
        public string Id, Name, Desc;
        public List<PropDef> Props = new List<PropDef>();
        public BuildFn Build;
    }

    /// <summary>A block's type and property values. The JSON form is the truth for the note; the HTML is regenerated from it.</summary>
    public class BlockData
    {
        public string Type = "";
        public Dictionary<string, object> P = new Dictionary<string, object>();

        public BlockType T { get { return BlockTypes.Find(Type); } }

        public string Str(string k) { object v; return P.TryGetValue(k, out v) && v is string ? (string)v : ""; }
        public int Int(string k) { object v; return P.TryGetValue(k, out v) && v is int ? (int)v : 0; }
        public bool Bool(string k) { object v; return P.TryGetValue(k, out v) && v is bool && (bool)v; }
        public List<Dictionary<string, object>> Items(string k)
        {
            object v; var l = P.TryGetValue(k, out v) ? v as List<Dictionary<string, object>> : null;
            return l ?? new List<Dictionary<string, object>>();
        }
        public static string S(Dictionary<string, object> item, string k) { object v; return item.TryGetValue(k, out v) && v is string ? (string)v : ""; }
        public static bool Bo(Dictionary<string, object> item, string k) { object v; return item.TryGetValue(k, out v) && v is bool && (bool)v; }

        public static BlockData New(BlockType t)
        {
            var d = new BlockData { Type = t.Id };
            foreach (var p in t.Props) d.P[p.Key] = PropDef.Default(p);
            return d;
        }

        public BlockData Clone()
        {
            var d = new BlockData { Type = Type };
            foreach (var kv in P)
            {
                var l = kv.Value as List<Dictionary<string, object>>;
                d.P[kv.Key] = l != null ? (object)l.Select(PropDef.CloneItem).ToList() : kv.Value;
            }
            return d;
        }

        // ---------- reading ----------

        /// <summary>Reads the JSON of a block. Null if it isn't valid JSON or names a type Konbini doesn't have.</summary>
        public static BlockData Parse(string json)
        {
            try
            {
                var root = Konbini.Conversion.Json.Parse(json) as Dictionary<string, object>;
                if (root == null) return null;
                object tv; if (!root.TryGetValue("type", out tv) || !(tv is string)) return null;
                var t = BlockTypes.Find((string)tv); if (t == null) return null;
                object pv; root.TryGetValue("props", out pv);
                var props = pv as Dictionary<string, object> ?? new Dictionary<string, object>();
                var d = new BlockData { Type = t.Id };
                foreach (var p in t.Props)
                {
                    object v; props.TryGetValue(p.Key, out v);
                    d.P[p.Key] = Coerce(p, v, props.ContainsKey(p.Key));
                }
                return d;
            }
            catch (Exception) { return null; }
        }

        static object Coerce(PropDef p, object v, bool present)
        {
            switch (p.Kind)
            {
                case PropKind.Text: { var s = v as string; return s == null ? p.Def : Cap(s.Replace("\r", "").Replace("\n", " "), 400); }
                case PropKind.Multiline: { var s = v as string; return s == null ? p.Def : Cap(s.Replace("\r\n", "\n").Replace('\r', '\n'), 4000); }
                case PropKind.Colour: { var s = v as string; return s != null && Pal.IsHex(s) ? s.ToLowerInvariant() : ""; }
                case PropKind.Image: { var s = v as string; var ok = s == null ? null : BlockHtml.SafeImage(s); return ok ?? ""; }
                case PropKind.Choice: { var s = v as string; return s != null && Array.IndexOf(p.Choices, s) >= 0 ? s : p.Def; }
                case PropKind.Bool: return v is bool ? (bool)v : p.Def == "true";
                case PropKind.Number:
                    {
                        int n;
                        if (v is int || v is long || v is double || v is decimal) { try { n = (int)Math.Round(Convert.ToDouble(v, CultureInfo.InvariantCulture)); } catch (Exception) { n = int.Parse(p.Def); } }
                        else n = int.Parse(p.Def, CultureInfo.InvariantCulture);
                        return Math.Max(p.Min, Math.Min(p.Max, n));
                    }
                default:
                    {
                        var list = v as ArrayList;
                        if (list == null) return p.DefItems.Select(PropDef.CloneItem).ToList();
                        var res = new List<Dictionary<string, object>>();
                        foreach (var o in list)
                        {
                            var src = o as Dictionary<string, object>; if (src == null) continue;
                            var item = new Dictionary<string, object>();
                            foreach (var f in p.Item) { object fv; src.TryGetValue(f.Key, out fv); item[f.Key] = Coerce(f, fv, false); }
                            res.Add(item);
                            if (res.Count >= p.MaxItems) break;
                        }
                        return res;
                    }
            }
        }

        static string Cap(string s, int n) { return s.Length > n ? s.Substring(0, n) : s; }

        // ---------- writing ----------

        /// <summary>One line of JSON, safe inside an HTML comment (&lt; &gt; &amp; are escaped, so there's never a "--&gt;").</summary>
        public string ToJson()
        {
            var sb = new StringBuilder("{\"type\":");
            Q(sb, Type); sb.Append(",\"props\":{");
            var t = T; bool first = true;
            if (t != null)
                foreach (var p in t.Props)
                {
                    if (!first) sb.Append(','); first = false;
                    Q(sb, p.Key); sb.Append(':');
                    object v; P.TryGetValue(p.Key, out v);
                    W(sb, p, v ?? PropDef.Default(p));
                }
            return sb.Append("}}").ToString();
        }

        static void W(StringBuilder sb, PropDef p, object v)
        {
            if (p.Kind == PropKind.Bool) sb.Append(v is bool && (bool)v ? "true" : "false");
            else if (p.Kind == PropKind.Number) sb.Append(((int)(v is int ? (int)v : 0)).ToString(CultureInfo.InvariantCulture));
            else if (p.Kind == PropKind.List)
            {
                sb.Append('[');
                var l = v as List<Dictionary<string, object>> ?? new List<Dictionary<string, object>>();
                for (int i = 0; i < l.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append('{');
                    for (int j = 0; j < p.Item.Count; j++)
                    {
                        if (j > 0) sb.Append(',');
                        Q(sb, p.Item[j].Key); sb.Append(':');
                        object fv; l[i].TryGetValue(p.Item[j].Key, out fv);
                        W(sb, p.Item[j], fv ?? PropDef.Default(p.Item[j]));
                    }
                    sb.Append('}');
                }
                sb.Append(']');
            }
            else Q(sb, v as string ?? "");
        }

        static void Q(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': break;
                    case '\t': sb.Append("\\t"); break;
                    case '<': case '>': case '&': case (char)0x2028: case (char)0x2029: sb.Append("\\u").Append(((int)c).ToString("x4")); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
