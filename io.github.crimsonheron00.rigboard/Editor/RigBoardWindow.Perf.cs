using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Dynamics.PhysBone.Components;
using VRC.SDKBase.Validation.Performance;

namespace RigBoard
{
    // 軽さチェックのノード
    public sealed partial class RigBoardWindow
    {
        [SerializeField] private RigBoardPerf _perf;
        /// <summary>アップロードと同じ形で測った値と、測った時刻</summary>
        [SerializeField] private RigBoardPerf _built;
        [SerializeField] private string _builtAt;
        [SerializeField] private bool _mobile;
        private string _detailsFor;
        private List<RigBoardPerf.Share> _details;

        private static Color RatingColor(PerformanceRating r)
        {
            switch (r)
            {
                case PerformanceRating.Excellent: return new Color(0.16f, 0.44f, 0.30f);
                case PerformanceRating.Good: return new Color(0.24f, 0.44f, 0.24f);
                case PerformanceRating.Medium: return new Color(0.52f, 0.44f, 0.14f);
                case PerformanceRating.Poor: return new Color(0.62f, 0.34f, 0.14f);
                default: return new Color(0.62f, 0.22f, 0.22f);
            }
        }

        private void MeasurePerf(bool built)
        {
            _details = null;
            if (!built)
            {
                var grows = _perf == null;
                _perf = RigBoardPerf.Measure(_avatar.gameObject, _mobile);
                if (!grows) return;
                // 初めて測ると項目が増えて伸びるので、下のノードをよける
                Rebuild();
                var node = _nodes.Find(n => n.Id == "perf");
                if (node != null) PushDown(node);
                return;
            }
            StopPosing();
            _built = RigBoardPerf.MeasureBuilt(_avatar, _mobile);
            _builtAt = DateTime.Now.ToString("H:mm");
            if (_built == null) ShowNotification(new GUIContent("組み立てに失敗しました。Console の赤い文を見てください"));
        }

        private void EnablePerf()
        {
            // まだ測っていない所は、読み直しのときに空の入れ物になる
            if (_perf != null && _perf.Rows.Count == 0) _perf = null;
            if (_built != null && _built.Rows.Count == 0) _built = null;
        }

        private void ForgetPerf()
        {
            _perf = _built = null;
            _details = null;
        }

        private void BuildPerfNode()
        {
            var node = new Node { Id = "perf", Category = "軽さチェック", Title = _perf == null ? "軽さ" : $"{RigBoardPerf.RatingLabel(_perf.Overall)}（{_perf.Overall}）", Color = new Color(0.75f, 0.85f, 0.55f), Column = 5 };
            node.Blocks.Add(new Block { Id = "perf:all", Title = _perf == null ? "測る…" : "まとめ・軽くする", Color = _perf == null ? new Color(0.30f, 0.40f, 0.24f) : RatingColor(_perf.Overall) });
            // 段階の悪いものから。軽いものは右の欄で見られる
            if (_perf != null)
                foreach (var row in _perf.Rows.Where(r => r.Rating > PerformanceRating.Good).Take(9))
                    node.Blocks.Add(new Block { Id = "perf:" + row.Kind.Id, Title = row.Kind.Label, Tail = RigBoardPerf.Format(row.Kind, row.Value), Color = RatingColor(row.Rating) });
            _nodes.Add(node);
        }

        private void DrawPerfPanel(string id)
        {
            if (_perf == null)
            {
                EditorGUILayout.LabelField("軽さチェック", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("VRChat と同じ基準で、アバターの軽さを調べます。", _panelText);
                if (GUILayout.Button("測る", GUILayout.Height(28f))) _deferred += () => MeasurePerf(false);
                return;
            }
            var row = _perf.Rows.Find(r => "perf:" + r.Kind.Id == id);
            if (row != null) DrawPerfRow(row);
            else DrawPerfAll();
        }

        private void DrawPerfAll()
        {
            EditorGUILayout.LabelField($"軽さチェック・{RigBoardPerf.RatingLabel(_perf.Overall)}（{_perf.Overall}）", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("全体の段階は、一番悪い項目で決まります。値を変えると、自動で測り直します。", _panelText);
            var mobile = GUILayout.Toolbar(_mobile ? 1 : 0, new[] { "PC の基準", "Quest・スマホの基準" }) == 1;
            if (mobile != _mobile)
                _deferred += () =>
                {
                    _mobile = mobile;
                    _built = null;
                    MeasurePerf(false);
                };

            if (GUILayout.Button("測り直す（テクスチャの設定を変えた後など）", EditorStyles.miniButton)) _deferred += () => MeasurePerf(false);
            EditorGUILayout.Space();
            if (GUILayout.Button("アップロードと同じ形で測る（20 秒ほど）", GUILayout.Height(24f))) _deferred += () => MeasurePerf(true);
            if (_built != null)
            {
                EditorGUILayout.LabelField($"「アップロード時」は {_builtAt} に測った値です。アバターを変えたら、測り直してください。", _panelText);
                if (_built.SyncBits.HasValue)
                {
                    var bits = _built.SyncBits.Value;
                    EditorGUILayout.HelpBox($"同期の容量: {bits} / 256{(bits > 256 ? "（超えています。このままではアップロードできません）" : "")}", bits > 256 ? MessageType.Error : MessageType.Info);
                }
            }
            else EditorGUILayout.LabelField("MA・VRCFury などを組み込んだ後の、本当の値と同期の容量が出ます。アバターは変わりません。", _panelText);

            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("項目", EditorStyles.miniLabel, GUILayout.Width(140f));
                GUILayout.Label("今のシーン", EditorStyles.miniLabel, GUILayout.Width(90f));
                if (_built != null) GUILayout.Label("アップロード時", EditorStyles.miniLabel);
            }
            foreach (var row in _perf.Rows)
            {
                var r = GUILayoutUtility.GetRect(10f, 20f, GUILayout.ExpandWidth(true));
                Fill(new Rect(r.x, r.y + 1f, 4f, 17f), RatingColor(row.Rating) * 1.5f, 2f);
                if (GUI.Button(new Rect(r.x + 8f, r.y, 134f, 18f), row.Kind.Label, EditorStyles.miniButtonLeft)) Select("perf", "perf:" + row.Kind.Id);
                GUI.Label(new Rect(r.x + 148f, r.y, 90f, 18f), RigBoardPerf.Format(row.Kind, row.Value));
                var after = _built?.Rows.Find(b => b.Kind == row.Kind);
                if (after == null) continue;
                Fill(new Rect(r.x + 240f, r.y + 1f, 4f, 17f), RatingColor(after.Rating) * 1.5f, 2f);
                GUI.Label(new Rect(r.x + 248f, r.y, 90f, 18f), RigBoardPerf.Format(after.Kind, after.Value));
            }
            DrawLighten();
        }

        private void DrawLighten()
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("軽くする", EditorStyles.boldLabel);
            // 隠してあり、メニューでも出せない物は、送るだけ無駄になる
            var unused = _wear.Items.Where(i => i.Object != null && !i.Shown && i.Uploaded && i.Switch == null && i.Fury == null && i.Entry == null && !i.OtherToggle && !i.Gimmick).ToList();
            foreach (var item in unused)
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField($"「{item.Label}」は隠したままです", _panelText);
                    if (GUILayout.Button("アップロードから外す", GUILayout.Width(130f))) _deferred += () => RigBoardWear.SetUploaded(item, false);
                }
            if (RigBoardPerf.OptimizerType != null)
            {
                var on = _avatar.GetComponent(RigBoardPerf.OptimizerType) != null;
                var next = EditorGUILayout.ToggleLeft("アップロードのとき、自動で軽くする（AAO）", on);
                if (next != on) _deferred += () => RigBoardPerf.SetOptimizer(_avatar, next);
                EditorGUILayout.LabelField("Avatar Optimizer の Trace And Optimize を付けます。使っていない骨やシェイプなどを、アップロードのときだけ省きます。まれに仕掛けが動かなくなるので、付けた後はゲーム内で確かめてください。", _panelText);
            }
            EditorGUILayout.LabelField("ほかは、上の項目を押すと、何が重いかが分かります。", _panelText);
        }

        private void DrawPerfRow(RigBoardPerf.Row row)
        {
            var kind = row.Kind;
            EditorGUILayout.LabelField($"軽さ・{kind.Label}", EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"今 {RigBoardPerf.Format(kind, row.Value)} — {RigBoardPerf.RatingLabel(row.Rating)}（{row.Rating}）");
            if (row.Next.HasValue) EditorGUILayout.LabelField($"{RigBoardPerf.Format(kind, row.Next.Value)} 以下にすると「{RigBoardPerf.RatingLabel(row.NextRating)}」になります。", _panelText);
            if (kind.Hint.Length > 0) EditorGUILayout.LabelField(kind.Hint, _panelText);
            if (_details == null || _detailsFor != kind.Id)
            {
                _detailsFor = kind.Id;
                _details = RigBoardPerf.Details(kind, _model);
            }
            if (_details.Count > 0)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("多いもの（押すと開く）", EditorStyles.boldLabel);
                var max = _details[0].Value;
                foreach (var share in _details)
                {
                    if (share.Target == null) continue;
                    var r = GUILayoutUtility.GetRect(10f, 24f, GUILayout.ExpandWidth(true));
                    r.height = 21f;
                    Fill(r, Card, 4f);
                    Fill(new Rect(r.x, r.y, r.width * share.Value / max, r.height), RatingColor(row.Rating), 4f);
                    if (GUI.Button(r, GUIContent.none, GUIStyle.none)) _deferred += () => OpenShare(share.Target);
                    _text.normal.textColor = _right.normal.textColor = Color.white;
                    GUI.Label(new Rect(r.x + 8f, r.y, r.width * 0.6f, r.height), share.Name, _text);
                    GUI.Label(new Rect(r.x + r.width * 0.4f, r.y, r.width * 0.6f - 8f, r.height), share.Text, _right);
                }
            }
            EditorGUILayout.Space();
            if (GUILayout.Button("← まとめに戻る")) Select("perf", "perf:all");
        }

        /// <summary>重い物の、リグボードでの場所を開く。なければインスペクターで開く</summary>
        private void OpenShare(UnityEngine.Object target)
        {
            if (target is VRCPhysBone bone)
            {
                var group = _model.Springs.Find(g => g.Bones.Contains(bone));
                if (group != null) Select("spring:" + group.Category, "pb:" + group.Key);
                return;
            }
            if (target is VRCPhysBoneCollider collider)
            {
                Select("colliders", "col:" + collider.GetInstanceID());
                return;
            }
            var g = target as GameObject;
            var item = g != null ? _wear.Items.Find(i => i.Object != null && (g == i.Object || g.transform.IsChildOf(i.Object.transform))) : null;
            if (item != null) Select("wear", WearId(item));
            else
            {
                Selection.activeObject = target;
                EditorGUIUtility.PingObject(target);
            }
        }
    }
}
