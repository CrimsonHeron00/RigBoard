using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace RigBoard
{
    // エクスプレッションメニューのノード。項目をつかんで並べ替え、サブメニューへ出し入れする
    public sealed partial class RigBoardWindow
    {
        private static readonly Color ExpressionColor = new Color(0.55f, 0.72f, 1f);
        private const string RemovedRow = "menu-removed";

        private RigBoardMenu _menu = new RigBoardMenu();
        [SerializeField] private List<string> _menuOpen = new List<string>();
        /// <summary>つかんでいる項目</summary>
        private string _menuDrag;
        private Vector2 _menuFrom, _menuMouse;
        private bool _menuMoved;

        private void BuildMenuNode()
        {
            _menu = RigBoardMenu.Read(_avatar);
            if (!RigBoardMenu.Supported) return;
            _gimmicks = RigBoardGimmick.Read(_avatar);
            _fury = RigBoardFury.Items(_avatar);
            BuildGimmickNodes();
            var canEdit = !EditorApplication.isPlayingOrWillChangePlaymode;
            var node = new Node { Id = "menu", Category = "メニュー", Title = "エクスプレッションメニュー", Color = ExpressionColor, Column = 6, Outputs = new[] { "ためす" } };
            if (_gimmicks.Any(g => g.Object != null)) node.Inputs = new[] { "後付け" };
            var add = Color.Lerp(ExpressionColor, Ground, 0.7f);
            void Button(string id, string title, Action press) => node.Blocks.Add(new Block { Id = id, Title = title, Color = add, Press = canEdit ? press : null });

            if (_menu.Broken) node.Lines.Add("並べ替えたメニューが消されています");
            else if (!_menu.Editing) node.Lines.Add("今のメニュー（見るだけ）");
            else node.Lines.Add("つかんで、並べ替え・サブメニューへ移動");
            var count = _menu.Root.Sum(e => e.Count);
            if (count > VRCExpressionsMenu.MAX_CONTROLS) node.Lines.Add($"{count} 個あるので、8 個目からは「More」の中");
            if (_menu.Lost.Count > 0) node.Lines.Add($"まだ入っていない後付けのメニュー {_menu.Lost.Count} 個");
            if (_menu.Detached.Count > 0) node.Lines.Add($"作り直されて、置き場所から外れた物 {_menu.Detached.Count} 個");
            if (RigBoardFury.HasSockets(_avatar)) node.Lines.Add("VRCFury の SPS の項目は、ここには出ません");

            if (_menu.Broken) Button("menu-end", "元のメニューに戻す", EndMenu);
            else if (!_menu.Editing) Button("menu-begin", "並べ替えを始める", () => EditMenu(m => m.Begin()));
            if (_menu.Lost.Count + _menu.Detached.Count > 0) Button("menu-adopt", "取り込む", () => EditMenu(m => m.Adopt()));
            foreach (var e in _menu.Root) AddMenuRow(node, e, 0);
            AddFuryRows(node);
            if (_menu.Editing)
            {
                Button("menu-folder", "＋ サブメニューを足す", () => AddFolder(null));
                var open = RigBoardState.instance.OpenGroups.Contains(RemovedRow);
                node.Blocks.Add(new Block { Id = RemovedRow, Title = "メニューから外したもの", Tail = $"{_menu.Removed.Count} 個", IsGroup = true, Open = open, Color = BlockOff });
                if (open)
                    foreach (var e in _menu.Removed) AddMenuRow(node, e, 1);
            }
            _nodes.Add(node);
        }

        private void AddMenuRow(Node node, MenuEntry e, int depth)
        {
            var gimmick = e.Installer != null ? GimmickOf(e) : null;
            // 専用のノードがある物は、中身をそちらに出す
            var folder = e.Folder && gimmick == null;
            var open = folder && _menuOpen.Contains(e.Id);
            var color = gimmick != null ? Color.Lerp(GimmickColor(gimmick), Ground, 0.5f) : e.Installer != null ? new Color(0.45f, 0.32f, 0.62f) : e.Folder ? new Color(0.20f, 0.38f, 0.66f) : new Color(0.22f, 0.30f, 0.44f);
            if (e.Fixed && _menu.Editing) color = Color.Lerp(color, Ground, 0.5f);
            node.Blocks.Add(new Block
            {
                Id = e.Id, Title = e.Label, Tail = gimmick != null ? gimmick.Name : e.Installer != null ? "後付け" : e.Folder ? $"{e.Children.Sum(c => c.Count)} 個" : e.Kind, IsGroup = folder, Open = open, Depth = depth, Icon = e.Icon, Color = color,
            });
            if (!open) return;
            foreach (var c in e.Children) AddMenuRow(node, c, depth + 1);
        }

        /// <summary>メニューを変え、ノードを組み直す</summary>
        private void EditMenu(Action<RigBoardMenu> change)
        {
            change(RigBoardMenu.Read(_avatar));
            Rebuild();
            var node = _nodes.Find(n => n.Id == "menu");
            if (node != null) PushDown(node);
            Repaint();
        }

        private void EndMenu() => EditMenu(m =>
        {
            if (m.End()) Select("menu", null);
            else ShowNotification(new GUIContent("元のメニューのファイルが見つかりません。Avatar Descriptor の Expressions Menu で選び直してください"));
        });

        private void AddFolder(string parent) => EditMenu(m =>
        {
            var made = m.AddFolder(parent);
            if (made == null) return;
            if (parent != null && !_menuOpen.Contains(parent)) _menuOpen.Add(parent);
            Select("menu", "menu:" + made.GetInstanceID());
        });

        // ---------------------------------------------------------------------
        // つかんで動かす
        // ---------------------------------------------------------------------

        private Node MenuNode => _nodes.Find(n => n.Id == "menu");

        private bool StartMenuDrag(Vector2 p)
        {
            var node = MenuNode;
            if (node == null || Layout(node).State != 0 || _nodes.LastOrDefault(n => NodeRect(n).Contains(p)) != node) return false;
            var hit = BlockRects(node).FirstOrDefault(r => r.Row.Contains(p)).Block;
            if (hit == null || _menu.Find(hit.Id) == null) return false;
            _menuDrag = hit.Id;
            _menuFrom = _menuMouse = p;
            _menuMoved = false;
            return true;
        }

        private void MoveMenuDrag(Vector2 p)
        {
            _menuMouse = p;
            if ((p - _menuFrom).magnitude > 5f) _menuMoved = true;
            Repaint();
        }

        private void EndMenuDrag(bool blocked)
        {
            var id = _menuDrag;
            _menuDrag = null;
            Repaint();
            var entry = _menu.Find(id);
            if (entry == null) return;
            if (!_menuMoved)
            {
                // 動かさずに離したら、選ぶ。サブメニューは開け閉めもする
                Select("menu", id);
                if (!entry.Folder || GimmickOf(entry) != null) return;
                if (!_menuOpen.Remove(id)) _menuOpen.Add(id);
                _deferred += () => EditMenu(m => { });
                return;
            }
            if (blocked || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!_menu.Editing)
            {
                ShowNotification(new GUIContent("先に「並べ替えを始める」を押してください"));
                return;
            }
            if (!(DropAt(_menuMouse, entry) is Drop drop)) return;
            // 取り込みで番号が変わる項目があるので、選択はいったん外す
            _deferred += () =>
            {
                Select("menu", entry.Object != null ? id : null);
                EditMenu(m =>
                {
                    if (drop.Remove) m.Remove(id);
                    else m.Place(id, drop.Parent, drop.Anchor, drop.After);
                });
            };
        }

        private sealed class Drop
        {
            public bool Remove, After;
            public string Parent, Anchor;
            /// <summary>印を出す所。Inside なら枠、そうでなければ線</summary>
            public Rect Mark;
            public bool Inside;
        }

        /// <summary>ここで離すと、どこに入るか。入れられない所では null</summary>
        private Drop DropAt(Vector2 p, MenuEntry dragged)
        {
            var node = MenuNode;
            if (node == null || dragged.Fixed || !NodeRect(node).Contains(p)) return null;
            Drop end = null;
            var removed = false;
            foreach (var (block, row, _) in BlockRects(node))
            {
                var hit = p.y >= row.y - 1.5f && p.y < row.yMax + 1.5f;
                if (block.Id == RemovedRow) removed = true;
                var e = _menu.Find(block.Id);
                if (removed)
                {
                    if (hit) return _menu.Removed.Contains(dragged) ? null : new Drop { Remove = true, Mark = row, Inside = true };
                    continue;
                }
                if (e == null) 
                {
                    if (hit) return end;
                    continue;
                }
                end = new Drop { Mark = new Rect(NodeRect(node).x + 10f, row.yMax, row.xMax - NodeRect(node).x - 10f, 3f) };
                if (!hit) continue;
                if (e.IsUnder(dragged)) return null;
                // 後付けのメニューの中身の上では、そのメニューの後ろ
                var inner = false;
                while (e.Fixed && e.Parent != null)
                {
                    e = e.Parent;
                    inner = true;
                }
                if (e.Fixed || e.IsUnder(dragged)) return null;
                var part = (p.y - row.y) / row.height;
                if (e.CanHold && part > 0.25f && (part < 0.75f || _menuOpen.Contains(e.Id)))
                {
                    var first = _menuOpen.Contains(e.Id) && part >= 0.75f && e.Children.Count > 0 ? e.Children[0].Id : null;
                    return new Drop { Parent = e.Id, Anchor = first, Mark = row, Inside = true };
                }
                var after = inner || part >= 0.5f;
                return new Drop { Parent = e.Parent?.Id, Anchor = e.Id, After = after, Mark = new Rect(row.x, after ? row.yMax : row.y - 3f, row.width, 3f) };
            }
            return null;
        }

        private void DrawMenuDrag()
        {
            var e = _menuDrag != null && _menuMoved ? _menu.Find(_menuDrag) : null;
            if (e == null) return;
            var drop = _menu.Editing ? DropAt(_menuMouse, e) : null;
            if (drop != null) Fill(S(drop.Mark), Color.white, 4f * _zoom, drop.Inside ? 2f : 0f);
            var box = new Rect(_menuMouse.x + 10f, _menuMouse.y + 8f, 200f, 24f);
            Fill(S(box), new Color(0.2f, 0.38f, 0.66f, 0.9f), 4f * _zoom);
            Label(new Rect(box.x + 8f, box.y + 2f, box.width - 12f, 20f), e.Label, _bold, Color.white);
        }

        // ---------------------------------------------------------------------
        // 右の欄
        // ---------------------------------------------------------------------

        private void DrawMenuPanel(string id)
        {
            if (id.StartsWith("fury:"))
            {
                DrawFuryItem(id);
                return;
            }
            var e = _menu.Find(id);
            if (e == null)
            {
                EditorGUILayout.LabelField("メニュー・エクスプレッションメニュー", EditorStyles.boldLabel);
                EditorGUILayout.LabelField(_menu.Editing
                    ? "項目をつかんで動かすと、順番が変わります。サブメニューの真ん中で離すと、その中に入ります。「メニューから外したもの」で離すと、メニューから消えます（いつでも戻せます）。"
                    : "「並べ替えを始める」を押すと、今のメニューをシーンの部品に写して、並べ替えられるようにします。元のメニューのファイルは変わりません。押した直後は、ゲーム内のメニューも前と同じです。", _panelText);
                EditorGUILayout.LabelField("紫の「後付け」は、GoGoLoco など、Modular Avatar で足しているメニューです。", _panelText);
                if (_fury.Count > 0) EditorGUILayout.LabelField("「VRCFury が足すもの」は、組み立てのときに、上の項目の後ろへ入ります。押すと、入れるサブメニューを選べます（同じ所の中での順番は変えられません）。", _panelText);
                if (!_menu.Editing) return;
                EditorGUILayout.Space();
                if (GUILayout.Button("元のメニューに戻す")) _deferred += EndMenu;
                EditorGUILayout.LabelField("並べ替えた内容・足したサブメニュー・変えた名前は消えます（Ctrl+Z で取り消せます）。", _panelText);
                return;
            }
            EditorGUILayout.LabelField($"メニュー・{e.Label}", EditorStyles.boldLabel);
            if (e.Fixed)
            {
                var owner = e;
                while (owner != null && owner.Installer == null) owner = owner.Parent;
                EditorGUILayout.LabelField(owner != null ? $"「{owner.Label}」の中身なので、ここでは動かせません。" : _menu.Editing ? "元のメニューのままの所なので、ここでは動かせません。" : "先に「並べ替えを始める」を押してください。", _panelText);
                return;
            }
            var removed = _menu.Removed.Contains(e);
            if (e.Item != null)
            {
                EditorGUI.BeginChangeCheck();
                var label = EditorGUILayout.DelayedTextField("名前", e.Raw);
                var icon = (Texture2D)EditorGUILayout.ObjectField("絵", e.Icon, typeof(Texture2D), false, GUILayout.Height(EditorGUIUtility.singleLineHeight));
                if (EditorGUI.EndChangeCheck()) RigBoardMenu.Edit(e, string.IsNullOrEmpty(label) ? " " : label, icon);
            }
            else EditorGUILayout.LabelField($"後付けのメニューです（{e.Installer.gameObject.name}）。{(e.Count > 1 ? $"{e.Count} 個の項目が、まとまって並びます。" : "")}", _panelText);

            EditorGUILayout.Space();
            DrawMenuPlace(e, "menu");
            if (e.CanHold && !removed)
            {
                EditorGUILayout.Space();
                var count = e.Children.Sum(c => c.Count);
                if (count > VRCExpressionsMenu.MAX_CONTROLS) EditorGUILayout.LabelField($"{count} 個あるので、ゲーム内では 8 個目からが「More」の中に入ります。", _panelText);
                if (GUILayout.Button("この中にサブメニューを足す")) _deferred += () => AddFolder(id);
                if (e.Children.Count == 0 && GUILayout.Button("この空のサブメニューを消す"))
                    _deferred += () =>
                    {
                        Select("menu", null);
                        EditMenu(m => m.Delete(m.Find(id)));
                    };
            }
            if (removed) EditorGUILayout.LabelField("メニューには出ませんが、動きの仕組みとパラメータは残っています（同期の容量は減りません）。", _panelText);
            EditorGUILayout.Space();
            if (GUILayout.Button("ヒエラルキーで選ぶ")) Selection.activeGameObject = e.Installer != null ? e.Installer.gameObject : e.Object;
        }

        /// <summary>置き場所を変える欄（後付けの専用ノードと共用）</summary>
        private void DrawMenuPlace(MenuEntry e, string node)
        {
            var id = e.Id;
            var removed = _menu.Removed.Contains(e);
            var list = _menu.Siblings(e);
            var at = list.IndexOf(e);
            if (!removed)
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(at <= 0))
                        if (GUILayout.Button("上へ")) MenuAction(e, node, m => m.Step(id, -1));
                    using (new EditorGUI.DisabledScope(at >= list.Count - 1))
                        if (GUILayout.Button("下へ")) MenuAction(e, node, m => m.Step(id, 1));
                    if (GUILayout.Button("メニューから外す")) MenuAction(e, node, m => m.Remove(id));
                }

            // 移す先: 一番上の階層と、自分より下でないサブメニュー
            var holders = _menu.All().Where(x => x.CanHold && !x.IsUnder(e) && !InRemoved(x)).ToList();
            var names = new[] { removed ? "（選んで、メニューに戻す）" : "（選ぶと移ります）", "一番上の階層" }.Concat(holders.Select((x, i) => $"{i + 1}: {PathOf(x)}")).ToArray();
            var picked = EditorGUILayout.Popup(removed ? "戻す先" : "別の所へ移す", 0, names);
            if (picked > 0) MenuAction(e, node, m => m.Place(id, picked == 1 ? null : holders[picked - 2].Id, null, false));
        }

        /// <summary>メニューから外したものの中か</summary>
        private bool InRemoved(MenuEntry e)
        {
            while (e.Parent != null) e = e.Parent;
            return _menu.Removed.Contains(e);
        }

        private static string PathOf(MenuEntry e) => (e.Parent != null ? PathOf(e.Parent) + " > " : "") + e.Label.Replace('/', '／');

        private void MenuAction(MenuEntry e, string node, Action<RigBoardMenu> change)
        {
            _deferred += () =>
            {
                if (e.Object == null) Select(node, null);
                EditMenu(change);
            };
        }
    }
}
