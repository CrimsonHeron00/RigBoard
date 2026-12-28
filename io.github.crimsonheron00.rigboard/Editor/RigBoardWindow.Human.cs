using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    // 中央のヒューマノイドノード。全身の絵の部位に、効いているノードから線を引く
    public sealed partial class RigBoardWindow
    {
        private const float HumanWidth = 440f;
        private const float FigureHeight = 720f;
        private RigBoardParts _parts = new RigBoardParts(null);
        private RigBoardFigure _figure;
        private long _figureSignature, _seenSignature;
        private double _nextFigure;
        /// <summary>絵を 1 枚描くのにかかった秒数</summary>
        private double _figureCost;
        /// <summary>動かしている間は軽さを測らないので、離した後で測る</summary>
        private bool _perfLate;

        private Node Human => _nodes.Find(n => n.Id == "avatar");
        /// <summary>絵の上で選んでいる部位</summary>
        private BodyPart PickedPart => _selectedNode == "avatar" && _selectedBlock != null && _selectedBlock.StartsWith("part:") && Enum.TryParse<BodyPart>(_selectedBlock.Substring(5), out var p) ? p : BodyPart.None;

        private void EnableHuman() => EditorApplication.update += TickHuman;

        private void DisableHuman()
        {
            EditorApplication.update -= TickHuman;
            ForgetFigure();
        }

        private void ForgetFigure()
        {
            _figure?.Dispose();
            _figure = null;
        }

        /// <summary>体型か骨の値を、右の欄でドラッグして動かしている間か</summary>
        /// <summary>全身の絵を後ろから写しているか</summary>
        private bool _figureBack;
        /// <summary>全身の絵の上で、部位ではない物を選んでいるところか</summary>
        private bool _figurePick = false;
        /// <summary>この時刻までは、値を動かしている途中として絵を描き続ける</summary>
        private double _figureLive = 0;

        private void TurnFigure()
        {
            _figureBack = !_figureBack;
            ForgetFigure();
            _nextFigure = 0;
            MarkDirty();
        }

        private bool Sizing => EditorApplication.timeSinceStartup < _figureLive || GUIUtility.hotControl != 0 && _selectedBlock != null && (_selectedBlock.StartsWith("scale:") || _selectedBlock.StartsWith("shape:") || _selectedBlock.StartsWith("bone:"));

        /// <summary>見た目が変わって、少し落ち着いたら絵を描き直す。大きさを動かしている間は、待たずに描く</summary>
        private void TickHuman()
        {
            if (_avatar == null || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.timeSinceStartup < _nextFigure || GUIUtility.hotControl != 0 && !Sizing) return;
            var sizing = Sizing;
            _nextFigure = EditorApplication.timeSinceStartup + (sizing ? 0.05 : 0.6);
            var now = RigBoardFigure.Signature(_avatar);
            var settled = sizing || now == _seenSignature || _figure == null;
            _seenSignature = now;
            if (!settled) return;
            if (_figure != null && _figureSignature == now)
            {
                if (_perfLate && !sizing) MeasureLate();
                return;
            }
            _figureSignature = now;
            var start = EditorApplication.timeSinceStartup;
            ForgetFigure();
            _figure = RigBoardFigure.Make(_avatar, (int)(HumanWidth - 20f) * 2, (int)FigureHeight * 2, Ground, _figureBack);
            _figureCost = EditorApplication.timeSinceStartup - start;
            if (sizing)
            {
                _perfLate = true;
                // 重いアバターでもスライダーが引っかからないように、今かかった時間の 2 倍は空ける（読み込みで一度だけ重いこともあるので、上限も決める）
                _nextFigure = EditorApplication.timeSinceStartup + Math.Min(0.25, Math.Max(0.05, _figureCost * 2));
                Repaint();
                return;
            }
            MeasureLate();
        }

        private void MeasureLate()
        {
            _perfLate = false;
            if (_facePreview != null && _facePreview.Alive && _facePreview.Stale)
            {
                // 顔の見本と一覧の絵も、新しい色で作り直す
                CloseFacePreview();
                ClearThumbs();
            }
            if (_perf != null) MeasurePerf(false);
            MarkDirty();
        }

        private Rect FigureRect(Node human)
        {
            var r = NodeRect(human);
            return new Rect(r.x + 10f, r.y + HeaderHeight + 8f, r.width - 20f, FigureHeight);
        }

        private static BodyPart PartsOf(Node n) => n.Blocks.Aggregate(BodyPart.None, (a, b) => a | b.Parts);

        /// <summary>部位の場所。最小化しているときや、絵がないときはノードの脇</summary>
        private Vector2 PartPosition(Node human, BodyPart part, bool fromLeft)
        {
            var r = NodeRect(human);
            if (Layout(human).State == 0 && _figure != null && _figure.Anchors.TryGetValue(part, out var a))
            {
                var f = FigureRect(human);
                return new Vector2(f.x + a.x * f.width, f.y + a.y * f.height);
            }
            return new Vector2(fromLeft ? r.x : r.xMax, r.y + (Layout(human).State == 2 ? MiniHeight * 0.5f : HeaderHeight + 26f));
        }

        private void DrawPartWires()
        {
            var human = Human;
            // 場所を選んでいる間は、絵を隠さない
            if (human == null || _figurePick) return;
            var picked = PickedPart;
            foreach (var wire in _wires.Where(w => w.To == "avatar"))
            {
                var from = _nodes.Find(n => n.Id == wire.From);
                if (from == null) continue;
                var parts = PartsOf(from);
                var selected = _selectedNode == from.Id;
                if (selected && _selectedBlock != null)
                {
                    var block = from.Blocks.Find(b => b.Id == _selectedBlock);
                    if (block != null && block.Parts != BodyPart.None) parts = block.Parts;
                }
                var active = selected;
                if (picked != BodyPart.None)
                {
                    active = (parts & picked) != 0;
                    if (active) parts = picked;
                }
                var start = PortPosition(from, 0, true);
                var left = !OutputsLeft(from);
                // たくさんの部位に効く物は、選ぶまで「全身」の 1 本にまとめる
                if (!active && RigBoardParts.Count(parts) > 4 || parts == BodyPart.None) DrawPartWire(start, PartPosition(human, BodyPart.All, left), left, wire.Color, active);
                else
                    foreach (var p in RigBoardParts.List.Where(p => (parts & p.Part) != 0)) DrawPartWire(start, PartPosition(human, p.Part, left), left, wire.Color, active);
            }
        }

        private void DrawPartWire(Vector2 from, Vector2 to, bool fromLeft, Color color, bool active)
        {
            var a = S(from);
            var b = S(to);
            var dx = new Vector2(Mathf.Max(30f * _zoom, Mathf.Abs(b.x - a.x) * 0.45f) * (fromLeft ? 1f : -1f), 0f);
            color.a = active ? 0.95f : _selectedNode == null ? 0.6f : 0.15f;
            Handles.DrawBezier(a, b, a + dx, b - dx, color, null, active ? 4f : 2f);
            var size = (active ? 9f : 6f) * _zoom;
            Fill(new Rect(b.x - size, b.y - size, size * 2f, size * 2f), color, size);
        }

        private void DrawFigure(Node human)
        {
            var f = S(FigureRect(human));
            Fill(f, Ground, 6f * _zoom);
            if (_figure != null && _figure.Image != null) GUI.DrawTexture(f, _figure.Image, ScaleMode.StretchToFill, false);
        }

        /// <summary>部位の名前と、そこに効いているものの数（線の上に描く）</summary>
        private void DrawPartLabels(Node human)
        {
            if (_figure == null || Layout(human).State != 0 || _figurePick) return;
            var picked = PickedPart;
            var block = _nodes.Find(n => n.Id == _selectedNode)?.Blocks.Find(b => b.Id == _selectedBlock);
            foreach (var (part, label, _) in RigBoardParts.List)
            {
                if (!_figure.Anchors.ContainsKey(part)) continue;
                var on = part == picked || block != null && (block.Parts & part) != 0;
                var r = LabelRect(human, part);
                Fill(S(r), on ? new Color(0.95f, 0.80f, 0.40f, 0.95f) : new Color(0.06f, 0.07f, 0.1f, 0.82f), 9f * _zoom);
                Fill(S(r), on ? Color.white : Muted, 9f * _zoom, 1f);
                Label(r, $"{label} {BlocksAt(part).Count()}", _pill, on ? new Color(0.1f, 0.1f, 0.12f) : TextColor);
            }
            var note = NodeRect(human);
            Label(new Rect(note.x + 18f, note.y + HeaderHeight + 12f, 60f, 18f), "全身", _small, Muted);
            Label(new Rect(note.xMax - 78f, note.y + HeaderHeight + 12f, 60f, 18f), "全身", _right, Muted);
        }

        private Rect LabelRect(Node human, BodyPart part)
        {
            var p = PartPosition(human, part, true);
            return new Rect(p.x - 29f, p.y + 11f, 58f, 19f);
        }

        /// <summary>その部位に効いているブロック（見出しの中が閉じていれば見出しで数える）</summary>
        private IEnumerable<(Node Node, Block Block)> BlocksAt(BodyPart part) =>
            _nodes.SelectMany(n => n.Blocks.Where(b => (b.Parts & part) != 0 && !(b.IsGroup && b.Open)).Select(b => (n, b)));

        private bool ClickFigure(Node human, Vector2 p)
        {
            if (_figure == null || Layout(human).State != 0 || !FigureRect(human).Contains(p)) return false;
            var used = false;
            ClickExtra(human, p, ref used);
            if (used) return true;
            var near = RigBoardParts.List.Where(x => _figure.Anchors.ContainsKey(x.Part))
                .Select(x => (x.Part, Distance: Mathf.Min(Vector2.Distance(p, PartPosition(human, x.Part, true)), Vector2.Distance(p, LabelRect(human, x.Part).center)))).OrderBy(x => x.Distance).FirstOrDefault();
            Select("avatar", near.Part != BodyPart.None && near.Distance < 80f ? "part:" + near.Part : null);
            return true;
        }

        private void DrawHumanPanel()
        {
            var picked = PickedPart;
            EditorGUILayout.LabelField(_avatar.gameObject.name, EditorStyles.boldLabel);
            foreach (var line in Human.Lines) EditorGUILayout.LabelField(line, _panelText);
            EditorGUILayout.LabelField("絵の部位を押すと、そこに効いているものだけが光ります。左右はアバターから見た向きです。", _panelText);
            for (int i = 0; i < RigBoardParts.List.Length; i += 4)
                using (new EditorGUILayout.HorizontalScope())
                    foreach (var (part, label, _) in RigBoardParts.List.Skip(i).Take(4))
                        if (GUILayout.Toggle(part == picked, label, EditorStyles.miniButton, GUILayout.Width((PanelWidth - 60f) / 4f)) != (part == picked)) _deferred += () => Select("avatar", part == picked ? null : "part:" + part);
            if (picked != BodyPart.None)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField(RigBoardParts.Names(picked) + "に効いているもの（押すと開く）", EditorStyles.boldLabel);
                foreach (var node in BlocksAt(picked).GroupBy(x => x.Node))
                {
                    EditorGUILayout.LabelField($"{node.Key.Category}・{node.Key.Title}", _panelText);
                    // 狭い所だけに効く物を先に出す
                    foreach (var (n, block) in node.OrderBy(x => RigBoardParts.Count(x.Block.Parts)))
                        if (GUILayout.Button(block.Title + (block.Parts == BodyPart.All ? "（全身）" : ""), EditorStyles.miniButton)) _deferred += () => OpenBlock(n.Id, block);
                }
            }
            EditorGUILayout.Space();
            if (GUILayout.Button(_figureBack ? "絵を前から見る" : "絵を後ろから見る")) _deferred += TurnFigure;
            if (GUILayout.Button("ヒエラルキーで選ぶ")) Selection.activeGameObject = _avatar.gameObject;
        }

        private void OpenBlock(string node, Block block)
        {
            if (block.IsGroup && !RigBoardState.instance.OpenGroups.Contains(block.Id)) RigBoardState.instance.OpenGroups.Add(block.Id);
            Rebuild();
            var n = _nodes.Find(x => x.Id == node);
            if (n != null) PushDown(n);
            Select(node, block.IsGroup ? null : block.Id);
        }
    }
}
