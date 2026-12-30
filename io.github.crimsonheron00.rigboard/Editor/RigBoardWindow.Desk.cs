using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    // ツールの受付。入っているツールと、ALCOM で入れられるツールを 1 か所にまとめる
    public sealed partial class RigBoardWindow
    {
        private const string DeskId = "desk";
        private const int MaxPrefabs = 40;
        private static readonly Color DeskColor = new Color(0.98f, 0.80f, 0.40f);
        private string _deskUrl = "", _deskFind = "";
        /// <summary>部品を付ける場所（0: 新しい入れ物、1: ヒエラルキーで選んでいる物、2: アバター本体）</summary>
        private int _deskPlace;
        /// <summary>アバターに付いているツールの場所と、それが出ているノード</summary>
        private readonly Dictionary<string, string> _deskNodes = new Dictionary<string, string>();

        private static string ToolBlock(DeskTool t) => "desk:tool:" + t.Folder;

        private void OnFocus()
        {
            if (RigBoardDesk.Refresh()) MarkDirty();
        }

        /// <summary>専用のノードがあるツールなら、それ</summary>
        private RigBoardGimmick DeskGimmick(DeskTool tool) => _gimmicks.Find(g => g.Name == RigBoardGimmick.FaceEmo
            ? tool.Folder == "Packages/jp.suzuryg.face-emo"
            : PrefabsOf(g).Any(p => tool.Has(AssetDatabase.GetAssetPath(p))));

        /// <summary>アバターに付いていれば、それが出ているノード。付いていなければ null</summary>
        private string DeskNode(DeskTool tool, List<(string Prefab, Transform At)> placed, Dictionary<Component, string> scripts)
        {
            var g = DeskGimmick(tool);
            if (g != null) return g.Object != null || g.Direct || g.Launcher != null ? g.NodeId : null;
            // そのツールの部品か、そのツールのプレハブを使っているノード。名前が同じ物を先に見る
            foreach (var t in _tools.OrderBy(t => t.Title == tool.Title ? 0 : 1))
                if (t.Parts.Any(c => scripts.TryGetValue(c, out var s) && tool.Has(s)) || t.Object != null && placed.Any(p => tool.Prefabs.Contains(p.Prefab) && (p.At == t.Object.transform || p.At.IsChildOf(t.Object.transform)))) return t.Id;
            return placed.Any(p => tool.Prefabs.Contains(p.Prefab) && _wear.Items.Any(i => i.Object != null && p.At.IsChildOf(i.Object.transform))) ? "wear" : null;
        }

        private void BuildDeskNode()
        {
            var placed = _avatar.GetComponentsInChildren<Transform>(true).Where(t => t != _avatar.transform && PrefabUtility.IsAnyPrefabInstanceRoot(t.gameObject))
                // アバターのプレハブの中に、別のプレハブとして入っている物もある
                .SelectMany(t => new[] { PrefabUtility.GetCorrespondingObjectFromSource(t.gameObject), PrefabUtility.GetCorrespondingObjectFromOriginalSource(t.gameObject) }.Distinct().Select(o => (AssetDatabase.GetAssetPath(o), t))).ToList();
            var scripts = _tools.SelectMany(t => t.Parts).OfType<MonoBehaviour>().Distinct().ToDictionary(c => (Component)c, c => AssetDatabase.GetAssetPath(MonoScript.FromMonoBehaviour(c)));
            var used = new List<(DeskTool Tool, string Node)>();
            _deskNodes.Clear();
            var idle = new List<DeskTool>();
            var rest = new List<DeskTool>();
            foreach (var t in RigBoardDesk.Tools)
            {
                var at = DeskNode(t, placed, scripts);
                if (at != null)
                {
                    used.Add((t, at));
                    _deskNodes[t.Folder] = at;
                }
                else if (t.Prefabs.Count > 0 || t.Parts.Count > 0 || DeskGimmick(t) != null) idle.Add(t);
                else rest.Add(t);
            }

            var dark = Color.Lerp(DeskColor, Ground, 0.66f);
            var node = new Node { Id = DeskId, Category = "受付", Title = "ツールの受付", Color = DeskColor, Column = 0 };
            node.Lines.Add($"付いている {used.Count}・付けられる {idle.Count}" + (RigBoardDesk.Ready ? "" : "（探しています…）"));
            var opened = RigBoardState.instance.OpenGroups;
            bool Group(string id, string title, string tail, int depth = 0)
            {
                var open = opened.Contains(id);
                node.Blocks.Add(new Block { Id = id, Title = title, Tail = tail, IsGroup = true, Open = open, Color = dark, Depth = depth });
                return open;
            }
            var light = Color.Lerp(dark, Color.white, 0.06f);
            if (used.Count > 0 && Group("desk:used", "アバターに付いている", $"{used.Count} 個"))
                foreach (var (tool, at) in used)
                {
                    // ほかにも付けられる物があるツールは、右の欄で選べるようにする
                    var more = HasMore(tool);
                    node.Blocks.Add(new Block { Id = ToolBlock(tool), Title = DeskTitle(tool), Tail = more ? "…" : "→", Color = light, Depth = 1, Press = more ? null : () => GoTo(at) });
                }
            if (idle.Count > 0 && Group("desk:idle", "付けられる", $"{idle.Count} 個"))
                foreach (var tool in idle) node.Blocks.Add(new Block { Id = ToolBlock(tool), Title = DeskTitle(tool), Tail = IsPicked(tool) ? "→" : "付ける", Color = light, Depth = 1, Press = ToPicked(tool) });
            if (rest.Count > 0 && Group("desk:rest", "入っているだけ", $"{rest.Count} 個"))
                foreach (var tool in rest) node.Blocks.Add(new Block { Id = ToolBlock(tool), Title = DeskTitle(tool), Tail = IsPicked(tool) ? "→" : tool.Version, Color = light, Depth = 1, Press = ToPicked(tool) });
            // 取り出してある物は、押すとそのノードへ移る
            System.Action ToPicked(DeskTool tool) => IsPicked(tool) && DeskGimmick(tool) == null ? () => GoTo(PickId(tool)) : (System.Action)null;
            var popular = RigBoardDesk.Popular;
            var offers = RigBoardDesk.Offers;
            if (popular.Count > 0 && Group("desk:hot", "人気のツール", $"{popular.Count} 個"))
                foreach (var t in popular) node.Blocks.Add(new Block { Id = "desk:hot:" + t.Id, Title = t.Title, Detail = t.Kind + (t.Listing != null && offers != null && offers.Any(o => o.Id == t.Id) ? "・一覧は追加ずみ（まだ入っていない）" : ""), Tail = RigBoardCatalog.Count(t.Downloads), Color = light, Depth = 1 });
            if (offers == null) node.Lines.Add("ALCOM の一覧を読んでいます…");
            else if (offers.Count > 0 && Group("desk:get", "ALCOM で入れられる", $"{offers.Count} 個"))
                foreach (var repo in offers.GroupBy(o => o.Repository))
                    if (Group("desk:repo:" + repo.Key, repo.Key, $"{repo.Count()} 個", 1))
                        foreach (var o in repo) node.Blocks.Add(new Block { Id = "desk:get:" + o.Id, Title = o.Title, Tail = o.Version, Color = light, Depth = 2 });
            node.Blocks.Add(new Block { Id = "desk:add", Title = "+ 追加リポジトリを足す", Color = dark });
            if (used.Count + idle.Count + rest.Count > 0) node.Lines.Add("つかんで外に出すと、ノードになります");
            _nodes.Add(node);
            BuildPickNodes();

            if (RigBoardDesk.Added() is CatalogTool added)
            {
                if (!opened.Contains("desk:hot")) opened.Add("desk:hot");
                ShowNotification(new GUIContent("一覧を追加しました。ツールはまだ入っていません。次は「ALCOM で入れる」です"));
                _deferred += () => TrySelect(DeskId, "desk:hot:" + added.Id);
            }
            var arrived = RigBoardDesk.Arrived();
            if (arrived == null) return;
            foreach (var id in new[] { "desk:idle", "desk:rest" })
                if (!opened.Contains(id)) opened.Add(id);
            ShowNotification(new GUIContent(arrived.Title + " が入りました。使い方は右の欄に出ます"));
            _deferred += () => TrySelect(DeskId, ToolBlock(arrived));
        }

        private string DeskTitle(DeskTool tool) => DeskGimmick(tool)?.Name ?? tool.Title;

        /// <summary>ノードを選んで、画面の真ん中に出す</summary>
        private void GoTo(string id)
        {
            var node = _nodes.Find(n => n.Id == id);
            if (node == null || !TrySelect(id, null)) return;
            if (Layout(node).State != 0) Layout(node).State = 0;
            var r = NodeRect(node);
            var room = new Vector2(position.width - PanelWidth - 16f, position.height - TopBar);
            _pan = new Vector2(room.x * 0.5f - r.center.x * _zoom, TopBar + Mathf.Max(20f, (room.y - r.height * _zoom) * 0.5f) - r.y * _zoom);
        }

        // ---------------------------------------------------------------------
        // 右の欄
        // ---------------------------------------------------------------------

        private void DrawDeskPanel(string id)
        {
            if (id == "desk:add") DrawDeskAdd();
            else if (id.StartsWith("desk:hot:") && RigBoardCatalog.Find(id.Substring(9)) is CatalogTool popular) DrawDeskPopular(popular);
            else if (id.StartsWith("desk:get:") && RigBoardDesk.Offers?.Find(o => "desk:get:" + o.Id == id) is DeskOffer offer) DrawDeskOffer(offer);
            else if (id.StartsWith("desk:tool:") && RigBoardDesk.Tools.Find(t => ToolBlock(t) == id) is DeskTool tool) DrawDeskTool(tool);
            else
            {
                EditorGUILayout.LabelField("ツールの受付", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("プロジェクトに入っているツールを、自動で見つけてここに並べます。\n\n・付いている: 押すと、そのノードへ移ります。「…」が付いた物は、ほかにも付けられる物があります。\n・付けられる: ブロックをつかんで外へ出すと、ノードになります。スイッチを入れた物が、アバターに付きます。\n・入っているだけ: 付ける物がないツールです（シェーダーや、メニューから使う物など）。外へ出すと、そのツールのメニューがブロックになります。\n・人気のツール: まだ入っていない物を、ダウンロード数の多い順に並べます。\n・ALCOM で入れられる: 追加リポジトリにあって、まだ入っていない物です。", _panelText);
                if (!RigBoardDesk.HasManager) EditorGUILayout.HelpBox("ALCOM（または VCC）の一覧が、この PC に見つかりません。", MessageType.Info);
                EditorGUILayout.Space();
                DrawCatalogUpdate();
            }
        }

        private void DrawCatalogUpdate()
        {
            using (new EditorGUI.DisabledScope(RigBoardCatalog.Loading))
                if (GUILayout.Button(RigBoardCatalog.Loading ? "読んでいます…" : "人気の一覧を新しくする")) _deferred += () => RigBoardCatalog.Fetch(ok =>
                {
                    if (this == null) return;
                    Tell(ok ? null : "一覧を読めませんでした。ネットにつながっているか確かめてください");
                    if (ok) ShowNotification(new GUIContent("一覧は " + RigBoardCatalog.Updated + " の物です"));
                    MarkDirty();
                    Repaint();
                });
            EditorGUILayout.LabelField($"今の一覧は {(RigBoardCatalog.Tools.Count > 0 ? RigBoardCatalog.Updated : "なし")} の物です。押したときだけ、GitHub から読みます。数は GitHub でのダウンロード数の合計で、ほかの場所で配っている物は少なく出ます。", _panelText);
        }

        private void DrawDeskPopular(CatalogTool tool)
        {
            EditorGUILayout.LabelField(tool.Title, EditorStyles.boldLabel);
            EditorGUILayout.LabelField(tool.Kind + (tool.Author != null ? "・" + tool.Author : "") + (tool.Downloads > 0 ? $"\nダウンロード {tool.Downloads:N0} 回" : ""), _panelText);
            if (tool.Note != null) EditorGUILayout.LabelField(tool.Note, _panelText);
            DrawAdvice(tool);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("入れ方", EditorStyles.boldLabel);
            var offers = RigBoardDesk.Offers;
            if (offers == null) EditorGUILayout.LabelField("ALCOM の一覧を読んでいます…", _panelText);
            else if (tool.Listing == null || offers.Any(o => o.Id == tool.Id))
            {
                if (tool.Listing != null) EditorGUILayout.HelpBox("作者の一覧は、もうALCOMにあります。ツールは、まだこのプロジェクトに入っていません。", MessageType.Info);
                DrawManagerButton(tool.Id, offers.Find(o => o.Id == tool.Id)?.Title ?? tool.Title);
            }
            else
            {
                if (GUILayout.Button("作者の一覧を ALCOM に追加", GUILayout.Height(28f))) _deferred += () => Tell(RigBoardDesk.AddRepository(tool));
                EditorGUILayout.LabelField("入れるには、2 つの段階があります。\n1. 作者の一覧（追加リポジトリ）を ALCOM に足す ← 今はここ\n2. ツールを、このプロジェクトに入れる\n\n一覧を足しただけでは、ツールは入りません。ALCOM で追加したら Unity に戻ってください。ここが「ALCOM で入れる」に変わります。\n\n" + tool.Listing, _panelText);
            }
            EditorGUILayout.Space();
            DrawHow(tool);
            DrawLink(tool.Link);
            EditorGUILayout.LabelField("リグボードとは別の作者のツールです。使う前に、それぞれの規約を確かめてください。", _panelText);
        }

        /// <summary>どんなときに使うか、要らないのはどんなときか</summary>
        private void DrawAdvice(CatalogTool tool)
        {
            if (tool?.When != null)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("こんなときに", EditorStyles.boldLabel);
                EditorGUILayout.LabelField(tool.When, _panelText);
            }
            if (tool?.Skip != null)
            {
                EditorGUILayout.LabelField("要らないとき", EditorStyles.boldLabel);
                EditorGUILayout.LabelField(tool.Skip, _panelText);
            }
        }

        private void DrawHow(CatalogTool tool)
        {
            if (tool == null || tool.How.Count == 0) return;
            EditorGUILayout.LabelField("入れた後の使い方", EditorStyles.boldLabel);
            // 番号と文を分け、折り返しても文の頭がそろうようにする
            for (int i = 0; i < tool.How.Count; i++)
            {
                EditorGUILayout.BeginHorizontal();
                GUILayout.Label($"{i + 1}.", _panelText, GUILayout.Width(18f));
                GUILayout.Label(tool.How[i], _panelText);
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.Space();
        }

        private void DrawManagerButton(string id, string title)
        {
            if (GUILayout.Button("ALCOM で入れる", GUILayout.Height(28f))) _deferred += () =>
            {
                RigBoardDesk.OpenManager(id, title);
                ShowNotification(new GUIContent("名前をコピーしました。ALCOM で貼り付けて探してください"));
            };
            EditorGUILayout.LabelField("ALCOM が開き、名前がコピーされます。\n1. このプロジェクトの「管理」を開く\n2. 検索の欄に貼り付け（Ctrl+V）、「＋」を押す\n3. Unity に戻る\n読み込みが終わると、ここに「入りました」と出ます。", _panelText);
        }

        /// <summary>プレハブがないツールの、部品を付けるボタン</summary>
        private void DrawDeskParts(DeskTool tool)
        {
            if (tool.Parts.Count == 0) return;
            EditorGUILayout.LabelField("部品を付ける", EditorStyles.boldLabel);
            var shown = tool.Parts.Where(p => tool.Parts.Count <= 8 || _deskFind.Length == 0 || p.Title.IndexOf(_deskFind, System.StringComparison.OrdinalIgnoreCase) >= 0 || p.Type.Name.IndexOf(_deskFind, System.StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (tool.Parts.Count > 8 && tool.Prefabs.Count <= 8) _deskFind = EditorGUILayout.TextField("名前で探す", _deskFind);
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                foreach (var part in shown.Where(p => p.Root))
                    if (GUILayout.Button(new GUIContent("付ける: " + part.Title, part.Type.Name + "（アバター本体に付けます）"), GUILayout.Height(24f))) _deferred += () => PlacePart(part, _avatar.gameObject);
                if (shown.All(p => p.Root)) return;
                using (new EditorGUI.DisabledScope(!DrawPlace()))
                    foreach (var part in shown.Where(p => !p.Root).Take(MaxPrefabs))
                        if (GUILayout.Button(new GUIContent("付ける: " + part.Title, part.Type.Name), GUILayout.Height(24f))) _deferred += () => PlacePart(part, PlaceAt());
            }
        }

        /// <summary>ヒエラルキーで選んでいる、アバターの中の物</summary>
        private GameObject PickedObject()
        {
            var picked = Selection.activeGameObject;
            return picked != null && !EditorUtility.IsPersistent(picked) && picked.transform.IsChildOf(_avatar.transform) ? picked : null;
        }

        /// <summary>付ける場所の欄。その場所に付けられるなら true</summary>
        private bool DrawPlace()
        {
            var picked = PickedObject();
            _deskPlace = EditorGUILayout.Popup("付ける場所", _deskPlace, new[] { "新しい入れ物", "選んでいる物（" + (picked != null ? picked.name.Replace('/', '／') : "なし") + "）", "アバター本体" });
            return _deskPlace != 1 || picked != null;
        }

        /// <summary>部品を付ける場所。null なら新しい入れ物</summary>
        private GameObject PlaceAt() => _deskPlace == 0 ? null : _deskPlace == 1 ? PickedObject() : _avatar.gameObject;

        /// <param name="stay">画面を動かさない（取り出したノードから付けたとき）</param>
        private void PlacePart(DeskPart part, GameObject at, bool stay = false)
        {
            var made = RigBoardCatalog.Place(part, _avatar.gameObject, at, out var error);
            Tell(error);
            if (made == null) return;
            AskRebuildPlay();
            Rebuild();
            var node = _tools.Find(t => t.Parts.Contains(made))?.Id;
            if (node == null) return;
            if (stay) TrySelect(node, null);
            else GoTo(node);
        }

        private static void DrawLink(string link)
        {
            if (link != null && GUILayout.Button("説明のページを開く")) Application.OpenURL(link);
        }

        private void DrawDeskTool(DeskTool tool)
        {
            EditorGUILayout.LabelField(DeskTitle(tool), EditorStyles.boldLabel);
            EditorGUILayout.LabelField((tool.Version != null ? "版 " + tool.Version + "・" : "") + tool.Folder, _panelText);
            var guide = RigBoardCatalog.Find(tool.Id);
            if (guide?.Note is string note) EditorGUILayout.LabelField(note, _panelText);
            else if (!string.IsNullOrEmpty(tool.Description)) EditorGUILayout.LabelField(tool.Description, _panelText);
            DrawAdvice(guide);
            EditorGUILayout.Space();
            DrawPickButton(tool);
            DrawHow(guide);
            var g = DeskGimmick(tool);
            if (g != null)
            {
                EditorGUILayout.LabelField("専用のノードがあります。付ける・外す・設定は、そのノードで行います。", _panelText);
                if (GUILayout.Button("「" + g.Name + "」のノードへ", GUILayout.Height(26f))) _deferred += () => GoTo(g.NodeId);
            }
            else if (tool.Prefabs.Count + tool.Parts.Count == 0)
                EditorGUILayout.LabelField("アバターに付ける物は見つかりませんでした。" + (guide != null ? "上の使い方を見てください。" : "使い方は、ツールの説明を見てください。"), _panelText);
            else
            {
                if (_deskNodes.TryGetValue(tool.Folder, out var at) && GUILayout.Button("付いている物のノードへ", GUILayout.Height(26f))) _deferred += () => GoTo(at);
                EditorGUILayout.LabelField("アバターに付けると、そのノードが増えます。どれを付けるか分からないときは、" + (guide != null ? "上の使い方か、" : "") + "ツールの説明を見てください。Ctrl+Z で戻せます。", _panelText);
                if (tool.Prefabs.Count > 8) _deskFind = EditorGUILayout.TextField("名前で探す", _deskFind);
                var shown = tool.Prefabs.Where(p => tool.Prefabs.Count <= 8 || _deskFind.Length == 0 || p.IndexOf(_deskFind, System.StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
                    foreach (var path in shown.Take(MaxPrefabs))
                        if (GUILayout.Button(new GUIContent("付ける: " + Path.GetFileNameWithoutExtension(path), path), GUILayout.Height(24f))) _deferred += () => PlaceTool(path);
                if (shown.Count > MaxPrefabs) EditorGUILayout.LabelField($"ほか {shown.Count - MaxPrefabs} 個。名前で絞ってください。", _panelText);
                DrawDeskParts(tool);
            }
            EditorGUILayout.Space();
            DrawLink(tool.Link);
        }

        private void PlaceTool(string path, bool stay = false)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
            {
                Tell("プレハブを開けませんでした");
                return;
            }
            var made = (GameObject)PrefabUtility.InstantiatePrefab(prefab, _avatar.transform);
            Undo.RegisterCreatedObjectUndo(made, $"リグボード: {prefab.name} を付ける");
            AskRebuildPlay();
            Tell(null);
            Rebuild();
            var at = _tools.Find(t => t.Object == made)?.Id ?? (_wear.Items.Any(i => i.Object == made) ? "wear" : null);
            if (at == null) return;
            if (stay && at != "wear") TrySelect(at, null);
            else GoTo(at);
        }

        private void DrawDeskOffer(DeskOffer offer)
        {
            EditorGUILayout.LabelField(offer.Title, EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"版 {offer.Version}" + (offer.Author != null ? "・" + offer.Author : "") + $"\n{offer.Repository}", _panelText);
            if (offer.Description != null) EditorGUILayout.LabelField(offer.Description, _panelText);
            EditorGUILayout.Space();
            var guide = RigBoardCatalog.Find(offer.Id);
            DrawAdvice(guide);
            DrawManagerButton(offer.Id, offer.Title);
            EditorGUILayout.Space();
            DrawHow(guide);
            EditorGUILayout.Space();
            DrawLink(offer.Link);
        }

        private void DrawDeskAdd()
        {
            EditorGUILayout.LabelField("追加リポジトリを足す", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("ツールの配布ページにある、一覧の URL を貼ってください。ALCOM が開くので、内容を確かめてから追加します。知らない人の URL は足さないでください。", _panelText);
            _deskUrl = EditorGUILayout.TextField(_deskUrl);
            using (new EditorGUI.DisabledScope(_deskUrl.Trim().Length == 0))
                if (GUILayout.Button("ALCOM に追加", GUILayout.Height(26f))) _deferred += () =>
                {
                    var error = RigBoardDesk.AddRepository(_deskUrl);
                    Tell(error);
                    if (error == null) _deskUrl = "";
                };
            EditorGUILayout.LabelField("追加した後に Unity へ戻ると、「ALCOM で入れられる」に増えています。", _panelText);
        }
    }
}
