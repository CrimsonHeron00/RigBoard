using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    // 受付から取り出したツールのノード。付けられる物とツールのメニューが、ブロックになる
    public sealed partial class RigBoardWindow
    {
        private const string PickPrefix = "pick:";
        private const string PrefabMark = "#pre:", PartMark = "#part:", CommandMark = "#cmd:";
        /// <summary>受付からつかんでいるツール（DeskTool.Folder）</summary>
        private string _deskDrag;
        private bool _deskMoved;
        private Vector2 _deskFrom, _deskMouse;
        /// <summary>まだ付いていない物として、いま画面に出ているノード</summary>
        private readonly HashSet<string> _pickShown = new HashSet<string>();

        private static string PickId(DeskTool tool) => PickPrefix + tool.Folder;
        private string PickKey(DeskTool tool) => _avatar.gameObject.name + "|" + tool.Folder;
        private bool IsPicked(DeskTool tool) => RigBoardState.instance.Picked.Contains(PickKey(tool));
        /// <summary>1 つ付けた後も、ほかに付けられる物があるか</summary>
        private bool HasMore(DeskTool tool) => tool.Prefabs.Count + tool.Parts.Count > 1 && DeskGimmick(tool) == null;

        // ---------------------------------------------------------------------
        // ノード
        // ---------------------------------------------------------------------

        private void BuildPickNodes()
        {
            var canEdit = !EditorApplication.isPlayingOrWillChangePlaymode;
            var dark = Color.Lerp(DeskColor, Ground, 0.66f);
            foreach (var tool in RigBoardDesk.Tools.Where(t => IsPicked(t) && DeskGimmick(t) == null))
            {
                var id = PickId(tool);
                var real = _deskNodes.TryGetValue(tool.Folder, out var at) ? _nodes.Find(n => n.Id == at && IsToolNode(n)) : null;
                if (real != null)
                {
                    // 付けた後は、そのツールのノードに入れ替わる。入れ替わるときだけ、場所を引き継ぐ
                    if (_pickShown.Remove(LayoutKey(new Node { Id = id })))
                    {
                        var before = Layout(new Node { Id = id });
                        Layout(real).X = before.X;
                        Layout(real).Y = before.Y;
                        Layout(real).Height = 0f; // 伸びた分だけ、下のノードがよける
                    }
                    if (HasMore(tool) && AddPickGroup(real, id + "/more", "+ 足せる物", tool.Prefabs.Count + tool.Parts.Count, dark, 0)) AddPickRows(real, tool, dark, canEdit, 1);
                    AddCommandRows(real, tool, dark, true);
                    continue;
                }
                var some = tool.Prefabs.Count + tool.Parts.Count > 0;
                var node = new Node { Id = id, Category = at != null ? "取り出したツール" : some ? "まだ付いていないツール" : "入っているツール", Title = tool.Title, Color = DeskColor, Column = 6 };
                if (some) node.Lines.Add("スイッチを入れると、アバターに付きます");
                else node.Lines.Add("アバターに付ける物はありません");
                if (!some && RigBoardCatalog.Find(tool.Id)?.Kind == "シェーダー") node.Lines.Add("マテリアルのシェーダーの欄で選びます");
                AddPickRows(node, tool, dark, canEdit, 0);
                AddCommandRows(node, tool, dark, some);
                node.Blocks.Add(new Block { Id = id + "/back", Title = "受付に戻す", Color = Color.Lerp(DeskColor, Ground, 0.82f), Press = () => PutBack(tool) });
                _nodes.Add(node);
                _pickShown.Add(LayoutKey(node));
            }
        }

        /// <summary>ツールが足しているメニュー</summary>
        private void AddCommandRows(Node node, DeskTool tool, Color color, bool fold)
        {
            var id = PickId(tool);
            if (tool.Commands.Count == 0 || fold && !AddPickGroup(node, id + "/commands", "メニューの機能", tool.Commands.Count, color, 0)) return;
            foreach (var c in tool.Commands.Take(MaxRows)) node.Blocks.Add(new Block { Id = id + CommandMark + c, Title = CommandTitle(c), Tail = c.StartsWith("GameObject/") ? "選んだ物に" : "メニュー", Color = Color.Lerp(color, Color.white, 0.06f), Depth = fold ? 1 : 0 });
        }

        /// <summary>奥の階層にある物は、1 つ上の名前も付ける（「Check for Update › Enabled」）</summary>
        private static string CommandTitle(string path)
        {
            var names = path.Split('/');
            return (names.Length > 3 ? names[names.Length - 2] + " › " : "") + names.Last();
        }

        private bool AddPickGroup(Node node, string id, string title, int count, Color color, int depth)
        {
            var open = _partOpen.Contains(id);
            node.Blocks.Add(new Block { Id = id, Title = title, Tail = $"{count} 個", IsGroup = true, Open = open, Color = color, Depth = depth, Press = () => OpenRows(node.Id, id) });
            return open;
        }

        /// <summary>付けられる物。多いときは、おすすめと短い名前の物だけを出し、残りは畳む</summary>
        private void AddPickRows(Node node, DeskTool tool, Color color, bool canEdit, int depth)
        {
            var id = PickId(tool);
            var light = Color.Lerp(color, Color.white, 0.06f);
            var rows = tool.Parts.Where(p => p.Pick).Select(PartRow).Concat(tool.Prefabs.Select(PrefabRow)).Concat(tool.Parts.Where(p => !p.Pick).Select(PartRow)).ToList();
            var first = rows.Count <= Crowded ? rows.Count : Mathf.Max(tool.Parts.Count(p => p.Pick), 6);
            node.Blocks.AddRange(rows.Take(first));
            if (rows.Count <= first || !AddPickGroup(node, id + "/rest", "ほかの物", rows.Count - first, color, depth)) return;
            foreach (var row in rows.Skip(first).Take(MaxRows))
            {
                row.Depth = depth + 1;
                node.Blocks.Add(row);
            }
            if (rows.Count - first > MaxRows) node.Blocks.Add(new Block { Id = id + "/find", Title = $"ほか {rows.Count - first - MaxRows} 個（右の欄で探せます）", Color = light, Depth = depth + 1 });

            Block PartRow(DeskPart p) => new Block { Id = id + PartMark + p.Type.FullName, Title = p.Title, Color = light, Depth = depth, On = false, SetOn = canEdit ? _ => PlacePart(p, p.Root ? _avatar.gameObject : PlaceAt(), true) : (Action<bool>)null };
            Block PrefabRow(string path) => new Block { Id = id + PrefabMark + path, Title = Path.GetFileNameWithoutExtension(path), Color = light, Depth = depth, On = false, SetOn = canEdit ? _ => PlaceTool(path, true) : (Action<bool>)null };
        }

        // ---------------------------------------------------------------------
        // 取り出す・戻す
        // ---------------------------------------------------------------------

        /// <summary>受付からノードに取り出す</summary>
        /// <param name="at">置く場所（ノードの座標）。null なら、空いている所に置いて画面をそこへ移す</param>
        private void PickOut(DeskTool tool, Vector2? at)
        {
            var g = DeskGimmick(tool);
            if (g == null && !IsPicked(tool)) RigBoardState.instance.Picked.Add(PickKey(tool));
            Rebuild();
            var id = g != null ? g.NodeId : _nodes.Exists(n => n.Id == PickId(tool)) ? PickId(tool) : _deskNodes.TryGetValue(tool.Folder, out var used) ? used : null;
            var node = _nodes.Find(n => n.Id == id);
            if (node == null) return;
            if (at == null) GoTo(id);
            else
            {
                Layout(node).X = at.Value.x;
                Layout(node).Y = at.Value.y;
                Settle(node);
                // ほかのノードをよけて画面の外へ出たときは、そこを映す
                if (!TrySelect(id, null) || S(NodeRect(node).position).y > position.height - 60f) GoTo(id);
            }
            RigBoardState.instance.SaveNow();
        }

        private void PutBack(DeskTool tool)
        {
            var id = PickId(tool);
            if (_selectedNode == id && !TrySelect(DeskId, ToolBlock(tool))) return;
            RigBoardState.instance.Picked.Remove(PickKey(tool));
            _pickShown.Remove(LayoutKey(new Node { Id = id }));
            RigBoardState.instance.Layouts.RemoveAll(l => l.Id == LayoutKey(new Node { Id = id }));
            _partOpen.RemoveWhere(x => x.StartsWith(id + "/"));
            RigBoardState.instance.SaveNow();
            MarkDirty();
        }

        /// <summary>置いた所にほかのノードがあれば、重ならない所までずらす</summary>
        private void Settle(Node node)
        {
            for (int guard = 0; guard < 50; guard++)
            {
                var r = NodeRect(node);
                var above = _nodes.Where(n => n != node && NodeRect(n).y < r.y && NodeRect(n).Overlaps(r)).ToList();
                if (above.Count == 0) break;
                Layout(node).Y = above.Max(n => NodeRect(n).yMax) + NodeGap;
            }
            PushDown(node);
        }

        private bool StartDeskDrag(Vector2 p)
        {
            var node = _nodes.LastOrDefault(n => NodeRect(n).Contains(p));
            if (node == null || node.Id != DeskId || Layout(node).State != 0) return false;
            var hit = BlockRects(node).FirstOrDefault(r => r.Row.Contains(p)).Block;
            var tool = hit == null ? null : RigBoardDesk.Tools.Find(t => ToolBlock(t) == hit.Id);
            if (tool == null) return false;
            _deskDrag = tool.Folder;
            _deskFrom = _deskMouse = p;
            _deskMoved = false;
            return true;
        }

        private void MoveDeskDrag(Vector2 p)
        {
            _deskMouse = p;
            if ((p - _deskFrom).magnitude > 5f) _deskMoved = true;
            Repaint();
        }

        private void EndDeskDrag(bool blocked)
        {
            var tool = RigBoardDesk.Tools.Find(t => t.Folder == _deskDrag);
            _deskDrag = null;
            Repaint();
            if (!_deskMoved)
            {
                Click(_deskFrom); // 動かさずに離したら、押しただけ
                return;
            }
            var desk = _nodes.Find(n => n.Id == DeskId);
            if (tool == null || blocked || desk == null || NodeRect(desk).Contains(_deskMouse)) return;
            var at = _deskMouse - new Vector2(NodeWidth * 0.5f, HeaderHeight * 0.5f);
            _deferred += () => PickOut(tool, at);
        }

        private void DrawDeskDrag()
        {
            if (_deskDrag == null || !_deskMoved || !(RigBoardDesk.Tools.Find(t => t.Folder == _deskDrag) is DeskTool tool)) return;
            var r = new Rect(_deskMouse.x - NodeWidth * 0.5f, _deskMouse.y - HeaderHeight * 0.5f, NodeWidth, HeaderHeight);
            var desk = _nodes.Find(n => n.Id == DeskId);
            var outside = desk != null && !NodeRect(desk).Contains(_deskMouse);
            Fill(S(r), Card, 10f * _zoom);
            Fill(S(r), outside ? DeskColor : Muted, 10f * _zoom, 2f);
            Label(new Rect(r.x + 14f, r.y + 5f, r.width - 28f, 16f), outside ? "離すと、ここにノードを置く" : "外へ動かすと、ノードになる", _small, outside ? DeskColor : Muted);
            Label(new Rect(r.x + 14f, r.y + 21f, r.width - 28f, 22f), DeskTitle(tool), _title, TextColor);
        }

        // ---------------------------------------------------------------------
        // 右の欄
        // ---------------------------------------------------------------------

        private static bool IsPick(string id) => id != null && id.StartsWith(PickPrefix);

        private void DrawPickPanel(string id)
        {
            var tool = RigBoardDesk.Tools.Find(t => id == PickId(t) || id.StartsWith(PickId(t) + "/") || id.StartsWith(PickId(t) + "#"));
            if (tool == null) return;
            var rest = id.Substring(PickId(tool).Length);
            var playing = EditorApplication.isPlayingOrWillChangePlaymode;
            if (rest.StartsWith(PrefabMark) && rest.Substring(PrefabMark.Length) is var path && tool.Prefabs.Contains(path))
            {
                EditorGUILayout.LabelField(Path.GetFileNameWithoutExtension(path), EditorStyles.boldLabel);
                EditorGUILayout.LabelField(tool.Title + "のプレハブ\n" + path, _panelText);
                EditorGUILayout.Space();
                using (new EditorGUI.DisabledScope(playing))
                    if (GUILayout.Button("アバターに付ける", GUILayout.Height(28f))) _deferred += () => PlaceTool(path, true);
                if (GUILayout.Button("プロジェクトの中で見る")) EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<GameObject>(path));
                EditorGUILayout.LabelField("ブロックのスイッチを入れても付きます。Ctrl+Z で戻せます。", _panelText);
            }
            else if (rest.StartsWith(PartMark) && tool.Parts.FindIndex(p => p.Type.FullName == rest.Substring(PartMark.Length)) is var index && index >= 0)
            {
                var part = tool.Parts[index];
                EditorGUILayout.LabelField(part.Title, EditorStyles.boldLabel);
                EditorGUILayout.LabelField(tool.Title + "の部品（" + part.Type.Name + "）", _panelText);
                EditorGUILayout.Space();
                using (new EditorGUI.DisabledScope(playing))
                {
                    var ready = true;
                    if (part.Root) EditorGUILayout.LabelField("アバター本体に付く部品です。", _panelText);
                    else ready = DrawPlace();
                    using (new EditorGUI.DisabledScope(!ready))
                        if (GUILayout.Button("アバターに付ける", GUILayout.Height(28f))) _deferred += () => PlacePart(part, part.Root ? _avatar.gameObject : PlaceAt(), true);
                }
                EditorGUILayout.LabelField("ブロックのスイッチを入れても付きます。Ctrl+Z で戻せます。", _panelText);
            }
            else if (rest.StartsWith(CommandMark) && rest.Substring(CommandMark.Length) is var command && tool.Commands.Contains(command))
            {
                EditorGUILayout.LabelField(CommandTitle(command), EditorStyles.boldLabel);
                EditorGUILayout.LabelField(tool.Title + "のメニュー\n" + command.Replace("/", " > "), _panelText);
                EditorGUILayout.Space();
                using (new EditorGUI.DisabledScope(playing))
                    if (GUILayout.Button("実行する", GUILayout.Height(28f))) RunCommand(command);
                EditorGUILayout.LabelField((command.StartsWith("GameObject/") ? "ヒエラルキーで選んでいる物に働きます。先に選んでください。\n\n" : "") + "上のメニューから選ぶのと同じです。画面が開く物も、すぐに処理が始まる物もあり、元に戻せないことがあります。初めて使うときは、ツールの説明を確かめてください。", _panelText);
            }
            else DrawDeskTool(tool);
        }

        /// <summary>ツールの処理が窓を出しても困らないように、この画面を描き終わってから動かす</summary>
        private void RunCommand(string command)
        {
            // delayCall は、Unity が裏にあると動かないことがある
            EditorApplication.update += Once;

            void Once()
            {
                EditorApplication.update -= Once;
                var ok = EditorApplication.ExecuteMenuItem(command);
                if (this != null) Tell(ok ? null : "今は使えないメニューです。先に何かを選ぶ必要があるかもしれません");
            }
        }

        /// <summary>取り出す・戻すボタン</summary>
        private void DrawPickButton(DeskTool tool)
        {
            if (DeskGimmick(tool) != null) return;
            var used = _deskNodes.ContainsKey(tool.Folder);
            if (IsPicked(tool))
            {
                if (GUILayout.Button(used ? "足せる物とメニューを、ノードから片付ける" : "受付に戻す", GUILayout.Height(24f))) _deferred += () => PutBack(tool);
            }
            else if ((!used || HasMore(tool) || tool.Commands.Count > 0) && GUILayout.Button(used ? "足せる物とメニューを、ノードに出す" : "ノードに取り出す", GUILayout.Height(28f))) _deferred += () => PickOut(tool, null);
        }
    }
}
