using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace RigBoard
{
    /// <summary>
    /// リグボード: アバターの揺れ物・当たり・マテリアルを、ノードと線で見て調整する画面。
    /// 見た目と操作は VRM Motion Streamer のリグボードに合わせている。
    /// このファイルは、ノードの組み立て・配置・描画・マウス操作。右の欄は RigBoardWindow.Panel.cs
    /// </summary>
    public sealed partial class RigBoardWindow : EditorWindow
    {
        private static readonly Color Ground = new Color(0.055f, 0.067f, 0.09f);
        private static readonly Color Card = new Color(0.086f, 0.102f, 0.133f);
        private static readonly Color Edge = new Color(0.165f, 0.192f, 0.25f);
        private static readonly Color TextColor = new Color(0.906f, 0.918f, 0.941f);
        private static readonly Color Muted = new Color(0.592f, 0.627f, 0.698f);
        private static readonly Color Green = new Color(0.36f, 0.86f, 0.52f);
        private static readonly Color BlockOff = new Color(0.27f, 0.30f, 0.36f);

        private const float TopBar = 44f;
        private const float HeaderHeight = 46f;
        private const float MiniHeight = 36f;
        private const float RowHeight = 22f;
        private const float LineHeight = 18f;
        private const float NodeGap = 24f;
        private const float NodeWidth = 280f;
        private const float PanelWidth = 380f;

        private sealed class Block
        {
            public string Id;
            public string Title;
            public string Detail;
            public string Tail;
            public Color Color;
            public Color? Swatch;
            public bool? On;
            public Action<bool> SetOn;
            /// <summary>押したときにすること（なければ、選んで右の欄に出す）</summary>
            public Action Press;
            /// <summary>まとまりの見出し（押すと開閉）</summary>
            public bool IsGroup;
            public bool Open;
            public bool Inside;
            /// <summary>メニューの階層の深さ</summary>
            public int Depth;
            public Texture2D Icon;
            /// <summary>体のどこに効いているか</summary>
            public BodyPart Parts;
            public float Height => Detail != null ? 44f : 24f;
        }

        private sealed class Node
        {
            public string Id;
            public string Category;
            public string Title;
            public Color Color;
            public int Column;
            public string[] Inputs = Array.Empty<string>();
            public string[] Outputs = Array.Empty<string>();
            public readonly List<string> Lines = new List<string>();
            public readonly List<Block> Blocks = new List<Block>();
        }

        private struct Wire
        {
            public string From;
            public string To;
            public int In;
            public Color Color;
        }

        [SerializeField] private VRCAvatarDescriptor _avatar;
        [SerializeField] private Vector2 _pan = new Vector2(24f, TopBar + 16f);
        [SerializeField] private float _zoom = 0.85f;
        [SerializeField] private string _selectedNode;
        [SerializeField] private string _selectedBlock;

        private RigBoardModel _model = new RigBoardModel();
        private List<Node> _nodes = new List<Node>();
        private readonly List<Wire> _wires = new List<Wire>();
        private bool _dirty = true;
        private bool _fit = true;
        private string _drag;
        private bool _panning;
        private double _nextRead;
        private Action _deferred;

        [MenuItem("Tools/リグボード")]
        public static void Open()
        {
            var window = GetWindow<RigBoardWindow>("リグボード");
            window.minSize = new Vector2(720f, 420f);
            window.Show();
        }

        private void OnEnable()
        {
            wantsMouseMove = false;
            Undo.undoRedoPerformed += MarkDirty;
            EditorApplication.hierarchyChanged += MarkDirty;
            SceneView.duringSceneGui += DrawInScene;
            EnableMotion();
            EnableFace();
            EnableHuman();
            EnablePerf();
            MarkDirty();
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= MarkDirty;
            EditorApplication.hierarchyChanged -= MarkDirty;
            SceneView.duringSceneGui -= DrawInScene;
            DisableMotion();
            DisableFace();
            DisableHuman();
            StopPlay();
            ResetExtra();
            RigBoardState.instance.SaveNow();
        }

        // 追加の機能の差し込み口。中身がなければ、呼び出しごと消える
        partial void BuildExtraNodes();
        partial void ResetExtra();
        partial void DrawExtraMarks(Node human);
        partial void ClickExtra(Node human, Vector2 p, ref bool used);
        partial void DrawExtraPanel(string node, ref bool drawn);

        // コードの展開（RigBoardWindow.Code.cs）。無料版には、そのファイルを入れない
        partial void ForgetCode();
        partial void HoldSelection(string node, string block, ref bool held);
        partial void ClickCodeButton(Node n, Rect r, Vector2 p, ref bool used);
        partial void DrawCodeButton(Node n, Rect r);
        partial void DrawCodeHint();
        partial void DrawCodePanel(Node node, ref bool drawn);

        /// <summary>選ぶ。コードを書き換えている間は移らず、false</summary>
        private bool TrySelect(string node, string block)
        {
            var held = false;
            HoldSelection(node, block, ref held);
            if (!held) Select(node, block);
            return !held;
        }

        private void MarkDirty()
        {
            _dirty = true;
            Repaint();
        }

        /// <summary>インスペクターで直接変えた値も、1 秒ほどで画面に出す</summary>
        private void OnInspectorUpdate()
        {
            if (EditorApplication.timeSinceStartup < _nextRead) return;
            _nextRead = EditorApplication.timeSinceStartup + 1.0;
            MarkDirty();
        }

        private void SetAvatar(VRCAvatarDescriptor avatar)
        {
            StopPosing();
            StopPlay();
            ResetExtra();
            _figurePick = false;
            _avatar = avatar;
            _selectedNode = _selectedBlock = null;
            ForgetCode();
            ForgetFigure();
            ForgetPerf();
            _fit = true;
            MarkDirty();
        }

        private void OnGUI()
        {
            EnsureStyles();
            // 中身の組み直しは Layout のときだけ（途中で部品の数が変わると IMGUI の並びが合わなくなる）
            if (Event.current.type == EventType.Layout)
            {
                var action = _deferred;
                _deferred = null;
                if (action != null && _dirty) Rebuild(); // 古い読み取り結果のまま動かさない
                action?.Invoke();
                if (_dirty || action != null) Rebuild();
                _panelOpen = _avatar != null && (_selectedNode != null || _showPresets);
            }
            var panel = _panelOpen ? new Rect(position.width - PanelWidth - 8f, TopBar + 8f, PanelWidth, position.height - TopBar - 16f) : Rect.zero;
            HandleInput(panel);
            HandleLinkKeys();
            if (Event.current.type == EventType.Repaint) DrawBoard();
            DrawTopBar();
            if (_avatar == null)
                GUI.Label(new Rect(0f, TopBar, position.width, position.height - TopBar), "シーンに VRChat アバターがありません。\nアバターのいるシーンを開くか、上の欄で選んでください。", _center);
            if (_panelOpen) DrawPanel(panel);
        }

        // =====================================================================
        // ノードの組み立て
        // =====================================================================

        private static Color CategoryColor(string category)
        {
            switch (category)
            {
                case "髪": return new Color(0.62f, 0.27f, 0.45f);
                case "耳": return new Color(0.60f, 0.36f, 0.25f);
                case "尻尾": return new Color(0.72f, 0.34f, 0.52f);
                case "体": return new Color(0.70f, 0.30f, 0.28f);
                case "服": return new Color(0.44f, 0.33f, 0.66f);
                case "小物": return new Color(0.62f, 0.45f, 0.12f);
                default: return new Color(0.30f, 0.38f, 0.55f);
            }
        }

        private static string Range(IEnumerable<float> values)
        {
            var list = values.ToList();
            float min = list.Min(), max = list.Max();
            return Mathf.Approximately(min, max) ? min.ToString("0.##") : $"{min:0.##}〜{max:0.##}";
        }

        private void Rebuild()
        {
            _dirty = false;
            if (_avatar == null)
                _avatar = FindObjectsByType<VRCAvatarDescriptor>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID)
                    .OrderByDescending(a => a.gameObject.activeInHierarchy).FirstOrDefault();
            _model = RigBoardModel.Read(_avatar);
            _nodes = new List<Node>();
            _wires.Clear();
            _links.Clear();
            if (_avatar == null) return;
            _parts = new RigBoardParts(_avatar);
            var open = RigBoardState.instance.OpenGroups;
            var canEdit = !EditorApplication.isPlayingOrWillChangePlaymode;

            var avatar = new Node { Id = "avatar", Category = "ヒューマノイド", Title = _avatar.gameObject.name, Color = new Color(0.79f, 0.82f, 0.89f), Column = 2 };
            avatar.Lines.Add($"揺れ物 {_model.Springs.Sum(g => g.Bones.Count)} 個・当たり {_model.Colliders.Count} 個");
            avatar.Lines.Add($"マテリアル {_model.Materials.Count} 個・メッシュ {_model.Renderers.Count} 個");
            _nodes.Add(avatar);

            if (_model.Colliders.Count > 0)
            {
                var node = new Node { Id = "colliders", Category = "当たり", Title = "PhysBone コライダー", Color = new Color(1f, 0.45f, 0.42f), Column = 0, Outputs = new[] { "当たり" } };
                foreach (var c in _model.Colliders)
                    node.Blocks.Add(new Block { Id = "col:" + c.GetInstanceID(), Title = c.gameObject.name, Tail = $"半径 {c.radius:0.###}", Color = new Color(0.55f, 0.24f, 0.22f), Parts = _parts.Of(c.rootTransform != null ? c.rootTransform : c.transform) });
                _nodes.Add(node);
            }

            foreach (var category in RigBoardModel.Categories)
            {
                var groups = _model.Springs.Where(g => g.Category == category).ToList();
                if (groups.Count == 0) continue;
                var color = CategoryColor(category);
                var light = Color.Lerp(color, Color.white, 0.45f);
                var node = new Node { Id = "spring:" + category, Category = "揺れ物", Title = category, Color = light, Column = category == "その他" ? 0 : 1, Inputs = new[] { "当たり" }, Outputs = new[] { "揺れ物" } };
                foreach (var g in groups)
                {
                    var group = g;
                    node.Blocks.Add(new Block
                    {
                        Id = "pb:" + g.Key,
                        Title = g.Bones.Count > 1 ? $"{g.Name}  ×{g.Bones.Count}" : g.Name,
                        Detail = $"戻る力 {Range(g.Bones.Select(b => b.pull))}・弾み {Range(g.Bones.Select(b => b.spring))}・重力 {Range(g.Bones.Select(b => b.gravity))}",
                        Color = color,
                        Parts = g.Bones.Aggregate(BodyPart.None, (a, b) => a | _parts.Of(RigBoardModel.RootOf(b))),
                        On = g.Bones.Any(b => b.enabled),
                        SetOn = canEdit ? on => SetEnabled(group, on) : (Action<bool>)null,
                    });
                }
                _nodes.Add(node);
                _wires.Add(new Wire { From = node.Id, To = "avatar", In = 0, Color = light });
                // 当たりの線は、その揺れ物がどれかのコライダーを実際に使っているときだけ出す
                if (_model.Colliders.Count > 0 && groups.Any(g => g.Bones.Any(b => b.colliders != null && b.colliders.Any(c => c != null))))
                    _wires.Add(new Wire { From = "colliders", To = node.Id, In = 0, Color = new Color(1f, 0.45f, 0.42f) });
            }

            if (_model.Renderers.Count > 0)
            {
                var green = new Color(0.45f, 0.88f, 0.62f);
                var node = new Node { Id = "materials", Category = "マテリアル・テクスチャ", Title = "メッシュごとの見た目", Color = green, Column = 3, Outputs = new[] { "見た目" } };
                // 小物のギミックなど、lilToon の色調補正を持たないメッシュは、ここでは変えられないので数だけ出す
                var editable = _model.Renderers.Where(r => r.sharedMaterials.Any(m => m != null && m.HasProperty("_MainTexHSVG"))).ToList();
                if (editable.Count < _model.Renderers.Count) node.Lines.Add($"ほか {_model.Renderers.Count - editable.Count} 個は lilToon 以外なので省略");
                foreach (var r in editable)
                {
                    var key = "mesh:" + r.gameObject.name;
                    var mats = r.sharedMaterials.Where(m => m != null).Distinct().ToList();
                    var isOpen = open.Contains(key);
                    node.Blocks.Add(new Block { Id = key, Title = r.gameObject.name, Tail = $"{mats.Count} 個", IsGroup = true, Open = isOpen, Color = new Color(0.16f, 0.40f, 0.46f), Parts = _parts.Of(r) });
                    if (!isOpen) continue;
                    foreach (var m in mats)
                        node.Blocks.Add(new Block
                        {
                            Id = "mat:" + m.GetInstanceID(), Title = m.name, Inside = true,
                            Tail = RigBoardMaterials.OriginalOf(m) != null ? "複製" : null,
                            Swatch = m.HasProperty("_Color") ? m.GetColor("_Color") : (Color?)null,
                            Color = new Color(0.14f, 0.32f, 0.37f), Parts = _parts.Of(r),
                        });
                }
                _nodes.Add(node);
                _wires.Add(new Wire { From = node.Id, To = "avatar", In = 3, Color = green });
            }

            BuildExtraNodes();
            BuildBodyNodes();
            BuildMotionNode();
            BuildFaceNode();
            BuildWearNode();
            BuildPerfNode();
            BuildMenuNode();
            BuildToolNodes();
            BuildDeskNode();
            BuildPlayNode();

            if (_nodes.All(n => n.Id != _selectedNode))
            {
                _selectedNode = _selectedBlock = null;
                ForgetCode();
            }
            PlaceNew();
            // 表情や服が増えて伸びたノードは、下のノードをよける
            foreach (var n in _nodes.OrderBy(n => Layout(n).Y).ToList())
            {
                var height = NodeRect(n).height;
                if (height > Layout(n).Height + 0.5f) PushDown(n);
                Layout(n).Height = height;
            }
            if (_fit && position.width > 100f)
            {
                _fit = false;
                FitView();
            }
        }

        private static void SetEnabled(SpringGroup group, bool on)
        {
            var so = new SerializedObject(group.Bones.ToArray<UnityEngine.Object>());
            so.FindProperty("m_Enabled").boolValue = on;
            so.ApplyModifiedProperties();
        }

        // =====================================================================
        // 配置
        // =====================================================================

        private string LayoutKey(Node n) => (_avatar != null ? _avatar.gameObject.name : "") + "|2|" + n.Id;

        private float WidthOf(Node n) => n.Id == "avatar" ? HumanWidth : n.Id == "play" && Playing ? PlayWidth : NodeWidth;
        private static float ColumnX(int column) => column * (NodeWidth + 90f) + (column > 2 ? HumanWidth - NodeWidth : 0f);
        private bool OutputsLeft(Node n) => n.Outputs.Length > 0 && Human != null && n.Id != "colliders" && n.Id != "menu" && !IsGimmickNode(n) && Layout(n).X + NodeWidth * 0.5f > Layout(Human).X + HumanWidth * 0.5f;
        /// <summary>入口・出口の行の数（どちらも左に出るときは縦に並べる）</summary>
        private int PortRows(Node n) => OutputsLeft(n) ? n.Inputs.Length + n.Outputs.Length : Mathf.Max(n.Inputs.Length, n.Outputs.Length);

        private NodeLayout Layout(Node n)
        {
            var key = LayoutKey(n);
            var list = RigBoardState.instance.Layouts;
            var layout = list.Find(l => l.Id == key);
            if (layout == null) list.Add(layout = new NodeLayout { Id = key });
            return layout;
        }

        private Rect NodeRect(Node n)
        {
            var l = Layout(n);
            if (l.State == 2) return new Rect(l.X, l.Y, WidthOf(n), MiniHeight);
            if (n.Id == "avatar") return new Rect(l.X, l.Y, HumanWidth, HeaderHeight + (l.State == 0 ? FigureHeight + n.Lines.Count * LineHeight + 24f : 40f));
            if (n.Id == "play" && Playing && l.State == 0) return new Rect(l.X, l.Y, PlayWidth, HeaderHeight + PlayHeight + 20f);
            var h = HeaderHeight + 8f + PortRows(n) * RowHeight + 8f;
            if (l.State == 0) h += n.Lines.Count * LineHeight + n.Blocks.Sum(b => b.Height + 3f) + 8f;
            return new Rect(l.X, l.Y, WidthOf(n), h);
        }

        private void PlaceNew()
        {
            var known = RigBoardState.instance.Layouts;
            var missing = _nodes.Where(n => !known.Exists(l => l.Id == LayoutKey(n))).ToList();
            if (missing.Count == 0) return;
            if (missing.Count == _nodes.Count)
            {
                Arrange();
                return;
            }
            // 後から出たノードは、同じ列の一番下に置く
            foreach (var n in missing.ToList())
            {
                var x = ColumnX(n.Column);
                var bottom = _nodes.Where(o => !missing.Contains(o)).Select(NodeRect).Where(r => r.xMax > x && r.x < x + WidthOf(n)).Select(r => r.yMax + NodeGap).DefaultIfEmpty(0f).Max();
                var l = Layout(n);
                l.X = x;
                l.Y = bottom;
                missing.Remove(n);
            }
        }

        private void Arrange()
        {
            for (int c = 0; c < 8; c++)
            {
                var y = 0f;
                // 表情と条件は、操作と並ぶように列の一番上に置く（線が短くなる）。受付は左上
                foreach (var n in _nodes.Where(n => n.Column == c).OrderBy(n => IsLinkNode(n) || n.Id == DeskId ? 0 : 1))
                {
                    var l = Layout(n);
                    l.X = ColumnX(c);
                    l.Y = y;
                    y += NodeRect(n).height + NodeGap;
                }
            }
        }

        private void FitView()
        {
            if (_nodes.Count == 0) return;
            var rects = _nodes.Select(NodeRect).ToList();
            var min = new Vector2(rects.Min(r => r.xMin), rects.Min(r => r.yMin));
            var max = new Vector2(rects.Max(r => r.xMax), rects.Max(r => r.yMax));
            var width = position.width - 40f - (_selectedNode != null || _showPresets ? PanelWidth + 16f : 0f);
            _zoom = Mathf.Clamp(Mathf.Min(width / (max.x - min.x), (position.height - TopBar - 40f) / (max.y - min.y)), 0.35f, 1f);
            _pan = new Vector2(20f, TopBar + 20f) - min * _zoom;
        }

        /// <summary>伸びたノードに重なった、下のノードを押し下げる</summary>
        private void PushDown(Node anchor)
        {
            var queue = new Queue<Node>();
            queue.Enqueue(anchor);
            for (int guard = 0; queue.Count > 0 && guard < 300; guard++)
            {
                var a = queue.Dequeue();
                var ra = NodeRect(a);
                foreach (var other in _nodes)
                {
                    if (other == a || other == anchor) continue;
                    var ro = NodeRect(other);
                    if (ro.y < ra.y || !ra.Overlaps(ro)) continue;
                    Layout(other).Y = ra.yMax + NodeGap;
                    queue.Enqueue(other);
                }
            }
        }

        // =====================================================================
        // マウス操作
        // =====================================================================

        private static Rect SizeButton(Rect r) => new Rect(r.xMax - 30f, r.y + 8f, 22f, 20f);

        private IEnumerable<(Block Block, Rect Row, Rect Switch)> BlockRects(Node n)
        {
            var r = NodeRect(n);
            var y = r.y + HeaderHeight + 12f + PortRows(n) * RowHeight + n.Lines.Count * LineHeight;
            foreach (var b in n.Blocks)
            {
                var inset = (b.Inside ? 12f : 0f) + Mathf.Min(b.Depth, 8) * 12f;
                var row = new Rect(r.x + 10f + inset, y, r.width - 20f - inset, b.Height);
                yield return (b, row, new Rect(row.xMax - 48f, row.y + 4f, 42f, 18f));
                y += b.Height + 3f;
            }
        }

        private void HandleInput(Rect panel)
        {
            var e = Event.current;
            var blocked = e.mousePosition.y < TopBar || panel.Contains(e.mousePosition);
            var p = (e.mousePosition - _pan) / _zoom;
            switch (e.type)
            {
                case EventType.ScrollWheel when !blocked && ScrollPlay(p, e.delta.y):
                    e.Use();
                    break;
                case EventType.ScrollWheel when !blocked:
                    _zoom = Mathf.Clamp(_zoom * Mathf.Pow(0.96f, e.delta.y), 0.35f, 1.6f);
                    _pan = e.mousePosition - p * _zoom; // マウスの下の点を動かさない
                    e.Use();
                    break;
                case EventType.MouseDown when !blocked:
                    GUI.FocusControl(null);
                    _linkFrom = _menuDrag = _deskDrag = null;
                    if (e.button == 0 && !StartLink(p) && !StartMenuDrag(p) && !StartDeskDrag(p) && !PressPlay(p)) Click(p);
                    if (_linkFrom == null && _drag == null && (e.button != 0 || !_nodes.Any(n => NodeRect(n).Contains(p)))) _panning = true;
                    e.Use();
                    break;
                case EventType.MouseDrag when _linkFrom != null:
                    _linkMouse = p;
                    Repaint();
                    e.Use();
                    break;
                case EventType.MouseDrag when DragPlay(p, e.delta):
                    e.Use();
                    break;
                case EventType.MouseDrag when _menuDrag != null:
                    MoveMenuDrag(p);
                    e.Use();
                    break;
                case EventType.MouseDrag when _deskDrag != null:
                    MoveDeskDrag(p);
                    e.Use();
                    break;
                case EventType.MouseDrag when _drag != null:
                    var node = _nodes.Find(n => n.Id == _drag);
                    if (node != null)
                    {
                        Layout(node).X += e.delta.x / _zoom;
                        Layout(node).Y += e.delta.y / _zoom;
                    }
                    e.Use();
                    break;
                case EventType.MouseDrag when _panning:
                    _pan += e.delta;
                    e.Use();
                    break;
            }
            if (e.rawType == EventType.MouseUp && _linkFrom != null) EndLink(p, blocked);
            if (e.rawType == EventType.MouseUp && _menuDrag != null) EndMenuDrag(blocked);
            if (e.rawType == EventType.MouseUp && _deskDrag != null) EndDeskDrag(blocked);
            if (e.rawType == EventType.MouseUp) ReleasePlay();
            // 窓の外で離しても、つかんだままにならないように
            if (e.rawType == EventType.MouseUp && (_drag != null || _panning))
            {
                _drag = null;
                _panning = false;
                RigBoardState.instance.SaveNow();
            }
        }

        /// <summary>ノードの座標での 1 クリック（動作確認からも呼ぶ）</summary>
        private void Click(Vector2 p)
        {
            for (int i = _nodes.Count - 1; i >= 0; i--)
            {
                var n = _nodes[i];
                var rect = NodeRect(n);
                if (!rect.Contains(p)) continue;
                if (SizeButton(rect).Contains(p))
                {
                    Layout(n).State = (Layout(n).State + 1) % 3;
                    PushDown(n);
                    return;
                }
                var used = false;
                ClickCodeButton(n, rect, p, ref used);
                if (used) return;
                if (n.Id == "avatar" && ClickFigure(n, p)) return;
                if (Layout(n).State == 0)
                    foreach (var (block, row, sw) in BlockRects(n))
                    {
                        if (!row.Contains(p)) continue;
                        if (block.SetOn != null && sw.Contains(p))
                        {
                            _deferred += () => block.SetOn(!block.On.Value);
                            return;
                        }
                        if (block.Press != null)
                        {
                            _deferred += block.Press;
                            return;
                        }
                        if (block.IsGroup)
                        {
                            var open = RigBoardState.instance.OpenGroups;
                            if (!open.Remove(block.Id)) open.Add(block.Id);
                            _deferred += () =>
                            {
                                Rebuild();
                                var grown = _nodes.Find(x => x.Id == n.Id);
                                if (grown != null) PushDown(grown);
                            };
                            return;
                        }
                        TrySelect(n.Id, block.Id);
                        return;
                    }
                if (_selectedNode != n.Id) TrySelect(n.Id, null);
                if (p.y < rect.y + (Layout(n).State == 2 ? MiniHeight : HeaderHeight)) _drag = n.Id;
                return;
            }
            if (!ClickLink(p)) TrySelect(null, null);
        }

        private void Select(string node, string block)
        {
            _showPresets = false;
            _selectedNode = node;
            _selectedBlock = block;
            _single = 0;
            _panelScroll = Vector2.zero;
            Repaint();
            SceneView.RepaintAll();
        }

        // =====================================================================
        // 描画（ノードの座標を画面の座標に直して描く）
        // =====================================================================

        private Rect S(Rect r) => new Rect(_pan.x + r.x * _zoom, _pan.y + r.y * _zoom, r.width * _zoom, r.height * _zoom);
        private Vector2 S(Vector2 p) => _pan + p * _zoom;

        private static void Fill(Rect r, Color color, float radius = 0f, float border = 0f) =>
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, color, border, radius);

        private void Label(Rect r, string text, GUIStyle style, Color color)
        {
            // 縮めたときも文字が枠に合うように、大きさを毎回合わせる
            var size = style.fontSize;
            style.fontSize = Mathf.Max(5, Mathf.RoundToInt(size * _zoom));
            style.normal.textColor = color;
            GUI.Label(S(r), text, style);
            style.fontSize = size;
        }

        private void DrawBoard()
        {
            Fill(new Rect(0f, 0f, position.width, position.height), Ground);
            var step = 32f * _zoom;
            var grid = new Color(1f, 1f, 1f, 0.035f);
            for (var x = Mathf.Repeat(_pan.x, step); x < position.width; x += step) Fill(new Rect(x, 0f, 1f, position.height), grid);
            for (var y = Mathf.Repeat(_pan.y, step); y < position.height; y += step) Fill(new Rect(0f, y, position.width, 1f), grid);
            foreach (var w in _wires.Where(w => w.To != "avatar")) DrawWire(w);
            DrawLinks();
            // 部位への線は、全身の絵の上・ほかのノードの下に描く
            var human = Human;
            if (human != null) DrawNode(human);
            DrawPartWires();
            if (human != null) DrawPartLabels(human);
            if (human != null) DrawExtraMarks(human);
            foreach (var n in _nodes.Where(n => n != human)) DrawNode(n);
            DrawPendingLink();
            DrawMenuDrag();
            DrawDeskDrag();
        }

        private Vector2 PortPosition(Node n, int index, bool output)
        {
            var r = NodeRect(n);
            var left = output && OutputsLeft(n);
            var y = Layout(n).State == 2 ? r.y + MiniHeight * 0.5f : r.y + HeaderHeight + 8f + (index + (left ? n.Inputs.Length : 0) + 0.5f) * RowHeight;
            return new Vector2(output && !left ? r.xMax : r.x, y);
        }

        private void DrawWire(Wire w)
        {
            var from = _nodes.Find(n => n.Id == w.From);
            var to = _nodes.Find(n => n.Id == w.To);
            if (from == null || to == null) return;
            var a = S(PortPosition(from, 0, true));
            var b = S(PortPosition(to, w.In, false));
            var dx = new Vector2(Mathf.Max(30f * _zoom, Mathf.Abs(b.x - a.x) * 0.5f), 0f);
            var active = _selectedNode == w.From || _selectedNode == w.To;
            var color = w.Color;
            color.a = _selectedNode == null || active ? 0.9f : 0.35f;
            Handles.DrawBezier(a, b, a + dx, b - dx, color, null, active ? 4f : 2.5f);
            // 入口の手前の矢じり（向きが分かるように）
            var tip = b - new Vector2(8f * _zoom, 0f);
            var s = 7f * _zoom;
            Handles.color = color;
            Handles.DrawAAConvexPolygon(tip, tip + new Vector2(-s, -s * 0.7f), tip + new Vector2(-s, s * 0.7f));
            Handles.color = Color.white;
        }

        private void DrawNode(Node n)
        {
            var r = NodeRect(n);
            var state = Layout(n).State;
            var selected = n.Id == _selectedNode;
            var radius = 10f * _zoom;
            Fill(S(new Rect(r.x + 3f, r.y + 5f, r.width, r.height)), new Color(0f, 0f, 0f, 0.35f), radius);
            Fill(S(r), Card, radius);
            Fill(S(r), selected ? TextColor : Edge, radius, selected ? 2f : 1f);
            if (state == 2)
            {
                Label(new Rect(r.x + 14f, r.y + 8f, r.width - 82f, 20f), $"{n.Category}・{n.Title}", _title, TextColor);
            }
            else
            {
                Label(new Rect(r.x + 14f, r.y + 5f, r.width - 82f, 16f), n.Category, _small, n.Color);
                Label(new Rect(r.x + 14f, r.y + 21f, r.width - 82f, 22f), n.Title, _title, TextColor);
                Fill(S(new Rect(r.x, r.y + HeaderHeight, r.width, 1f)), Edge);
            }
            var size = SizeButton(r);
            Fill(S(size), Edge, 5f * _zoom);
            Label(size, state == 2 ? "□" : "－", _pill, TextColor);
            DrawCodeButton(n, r);

            for (int i = 0; i < n.Inputs.Length; i++)
            {
                var p = PortPosition(n, i, false);
                DrawPort(p, n.Color);
                if (state != 2) Label(new Rect(r.x + 14f, p.y - 10f, r.width * 0.5f, 20f), n.Inputs[i], _text, TextColor);
            }
            for (int i = 0; i < n.Outputs.Length; i++)
            {
                var p = PortPosition(n, i, true);
                DrawPort(p, n.Color);
                if (state != 2) Label(new Rect(OutputsLeft(n) ? r.x + 14f : r.center.x, p.y - 10f, r.width * 0.5f - 14f, 20f), n.Outputs[i], OutputsLeft(n) ? _text : _right, TextColor);
            }
            if (state != 0)
            {
                DrawLinkPorts(n);
                return;
            }
            var y = r.y + HeaderHeight + 8f + PortRows(n) * RowHeight;
            if (n.Id == "avatar")
            {
                DrawFigure(n);
                y += FigureHeight + 6f;
            }
            if (n.Id == "play" && Playing) DrawPlay(n);
            foreach (var line in n.Lines)
            {
                Label(new Rect(r.x + 14f, y, r.width - 28f, LineHeight), line, _text, Muted);
                y += LineHeight;
            }
            foreach (var (block, row, sw) in BlockRects(n)) DrawBlock(block, row, sw);
            DrawLinkPorts(n);
        }

        private void DrawPort(Vector2 p, Color color)
        {
            Fill(S(new Rect(p.x - 7f, p.y - 7f, 14f, 14f)), Ground, 7f * _zoom);
            Fill(S(new Rect(p.x - 5f, p.y - 5f, 10f, 10f)), color, 5f * _zoom);
        }

        private void DrawBlock(Block b, Rect row, Rect sw)
        {
            var live = b.On != false;
            Fill(S(row), live ? b.Color : BlockOff, 4f * _zoom);
            // Scratch 風の、上のへこみ
            if (b.Detail != null) Fill(S(new Rect(row.x + 10f, row.y, 14f, 3f)), Card);
            if (b.Id == _selectedBlock) Fill(S(new Rect(row.x - 2f, row.y - 2f, row.width + 4f, row.height + 4f)), new Color(1f, 1f, 1f, 0.9f), 5f * _zoom, 2f);
            var x = row.x + 10f;
            if (b.Swatch.HasValue)
            {
                var c = b.Swatch.Value;
                Fill(S(new Rect(x, row.y + 6f, 12f, 12f)), new Color(c.r, c.g, c.b, 1f), 2f);
                x += 18f;
            }
            if (b.Icon != null)
            {
                GUI.DrawTexture(S(new Rect(x - 4f, row.y + 3f, 18f, 18f)), b.Icon, ScaleMode.ScaleToFit, true);
                x += 18f;
            }
            var right = row.xMax - 8f;
            if (b.On.HasValue)
            {
                var fill = b.On.Value ? new Color(0.14f, 0.34f, 0.21f) : new Color(0.15f, 0.17f, 0.21f);
                Fill(S(sw), fill, 9f * _zoom);
                if (b.SetOn != null) Fill(S(sw), b.On.Value ? Green : Muted, 9f * _zoom, 1f);
                Label(sw, b.On.Value ? "オン" : "オフ", _pill, b.On.Value ? Color.Lerp(Green, Color.white, 0.6f) : Muted);
                right = sw.x - 4f;
            }
            else if (b.Tail != null)
            {
                Label(new Rect(right - 80f, row.y + 2f, 80f, 20f), b.Tail, _right, new Color(1f, 1f, 1f, 0.7f));
                right -= 84f;
            }
            Label(new Rect(x, row.y + 2f, right - x, 20f), (b.IsGroup ? b.Open ? "▼ " : "▶ " : "") + b.Title, _bold, live ? Color.white : Muted);
            if (b.Detail != null) Label(new Rect(row.x + 10f, row.y + 22f, row.width - 16f, 18f), b.Detail, _small, new Color(1f, 1f, 1f, live ? 0.82f : 0.5f));
            // 部位を選んでいる間は、そこに効かない物を暗くする
            if (PickedPart != BodyPart.None && (b.Parts & PickedPart) == 0) Fill(S(row), new Color(Card.r, Card.g, Card.b, 0.72f), 4f * _zoom);
        }

        private void DrawTopBar()
        {
            Fill(new Rect(0f, 0f, position.width, TopBar), new Color(0.075f, 0.09f, 0.12f));
            _title.normal.textColor = TextColor;
            GUI.Label(new Rect(14f, 10f, 100f, 24f), "リグボード", _title);
            EditorGUI.BeginChangeCheck();
            var next = (VRCAvatarDescriptor)EditorGUI.ObjectField(new Rect(112f, 13f, 240f, 18f), _avatar, typeof(VRCAvatarDescriptor), true);
            if (EditorGUI.EndChangeCheck())
            {
                // プロジェクトのプレハブは元のデータなので、ここでは開かない
                if (next != null && EditorUtility.IsPersistent(next)) ShowNotification(new GUIContent("シーンに置いたアバターを選んでください"));
                else _deferred += () => SetAvatar(next);
            }
            if (GUI.Button(new Rect(362f, 11f, 100f, 22f), "自動で並べる"))
                _deferred += () =>
                {
                    Arrange();
                    FitView();
                    RigBoardState.instance.SaveNow();
                };
            if (GUI.Button(new Rect(468f, 11f, 100f, 22f), "全体を表示")) _deferred += FitView;
            if (GUI.Button(new Rect(574f, 11f, 100f, 22f), "プリセット")) _deferred += TogglePresets;
            if (EditorApplication.isPlaying) GUI.Label(new Rect(686f, 11f, 300f, 22f), "再生中は見るだけです", _warn);
        }
    }
}
