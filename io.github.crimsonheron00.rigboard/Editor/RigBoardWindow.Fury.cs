using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace RigBoard
{
    // VRCFury がメニューに足す項目。メニューのノードの下と、専用のノードに出す
    public sealed partial class RigBoardWindow
    {
        private const string FuryRow = "menu-fury";
        private static readonly Color FuryColor = new Color(0.50f, 0.30f, 0.44f);

        private List<FuryItem> _fury = new List<FuryItem>();

        /// <summary>今の名前（変えていれば、変えた後）</summary>
        private static string FuryLabel(FuryItem i) => RigBoardMenu.Plain(i.Now.Length > 0 ? RigBoardFury.Split(i.Now).Last() : i.Name);
        /// <summary>入っているサブメニュー</summary>
        private static string FuryPlace(FuryItem i)
        {
            var at = RigBoardFury.Split(i.Now);
            return at.Length <= 1 ? "一番上の階層" : string.Join(" > ", at.Take(at.Length - 1).Select(s => RigBoardMenu.Plain(s))) + " の中";
        }

        private void AddFuryRows(Node node)
        {
            if (_fury.Count == 0) return;
            var open = RigBoardState.instance.OpenGroups.Contains(FuryRow);
            node.Blocks.Add(new Block { Id = FuryRow, Title = "VRCFury が足すもの", Tail = $"{_fury.Count} 個", IsGroup = true, Open = open, Color = FuryColor });
            if (!open) return;
            foreach (var i in _fury) AddFuryRow(node, i, 1, Color.Lerp(FuryColor, Ground, 0.45f));
        }

        private void AddFuryRow(Node node, FuryItem i, int depth, Color color)
        {
            var at = RigBoardFury.Split(i.Now);
            var folder = string.Concat(at.Take(Math.Max(0, at.Length - 1)).Select(s => RigBoardMenu.Plain(s) + " > "));
            node.Blocks.Add(new Block
            {
                Id = i.Id, Title = folder + FuryLabel(i), Tail = i.Now.Length == 0 && i.From.Length > 0 ? "外した" : i.Inside != null ? $"{i.Inside.controls.Count} 個" : i.Kind, Depth = depth, Icon = i.Icon,
                Color = i.Now.Length == 0 && i.From.Length > 0 ? BlockOff : color,
            });
        }

        private void DrawFuryItem(string id)
        {
            var i = _fury.Find(x => x.Id == id);
            if (i == null) return;
            EditorGUILayout.LabelField($"VRCFury・{FuryLabel(i)}", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(i.Part.Kind == "Toggle" ? "VRCFury の入切・つまみ（Toggle）が足す項目です。" : "VRCFury がまるごと足すメニュー（Full Controller）の項目です。", _panelText);
            if (i.Part.Kind == "Toggle")
            {
                if (!i.Part.Flag("slider"))
                {
                    var on = EditorGUILayout.Toggle(new GUIContent("最初から入", "ゲームに入ったときの値"), i.Part.Flag("defaultOn"));
                    if (on != i.Part.Flag("defaultOn")) _deferred += () => SetFuryDefault(i, on);
                }
                var saved = EditorGUILayout.Toggle(new GUIContent("値を覚える", "ワールドを移っても、選んだ値を保ちます"), i.Part.Flag("saved"));
                if (saved != i.Part.Flag("saved")) _deferred += () => { RigBoardFury.Write(i.Part, "saved", saved); MarkDirty(); };
            }
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("メニューでの場所", EditorStyles.boldLabel);
            DrawFuryPlace(i);
            EditorGUILayout.Space();
            if (GUILayout.Button("ヒエラルキーで選ぶ")) Selection.activeGameObject = i.Part.Component.gameObject;
        }

        private void SetFuryDefault(FuryItem i, bool on)
        {
            // 服の表示を切り替える物なら、シーンの見た目と、同時に 1 つだけの仲間もそろえる
            var s = _wear.Furies.Find(f => f.Part.Component == i.Part.Component && f.Part.Path == i.Part.Path);
            var target = s != null && s.Simple ? s.Targets.FirstOrDefault(t => t.Value != null) : default;
            if (target.Key != null) RigBoardFury.Show(s, target.Key, target.Value == on, _wear.Furies);
            else RigBoardFury.Write(i.Part, "defaultOn", on);
            AskRebuildPlay();
            MarkDirty();
        }

        private void DrawFuryPlace(FuryItem i)
        {
            if (string.IsNullOrWhiteSpace(i.From))
            {
                EditorGUILayout.LabelField("名前がないので、場所は変えられません。", _panelText);
                return;
            }
            var removed = i.Now.Length == 0;
            EditorGUILayout.LabelField(removed ? "メニューから外しています。動きの仕組みとパラメータは残っています。" : FuryPlace(i), _panelText);
            if (!RigBoardFury.CanMove) return;
            var name = removed ? i.Name : RigBoardFury.Split(i.Now).Last();
            if (!removed)
            {
                var next = EditorGUILayout.DelayedTextField("名前", name);
                if (next != name && !string.IsNullOrWhiteSpace(next)) PlaceFury(i, RigBoardFury.Join(RigBoardFury.Split(i.Now).Reverse().Skip(1).Reverse().Append(next)));
            }
            var folders = FuryFolders().Where(f => !(f + "/").StartsWith(i.From + "/", StringComparison.Ordinal)).ToList();
            var names = new[] { removed ? "（選んで、メニューに戻す）" : "（選ぶと移ります）", "一番上の階層" }.Concat(folders.Select((f, n) => $"{n + 1}: " + string.Join(" > ", RigBoardFury.Split(f).Select(s => RigBoardMenu.Plain(s).Replace('/', '／'))))).ToArray();
            var picked = EditorGUILayout.Popup(removed ? "戻す先" : "別の所へ移す", 0, names);
            if (picked > 0) PlaceFury(i, RigBoardFury.Join((picked == 1 ? Array.Empty<string>() : RigBoardFury.Split(folders[picked - 2])).Append(name)));
            using (new EditorGUILayout.HorizontalScope())
            {
                if (!removed && GUILayout.Button("メニューから外す")) PlaceFury(i, "");
                if (i.Move != null && GUILayout.Button("元の場所に戻す")) PlaceFury(i, i.From);
            }
            EditorGUILayout.LabelField("同じ所に 9 個以上あると、後ろの項目は、VRCFury が作る「Next」の中に入ります。", _panelText);
            EditorGUILayout.LabelField($"元の部品は変えず、「{RigBoardFury.HolderName}」に VRCFury の「移動」を足します。", _panelText);
        }

        private void PlaceFury(FuryItem i, string to) => _deferred += () =>
        {
            RigBoardFury.Place(_avatar, i, to);
            AskRebuildPlay();
            MarkDirty();
        };

        /// <summary>入れられるサブメニューの道順。組み立てのときに「More」へ送られる物は、道順が変わるので外す</summary>
        private List<string> FuryFolders()
        {
            var list = new List<string>();
            void Walk(List<MenuEntry> entries, string[] above)
            {
                var many = entries.Sum(e => e.Count) > VRCExpressionsMenu.MAX_CONTROLS;
                var at = 0;
                foreach (var e in entries)
                {
                    at += e.Count;
                    if (many && at >= VRCExpressionsMenu.MAX_CONTROLS) break;
                    if (e.Count != 1)
                    {
                        Walk(e.Children, above);
                        continue;
                    }
                    if (!e.Folder || string.IsNullOrWhiteSpace(e.Raw)) continue;
                    var path = above.Append(e.Raw).ToArray();
                    list.Add(RigBoardFury.Join(path));
                    Walk(e.Children, path);
                }
            }
            Walk(_menu.Root, Array.Empty<string>());
            foreach (var i in _fury)
            {
                var at = RigBoardFury.Split(i.Now);
                for (int n = 1; n < at.Length; n++) list.Add(RigBoardFury.Join(at.Take(n)));
                if (i.Inside != null && at.Length > 0) list.Add(i.Now);
            }
            return list.Distinct().ToList();
        }
    }
}
