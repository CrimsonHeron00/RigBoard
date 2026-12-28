using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    // アバターに入っているツール・ギミックのノード。中の部品とパラメータがブロックになる
    public sealed partial class RigBoardWindow
    {
        private const int MaxRows = 40;
        private const int Crowded = 12;
        private static readonly Color ToolColor = new Color(0.62f, 0.72f, 1f);
        private List<RigBoardTool> _tools = new List<RigBoardTool>();
        private readonly HashSet<string> _partOpen = new HashSet<string>();

        private static bool IsToolNode(Node n) => n.Id.StartsWith("tool:");
        private static string PartId(Component c) => "cmp:" + c.GetInstanceID();

        private void BuildToolNodes()
        {
            var canEdit = !EditorApplication.isPlayingOrWillChangePlaymode;
            // 専用のノードがある物と、体の骨につなぐ服（衣装のノードに出ている）は除く
            _tools = RigBoardTool.Read(_avatar, _gimmicks.Select(g => g.Object).Concat(_wear.Items.Where(i => i.Outfit).Select(i => i.Object)));
            foreach (var t in _tools)
            {
                var tool = t;
                var dark = Color.Lerp(ToolColor, Ground, 0.62f);
                var node = new Node { Id = t.Id, Category = t.Category, Title = t.Title, Color = ToolColor, Column = 6 };
                var bits = t.Uploaded ? BitsOf(t.Parts) : 0;
                node.Lines.Add($"部品 {t.Parts.Count} 個" + (bits > 0 ? $"・同期の容量 {bits} / 256" : ""));
                if (t.Object != null) node.Blocks.Add(new Block { Id = t.Id + "/use", Title = "アップロードに含める", Color = dark, On = t.Uploaded, SetOn = canEdit ? on => SetToolUploaded(tool, on) : (Action<bool>)null });
                if (t.Parts.Count <= Crowded)
                    foreach (var c in t.Parts) AddPartRows(node, c, dark, canEdit);
                else
                    // 多いときは、種類ごとに畳んでおく
                    foreach (var kind in t.Parts.GroupBy(RigBoardTool.KindName))
                    {
                        var id = t.Id + "/kind:" + kind.Key;
                        var open = _partOpen.Contains(id);
                        var kindBits = BitsOf(kind);
                        node.Blocks.Add(new Block { Id = id, Title = kind.Key, Tail = $"{kind.Count()} 個" + (kindBits > 0 && t.Uploaded ? $"・{kindBits}" : ""), IsGroup = true, Open = open, Color = dark, Press = () => OpenRows(tool.Id, id) });
                        if (!open) continue;
                        foreach (var c in kind) AddPartRows(node, c, Color.Lerp(dark, Color.white, 0.04f), canEdit, 1);
                    }
                foreach (var c in t.Removed)
                {
                    var part = c;
                    node.Blocks.Add(new Block { Id = PartId(c), Title = PartTitle(c), Color = dark, On = false, SetOn = canEdit ? _ => RestorePart(part) : (Action<bool>)null });
                }
                _nodes.Add(node);
            }
        }

        private static int BitsOf(IEnumerable<Component> parts) => parts.OfType<ModularAvatarParameters>().SelectMany(p => p.parameters).GroupBy(p => p.nameOrPrefix).Sum(g => RigBoardGimmick.BitsOf(g.First()));

        private static string PartTitle(Component c)
        {
            var name = RigBoardTool.KindName(c);
            var t = c.transform;
            if (t.name == RigBoardTool.StashName && t.parent != null) t = t.parent;
            return $"{name}: {RigBoardMenu.Plain(t.name, t.name)}";
        }

        private void SetToolUploaded(RigBoardTool tool, bool on)
        {
            Undo.RecordObject(tool.Object, "リグボード: " + tool.Title + "の入切");
            tool.Object.tag = on ? "Untagged" : "EditorOnly";
            RigBoardBody.Changed(tool.Object);
            AskRebuildPlay();
            MarkDirty();
        }

        // ---------------------------------------------------------------------
        // ブロック
        // ---------------------------------------------------------------------

        /// <summary>選んで、中を開く。もう一度押すと閉じる</summary>
        private void OpenRows(string node, string id)
        {
            if (!TrySelect(node, id)) return;
            if (!_partOpen.Remove(id)) _partOpen.Add(id);
            Rebuild();
            var grown = _nodes.Find(n => n.Id == node);
            if (grown != null) PushDown(grown);
        }

        private void AddPartRows(Node node, Component c, Color color, bool canEdit, int depth = 0)
        {
            var id = PartId(c);
            var open = _partOpen.Contains(id);
            var head = new Block { Id = id, Title = depth > 0 ? RigBoardMenu.Plain(c.name, c.name) : PartTitle(c), IsGroup = true, Open = open, Color = color, Depth = depth };
            if (RigBoardTool.HasSwitch(c))
            {
                head.On = ((Behaviour)c).enabled;
                if (canEdit) head.SetOn = on => WritePart(c, "m_Enabled", p => p.boolValue = on);
            }
            else if (canEdit && RigBoardTool.WhyKeep(c) == null)
            {
                head.On = true;
                head.SetOn = _ => RemovePart(c);
            }
            head.Press = () => OpenRows(node.Id, id);
            node.Blocks.Add(head);
            if (!open) return;
            var light = Color.Lerp(color, Color.white, 0.08f);
            var rows = RigBoardFields.Fields(new SerializedObject(c)).Where(f => f.propertyPath != "m_Enabled").GroupBy(f => RigBoardFields.RowKey(RigBoardFields.KeyOf(f.propertyPath))).ToList();
            foreach (var row in rows.Take(MaxRows))
            {
                var block = new Block { Id = id + "/" + row.Key, Depth = depth + 1, Color = light };
                var first = row.First();
                var index = Regex.Match(row.Key, @"^parameters\[(\d+)\]$");
                if (c is ModularAvatarParameters list && index.Success)
                {
                    var i = int.Parse(index.Groups[1].Value);
                    var p = list.parameters[i];
                    var type = p.syncType == ParameterSyncType.NotSynced ? "アニメーターの中だけ" : p.syncType == ParameterSyncType.Bool ? "入切" : p.syncType == ParameterSyncType.Int ? "整数" : "小数";
                    block.Title = string.IsNullOrEmpty(p.nameOrPrefix) ? "（名前なし）" : p.nameOrPrefix;
                    block.Detail = $"{type}・最初の値 {p.defaultValue:0.##}" + (p.syncType == ParameterSyncType.NotSynced ? "" : p.localOnly ? "・同期しない" : $"・同期 {RigBoardGimmick.BitsOf(p)} ビット") + (p.saved ? "・保存" : "");
                    if (p.syncType != ParameterSyncType.NotSynced && !p.isPrefix)
                    {
                        block.On = !p.localOnly;
                        if (canEdit) block.SetOn = on => WritePart(c, $"parameters.Array.data[{i}].localOnly", x => x.boolValue = !on);
                    }
                }
                else if (row.Count() == 1 && !row.Key.Contains("["))
                {
                    var path = first.propertyPath;
                    block.Title = first.displayName;
                    if (first.propertyType == SerializedPropertyType.Boolean)
                    {
                        block.On = first.boolValue;
                        if (canEdit) block.SetOn = on => WritePart(c, path, x => x.boolValue = on);
                    }
                    else block.Tail = RigBoardFields.Show(first);
                }
                else
                {
                    var name = row.FirstOrDefault(f => f.propertyType == SerializedPropertyType.String && f.stringValue.Length > 0);
                    block.Title = name != null ? RigBoardMenu.Plain(name.stringValue, "") + "（" + row.Key + "）" : ObjectNames.NicifyVariableName(row.Key);
                    block.Tail = row.Count() == 1 ? RigBoardFields.Show(first) : $"{row.Count()} 項目";
                }
                node.Blocks.Add(block);
            }
            if (rows.Count > MaxRows) node.Blocks.Add(new Block { Id = id, Title = $"ほか {rows.Count - MaxRows} 個（右の欄にすべて出ます）", Depth = depth + 1, Color = light });
        }

        // ---------------------------------------------------------------------
        // 書き込む
        // ---------------------------------------------------------------------

        private void WritePart(Component c, string path, Action<SerializedProperty> change)
        {
            if (c == null) return;
            var so = new SerializedObject(c);
            var p = so.FindProperty(path);
            if (p == null) return;
            change(p);
            so.ApplyModifiedProperties();
            Written(c, new[] { RigBoardFields.KeyOf(path) });
        }

        /// <summary>部品の値を変えた後の仕上げ（ふにゃ指の配り直し・WithPhone の言葉の切り替え）と、画面の更新</summary>
        private void Written(Component c, ICollection<string> keys)
        {
            string error = null;
            var g = _gimmicks.Find(x => x.Gadget != null && x.Object != null && x.Gadget.PartOf(x.Object) == c);
            if (g != null) error = g.Gadget.Finish(c, g.Gadget.Groups.FirstOrDefault(x => x.Fields != null && x.Fields.Any(f => keys.Contains(f.Name))));
            AskRebuildPlay();
            Tell(error);
        }

        private void RemovePart(Component c)
        {
            var node = _selectedNode;
            var error = RigBoardTool.Remove(c);
            if (error == null) Select(node, null);
            AskRebuildPlay();
            Tell(error);
        }

        private void RestorePart(Component c)
        {
            var error = RigBoardTool.Restore(c);
            AskRebuildPlay();
            Tell(error);
        }

        // ---------------------------------------------------------------------
        // 右の欄
        // ---------------------------------------------------------------------

        private static Component PartOf(string id) =>
            id.StartsWith("cmp:") && int.TryParse(id.Substring(4).Split(new[] { '/' }, 2)[0], out var number) ? EditorUtility.InstanceIDToObject(number) as Component : null;

        private void DrawToolPanel(string nodeId, string id)
        {
            var tool = _tools.Find(t => t.Id == nodeId);
            if (tool == null) return;
            var part = PartOf(id);
            if (part != null)
            {
                DrawPart(part, id);
                return;
            }
            EditorGUILayout.LabelField(tool.Title, EditorStyles.boldLabel);
            EditorGUILayout.LabelField(tool.Object != null
                ? "ブロックを押すと、中のパラメータが開きます。部品のスイッチは付け外し、パラメータのスイッチは入切（同期するかどうか）です。"
                : "アバターや骨に直接付いている部品です。ブロックを押すと、中のパラメータが開きます。スイッチで付け外しできます。", _panelText);
            DrawCodeHint();
            if (tool.Object == null) return;
            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            var uploaded = EditorGUILayout.Toggle(new GUIContent("アップロードに含める", "外すと EditorOnly タグを付けます。部品と設定は残り、同期の容量は使わなくなります"), tool.Uploaded);
            if (EditorGUI.EndChangeCheck()) _deferred += () => SetToolUploaded(tool, uploaded);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("ヒエラルキーで選ぶ")) Selection.activeGameObject = tool.Object;
                if (GUILayout.Button(new GUIContent("アバターから外す", "取り消しで戻せます"))) _deferred += () =>
                {
                    if (IsInsidePrefab(tool.Object))
                    {
                        SetToolUploaded(tool, false);
                        Tell("アバターのプレハブの一部なので、消さずに「アップロードに含めない」にしました");
                        return;
                    }
                    Undo.DestroyObjectImmediate(tool.Object);
                    AskRebuildPlay();
                    Tell(null);
                };
            }
        }

        private static bool IsInsidePrefab(GameObject o) => PrefabUtility.IsPartOfPrefabInstance(o) && !PrefabUtility.IsOutermostPrefabInstanceRoot(o) && !PrefabUtility.IsAddedGameObjectOverride(o);

        /// <summary>部品の値を、そのまま入力できる欄で出す。パラメータを選んでいるときは、そのパラメータだけ</summary>
        private void DrawPart(Component c, string id)
        {
            EditorGUILayout.LabelField(PartTitle(c), EditorStyles.boldLabel);
            if (!RigBoardTool.Live(c))
            {
                EditorGUILayout.LabelField("外してあります。値は残っています。", _panelText);
                if (GUILayout.Button("付け直す")) _deferred += () => RestorePart(c);
                return;
            }
            var slash = id.IndexOf('/');
            var row = slash < 0 ? null : id.Substring(slash + 1);
            if (row != null && c is ModularAvatarParameters && row.StartsWith("parameters["))
                EditorGUILayout.LabelField("スイッチを切ると、このパラメータはほかの人に送られなくなり（Local Only）、同期の容量が空きます。自分の画面だけで動くようになるので、ほかの人に見せたい動きでは切らないでください。", _panelText);
            var so = new SerializedObject(c);
            string group = null;
            foreach (var f in RigBoardFields.Fields(so))
            {
                var key = RigBoardFields.KeyOf(f.propertyPath);
                var parent = RigBoardFields.RowKey(key);
                if (row != null && parent != row) continue;
                if (parent != key && parent != group)
                {
                    EditorGUILayout.Space(4f);
                    EditorGUILayout.LabelField(parent, EditorStyles.miniBoldLabel);
                }
                group = parent;
                DrawField(c, f);
            }
            EditorGUILayout.Space();
            if (row != null && GUILayout.Button("この部品の項目をすべて出す")) _deferred += () => Select(_selectedNode, PartId(c));
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("ヒエラルキーで選ぶ")) Selection.activeGameObject = c.gameObject;
                if (row == null && IsToolNode(_nodes.Find(n => n.Id == _selectedNode)) && !RigBoardTool.HasSwitch(c) && RigBoardTool.WhyKeep(c) == null
                    && GUILayout.Button(new GUIContent("この部品を外す", "値は残り、後で付け直せます"))) _deferred += () => RemovePart(c);
            }
            var why = row == null ? RigBoardTool.WhyKeep(c) : null;
            if (why != null) EditorGUILayout.LabelField(why, _panelText);
        }

        private void DrawField(Component c, SerializedProperty p)
        {
            var label = new GUIContent(p.propertyPath == "m_Enabled" ? "使う" : p.displayName, p.tooltip);
            var path = p.propertyPath;
            var wide = EditorGUIUtility.wideMode;
            EditorGUIUtility.wideMode = true;
            EditorGUI.BeginChangeCheck();
            Action<SerializedProperty> change = null;
            switch (p.propertyType)
            {
                case SerializedPropertyType.Boolean:
                    var on = EditorGUILayout.Toggle(label, p.boolValue);
                    change = x => x.boolValue = on;
                    break;
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.LayerMask:
                    var whole = EditorGUILayout.LongField(label, p.longValue);
                    change = x => x.longValue = whole;
                    break;
                case SerializedPropertyType.Float:
                    var number = EditorGUILayout.FloatField(label, p.floatValue);
                    change = x => x.floatValue = number;
                    break;
                case SerializedPropertyType.Enum when p.enumValueIndex >= 0:
                    var choice = EditorGUILayout.Popup(label, p.enumValueIndex, p.enumDisplayNames.Select(n => new GUIContent(n)).ToArray());
                    change = x => x.enumValueIndex = choice;
                    break;
                case SerializedPropertyType.String:
                    var text = EditorGUILayout.DelayedTextField(label, p.stringValue);
                    change = x => x.stringValue = text;
                    break;
                case SerializedPropertyType.Vector2:
                    var v2 = EditorGUILayout.Vector2Field(label, p.vector2Value);
                    change = x => x.vector2Value = v2;
                    break;
                case SerializedPropertyType.Vector3:
                    var v3 = EditorGUILayout.Vector3Field(label, p.vector3Value);
                    change = x => x.vector3Value = v3;
                    break;
                case SerializedPropertyType.Vector4:
                    var v4 = EditorGUILayout.Vector4Field(label, p.vector4Value);
                    change = x => x.vector4Value = v4;
                    break;
                case SerializedPropertyType.Color:
                    var color = EditorGUILayout.ColorField(label, p.colorValue);
                    change = x => x.colorValue = color;
                    break;
                default:
                    EditorGUILayout.LabelField(label, new GUIContent(RigBoardFields.Show(p)));
                    break;
            }
            if (EditorGUI.EndChangeCheck() && change != null) _deferred += () => WritePart(c, path, change);
            EditorGUIUtility.wideMode = wide;
        }
    }
}
