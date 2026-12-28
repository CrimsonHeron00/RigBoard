using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    // 操作と条件のノード、表情への線。線はマウスでつなぎ、外せる
    public sealed partial class RigBoardWindow
    {
        private static readonly Color MenuColor = new Color(0.98f, 0.80f, 0.40f);
        private static readonly Color LeftHandColor = new Color(0.45f, 0.80f, 1f);
        private static readonly Color RightHandColor = new Color(0.72f, 0.62f, 1f);
        private static readonly Color ConditionColor = new Color(0.45f, 0.90f, 0.72f);

        /// <summary>つないだ線 1 本。From・To は丸の名前（操作・表情はブロックの Id、条件は Id に /L・/R・/out を付けたもの）</summary>
        private sealed class Link
        {
            public string From;
            public string To;
            public string Label;
            public Color Color;
            public Action Cut;
            public string Id => "link:" + From + ">" + To;
        }

        private List<RigBoardCondition> _conditions = new List<RigBoardCondition>();
        private readonly List<Link> _links = new List<Link>();
        /// <summary>線を引いている間の、引き始めの丸</summary>
        private string _linkFrom;
        private Vector2 _linkMouse;

        private RigBoardRules Rules => RigBoardRules.LoadOrCreate(_avatar);

        private static Color TriggerColor(RigBoardTrigger t) =>
            t.From == RigBoardTrigger.Source.Menu ? MenuColor : t.From == RigBoardTrigger.Source.LeftHand ? LeftHandColor : RightHandColor;

        private static RigBoardTrigger TriggerOf(string block) => Array.Find(RigBoardTrigger.All, t => t.Id == block);
        private RigBoardFace FaceOf(string block) => _faces.Find(f => f != null && FaceId(f) == block);
        private RigBoardCondition ConditionOf(string block) => _conditions.Find(c => ConditionId(c) == block);

        private static string ConditionId(RigBoardCondition c) => "cond:" + c.Id;
        private static string BlockOf(string port) => port?.Split('/')[0];
        private static string NodeOf(string port) => port.StartsWith("trigger:") ? "triggers" : port.StartsWith("cond:") ? "conditions" : "faces";

        private static string HandText(int mask, bool not) => mask == 0 ? "（つないでください）" : string.Join("・", Enumerable.Range(1, 7).Where(g => (mask & 1 << g) != 0).Select(g => RigBoardFaceRig.Gestures[g])) + (not ? " 以外" : "");

        private Link SelectedLink => _selectedBlock != null && _selectedBlock.StartsWith("link:") ? _links.Find(l => l.Id == _selectedBlock) : null;

        // ---------------------------------------------------------------------
        // ノードの組み立て
        // ---------------------------------------------------------------------

        private void ReadConditions()
        {
            var rules = RigBoardRules.Load(_avatar);
            _conditions = rules != null ? rules.Conditions : new List<RigBoardCondition>();
        }

        private void BuildTriggerNodes()
        {
            ReadLinks();
            var canEdit = !EditorApplication.isPlayingOrWillChangePlaymode;
            var conditions = new Node { Id = "conditions", Category = "条件", Title = "両手がそろったら", Color = ConditionColor, Column = 4 };
            conditions.Lines.Add("両手の形が合うと出る（上ほど優先）");
            foreach (var c in _conditions)
                conditions.Blocks.Add(new Block
                {
                    Id = ConditionId(c), Title = "左手 " + HandText(c.Left, c.LeftNot), Detail = "かつ 右手 " + HandText(c.Right, c.RightNot), Color = Color.Lerp(ConditionColor, Ground, c.Ready ? 0.58f : 0.76f),
                });
            conditions.Blocks.Add(new Block { Id = "conditions:add", Title = "＋ 条件を足す", Color = Color.Lerp(ConditionColor, Ground, 0.7f), Press = canEdit ? AddCondition : (Action)null });
            _nodes.Add(conditions);

            var triggers = new Node { Id = "triggers", Category = "操作", Title = "いつ表情を出すか", Color = MenuColor, Column = 5 };
            triggers.Lines.Add(_faces.Count == 0 ? "先に「表情を作る」で表情を作ってください" : "丸から、表情か条件へ線を引く");
            foreach (var t in RigBoardTrigger.All)
            {
                var names = _links.Where(l => l.From == t.Id).Select(l => FaceOf(l.To)?.name ?? "条件").ToList();
                triggers.Blocks.Add(new Block
                {
                    Id = t.Id, Title = t.Label, Color = Color.Lerp(TriggerColor(t), Ground, 0.62f),
                    Tail = names.Count == 0 ? null : names.Count > 1 ? $"{names.Count} 本" : names[0].Length > 6 ? names[0].Substring(0, 5) + "…" : names[0],
                });
            }
            _nodes.Add(triggers);
        }

        private void ReadLinks()
        {
            _links.Clear();
            foreach (var t in RigBoardTrigger.All)
            {
                var trigger = t;
                foreach (var f in _faces.Where(t.Fires))
                {
                    var face = f;
                    _links.Add(new Link { From = t.Id, To = FaceId(f), Label = $"{t.Label} → {f.name}", Color = TriggerColor(t), Cut = () => trigger.Disconnect(face) });
                }
                if (t.From == RigBoardTrigger.Source.Menu) continue;
                var left = t.From == RigBoardTrigger.Source.LeftHand;
                foreach (var c in _conditions.Where(c => ((left ? c.Left : c.Right) & 1 << t.Gesture) != 0))
                {
                    var condition = c;
                    _links.Add(new Link { From = t.Id, To = ConditionId(c) + (left ? "/L" : "/R"), Label = $"{t.Label} → 条件", Color = TriggerColor(t), Cut = () => SetHand(condition, trigger, false) });
                }
            }
            foreach (var c in _conditions.Where(c => c.Face != null && _faces.Contains(c.Face)))
            {
                var condition = c;
                _links.Add(new Link { From = ConditionId(c) + "/out", To = FaceId(c.Face), Label = $"条件 → {c.Face.name}", Color = ConditionColor, Cut = () => Rules.Change("線を外す", () => condition.Face = null) });
            }
        }

        private void SetHand(RigBoardCondition c, RigBoardTrigger t, bool on) => Rules.Change(on ? "線をつなぐ" : "線を外す", () =>
        {
            var bit = 1 << t.Gesture;
            if (t.From == RigBoardTrigger.Source.LeftHand) c.Left = on ? c.Left | bit : c.Left & ~bit;
            else c.Right = on ? c.Right | bit : c.Right & ~bit;
        });

        private void AddCondition()
        {
            Rules.Add();
            Rebuild();
            var node = _nodes.Find(n => n.Id == "conditions");
            if (node != null) PushDown(node);
        }

        private void RemoveCondition(RigBoardCondition c)
        {
            Rules.Change("条件を消す", () => _conditions.Remove(c));
            Select("conditions", null);
            MarkDirty();
        }

        // ---------------------------------------------------------------------
        // 線の端の丸
        // ---------------------------------------------------------------------

        private static bool IsLinkNode(Node n) => n.Id == "triggers" || n.Id == "conditions" || n.Id == "faces";

        /// <summary>丸が、ノードの右側に出るか。線が出る丸は表情のある側、入る丸はその反対。表情の丸は体への線と反対の側</summary>
        private bool PortRight(Node n, string port)
        {
            if (n.Id == "faces") return OutputsLeft(n);
            var faces = _nodes.Find(x => x.Id == "faces");
            var right = faces != null && Layout(n).X < Layout(faces).X;
            return port.EndsWith("/L") || port.EndsWith("/R") ? !right : right;
        }

        /// <summary>開いているノードの丸。条件のブロックは、入る丸が 2 つ（左手・右手）と、出る丸が 1 つ</summary>
        private IEnumerable<(string Port, Vector2 At)> LinkPorts(Node n)
        {
            var r = NodeRect(n);
            foreach (var (b, row, _) in BlockRects(n))
            {
                var ports = b.Id.StartsWith("cond:") ? new[] { ("/L", 12f), ("/R", 32f), ("/out", 22f) } : b.Id.StartsWith("trigger:") || b.Id.StartsWith("face:") ? new[] { ("", row.height * 0.5f) } : Array.Empty<(string, float)>();
                foreach (var (suffix, y) in ports) yield return (b.Id + suffix, new Vector2(PortRight(n, b.Id + suffix) ? r.xMax : r.x, row.y + y));
            }
        }

        /// <summary>丸の場所。ノードを折りたたんでいる間は、見出しの脇にまとめる</summary>
        private Vector2 LinkPort(string port)
        {
            var n = _nodes.Find(x => x.Id == NodeOf(port));
            var r = NodeRect(n);
            var state = Layout(n).State;
            if (state == 0)
                foreach (var (id, at) in LinkPorts(n))
                    if (id == port) return at;
            return new Vector2(PortRight(n, port) ? r.xMax : r.x, r.y + (state == 2 ? MiniHeight : HeaderHeight) * 0.5f);
        }

        /// <summary>その場所にある丸。wholeRow なら、行のどこでもよい（線を落とすとき）</summary>
        private string LinkPortAt(Vector2 p, bool wholeRow)
        {
            // 縮めて見ているときも、画面の上で押せる大きさを保つ
            var reach = Mathf.Max(11f, 9f / _zoom);
            // 手前のノードから順に見る（後ろに隠れた丸は押せない）
            foreach (var n in Enumerable.Reverse(_nodes))
            {
                var inside = NodeRect(n).Contains(p);
                if (IsLinkNode(n) && Layout(n).State == 0)
                {
                    var near = LinkPorts(n).Select(x => (x.Port, Distance: Vector2.Distance(p, x.At))).OrderBy(x => x.Distance).FirstOrDefault();
                    if (near.Port != null && near.Distance <= reach) return near.Port;
                    if (wholeRow && inside) return BlockRects(n).Where(b => b.Row.Contains(p) && LinkPorts(n).Any(x => BlockOf(x.Port) == b.Block.Id)).Select(b => b.Block.Id).FirstOrDefault();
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
            _linkFrom = EditorApplication.isPlayingOrWillChangePlaymode ? null : LinkPortAt(p, false);
            _linkMouse = p;
            return _linkFrom != null;
        }

        /// <summary>引き始めの丸と、落とした所の組み合わせで、何をつなぐか。つなげなければ null。どちらの端から引いてもよい</summary>
        private Action Connection(string from, string to)
        {
            if (from == null || to == null) return null;
            string a = BlockOf(from), b = BlockOf(to);
            var trigger = TriggerOf(a) ?? TriggerOf(b);
            var condition = ConditionOf(a) ?? ConditionOf(b);
            var face = FaceOf(a) ?? FaceOf(b);
            if (trigger != null && face != null) return () => Connect(trigger, face);
            // 条件から引くときは、つかんだ丸に合う相手だけ。条件へ落とすときは、行のどこでも手に合う方へ入る
            var end = from.Contains("/") ? from.Substring(from.IndexOf('/')) : null;
            if (condition != null && face != null) return end == "/L" || end == "/R" ? null : (Action)(() => Rules.Change("線をつなぐ", () => condition.Face = face));
            if (condition == null || trigger == null || trigger.From == RigBoardTrigger.Source.Menu) return null;
            var hand = trigger.From == RigBoardTrigger.Source.LeftHand ? "/L" : "/R";
            return end != null && end != hand ? null : (Action)(() => SetHand(condition, trigger, true));
        }

        /// <summary>線を落とす。つなげない所で離したら、何も変えない</summary>
        private void EndLink(Vector2 p, bool blocked)
        {
            var from = _linkFrom;
            _linkFrom = null;
            Repaint();
            var to = blocked ? null : LinkPortAt(p, true);
            if (to == null) return;
            if (BlockOf(to) == BlockOf(from))
            {
                // 引かずに離したら、ただのクリック
                Select(NodeOf(from), BlockOf(from));
                return;
            }
            // つないでも選びはしない（右の欄が開くと、右端の操作が隠れて、続けて線を引けないため）
            var connect = Connection(from, to);
            if (connect != null)
            {
                connect();
                MarkDirty();
            }
            else if (NodeOf(from) != NodeOf(to) && (TriggerOf(BlockOf(from)) ?? TriggerOf(BlockOf(to)))?.From == RigBoardTrigger.Source.Menu)
                ShowNotification(new GUIContent("メニューは、表情に直接つないでください"), 1.5);
        }

        private void Connect(RigBoardTrigger trigger, RigBoardFace face)
        {
            if (trigger.Fires(face)) return;
            var old = trigger.From == RigBoardTrigger.Source.Menu ? null : _faces.Find(trigger.Fires);
            trigger.Connect(_faces, face);
            if (old != null) ShowNotification(new GUIContent($"{trigger.Label} を「{old.name}」から付け替えました"), 1.5);
            MarkDirty();
        }

        private void Disconnect(Link link)
        {
            link.Cut();
            if (_selectedBlock == link.Id) Select(NodeOf(link.From), BlockOf(link.From));
            MarkDirty();
        }

        /// <summary>選んだ線や条件を Delete キーで外す</summary>
        private void HandleLinkKeys()
        {
            var e = Event.current;
            var command = e.type == EventType.ValidateCommand || e.type == EventType.ExecuteCommand;
            var wanted = command ? e.commandName == "Delete" || e.commandName == "SoftDelete" : e.type == EventType.KeyDown && (e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace);
            if (!wanted || EditorGUIUtility.editingTextField || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var link = SelectedLink;
            var condition = ConditionOf(_selectedBlock);
            if (link == null && condition == null) return;
            if (e.type != EventType.ValidateCommand)
            {
                if (link != null) Disconnect(link);
                else RemoveCondition(condition);
            }
            e.Use();
        }

        /// <summary>線を押したら選ぶ</summary>
        private bool ClickLink(Vector2 p)
        {
            var mouse = S(p);
            var best = _links.Select(l => (Link: l, Curve: LinkCurve(l))).Select(l => (l.Link, Distance: HandleUtility.DistancePointBezier(mouse, l.Curve.A, l.Curve.B, l.Curve.TangentA, l.Curve.TangentB)))
                .OrderBy(l => l.Distance).FirstOrDefault();
            if (best.Link == null || best.Distance > 7f) return false;
            Select(NodeOf(best.Link.From), best.Link.Id);
            return true;
        }

        // ---------------------------------------------------------------------
        // 描画
        // ---------------------------------------------------------------------

        private (Vector2 A, Vector2 B, Vector2 TangentA, Vector2 TangentB) LinkCurve(Link l) =>
            Curve(S(LinkPort(l.From)), PortRight(_nodes.Find(n => n.Id == NodeOf(l.From)), l.From), S(LinkPort(l.To)), PortRight(_nodes.Find(n => n.Id == NodeOf(l.To)), l.To));

        private (Vector2 A, Vector2 B, Vector2 TangentA, Vector2 TangentB) Curve(Vector2 a, bool aRight, Vector2 b, bool bRight)
        {
            var dx = Mathf.Max(30f * _zoom, Mathf.Abs(b.x - a.x) * 0.5f);
            return (a, b, a + new Vector2(aRight ? dx : -dx, 0f), b + new Vector2(bRight ? dx : -dx, 0f));
        }

        private void DrawLinks()
        {
            var linkNode = _selectedNode == "triggers" || _selectedNode == "conditions" || _selectedNode == "faces";
            var focused = linkNode && _links.Exists(IsActive);
            foreach (var l in _links)
            {
                var c = LinkCurve(l);
                var active = IsActive(l);
                var color = l.Color;
                color.a = active ? 1f : focused ? 0.3f : _selectedNode == null || linkNode ? 0.85f : 0.35f;
                Handles.DrawBezier(c.A, c.B, c.TangentA, c.TangentB, color, null, active ? 5f : 3f);
            }
        }

        private bool IsActive(Link l) => _selectedBlock != null && (_selectedBlock == l.Id || _selectedBlock == BlockOf(l.From) || _selectedBlock == BlockOf(l.To));

        private Color PortColor(string port) =>
            port.EndsWith("/L") ? LeftHandColor : port.EndsWith("/R") ? RightHandColor : port.StartsWith("cond:") ? ConditionColor : TriggerOf(port) != null ? TriggerColor(TriggerOf(port)) : FaceColor;

        /// <summary>ブロックの脇の丸。つながっていれば中を塗る</summary>
        private void DrawLinkPorts(Node n)
        {
            if (!IsLinkNode(n)) return;
            if (Layout(n).State != 0)
            {
                foreach (var port in _links.SelectMany(l => new[] { l.From, l.To }).Where(p => NodeOf(p) == n.Id).GroupBy(p => PortRight(n, p)).Select(g => g.First())) DrawPort(LinkPort(port), n.Color);
                return;
            }
            foreach (var (port, at) in LinkPorts(n))
            {
                DrawPort(at, PortColor(port));
                if (!_links.Exists(l => l.From == port || l.To == port)) Fill(S(new Rect(at.x - 3f, at.y - 3f, 6f, 6f)), Ground, 3f * _zoom);
            }
        }

        /// <summary>引いている途中の線と、離したらつながる行の枠（いちばん手前に描く）</summary>
        private void DrawPendingLink()
        {
            if (_linkFrom == null || BlockOf(_linkFrom) == null) return;
            var from = _nodes.Find(n => n.Id == NodeOf(_linkFrom));
            if (from == null) return;
            var right = PortRight(from, _linkFrom);
            var c = Curve(S(LinkPort(_linkFrom)), right, S(_linkMouse), !right);
            var color = PortColor(_linkFrom);
            Handles.DrawBezier(c.A, c.B, c.TangentA, c.TangentB, color, null, 4f);
            var target = LinkPortAt(_linkMouse, true);
            if (Connection(_linkFrom, target) == null) return;
            foreach (var (block, row, _) in BlockRects(_nodes.Find(n => n.Id == NodeOf(target))))
                if (block.Id == BlockOf(target)) Fill(S(new Rect(row.x - 2f, row.y - 2f, row.width + 4f, row.height + 4f)), color, 5f * _zoom, 2f);
        }

        // ---------------------------------------------------------------------
        // 右の欄
        // ---------------------------------------------------------------------

        private void DrawTriggerPanel(string id)
        {
            var link = SelectedLink;
            var trigger = TriggerOf(id);
            var condition = ConditionOf(id);
            if (link != null)
            {
                EditorGUILayout.LabelField(link.Label, EditorStyles.boldLabel);
                if (TriggerOf(link.From) != null && FaceOf(link.To) != null) EditorGUILayout.LabelField(TriggerNote(TriggerOf(link.From)), _panelText);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(new GUIContent("線を外す", "Delete キーでも外せます"))) _deferred += () => Disconnect(link);
                    if (GUILayout.Button(FaceOf(link.To) != null ? "表情を開く" : "条件を開く")) _deferred += () => Select(NodeOf(link.To), BlockOf(link.To));
                }
            }
            else if (condition != null) DrawCondition(condition);
            else if (trigger != null)
            {
                EditorGUILayout.LabelField(trigger.Label, EditorStyles.boldLabel);
                EditorGUILayout.LabelField(TriggerNote(trigger), _panelText);
                foreach (var f in _faces)
                {
                    var face = f;
                    var on = trigger.Fires(face);
                    if (EditorGUILayout.ToggleLeft(face.name, on) == on) continue;
                    if (on) _deferred += () => trigger.Disconnect(face);
                    else _deferred += () => Connect(trigger, face);
                }
            }
            else if (_selectedNode == "conditions")
            {
                EditorGUILayout.LabelField("両手がそろったら", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("「左手がグー、かつ、右手がピース」のように、両手の形がそろったときだけ表情を出します。", _panelText);
                EditorGUILayout.LabelField("「＋ 条件を足す」を押し、操作の左手と右手を条件へ、条件を表情へつなぎます。同じ手から 2 本以上つなぐと「そのどれか」になります。条件を押すと、右の欄で「以外」も選べます。", _panelText);
            }
            else
            {
                EditorGUILayout.LabelField("いつ表情を出すか", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("操作の丸を押したまま、表情か条件のブロックまで引くと、線がつながります。線を押して選び、Delete キーで外せます。", _panelText);
                EditorGUILayout.LabelField("同時に当てはまったときは、メニュー → 条件 → 左手 → 右手 の順に優先します。", _panelText);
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

        private void DrawCondition(RigBoardCondition c)
        {
            EditorGUILayout.LabelField("条件", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(c.Ready ? "両手の形がそろっている間だけ出ます。片手だけの表情より優先します。" : "左手・右手・表情の 3 つがそろうまで、アバターには入りません。", _panelText);
            foreach (var source in new[] { RigBoardTrigger.Source.LeftHand, RigBoardTrigger.Source.RightHand })
                using (new EditorGUILayout.HorizontalScope())
                {
                    var left = source == RigBoardTrigger.Source.LeftHand;
                    GUILayout.Label(left ? "左手" : "右手", GUILayout.Width(28f));
                    foreach (var t in RigBoardTrigger.All.Where(t => t.From == source))
                    {
                        var on = ((left ? c.Left : c.Right) & 1 << t.Gesture) != 0;
                        if (GUILayout.Toggle(on, RigBoardFaceRig.Gestures[t.Gesture], EditorStyles.miniButton, GUILayout.MinWidth(20f)) != on) SetHand(c, t, !on);
                    }
                    var not = left ? c.LeftNot : c.RightNot;
                    if (GUILayout.Toggle(not, new GUIContent("以外", "選んだ形ではないときに当てはまります（何もしていない手も含みます）"), GUILayout.Width(44f)) != not)
                        Rules.Change("以外", () =>
                        {
                            if (left) c.LeftNot = !not;
                            else c.RightNot = !not;
                        });
                }
            // 同じ名前があっても選べるように、番号で選ぶ
            var names = new[] { "（つないでいません）" }.Concat(_faces.Select(f => f.name)).ToArray();
            var now = c.Face != null ? _faces.IndexOf(c.Face) + 1 : 0;
            var next = EditorGUILayout.Popup("出す表情", now, names);
            if (next != now) Rules.Change("条件の表情", () => c.Face = next == 0 ? null : _faces[next - 1]);
            var index = _conditions.IndexOf(c);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(index <= 0))
                    if (GUILayout.Button(new GUIContent("上へ", "上の条件ほど優先します"))) _deferred += () => MoveCondition(index, index - 1);
                using (new EditorGUI.DisabledScope(index >= _conditions.Count - 1))
                    if (GUILayout.Button(new GUIContent("下へ", "上の条件ほど優先します"))) _deferred += () => MoveCondition(index, index + 1);
                if (GUILayout.Button(new GUIContent("消す", "Delete キーでも消せます"))) _deferred += () => RemoveCondition(c);
            }
        }

        private void MoveCondition(int from, int to) => Rules.Change("条件の順番", () =>
        {
            var c = _conditions[from];
            _conditions.RemoveAt(from);
            _conditions.Insert(to, c);
        });

        private static string TriggerNote(RigBoardTrigger t)
        {
            switch (t.From)
            {
                case RigBoardTrigger.Source.Menu: return "ゲーム内のメニュー「" + RigBoardFaceRig.HolderName + "」で選ぶと出ます。いちばん優先します。いくつでもつなげます。";
                case RigBoardTrigger.Source.LeftHand: return "左手がこの形の間だけ出ます。右手より優先します。直接つなげる表情は 1 つです。";
                default: return "右手がこの形の間だけ出ます。左手の表情が出ている間は、そちらが優先です。直接つなげる表情は 1 つです。";
            }
        }
    }
}
