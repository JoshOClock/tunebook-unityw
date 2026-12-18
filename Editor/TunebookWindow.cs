using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tunebook
{
    /// <summary>
    /// Shows a JSON TextAsset as tables, laid out like the Project window:
    /// sections on the left, the selected section as a table on the right.
    /// </summary>
    public class TunebookWindow : EditorWindow
    {
        [SerializeField] TextAsset asset;
        [SerializeField] string selectedSection;

        TbDocument doc;
        TbSection section;
        string query = "";
        string sortColumn;               // null = file order; "__label" = the Name column
        bool sortDescending;

        ObjectField assetField;
        ToolbarSearchField searchField;
        Label statusLabel;
        ListView sectionList;
        VisualElement fileInfo, sectionFields, tableHost, emptyState;
        MultiColumnTreeView table;

        static readonly Color Orange = new Color(0.94f, 0.55f, 0.1f);
        static readonly Color Faint = new Color(0.5f, 0.5f, 0.5f);
        static Texture2D warnIcon;
        static Texture2D WarnIcon => warnIcon != null ? warnIcon : warnIcon = (Texture2D)EditorGUIUtility.IconContent("console.warnicon.sml").image;

        [MenuItem("Window/Tunebook")]
        public static TunebookWindow ShowWindow()
        {
            var w = GetWindow<TunebookWindow>();
            w.titleContent = new GUIContent("Tunebook");
            w.minSize = new Vector2(480, 240);
            return w;
        }

        [MenuItem("Assets/Open in Tunebook", false, 2000)]
        static void OpenSelected() => ShowWindow().Open(Selection.activeObject as TextAsset);

        [MenuItem("Assets/Open in Tunebook", true)]
        static bool CanOpenSelected() => Selection.activeObject is TextAsset t && IsJson(t);

        static bool IsJson(TextAsset t) => AssetDatabase.GetAssetPath(t).EndsWith(".json", StringComparison.OrdinalIgnoreCase);

        public void Open(TextAsset textAsset)
        {
            asset = textAsset;
            selectedSection = null; sortColumn = null; sortDescending = false;
            assetField?.SetValueWithoutNotify(asset);
            Reload();
        }

        void OnEnable() => TunebookAssetWatcher.Changed += OnAssetsChanged;
        void OnDisable() => TunebookAssetWatcher.Changed -= OnAssetsChanged;

        void OnAssetsChanged(string[] paths)
        {
            if (asset != null && paths.Contains(AssetDatabase.GetAssetPath(asset))) Reload();
        }

        // ---------- layout ----------
        public void CreateGUI()
        {
            var root = rootVisualElement;

            var bar = new Toolbar();
            assetField = new ObjectField { objectType = typeof(TextAsset), allowSceneObjects = false, value = asset };
            assetField.style.minWidth = 220;
            assetField.RegisterValueChangedCallback(e =>
            {
                var t = e.newValue as TextAsset;
                if (t != null && !IsJson(t)) { assetField.SetValueWithoutNotify(e.previousValue); ShowNotification(new GUIContent("Pick a .json file")); return; }
                Open(t);
            });
            bar.Add(assetField);
            bar.Add(new ToolbarButton(Reload) { text = "Reload", tooltip = "Read the file again" });
            bar.Add(new ToolbarSpacer { flex = true });
            statusLabel = new Label { style = { unityTextAlign = TextAnchor.MiddleRight, marginRight = 6, color = Faint } };
            bar.Add(statusLabel);
            searchField = new ToolbarSearchField { tooltip = "Show rows whose name or values contain this text" };
            searchField.style.width = 200;
            searchField.RegisterValueChangedCallback(e => { query = e.newValue ?? ""; RebuildTable(); });
            bar.Add(searchField);
            root.Add(bar);

            var split = new TwoPaneSplitView(0, 190, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1;

            var left = new VisualElement();
            fileInfo = new VisualElement { style = { paddingLeft = 6, paddingRight = 6, paddingTop = 4, paddingBottom = 4 } };
            left.Add(fileInfo);
            sectionList = new ListView
            {
                fixedItemHeight = 22,
                selectionType = SelectionType.Single,
                makeItem = MakeSectionItem,
                bindItem = BindSectionItem,
            };
            sectionList.style.flexGrow = 1;
            sectionList.selectionChanged += items =>
            {
                var s = items.FirstOrDefault() as TbSection;
                if (s == null || s == section) return;
                section = s; selectedSection = s.Key; sortColumn = null; sortDescending = false;
                ShowSection();
            };
            left.Add(sectionList);
            split.Add(left);

            var right = new VisualElement { style = { flexGrow = 1 } };
            sectionFields = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, paddingLeft = 8, paddingTop = 4, paddingBottom = 4 } };
            right.Add(sectionFields);
            tableHost = new VisualElement { style = { flexGrow = 1 } };
            right.Add(tableHost);
            emptyState = new Label("Pick a .json file above, drag one here, or right-click a .json asset and choose Open in Tunebook.")
            {
                style = { whiteSpace = WhiteSpace.Normal, unityTextAlign = TextAnchor.MiddleCenter, flexGrow = 1, color = Faint, paddingLeft = 20, paddingRight = 20 }
            };
            right.Add(emptyState);
            split.Add(right);
            root.Add(split);

            // drop a .json asset anywhere on the window
            root.RegisterCallback<DragUpdatedEvent>(_ =>
            {
                if (DragAndDrop.objectReferences.OfType<TextAsset>().Any(IsJson)) DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            });
            root.RegisterCallback<DragPerformEvent>(_ =>
            {
                var t = DragAndDrop.objectReferences.OfType<TextAsset>().FirstOrDefault(IsJson);
                if (t == null) return;
                DragAndDrop.AcceptDrag();
                Open(t);
            });

            Reload();
        }

        VisualElement MakeSectionItem()
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, paddingLeft = 4, paddingRight = 6 } };
            row.Add(new Label { name = "title", style = { flexGrow = 1 } });
            row.Add(new Label { name = "count", style = { color = Faint } });
            return row;
        }

        void BindSectionItem(VisualElement e, int i)
        {
            var s = doc.Sections[i];
            e.Q<Label>("title").text = s.Title;
            e.Q<Label>("count").text = s.Node.Children.Count.ToString();
            int warn = CountWarnings(s);
            e.tooltip = warn > 0 ? $"{warn} value{(warn == 1 ? "" : "s")} saved as text in a number column" : s.Key;
            e.Q<Label>("title").style.color = warn > 0 ? Orange : StyleKeyword.Null;
        }

        // ---------- loading ----------
        void Reload()
        {
            if (sectionList == null) return;   // before CreateGUI
            doc = null; section = null;
            fileInfo.Clear(); sectionFields.Clear(); tableHost.Clear(); table = null;

            if (asset == null) { ShowEmpty(true); sectionList.itemsSource = new List<TbSection>(); sectionList.Rebuild(); statusLabel.text = ""; return; }
            try { doc = TbDocument.Load(asset.text, AssetDatabase.GetAssetPath(asset)); }
            catch (Exception ex)
            {
                ShowEmpty(true);
                statusLabel.text = "";
                ((Label)emptyState).text = $"{asset.name} isn't valid JSON:\n{ex.Message}";
                sectionList.itemsSource = new List<TbSection>(); sectionList.Rebuild();
                return;
            }
            ShowEmpty(false);

            // fields at the top of the file, like "version", show above the section list
            foreach (var k in doc.RootNode.FieldOrder)
                fileInfo.Add(FieldChip(k, doc.RootNode.Fields[k]));
            fileInfo.style.display = doc.RootNode.FieldOrder.Count > 0 && doc.Sections[0].Node != doc.RootNode ? DisplayStyle.Flex : DisplayStyle.None;

            sectionList.itemsSource = doc.Sections;
            sectionList.Rebuild();
            int idx = Math.Max(0, doc.Sections.FindIndex(s => s.Key == selectedSection));
            section = doc.Sections.Count > 0 ? doc.Sections[idx] : null;
            sectionList.SetSelectionWithoutNotify(new[] { idx });
            ShowSection();
        }

        void ShowEmpty(bool empty)
        {
            emptyState.style.display = empty ? DisplayStyle.Flex : DisplayStyle.None;
            tableHost.style.display = sectionFields.style.display = empty ? DisplayStyle.None : DisplayStyle.Flex;
            if (empty) ((Label)emptyState).text = "Pick a .json file above, drag one here, or right-click a .json asset and choose Open in Tunebook.";
        }

        VisualElement FieldChip(string key, JToken value)
        {
            var chip = new VisualElement { style = { flexDirection = FlexDirection.Row, marginRight = 16, marginBottom = 2 } };
            chip.Add(new Label(TbText.PrettyName(key)) { style = { color = Faint, marginRight = 4 } });
            var v = new Label(value == null || value.Type == JTokenType.Null ? "null" : TbText.Cell(value)) { style = { unityFontStyleAndWeight = FontStyle.Bold } };
            if (Swatch(v, value)) v.style.paddingLeft = 4;
            chip.Add(v);
            return chip;
        }

        // ---------- the table ----------
        void ShowSection()
        {
            sectionFields.Clear(); tableHost.Clear(); table = null;
            if (section == null) { UpdateStatus(); return; }

            // fields that sit on the section itself, like a map's width and height
            if (section.Node != doc.RootNode)
                foreach (var k in section.Node.FieldOrder) sectionFields.Add(FieldChip(k, section.Node.Fields[k]));
            sectionFields.style.display = sectionFields.childCount > 0 ? DisplayStyle.Flex : DisplayStyle.None;

            table = new MultiColumnTreeView
            {
                fixedItemHeight = 20,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
                sortingMode = ColumnSortingMode.Custom,
                selectionType = SelectionType.Single,
            };
            table.style.flexGrow = 1;
            // drag a column header to move the column; the order (and widths) are remembered per file and section, not written to the JSON
            table.columns.reorderable = true;
            table.viewDataKey = "tunebook-" + AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset)) + "-" + section.Key;
            var kids = section.Node.Children;
            string firstCol = kids.Count > 0 && kids.All(k => k.AutoLabel) ? "#" : kids.Count > 0 && kids.All(k => k.KeyRow) ? "Key" : "Name";
            table.columns.Add(MakeColumn("__label", firstCol, kids.All(k => k.AutoLabel) ? 60 : 180));
            foreach (var c in section.Columns) table.columns.Add(MakeColumn(c, TbText.PrettyName(c), section.Types[c] == "number" ? 90 : 120));
            table.columnSortingChanged += OnSortChanged;
            tableHost.Add(table);
            RebuildTable();
        }

        Column MakeColumn(string key, string title, float width)
        {
            bool number = key != "__label" && section.Types.TryGetValue(key, out var t) && t == "number";
            return new Column
            {
                name = key,
                title = title,
                width = width,
                minWidth = 40,
                sortable = true,
                resizable = true,
                stretchable = false,
                makeCell = () =>
                {
                    var l = new Label { style = { unityTextAlign = number ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft, paddingLeft = 4, paddingRight = 6, overflow = Overflow.Hidden, textOverflow = TextOverflow.Ellipsis } };
                    // asset paths: click pings the asset in the Project window, double-click selects it
                    l.RegisterCallback<ClickEvent>(e =>
                    {
                        if (!(l.userData is string path)) return;
                        var obj = AssetDatabase.LoadMainAssetAtPath(path);
                        if (obj == null) return;
                        if (e.clickCount >= 2) Selection.activeObject = obj;
                        EditorGUIUtility.PingObject(obj);
                    });
                    return l;
                },
                bindCell = (e, i) => BindCell((Label)e, table.GetItemDataForIndex<TbNode>(i), key),
            };
        }

        void BindCell(Label label, TbNode node, string key)
        {
            label.style.color = StyleKeyword.Null;
            label.style.unityFontStyleAndWeight = StyleKeyword.Null;
            label.style.backgroundImage = StyleKeyword.Null;
            label.tooltip = null;
            label.userData = null;
            label.style.borderLeftWidth = StyleKeyword.Null;
            label.style.borderLeftColor = StyleKeyword.Null;

            if (key == "__label")
            {
                bool sorted = sortColumn != null;
                label.text = sorted && node.Parent != null ? $"{node.DisplayName}   #{node.Pos}" : node.DisplayName;
                label.tooltip = node.JPath;
                if (node.IsFolder) label.style.unityFontStyleAndWeight = FontStyle.Bold;
                if (node.AutoLabel) label.style.color = Faint;
                if (NodeWarnings(node) > 0) label.style.color = Orange;
                return;
            }

            if (!node.Fields.TryGetValue(key, out var v)) { label.text = ""; return; }
            if (v.Type == JTokenType.Null)
            {
                label.text = "null";
                label.style.color = Faint;
                label.style.unityFontStyleAndWeight = FontStyle.Italic;
                label.tooltip = "null in the file";
                return;
            }
            label.text = TbText.Cell(v);
            // numbers line up on the right; a plain word in a number column stays on the left, like a spreadsheet
            bool numCol = section.Types.TryGetValue(key, out var colType) && colType == "number";
            bool leftAlign = !numCol || (v.Type == JTokenType.String && !TbText.IsTextNumber(v, colType));
            label.style.unityTextAlign = leftAlign ? TextAnchor.MiddleLeft : TextAnchor.MiddleRight;
            if (Swatch(label, v)) return;
            if (TbText.IsAssetPath(v))
            {
                var path = v.Value<string>();
                label.text = System.IO.Path.GetFileName(path);
                bool exists = !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets));
                if (exists)
                {
                    label.userData = path;
                    label.style.color = EditorGUIUtility.isProSkin ? new Color(0.48f, 0.68f, 1f) : new Color(0.1f, 0.35f, 0.85f);
                    label.tooltip = path + "\nClick to ping it in the Project window. Double-click to select it.";
                }
                else
                {
                    label.style.color = Faint;
                    label.style.unityFontStyleAndWeight = FontStyle.Italic;
                    label.tooltip = path + "\nNo asset at this path in this project.";
                }
                return;
            }
            if (TbText.IsTextNumber(v, section.Types[key]))
            {
                // Unity's own warning icon at the left of the cell, like a Console warning
                label.style.backgroundImage = new StyleBackground(WarnIcon);
                label.style.backgroundPositionX = new BackgroundPosition(BackgroundPositionKeyword.Left, 3);
                label.style.backgroundRepeat = new BackgroundRepeat(Repeat.NoRepeat, Repeat.NoRepeat);
                label.style.backgroundSize = new BackgroundSize(14, 14);
                label.tooltip = "Saved as text, not a number. Games often read this wrong.";
            }
        }

        /// <summary>"#FFD43B" gets a color block at the left of the cell. Reads #RGB, #RRGGBB and #RRGGBBAA.</summary>
        static bool Swatch(VisualElement e, JToken v)
        {
            if (!TbText.IsHexColor(v) || !ColorUtility.TryParseHtmlString(v.Value<string>(), out var color)) return false;
            e.style.borderLeftWidth = 12;
            e.style.borderLeftColor = color;
            e.tooltip = v.Value<string>();
            return true;
        }

        void OnSortChanged()
        {
            var s = table.sortedColumns.FirstOrDefault();
            if (s == null) { sortColumn = null; sortDescending = false; }
            else { sortColumn = s.columnName; sortDescending = s.direction == SortDirection.Descending; }
            RebuildTable();
        }

        int nextId;
        void RebuildTable()
        {
            if (table == null || section == null) { UpdateStatus(); return; }
            nextId = 0;
            var items = Items(section.Node);
            table.SetRootItems(items);
            table.Rebuild();
            if (!string.IsNullOrEmpty(query) || CountNodes(section.Node) < 300) table.ExpandAll();
            UpdateStatus();
        }

        /// <summary>Tree items for a node's children, sorted for the view only and filtered by search.</summary>
        List<TreeViewItemData<TbNode>> Items(TbNode parent, bool parentMatched = false)
        {
            IEnumerable<TbNode> kids = parent.Children;
            if (sortColumn != null)
            {
                // a stable sort: rows with equal values keep their file order
                var list = kids.ToList();
                string col = sortColumn;
                Comparison<TbNode> cmp;
                if (col == "__label") cmp = (a, b) => TbText.Natural(a.DisplayName, b.DisplayName);
                else cmp = (a, b) => TbText.Compare(a.Fields.TryGetValue(col, out var x) ? x : null, b.Fields.TryGetValue(col, out var y) ? y : null);
                kids = list.Select((n, i) => (n, i)).OrderBy(x => x, Comparer<(TbNode n, int i)>.Create((x, y) =>
                {
                    int c = cmp(x.n, y.n);
                    if (sortColumn != "__label" && (IsBlank(x.n) || IsBlank(y.n))) return c != 0 ? c : x.i.CompareTo(y.i);   // blanks stay last either way
                    if (sortDescending) c = -c;
                    return c != 0 ? c : x.i.CompareTo(y.i);
                })).Select(x => x.n);
            }

            var result = new List<TreeViewItemData<TbNode>>();
            foreach (var n in kids)
            {
                bool self = parentMatched || Matches(n);
                var children = n.IsFolder ? Items(n, self) : null;
                if (!string.IsNullOrEmpty(query) && !self && (children == null || children.Count == 0)) continue;
                result.Add(new TreeViewItemData<TbNode>(nextId++, n, children));
            }
            return result;
        }

        bool IsBlank(TbNode n) => !n.Fields.TryGetValue(sortColumn, out var v) || v.Type == JTokenType.Null;

        bool Matches(TbNode n)
        {
            if (string.IsNullOrEmpty(query)) return true;
            if (n.DisplayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return n.Fields.Values.Any(v => TbText.Raw(v).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        static int CountNodes(TbNode n) => 1 + n.Children.Sum(CountNodes);

        int CountWarnings(TbSection s)
        {
            int count = 0;
            void Walk(TbNode n) { count += OwnWarnings(n, s); foreach (var c in n.Children) Walk(c); }
            foreach (var c in s.Node.Children) Walk(c);
            return count;
        }

        int NodeWarnings(TbNode n) => section == null ? 0 : OwnWarnings(n, section) + n.Children.Sum(c => NodeWarnings(c));

        static int OwnWarnings(TbNode n, TbSection s) =>
            n.Fields.Count(kv => s.Types.TryGetValue(kv.Key, out var t) && TbText.IsTextNumber(kv.Value, t));

        void UpdateStatus()
        {
            if (statusLabel == null) return;
            if (section == null) { statusLabel.text = ""; return; }
            var parts = new List<string> { $"{section.Node.Children.Count} rows" };
            if (sortColumn != null) parts.Add($"sorted by {(sortColumn == "__label" ? "name" : TbText.PrettyName(sortColumn).ToLowerInvariant())} (view only)");
            int warn = CountWarnings(section);
            if (warn > 0) parts.Add($"{warn} warning{(warn == 1 ? "" : "s")}");
            statusLabel.text = string.Join(" · ", parts);
        }
    }

    /// <summary>Tells open Tunebook windows when a JSON file was changed on disk or reimported.</summary>
    class TunebookAssetWatcher : AssetPostprocessor
    {
        public static event Action<string[]> Changed;

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (imported.Length > 0) Changed?.Invoke(imported);
        }
    }
}
