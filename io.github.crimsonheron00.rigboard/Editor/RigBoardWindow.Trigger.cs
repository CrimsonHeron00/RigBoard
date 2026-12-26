using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    // きっかけのノードと、表情への線。線はマウスでつなぎ、外せる
    public sealed partial class RigBoardWindow
    {
        private static readonly Color MenuColor = new Color(0.98f, 0.80f, 0.40f);
        private static readonly Color LeftHandColor = new Color(0.45f, 0.80f, 1f);
        private static readonly Color RightHandColor = new Color(0.72f, 0.62f, 1f);

        /// <summary>線を引いている間の、引き始めのブロック</summary>
        private string _linkFrom;
        private Vector2 _linkMouse;

        private static Color TriggerColor(RigBoardTrigger t) =>
            t.From == RigBoardTrigger.Source.Menu ? MenuColor : t.From == RigBoardTrigger.Source.LeftHand ? LeftHandColor : RightHandColor;

        private static RigBoardTrigger TriggerOf(string block) => Array.Find(RigBoardTrigger.All, t => t.Id == block);
        private RigBoardFace FaceOf(string block) => _faces.Find(f => f != null && FaceId(f) == block);

        private static string LinkId(RigBoardTrigger t, RigBoardFace f) => "link:" + t.Id + "|" + FaceId(f);

        private IEnumerable<(RigBoardTrigger Trigger, RigBoardFace Face)> Links =>
            RigBoardTrigger.All.SelectMany(t => _faces.Where(f => f != null && t.Fires(f)).Select(f => (t, f)));

        /// <summary>選んでいる線。なければ Face が null</summary>
        private (RigBoardTrigger Trigger, RigBoardFace Face) SelectedLink =>
            _selectedBlock != null && _selectedBlock.StartsWith("link:") ? Links.FirstOrDefault(l => LinkId(l.Trigger, l.Face) == _selectedBlock) : default;

        private void BuildTriggerNode()
        {
            var node = new Node { Id = "triggers", Category = "きっかけ", Title = "いつ表情を出すか", Color = MenuColor, Column = 4 };
            node.Lines.Add(_faces.Count == 0 ? "先に「表情を作る」で表情を作ってください" : "丸から表情へ線を引く（上ほど優先）");
            foreach (var t in RigBoardTrigger.All)
            {
                var names = _faces.Where(t.Fires).Select(f => f.name).ToList();
                node.Blocks.Add(new Block
                {
                    Id = t.Id, Title = t.Label, Color = Color.Lerp(TriggerColor(t), Ground, 0.62f),
                    Tail = names.Count == 0 ? null : names.Count > 1 ? $"{names.Count} 個" : names[0].Length > 6 ? names[0].Substring(0, 5) + "…" : names[0],
                });
            }
            _nodes.Add(node);
        }

        // ---------------------------------------------------------------------
        // 線の端の丸
        // ---------------------------------------------------------------------

        private static bool HasLinkPort(Block b) => b.Id.StartsWith("trigger:") || b.Id.StartsWith("face:");

        /// <summary>線の端が、ノードの右側に出るか。きっかけは表情のある側、表情は体への線と反対の側</summary>
        private bool LinkPortRight(Node n)
        {
            if (n.Id == "faces") return OutputsLeft(n);
            var faces = _nodes.Find(x => x.Id == "faces");
            return faces != null && Layout(n).X < Layout(faces).X;
        }

        private float LinkPortX(Node n) => LinkPortRight(n) ? NodeRect(n).xMax : NodeRect(n).x;

        /// <summary>ブロックの丸の場所。ノードを折りたたんでいる間は、見出しの脇にまとめる</summary>
        private Vector2 LinkPort(Node n, string block)
        {
            var r = NodeRect(n);
            var state = Layout(n).State;
            if (state == 0)
                foreach (var (b, row, _) in BlockRects(n))
                    if (b.Id == block) return new Vector2(LinkPortX(n), row.center.y);
            return new Vector2(LinkPortX(n), r.y + (state == 2 ? MiniHeight : HeaderHeight) * 0.5f);
        }

        /// <summary>その場所にある、線をつなげるブロック。wholeRow なら丸だけでなく行のどこでもよい（線を落とすとき）</summary>
        private string LinkBlockAt(Vector2 p, bool wholeRow)
        {
            // 縮めて見ているときも、画面の上で押せる大きさを保つ
            var reach = Mathf.Max(11f, 9f / _zoom);
            // 手前のノードから順に見る（後ろに隠れた丸は押せない）
            foreach (var n in Enumerable.Reverse(_nodes))
            {
                var inside = NodeRect(n).Contains(p);
                if ((n.Id == "triggers" || n.Id == "faces") && Layout(n).State == 0)
                {
                    var x = LinkPortX(n);
                    var near = BlockRects(n).Where(b => HasLinkPort(b.Block)).Select(b => (b.Block.Id, b.Row, Distance: Vector2.Distance(p, new Vector2(x, b.Row.center.y)))).OrderBy(b => b.Distance).FirstOrDefault();
                    if (near.Id != null && near.Distance <= reach) return near.Id;
                    if (wholeRow && inside) return BlockRects(n).Where(b => HasLinkPort(b.Block) && b.Row.Contains(p)).Select(b => b.Block.Id).FirstOrDefault();
                }
                if (inside) return null;
            }
            return null;
        }

        // ---------------------------------------------------------------------
        // つなぐ・外す
        // ---------------------------------------------------------------------

        private bool StartLink(Vector2 p)
        {
            _linkFrom = EditorApplication.isPlayingOrWillChangePlaymode ? null : LinkBlockAt(p, false);
            _linkMouse = p;
            return _linkFrom != null;
        }

        /// <summary>線を落とす。つなげない所で離したら、何も変えない</summary>
        private void EndLink(Vector2 p, bool blocked)
        {
            var from = _linkFrom;
            _linkFrom = null;
            Repaint();
            var to = blocked ? null : LinkBlockAt(p, true);
            if (to == null) return;
            if (to == from)
            {
                // 引かずに離したら、ただのクリック
                Select(from.StartsWith("trigger:") ? "triggers" : "faces", from);
                return;
            }
            // どちらの端から引いてもよい
            var trigger = TriggerOf(from) ?? TriggerOf(to);
            var face = FaceOf(from) ?? FaceOf(to);
            if (trigger == null || face == null) return;
            // 選びはしない（右の欄が開くと、右端のきっかけが隠れて、続けて線を引けないため）
            Connect(trigger, face);
        }

        private void Connect(RigBoardTrigger trigger, RigBoardFace face)
        {
            if (trigger.Fires(face)) return;
            var old = trigger.From == RigBoardTrigger.Source.Menu ? null : _faces.Find(trigger.Fires);
            trigger.Connect(_faces, face);
            if (old != null) ShowNotification(new GUIContent($"{trigger.Label} を「{old.name}」から付け替えました"), 1.5);
            MarkDirty();
        }

        private void Disconnect(RigBoardTrigger trigger, RigBoardFace face)
        {
            trigger.Disconnect(face);
            if (_selectedBlock == LinkId(trigger, face)) Select("triggers", trigger.Id);
            MarkDirty();
        }

        /// <summary>選んだ線を Delete キーで外す</summary>
        private void HandleLinkKeys()
        {
            var e = Event.current;
            var command = e.type == EventType.ValidateCommand || e.type == EventType.ExecuteCommand;
            var wanted = command ? e.commandName == "Delete" || e.commandName == "SoftDelete" : e.type == EventType.KeyDown && (e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace);
            if (!wanted || EditorGUIUtility.editingTextField || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var (trigger, face) = SelectedLink;
            if (face == null) return;
            if (e.type != EventType.ValidateCommand) Disconnect(trigger, face);
            e.Use();
        }

        /// <summary>線を押したら選ぶ</summary>
        private bool ClickLink(Vector2 p)
        {
            var mouse = S(p);
            var best = Links.Select(l => (Link: l, Curve: LinkCurve(l.Trigger, l.Face))).Where(l => l.Curve.HasValue)
                .Select(l => (l.Link, Distance: HandleUtility.DistancePointBezier(mouse, l.Curve.Value.A, l.Curve.Value.B, l.Curve.Value.TangentA, l.Curve.Value.TangentB)))
                .OrderBy(l => l.Distance).FirstOrDefault();
            if (best.Link.Face == null || best.Distance > 7f) return false;
            Select("triggers", LinkId(best.Link.Trigger, best.Link.Face));
            return true;
        }

        // ---------------------------------------------------------------------
        // 描画
        // ---------------------------------------------------------------------

        private (Vector2 A, Vector2 B, Vector2 TangentA, Vector2 TangentB)? LinkCurve(RigBoardTrigger t, RigBoardFace f)
        {
            var from = _nodes.Find(n => n.Id == "triggers");
            var to = _nodes.Find(n => n.Id == "faces");
            if (from == null || to == null) return null;
            return Curve(S(LinkPort(from, t.Id)), LinkPortRight(from), S(LinkPort(to, FaceId(f))), LinkPortRight(to));
        }

        private (Vector2 A, Vector2 B, Vector2 TangentA, Vector2 TangentB) Curve(Vector2 a, bool aRight, Vector2 b, bool bRight)
        {
            var dx = Mathf.Max(30f * _zoom, Mathf.Abs(b.x - a.x) * 0.5f);
            return (a, b, a + new Vector2(aRight ? dx : -dx, 0f), b + new Vector2(bRight ? dx : -dx, 0f));
        }

        private void DrawLinks()
        {
            var focused = _selectedBlock != null && (_selectedNode == "triggers" || _selectedNode == "faces" && FaceOf(_selectedBlock) != null);
            foreach (var (t, f) in Links)
            {
                var curve = LinkCurve(t, f);
                if (!curve.HasValue) continue;
                var c = curve.Value;
                var active = _selectedBlock == LinkId(t, f) || _selectedBlock == t.Id || _selectedBlock == FaceId(f);
                var color = TriggerColor(t);
                color.a = active ? 1f : focused ? 0.3f : _selectedNode == null || _selectedNode == "triggers" || _selectedNode == "faces" ? 0.85f : 0.35f;
                Handles.DrawBezier(c.A, c.B, c.TangentA, c.TangentB, color, null, active ? 5f : 3f);
            }
        }

        /// <summary>ブロックの脇の丸。つながっていれば中を塗る</summary>
        private void DrawLinkPorts(Node n)
        {
            if (n.Id != "triggers" && n.Id != "faces") return;
            foreach (var b in n.Blocks.Where(HasLinkPort))
            {
                var trigger = TriggerOf(b.Id);
                var color = trigger != null ? TriggerColor(trigger) : FaceColor;
                var face = trigger == null ? FaceOf(b.Id) : null;
                var linked = trigger != null ? _faces.Exists(trigger.Fires) : face != null && RigBoardTrigger.All.Any(t => t.Fires(face));
                var p = LinkPort(n, b.Id);
                DrawPort(p, color);
                if (!linked) Fill(S(new Rect(p.x - 3f, p.y - 3f, 6f, 6f)), Ground, 3f * _zoom);
            }
        }

        /// <summary>引いている途中の線と、離したらつながる行の枠（いちばん手前に描く）</summary>
        private void DrawPendingLink()
        {
            if (_linkFrom == null) return;
            var trigger = TriggerOf(_linkFrom);
            var from = _nodes.Find(n => n.Id == (trigger != null ? "triggers" : "faces"));
            if (from == null) return;
            var target = LinkBlockAt(_linkMouse, true);
            var node = target == null || TriggerOf(target) != null == (trigger != null) ? null : _nodes.Find(n => n.Blocks.Exists(b => b.Id == target));
            var right = LinkPortRight(from);
            var c = Curve(S(LinkPort(from, _linkFrom)), right, S(node != null ? LinkPort(node, target) : _linkMouse), node != null ? LinkPortRight(node) : !right);
            var color = trigger != null ? TriggerColor(trigger) : FaceColor;
            Handles.DrawBezier(c.A, c.B, c.TangentA, c.TangentB, color, null, 4f);
            if (node == null) return;
            var row = BlockRects(node).First(b => b.Block.Id == target).Row;
            Fill(S(new Rect(row.x - 2f, row.y - 2f, row.width + 4f, row.height + 4f)), color, 5f * _zoom, 2f);
        }

        // ---------------------------------------------------------------------
        // 右の欄
        // ---------------------------------------------------------------------

        private void DrawTriggerPanel(string id)
        {
            var (linkTrigger, linkFace) = SelectedLink;
            var trigger = TriggerOf(id);
            if (linkFace != null)
            {
                EditorGUILayout.LabelField($"{linkTrigger.Label} → {linkFace.name}", EditorStyles.boldLabel);
                EditorGUILayout.LabelField(TriggerNote(linkTrigger), _panelText);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(new GUIContent("線を外す", "Delete キーでも外せます"))) _deferred += () => Disconnect(linkTrigger, linkFace);
                    if (GUILayout.Button("表情を開く")) _deferred += () => Select("faces", FaceId(linkFace));
                }
            }
            else if (trigger != null)
            {
                EditorGUILayout.LabelField(trigger.Label, EditorStyles.boldLabel);
                EditorGUILayout.LabelField(TriggerNote(trigger), _panelText);
                foreach (var f in _faces)
                {
                    var face = f;
                    var on = trigger.Fires(face);
                    if (EditorGUILayout.ToggleLeft(face.name, on) == on) continue;
                    if (on) _deferred += () => Disconnect(trigger, face);
                    else _deferred += () => Connect(trigger, face);
                }
            }
            else
            {
                EditorGUILayout.LabelField("いつ表情を出すか", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("きっかけの丸を押したまま、表情のブロックまで引くと、線がつながります。線を押して選び、Delete キーで外せます。", _panelText);
                EditorGUILayout.LabelField("同時に当てはまったときは、メニュー → 左手 → 右手 の順に優先します。", _panelText);
            }
            EditorGUILayout.Space();
            if (_faces.Count == 0)
            {
                EditorGUILayout.LabelField("まだ表情がありません。", _panelText);
                if (GUILayout.Button("表情を作る")) _deferred += () => Select("faces", "faces:list");
                return;
            }
            if (!_facesApplied) EditorGUILayout.LabelField("今の線は、まだアバターに反映していません。", _panelText);
            DrawApplyFaces();
        }

        private static string TriggerNote(RigBoardTrigger t)
        {
            switch (t.From)
            {
                case RigBoardTrigger.Source.Menu: return "ゲーム内のメニュー「" + RigBoardFaceRig.HolderName + "」で選ぶと出ます。手の形より優先します。いくつでもつなげます。";
                case RigBoardTrigger.Source.LeftHand: return "左手がこの形の間だけ出ます。右手より優先します。つなげる表情は 1 つです。";
                default: return "右手がこの形の間だけ出ます。左手の表情が出ている間は、そちらが優先です。つなげる表情は 1 つです。";
            }
        }
    }
}
