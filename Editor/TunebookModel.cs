using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Tunebook
{
    /// <summary>
    /// One row in a table. Objects in a list become rows, and lists inside a row become its child rows (a folder).
    /// Plain values inside a row are its cells. Mirrors build() in the web version so both read files the same way.
    /// </summary>
    public class TbNode
    {
        public string Label;
        public string LabelKey;          // the field the label came from ("name", "id"...), if any
        public JToken Token;
        public string JPath;
        public TbNode Parent;
        public int Pos;                  // 1-based position in its list, shown while a table is sorted
        public bool Prim;                // a plain value sitting in a list
        public bool NumPrim;             // a number in a list, like one step of an XP curve
        public string FlatKey;           // the key of a single list shown as this row's children, like "levels"
        public bool AutoLabel;           // no name field, so the row is numbered 1, 2, 3 like a spreadsheet
        public bool KeyRow;              // one key of a plain object, shown as a Key / Value row
        public readonly List<TbNode> Children = new List<TbNode>();
        public readonly List<string> FieldOrder = new List<string>();
        public readonly Dictionary<string, JToken> Fields = new Dictionary<string, JToken>();

        public bool IsFolder => Children.Count > 0;

        public void SetField(string key, JToken value)
        {
            if (!Fields.ContainsKey(key)) FieldOrder.Add(key);
            Fields[key] = value;
        }

        public string DisplayName => Label + (FlatKey != null ? " › " + TbText.PrettyName(FlatKey) : "");
    }

    /// <summary>A top-level list or object, shown as its own table.</summary>
    public class TbSection
    {
        public TbNode Node;
        public readonly List<string> Columns = new List<string>();
        public readonly Dictionary<string, string> Types = new Dictionary<string, string>();   // "number", "string", "boolean", "list"
        public string Title => Node.Label;
        public string Key => Node.JPath;
    }

    public class TbDocument
    {
        public JToken Root;
        public TbNode RootNode;
        public readonly List<TbSection> Sections = new List<TbSection>();

        static readonly string[] LabelKeys = { "name", "label", "title", "id" };
        const int SmallObjectMaxKeys = 12;

        /// <summary>Parse without turning date-like strings into dates, so saving later writes the same text back.</summary>
        public static JToken Parse(string text)
        {
            using var reader = new JsonTextReader(new StringReader(text))
            {
                DateParseHandling = DateParseHandling.None,
                FloatParseHandling = FloatParseHandling.Double,
            };
            var token = JToken.ReadFrom(reader, new JsonLoadSettings { CommentHandling = CommentHandling.Ignore });
            return token;
        }

        public static TbDocument Load(string text, string fileName)
        {
            var doc = new TbDocument { Root = Parse(text) };
            // a list wrapped in another list ([[...]]) opens as the inner list
            JToken baseToken = doc.Root; string basePath = "$";
            while (baseToken is JArray w && w.Count == 1 && w[0] is JArray inner && !IsPlainList(inner)) { baseToken = inner; basePath += "[0]"; }
            doc.RootNode = Build(baseToken, Path.GetFileNameWithoutExtension(fileName), basePath, false, 0, null, 0);

            // each top-level container is a section; a flat list or object is one section
            var tops = doc.RootNode.Children.Any(c => c.IsFolder) ? doc.RootNode.Children : new List<TbNode> { doc.RootNode };
            foreach (var node in tops)
            {
                // a section holding only plain values (like settings) is a Key / Value table
                if (node.Children.Count == 0 && node.FieldOrder.Count > 0 && node.Token is JObject)
                {
                    foreach (var k in node.FieldOrder)
                    {
                        var row = new TbNode { Label = k, Token = node.Fields[k], JPath = $"{node.JPath}.{k}", Parent = node, Pos = node.Children.Count + 1, KeyRow = true };
                        row.SetField("value", node.Fields[k]);
                        node.Children.Add(row);
                    }
                    node.Fields.Clear(); node.FieldOrder.Clear();
                }
                var s = new TbSection { Node = node };
                foreach (var c in node.Children) CollectColumns(c, s.Columns);
                WorkOutTypes(s);
                doc.Sections.Add(s);
            }
            return doc;
        }

        static bool IsContainer(JToken t) => t is JContainer;
        static bool IsPlainList(JToken t) => t is JArray a && a.Count > 0 && a.All(x => !IsContainer(x));
        static bool IsSmallObject(JToken t) =>
            t is JObject o && o.Count > 0 && o.Count <= SmallObjectMaxKeys &&
            o.Properties().All(p => !IsContainer(p.Value) || IsPlainList(p.Value));

        static (string text, string key) LabelFor(JToken v, string fallback)
        {
            if (v is JObject o)
                foreach (var k in LabelKeys)
                    if (o[k] is JValue jv && (jv.Type == JTokenType.String || jv.Type == JTokenType.Integer || jv.Type == JTokenType.Float))
                        return (TbText.Raw(jv), k);
            return (fallback, null);
        }

        static TbNode Build(JToken value, string fallback, string jpath, bool inArray, int idx, string key, int depth)
        {
            if (inArray && !IsContainer(value))
            {
                if (value.Type == JTokenType.Integer || value.Type == JTokenType.Float)
                {
                    // a number in a list is a row numbered by position, with the number in a column you can sort and read
                    var n = new TbNode { Label = (idx + 1).ToString(CultureInfo.InvariantCulture), Token = value, JPath = jpath, Prim = true, NumPrim = true };
                    n.SetField(key ?? "value", value);
                    return n;
                }
                // any other plain value in a list (like "Weapon" in a list of types) is a row named by the value
                return new TbNode { Label = TbText.Raw(value), Token = value, JPath = jpath, Prim = true };
            }

            var (text, labKey) = LabelFor(value, fallback);
            // a row with no name field is numbered 1, 2, 3 like a spreadsheet's row headers
            bool autoLabel = labKey == null && inArray && System.Text.RegularExpressions.Regex.IsMatch(fallback ?? "", @"^\[\d+\]$");
            if (autoLabel) text = (idx + 1).ToString(CultureInfo.InvariantCulture);
            var node = new TbNode { Label = text, LabelKey = labKey, Token = value, JPath = jpath, AutoLabel = autoLabel };

            if (value is JArray rows && rows.Count > 0 && rows.All(IsPlainList))
            {
                // a list of lists (like rows read from a CSV) is a table with columns A, B, C...
                for (int i = 0; i < rows.Count; i++)
                {
                    var r = new TbNode { Label = (i + 1).ToString(CultureInfo.InvariantCulture), AutoLabel = true, Token = rows[i], JPath = $"{jpath}[{i}]" };
                    var cells = (JArray)rows[i];
                    for (int j = 0; j < cells.Count; j++) r.SetField(ColumnLetter(j), cells[j]);
                    node.Children.Add(r);
                }
            }
            else if (value is JArray arr)
            {
                for (int i = 0; i < arr.Count; i++)
                    node.Children.Add(Build(arr[i], $"[{i}]", $"{jpath}[{i}]", true, i, key, depth + 1));
            }
            else if (value is JObject obj)
            {
                // inside a row, plain lists and small objects show as cells instead of child rows
                bool isRow = inArray || depth >= 2;
                bool Inline(JToken v) => isRow && (IsPlainList(v) || IsSmallObject(v));
                var containerKeys = obj.Properties().Where(p => IsContainer(p.Value) && !Inline(p.Value)).Select(p => p.Name).ToList();
                // a single list of child objects (like "levels") shows as the row's direct children,
                // except at the top of the file, so a file holding just "characters" still shows a Characters section
                bool flatten = jpath != "$" && containerKeys.Count == 1 && obj[containerKeys[0]] is JArray;

                foreach (var p in obj.Properties())
                {
                    if (p.Name == labKey) continue;
                    var v = p.Value;
                    string childPath = $"{jpath}.{p.Name}";
                    if (Inline(v))
                    {
                        if (v is JArray) node.SetField(p.Name, v);
                        else foreach (var sp in ((JObject)v).Properties()) node.SetField(p.Name + "." + sp.Name, sp.Value);
                    }
                    else if (IsContainer(v))
                    {
                        if (flatten)
                        {
                            node.FlatKey = p.Name;
                            var list = (JArray)v;
                            for (int i = 0; i < list.Count; i++)
                                node.Children.Add(Build(list[i], $"[{i}]", $"{childPath}[{i}]", true, i, p.Name, depth + 1));
                        }
                        else node.Children.Add(Build(v, TbText.PrettyName(p.Name), childPath, false, 0, p.Name, depth + 1));
                    }
                    else node.SetField(p.Name, v);
                }
            }
            else node.SetField("value", value);

            for (int i = 0; i < node.Children.Count; i++) { node.Children[i].Parent = node; node.Children[i].Pos = i + 1; }
            return node;
        }

        /// <summary>0 -> A, 25 -> Z, 26 -> AA, like spreadsheet columns.</summary>
        public static string ColumnLetter(int j)
        {
            var s = ""; j++;
            while (j > 0) { int m = (j - 1) % 26; s = (char)('A' + m) + s; j = (j - 1) / 26; }
            return s;
        }

        static void CollectColumns(TbNode n, List<string> cols)
        {
            foreach (var k in n.FieldOrder) if (!cols.Contains(k)) cols.Add(k);
            foreach (var c in n.Children) CollectColumns(c, cols);
        }

        /// <summary>
        /// A column's type is the most common type in it, so one number saved as text doesn't make it a text column.
        /// Types are per section: "enemies" can be a count in one table and a list of names in another.
        /// </summary>
        static void WorkOutTypes(TbSection s)
        {
            var tally = new Dictionary<string, Dictionary<string, int>>();
            void Walk(TbNode n)
            {
                foreach (var k in n.FieldOrder)
                {
                    var kind = TbText.Kind(n.Fields[k]);
                    if (kind == null) continue;
                    if (!tally.TryGetValue(k, out var t)) tally[k] = t = new Dictionary<string, int>();
                    t[kind] = t.TryGetValue(kind, out var c) ? c + 1 : 1;
                }
                foreach (var ch in n.Children) Walk(ch);
            }
            foreach (var c in s.Node.Children) Walk(c);
            foreach (var col in s.Columns)
                s.Types[col] = tally.TryGetValue(col, out var t) ? t.OrderByDescending(x => x.Value).First().Key : "string";
        }
    }

    /// <summary>Text helpers shared by the model and the window.</summary>
    public static class TbText
    {
        /// <summary>"goldReward" -> "Gold reward", "unlock_at_level" -> "Unlock at level", "position.x" -> "Position › X"</summary>
        public static string PrettyName(string k)
        {
            if (string.IsNullOrEmpty(k)) return "";
            if (k.Contains('.')) return string.Join(" › ", k.Split('.').Select(PrettyName));
            var s = System.Text.RegularExpressions.Regex.Replace(k, "[_-]+", " ");
            s = System.Text.RegularExpressions.Regex.Replace(s, "([a-z0-9])([A-Z])", "$1 $2").Trim().ToLowerInvariant();
            if (s.Length <= 2) return s.ToUpperInvariant();
            return char.ToUpperInvariant(s[0]) + s.Substring(1);
        }

        public static string Kind(JToken v)
        {
            switch (v?.Type)
            {
                case JTokenType.Integer:
                case JTokenType.Float: return "number";
                case JTokenType.Boolean: return "boolean";
                case JTokenType.Array: return "list";
                case JTokenType.Null:
                case null: return null;
                default: return "string";
            }
        }

        public static string Raw(JToken v)
        {
            if (v == null || v.Type == JTokenType.Null) return "";
            if (v is JArray a) return string.Join(", ", a.Select(Raw));
            if (v is JValue jv)
            {
                if (jv.Value is double d) return d.ToString("R", CultureInfo.InvariantCulture);
                if (jv.Value is IFormattable f) return f.ToString(null, CultureInfo.InvariantCulture);
                return jv.Value?.ToString() ?? "";
            }
            return v.ToString(Formatting.None);
        }

        /// <summary>Text for a cell: thousands separators on whole numbers, two decimals at most, ✓ / ✗ for true / false.</summary>
        public static string Cell(JToken v)
        {
            if (v == null || v.Type == JTokenType.Null) return "";
            switch (v.Type)
            {
                case JTokenType.Integer: return v.Value<long>().ToString("N0", CultureInfo.InvariantCulture);
                case JTokenType.Float:
                    var d = v.Value<double>();
                    return Math.Round(d, 2).ToString("#,0.##", CultureInfo.InvariantCulture);
                case JTokenType.Boolean: return v.Value<bool>() ? "✓" : "✗";
                case JTokenType.Array: return string.Join(", ", ((JArray)v).Select(Cell));
                default: return Raw(v);
            }
        }

        /// <summary>A color written as hex, like "#FFD43B", "#fd4" or "#FFD43B80".</summary>
        public static bool IsHexColor(JToken v) =>
            v != null && v.Type == JTokenType.String &&
            System.Text.RegularExpressions.Regex.IsMatch(v.Value<string>(), "^#([0-9A-Fa-f]{3}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$");

        /// <summary>A Unity asset path like "Assets/Prefabs/Characters/Aria.prefab".</summary>
        public static bool IsAssetPath(JToken v) =>
            v != null && v.Type == JTokenType.String &&
            System.Text.RegularExpressions.Regex.IsMatch(v.Value<string>(), @"^(Assets|Packages)/.+\.[A-Za-z0-9]+$");

        /// <summary>A number column holding a value like "125" in quotes, which games often read wrong.</summary>
        public static bool IsTextNumber(JToken v, string columnType) =>
            columnType == "number" && v != null && v.Type == JTokenType.String &&
            double.TryParse(v.Value<string>().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

        /// <summary>Order for view-only sorting: numbers by value, text naturally (Level 2 before Level 10), blanks last.</summary>
        public static int Compare(JToken a, JToken b)
        {
            bool aEmpty = a == null || a.Type == JTokenType.Null, bEmpty = b == null || b.Type == JTokenType.Null;
            if (aEmpty || bEmpty) return aEmpty == bEmpty ? 0 : aEmpty ? 1 : -1;
            bool aNum = a.Type == JTokenType.Integer || a.Type == JTokenType.Float, bNum = b.Type == JTokenType.Integer || b.Type == JTokenType.Float;
            if (aNum && bNum) return a.Value<double>().CompareTo(b.Value<double>());
            return Natural(Raw(a), Raw(b));
        }

        public static int Natural(string x, string y)
        {
            int i = 0, j = 0;
            while (i < x.Length && j < y.Length)
            {
                if (char.IsDigit(x[i]) && char.IsDigit(y[j]))
                {
                    int si = i, sj = j;
                    while (i < x.Length && char.IsDigit(x[i])) i++;
                    while (j < y.Length && char.IsDigit(y[j])) j++;
                    var nx = x.Substring(si, i - si).TrimStart('0'); var ny = y.Substring(sj, j - sj).TrimStart('0');
                    if (nx.Length != ny.Length) return nx.Length.CompareTo(ny.Length);
                    int c = string.CompareOrdinal(nx, ny); if (c != 0) return c;
                }
                else
                {
                    int c = char.ToLowerInvariant(x[i]).CompareTo(char.ToLowerInvariant(y[j]));
                    if (c != 0) return c;
                    i++; j++;
                }
            }
            return (x.Length - i).CompareTo(y.Length - j);
        }
    }
}
