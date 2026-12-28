using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    // GoGoLoco・FaceEmo・WithPhone・ふにゃ指の専用ノード。メニューのノードへ線でつながる
    public sealed partial class RigBoardWindow
    {
        private static readonly Color GoGoColor = new Color(0.98f, 0.62f, 0.35f);
        private static readonly Color FaceEmoColor = new Color(1f, 0.62f, 0.80f);

        private List<RigBoardGimmick> _gimmicks = new List<RigBoardGimmick>();

        private static Color GimmickColor(RigBoardGimmick g) => g.Gadget != null ? g.Gadget.Color : g.Name == RigBoardGimmick.GoGoLoco ? GoGoColor : FaceEmoColor;
        private static bool IsGimmickNode(Node n) => n.Id.StartsWith("gimmick:");
        private RigBoardGimmick GimmickOf(MenuEntry e) => _gimmicks.Find(g => g.Owns(e));
        private List<MenuEntry> MenusOf(RigBoardGimmick g) => _menu.All().Where(g.Owns).ToList();

        /// <summary>メニューのどこにあるか</summary>
        private string PlaceOf(RigBoardGimmick g)
        {
            if (g.Direct) return "アバターの設定に直接入っています";
            if (g.Object == null) return g.Launcher != null ? "まだアバターに適用していません" : "まだアバターに付いていません";
            if (!g.Uploaded) return "アップロードに含めていません";
            if (g.Fury)
            {
                var item = _fury.Find(g.Owns);
                if (item == null) return "メニューには出ていません";
                return item.Now.Length == 0 ? "メニュー: 外しています" : "メニュー: " + FuryPlace(item);
            }
            var e = MenusOf(g).FirstOrDefault();
            if (e == null) return "メニューには出ていません";
            if (InRemoved(e)) return "メニュー: 外しています";
            return "メニュー: " + (e.Parent == null ? "一番上の階層" : PathOf(e.Parent) + " の中");
        }

        private void BuildGimmickNodes()
        {
            var canEdit = !EditorApplication.isPlayingOrWillChangePlaymode;
            foreach (var g in _gimmicks)
            {
                var gimmick = g;
                var color = GimmickColor(g);
                var dark = Color.Lerp(color, Ground, 0.62f);
                var node = new Node
                {
                    Id = g.NodeId, Category = g.Gadget != null ? g.Gadget.Category : g.Name == RigBoardGimmick.GoGoLoco ? "移動・姿勢" : "表情（FaceEmo）", Title = g.Name, Color = color, Column = 5, Outputs = new[] { "メニュー" },
                };
                node.Lines.Add(PlaceOf(g));
                if (g.Object != null)
                {
                    if (g.Bits > 0 && g.Uploaded) node.Lines.Add($"同期の容量 {g.Bits} / 256");
                    // メニューから外しただけでは、パラメータは残る
                    if (g.Bits > 0 && g.Uploaded && MenusOf(g) is var shown && shown.Count > 0 && shown.All(InRemoved)) node.Lines.Add("メニューから外しても、容量は減りません");
                    if (g.Name == RigBoardGimmick.FaceEmo && RigBoardFaceRig.HolderOf(_avatar) != null) node.Lines.Add("リグボードの表情が、この上に重なります");
                    node.Blocks.Add(new Block { Id = g.NodeId + "/use", Title = "アップロードに含める", Color = dark, On = g.Uploaded, SetOn = canEdit ? on => { gimmick.SetUploaded(on); MarkDirty(); } : (Action<bool>)null });
                }
                else if (canEdit && CanAttach(g)) node.Blocks.Add(new Block { Id = g.NodeId + "/attach", Title = AttachText(g), Color = dark, Press = () => Attach(gimmick, null) });
                if (g.Name == RigBoardGimmick.GoGoLoco && g.Object != null) AddGoGoRows(node, g, dark, canEdit);
                if (g.Gadget != null && g.Object != null) AddGadgetRows(node, g, dark, canEdit);
                if (g.Launcher != null) AddPatternRows(node, g, dark, canEdit);
                foreach (var p in GimmickParts(g).OfType<ModularAvatarParameters>()) AddPartRows(node, p, dark, canEdit);
                var menus = MenusOf(g);
                // メニューが 1 つなら、その中身から並べる（設定のブロックがあるときは、長くなりすぎないように畳んでおく）
                foreach (var e in g.Launcher == null && g.Name == RigBoardGimmick.FaceEmo && menus.Count == 1 && menus[0].Children.Count > 0 ? menus[0].Children : menus) AddGimmickRow(node, e, 0, dark);
                foreach (var i in _fury.Where(g.Owns)) AddFuryRow(node, i, 0, dark);
                _nodes.Add(node);
                if (menus.Any(e => !InRemoved(e)) || _fury.Any(i => g.Owns(i) && i.Now.Length > 0)) _wires.Add(new Wire { From = node.Id, To = "menu", In = 0, Color = color });
            }
        }

        private void AddGimmickRow(Node node, MenuEntry e, int depth, Color color)
        {
            var open = e.Folder && _menuOpen.Contains(e.Id);
            node.Blocks.Add(new Block
            {
                Id = e.Id, Title = e.Label, Tail = e.Folder ? $"{e.Children.Sum(c => c.Count)} 個" : e.Kind, IsGroup = e.Folder, Open = open, Depth = depth, Icon = e.Icon, Color = color,
                Press = () =>
                {
                    Select(node.Id, e.Id);
                    if (!e.Folder) return;
                    if (!_menuOpen.Remove(e.Id)) _menuOpen.Add(e.Id);
                    Rebuild();
                    var grown = _nodes.Find(n => n.Id == node.Id);
                    if (grown != null) PushDown(grown);
                },
            });
            if (!open) return;
            foreach (var c in e.Children) AddGimmickRow(node, c, depth + 1, color);
        }

        private void DrawGimmickPanel(string nodeId)
        {
            var g = _gimmicks.Find(x => x.NodeId == nodeId);
            if (g == null) return;
            var id = _selectedBlock ?? "";
            if (g.Object != null && id.StartsWith(nodeId + "/set:"))
            {
                DrawGoGoSetting(g, id.Substring(nodeId.Length + 5));
                return;
            }
            if (g.Gadget != null && g.Object != null && id.StartsWith(nodeId + "/gad:"))
            {
                DrawGadget(g, id.Substring(nodeId.Length + 5));
                return;
            }
            if (PartOf(id) is Component part)
            {
                DrawPart(part, id);
                return;
            }
            if (g.Launcher != null && id.StartsWith(nodeId + "/pat:"))
            {
                DrawPattern(g, id.Substring(nodeId.Length + 5));
                return;
            }
            if (id.StartsWith("fury:"))
            {
                DrawFuryItem(id);
                return;
            }
            EditorGUILayout.LabelField(g.Name, EditorStyles.boldLabel);
            EditorGUILayout.LabelField(PlaceOf(g), _panelText);
            if (g.Direct) EditorGUILayout.LabelField("後付けの部品ではないので、ここでは設定を変えられません。", _panelText);
            if (g.Gadget != null)
            {
                EditorGUILayout.LabelField(g.Gadget.Note, _panelText);
                if (g.Object != null) DrawGadgetInspector(g, g.Gadget.PartOf(g.Object));
            }
            if (CanAttach(g)) DrawAttach(g);
            if (g.Launcher != null)
            {
                EditorGUILayout.LabelField("ノードのパターンを押すと、中身を変えられます。変えたら「アバターに適用する」を押してください。", _panelText);
                DrawApplyFaceEmo(g);
                if (GUILayout.Button("FaceEmo の設定を選ぶ（詳しい設定）")) Selection.activeGameObject = g.Launcher;
            }
            else if (g.Name == RigBoardGimmick.FaceEmo && g.Object != null)
                EditorGUILayout.LabelField("アバターに FaceEmo の部品はありますが、元の設定がシーンにありません。FaceEmo のメニューの「Restore Menu」で控えから戻すと、ここで変えられます。", _panelText);
            if (g.Object == null) return;
            if (g.Name == RigBoardGimmick.GoGoLoco && Playing)
            {
                EditorGUILayout.Space();
                if (GUILayout.Button(new GUIContent("「メニューで動かす」の今の値を初期値にする", "試して気に入った立ち方などを、GoGoLoco の設定に書き込みます"))) _deferred += () => TakePlayValues(g);
            }
            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            var uploaded = EditorGUILayout.Toggle(new GUIContent("アップロードに含める", "外すと EditorOnly タグを付けます。部品と設定は残ります"), g.Uploaded);
            if (EditorGUI.EndChangeCheck()) _deferred += () => { g.SetUploaded(uploaded); MarkDirty(); };
            foreach (var e in MenusOf(g))
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField($"「{e.Label}」のメニューでの場所", EditorStyles.boldLabel);
                if (e.Fixed)
                {
                    EditorGUILayout.LabelField("動かすには、「メニュー」のノードで「並べ替えを始める」を押してください。", _panelText);
                    if (!_menu.Editing && !_menu.Broken && GUILayout.Button("並べ替えを始める")) _deferred += () => EditMenu(m => m.Begin());
                }
                else DrawMenuPlace(e, g.NodeId);
            }
            foreach (var i in _fury.Where(g.Owns))
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField($"「{FuryLabel(i)}」のメニューでの場所", EditorStyles.boldLabel);
                DrawFuryPlace(i);
            }
            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("ヒエラルキーで選ぶ")) Selection.activeGameObject = g.Object;
                if (GUILayout.Button(new GUIContent("アバターから外す", "取り消しで戻せます"))) _deferred += () => Detach(g);
            }
        }

        private void Tell(string error)
        {
            if (error != null) ShowNotification(new GUIContent(error));
            MarkDirty();
        }

        // ---------------------------------------------------------------------
        // 付け外し
        // ---------------------------------------------------------------------

        private bool CanAttach(RigBoardGimmick g) => g.Object == null && !g.Direct && (g.Gadget != null ? g.Gadget.Prefabs().Count > 0 : g.Name == RigBoardGimmick.GoGoLoco ? RigBoardGoGo.Prefabs().Count > 0 : g.Launcher == null && RigBoardFaceEmo.CanEdit);
        private static string AttachText(RigBoardGimmick g) => g.Name == RigBoardGimmick.FaceEmo ? "FaceEmo を使い始める" : "アバターに付ける";
        private static List<GameObject> PrefabsOf(RigBoardGimmick g) => g.Gadget != null ? g.Gadget.Prefabs() : RigBoardGoGo.Prefabs();

        private void DrawAttach(RigBoardGimmick g)
        {
            if (g.Name == RigBoardGimmick.FaceEmo)
            {
                EditorGUILayout.LabelField("アバターに元からある表情を、FaceEmo のパターンとして取り込みます。「アバターに適用する」を押すまで、アバターは変わりません。", _panelText);
                if (GUILayout.Button(AttachText(g), GUILayout.Height(26f))) _deferred += () => Attach(g, null);
                return;
            }
            foreach (var prefab in PrefabsOf(g))
                if (GUILayout.Button("付ける: " + prefab.name, GUILayout.Height(24f))) _deferred += () => Attach(g, prefab);
        }

        private void Attach(RigBoardGimmick g, GameObject prefab)
        {
            if (g.Name == RigBoardGimmick.FaceEmo)
            {
                Tell(RigBoardFaceEmo.Start(_avatar));
                return;
            }
            var stop = g.Gadget?.Check(_avatar);
            if (stop != null)
            {
                Tell(stop);
                return;
            }
            var made = (GameObject)PrefabUtility.InstantiatePrefab(prefab != null ? prefab : PrefabsOf(g)[0], _avatar.transform);
            Undo.RegisterCreatedObjectUndo(made, $"リグボード: {g.Name} を付ける");
            Tell(g.Gadget?.Finish(g.Gadget.PartOf(made), null));
        }

        private void Detach(RigBoardGimmick g)
        {
            // プレハブの中の部品は消せないので、アップロードから外す
            if (IsInsidePrefab(g.Object))
            {
                g.SetUploaded(false);
                Tell("アバターのプレハブの一部なので、消さずに「アップロードに含めない」にしました");
                return;
            }
            Undo.DestroyObjectImmediate(g.Object);
            Tell(null);
        }

        // ---------------------------------------------------------------------
        // GoGoLoco の設定
        // ---------------------------------------------------------------------

        private void AddGoGoRows(Node node, RigBoardGimmick g, Color color, bool canEdit)
        {
            foreach (var setting in RigBoardGoGo.Settings)
            {
                var s = setting;
                var value = RigBoardGoGo.Get(g.Object, s.Name);
                if (value == null) continue;
                var block = new Block { Id = g.NodeId + "/set:" + s.Name, Title = s.Title, Color = color };
                if (s.Switch)
                {
                    block.On = value != 0f != s.ZeroIsOn;
                    if (canEdit) block.SetOn = on => SetGoGo(g, s, on != s.ZeroIsOn ? 1f : 0f);
                }
                else block.Tail = value == 0f ? "標準" : $"{value:0} 番";
                node.Blocks.Add(block);
            }
        }

        private void SetGoGo(RigBoardGimmick g, RigBoardGoGo.Setting s, float value)
        {
            RigBoardGoGo.Set(g.Object, s.Name, value);
            AskRebuildPlay();
            MarkDirty();
        }

        private void DrawGoGoSetting(RigBoardGimmick g, string name)
        {
            var s = Array.Find(RigBoardGoGo.Settings, x => x.Name == name);
            var value = s == null ? null : RigBoardGoGo.Get(g.Object, name);
            if (value == null) return;
            EditorGUILayout.LabelField("GoGoLoco: " + s.Title, EditorStyles.boldLabel);
            if (s.Tip != null) EditorGUILayout.LabelField(s.Tip, _panelText);
            if (s.Switch)
            {
                EditorGUI.BeginChangeCheck();
                var on = EditorGUILayout.Toggle("オン", value != 0f != s.ZeroIsOn);
                if (EditorGUI.EndChangeCheck()) _deferred += () => SetGoGo(g, s, on != s.ZeroIsOn ? 1f : 0f);
            }
            else
                DrawThumbs(RigBoardGoGo.Choices(g.Object, name).Select(c => ((c.Value == Mathf.RoundToInt(value.Value) ? "✓ " : "") + c.Label, c.Icon, (Action)(() => _deferred += () => SetGoGo(g, s, c.Value)))).ToList());
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("アバターに付けた GoGoLoco の初期値を変えます。GoGoLoco の元のファイルは変わりません。ゲーム内のメニューでは、今までどおり切り替えられます。", _panelText);
            EditorGUILayout.LabelField("VRChat は前に使ったときの値を覚えています。アップロードし直しても変わらないときは、ゲーム内でアバターをリセットしてください。", _panelText);
        }

        private void TakePlayValues(RigBoardGimmick g)
        {
            var count = 0;
            foreach (var s in RigBoardGoGo.Settings)
            {
                var old = RigBoardGoGo.Get(g.Object, s.Name);
                if (old == null || _play.Find(s.Name) == null) continue;
                var now = _play.Get(s.Name);
                if (Mathf.Approximately(now, old.Value)) continue;
                RigBoardGoGo.Set(g.Object, s.Name, now);
                count++;
            }
            if (count > 0) AskRebuildPlay();
            Tell(count > 0 ? $"設定 {count} 個を GoGoLoco に書き込みました" : "今の初期値と同じです");
        }

        // ---------------------------------------------------------------------
        // FaceEmo のパターン
        // ---------------------------------------------------------------------

        private void AddPatternRows(Node node, RigBoardGimmick g, Color color, bool canEdit)
        {
            if (!RigBoardFaceEmo.CanEdit)
            {
                node.Blocks.Add(new Block { Id = g.NodeId + "/open", Title = "FaceEmo の設定を選ぶ", Color = color, Press = () => Selection.activeGameObject = g.Launcher });
                return;
            }
            if (!RigBoardFaceEmo.Applied(g.Launcher) || g.Object == null)
                node.Blocks.Add(new Block { Id = g.NodeId + "/apply", Title = "アバターに適用する", Tail = "未適用", Color = new Color(0.62f, 0.42f, 0.10f), Press = () => { if (canEdit) ApplyFaceEmo(g); } });
            foreach (var pattern in RigBoardFaceEmo.Read(g.Launcher))
            {
                var p = pattern;
                var block = new Block { Id = g.NodeId + "/pat:" + p.Id, Title = (p.Default ? "★ " : "") + p.Name, Tail = p.IsGroup ? null : p.Branches.Count > 0 ? $"表情 {p.Branches.Count}" : null, Depth = p.Depth, Color = color };
                // グループの中身は、グループごと入切する
                if (p.Depth == 0)
                {
                    block.On = p.On;
                    if (canEdit) block.SetOn = on => Tell(RigBoardFaceEmo.SetOn(g.Launcher, p.Id, on));
                }
                node.Blocks.Add(block);
            }
        }

        private void DrawApplyFaceEmo(RigBoardGimmick g)
        {
            if (!RigBoardFaceEmo.CanEdit) return;
            var same = g.Object != null && RigBoardFaceEmo.Applied(g.Launcher);
            if (GUILayout.Button(same ? "アバターに適用済み（もう一度適用）" : "アバターに適用する", GUILayout.Height(26f))) _deferred += () => ApplyFaceEmo(g);
        }

        private void ApplyFaceEmo(RigBoardGimmick g)
        {
            var error = RigBoardFaceEmo.Apply(g.Launcher);
            AskRebuildPlay();
            Tell(error ?? "FaceEmo をアバターに適用しました（シーンを保存してください）");
        }

        private void DrawPattern(RigBoardGimmick g, string id)
        {
            var p = RigBoardFaceEmo.Read(g.Launcher).Find(x => x.Id == id);
            if (p == null) return;
            EditorGUILayout.LabelField((p.IsGroup ? "FaceEmo のグループ: " : "FaceEmo のパターン: ") + p.Name, EditorStyles.boldLabel);
            if (p.Depth == 0)
            {
                EditorGUI.BeginChangeCheck();
                var on = EditorGUILayout.Toggle(new GUIContent("使う", "切っても、中身は FaceEmo に残ります"), p.On);
                if (EditorGUI.EndChangeCheck()) _deferred += () => Tell(RigBoardFaceEmo.SetOn(g.Launcher, id, on));
                if (p.On)
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("上へ")) _deferred += () => Tell(RigBoardFaceEmo.Move(g.Launcher, id, -1));
                        if (GUILayout.Button("下へ")) _deferred += () => Tell(RigBoardFaceEmo.Move(g.Launcher, id, 1));
                    }
            }
            if (!p.IsGroup && p.On)
                using (new EditorGUI.DisabledScope(p.Default))
                    if (GUILayout.Button(p.Default ? "★ 最初に使うパターンです" : "最初に使うパターンにする")) _deferred += () => Tell(RigBoardFaceEmo.SetDefault(g.Launcher, id));
            DrawApplyFaceEmo(g);
            EditorGUILayout.Space();
            if (p.Ours)
            {
                EditorGUILayout.LabelField("リグボードの表情から作ったものです。中身は「表情を作る」のノードで変えます。", _panelText);
                foreach (var b in p.Branches) EditorGUILayout.LabelField(b.When, (b.Clip != null ? b.Clip.name : "なし") + (b.Hidden ? "（出ません）" : ""));
                return;
            }
            if (p.IsGroup) return;
            EditorGUILayout.LabelField("手の形で出る表情（上にあるものほど優先）", EditorStyles.boldLabel);
            if (p.Branches.Count == 0) EditorGUILayout.LabelField("ありません。手の形の割り当ては FaceEmo で足せます。", _panelText);
            for (int i = 0; i < p.Branches.Count; i++)
            {
                var b = p.Branches[i];
                var index = i;
                EditorGUILayout.Space(4f);
                EditorGUILayout.LabelField(b.When + (b.Hidden ? "（上の表情に隠れて出ません）" : ""), _bold);
                EditorGUI.BeginChangeCheck();
                var clip = (AnimationClip)EditorGUILayout.ObjectField(b.Clip, typeof(AnimationClip), false);
                if (EditorGUI.EndChangeCheck()) _deferred += () => Tell(RigBoardFaceEmo.SetClip(g.Launcher, id, index, clip));
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    var blink = GUILayout.Toggle(b.Blink, "まばたき");
                    var talk = GUILayout.Toggle(b.Talk, "口パク");
                    if (EditorGUI.EndChangeCheck()) _deferred += () => Tell(RigBoardFaceEmo.SetTracking(g.Launcher, id, index, blink, talk));
                    GUILayout.FlexibleSpace();
                    using (new EditorGUI.DisabledScope(i == 0))
                        if (GUILayout.Button("上へ", EditorStyles.miniButton)) _deferred += () => Tell(RigBoardFaceEmo.MoveBranch(g.Launcher, id, index, index - 1));
                    using (new EditorGUI.DisabledScope(i == p.Branches.Count - 1))
                        if (GUILayout.Button("下へ", EditorStyles.miniButton)) _deferred += () => Tell(RigBoardFaceEmo.MoveBranch(g.Launcher, id, index, index + 1));
                    if (GUILayout.Button("外す", EditorStyles.miniButton)) _deferred += () => Tell(RigBoardFaceEmo.RemoveBranch(g.Launcher, id, index));
                }
            }
        }

        /// <summary>専用のノードがあるギミックで、値を直接変えてよい部品（FaceEmo の部品は、適用のたびに作り直されるので出さない）</summary>
        private static List<Component> GimmickParts(RigBoardGimmick g)
        {
            var list = new List<Component>();
            if (g == null || g.Object == null || g.Name == RigBoardGimmick.FaceEmo) return list;
            if (g.Gadget != null) list.Add(g.Gadget.PartOf(g.Object));
            list.AddRange(g.Object.GetComponentsInChildren<ModularAvatarParameters>(true).Where(RigBoardTool.Live));
            return list;
        }
    }
}
