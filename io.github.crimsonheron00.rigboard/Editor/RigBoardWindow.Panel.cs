using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace RigBoard
{
    // 右の欄（選んだものの値）と、シーンビューの目印
    public sealed partial class RigBoardWindow
    {
        private GUIStyle _title, _bold, _text, _right, _small, _pill, _center, _warn, _panelText;
        private bool _panelOpen;
        private Vector2 _panelScroll;
        /// <summary>0 = 組をまとめて / 1〜 = その番号の揺れ物だけ</summary>
        private int _single;

        private void EnsureStyles()
        {
            if (_title != null) return;
            GUIStyle Make(int size, FontStyle weight, TextAnchor align) => new GUIStyle(EditorStyles.label)
            {
                fontSize = size, fontStyle = weight, alignment = align, clipping = TextClipping.Clip, wordWrap = false,
                padding = new RectOffset(), margin = new RectOffset(),
            };
            _title = Make(15, FontStyle.Bold, TextAnchor.MiddleLeft);
            _bold = Make(12, FontStyle.Bold, TextAnchor.MiddleLeft);
            _text = Make(12, FontStyle.Normal, TextAnchor.MiddleLeft);
            _right = Make(12, FontStyle.Normal, TextAnchor.MiddleRight);
            _small = Make(11, FontStyle.Normal, TextAnchor.MiddleLeft);
            _pill = Make(11, FontStyle.Bold, TextAnchor.MiddleCenter);
            _center = Make(14, FontStyle.Normal, TextAnchor.MiddleCenter);
            _center.normal.textColor = Muted;
            _warn = Make(12, FontStyle.Bold, TextAnchor.MiddleLeft);
            _warn.normal.textColor = new Color(1f, 0.72f, 0.3f);
            _panelText = new GUIStyle(EditorStyles.wordWrappedLabel) { fontSize = 11 };
            _panelText.normal.textColor = Muted;
        }

        private void DrawPanel(Rect panel)
        {
            Fill(panel, EditorGUIUtility.isProSkin ? new Color(0.16f, 0.17f, 0.2f) : new Color(0.78f, 0.78f, 0.78f), 10f);
            Fill(panel, Edge, 10f, 1f);
            var top = DrawFaceView(panel);
            GUILayout.BeginArea(new Rect(panel.x + 12f, panel.y + 10f + top, panel.width - 24f, panel.height - 20f - top));
            _panelScroll = EditorGUILayout.BeginScrollView(_panelScroll);
            var labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 130f;
            EditorGUI.BeginChangeCheck();
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode)) DrawPanelBody();
            if (EditorGUI.EndChangeCheck()) MarkDirty();
            EditorGUIUtility.labelWidth = labelWidth;
            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawPanelBody()
        {
            if (_showPresets)
            {
                DrawPresetPanel();
                return;
            }
            var node = _nodes.Find(n => n.Id == _selectedNode);
            if (node == null) return;
            var id = _selectedBlock ?? "";
            var drawn = false;
            DrawExtraPanel(node.Id, ref drawn);
            if (!drawn) DrawCodePanel(node, ref drawn);
            if (drawn) return;
            if (node.Id == "motion") DrawMotionPanel();
            else if (node.Id == "faces") DrawFacePanel();
            else if (node.Id == "triggers" || node.Id == "conditions") DrawTriggerPanel(id);
            else if (node.Id == "wear") DrawWearPanel(id);
            else if (node.Id == "menu") DrawMenuPanel(id);
            else if (node.Id == "play") DrawPlayPanel();
            else if (IsPick(id) || IsPick(node.Id)) DrawPickPanel(IsPick(id) ? id : node.Id);
            else if (node.Id == DeskId) DrawDeskPanel(id);
            else if (IsGimmickNode(node)) DrawGimmickPanel(node.Id);
            else if (IsToolNode(node)) DrawToolPanel(node.Id, id);
            else if (node.Id == "perf") DrawPerfPanel(id);
            else if (node.Id == "avatar") DrawHumanPanel();
            else if (DrawBodyPanel(id))
            {
                // 体型・骨の値を出した
            }
            else if (id.StartsWith("pb:"))
            {
                var group = _model.Springs.Find(g => "pb:" + g.Key == id);
                if (group != null && group.Bones.All(b => b != null)) DrawSpring(group);
            }
            else if (id.StartsWith("col:"))
            {
                var collider = _model.Colliders.Find(c => c != null && "col:" + c.GetInstanceID() == id);
                if (collider != null) DrawCollider(collider);
            }
            else if (id.StartsWith("mat:"))
            {
                var use = _model.Materials.Find(m => m.Material != null && "mat:" + m.Material.GetInstanceID() == id);
                if (use != null) DrawMaterial(use);
            }
            else
            {
                EditorGUILayout.LabelField($"{node.Category}・{node.Title}", EditorStyles.boldLabel);
                foreach (var line in node.Lines) EditorGUILayout.LabelField(line, _panelText);
                EditorGUILayout.LabelField(node.Id == "avatar" ? "左のノードのブロックを押すと、ここで値を変えられます。" : "ブロックを押すと、ここに値が出ます。", _panelText);
                if (GUILayout.Button("ヒエラルキーで選ぶ")) Selection.activeGameObject = _avatar.gameObject;
            }
        }

        // ---------------------------------------------------------------------
        // 揺れ物
        // ---------------------------------------------------------------------

        private void DrawSpring(SpringGroup group)
        {
            EditorGUILayout.LabelField($"{group.Category}・{group.Name}", EditorStyles.boldLabel);
            if (group.Bones.Count > 1)
            {
                var names = new[] { $"{group.Bones.Count} 本まとめて" }
                    .Concat(group.Bones.Select((b, i) => $"{i + 1}: {RigBoardModel.RootOf(b).name}")).ToArray();
                EditorGUI.BeginChangeCheck();
                var picked = EditorGUILayout.Popup("変える範囲", Mathf.Min(_single, names.Length - 1), names);
                if (EditorGUI.EndChangeCheck())
                {
                    _single = picked;
                    SceneView.RepaintAll();
                }
                if (_single == 0) EditorGUILayout.LabelField("「―」は 1 本ごとに値が違う所です。変えると全部が同じ値になります。", _panelText);
            }
            var targets = Targets(group);
            // 複数をまとめた SerializedObject なので、値の違い・Ctrl+Z・プレハブの上書きは Unity が扱う
            var so = new SerializedObject(targets.ToArray<Object>());
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("揺れ方", EditorStyles.boldLabel);
            Slider(so, "pull", 0f, 1f, "戻る力", "大きいほど、元の形へ早く戻る");
            Slider(so, "spring", 0f, 1f, "弾み", "大きいほど、長く揺れる");
            // 硬さは、計算方式が Advanced のときだけ効く
            if (targets.Any(t => t.integrationType != VRC.Dynamics.VRCPhysBoneBase.IntegrationType.Simplified))
                Slider(so, "stiffness", 0f, 1f, "硬さ", "大きいほど、元の向きを保つ");
            Slider(so, "gravity", -1f, 1f, "重力", "プラスで下へ垂れ、マイナスで上へ浮く");
            Slider(so, "gravityFalloff", 0f, 1f, "普段は重力を抜く", "1 にすると、元の姿勢のときは重力がかからない");
            Slider(so, "immobile", 0f, 1f, "移動で揺れない", "大きいほど、歩いたときに揺れにくい");
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("当たり・つかみ", EditorStyles.boldLabel);
            Slider(so, "radius", 0f, 0.3f, "太さ（m）", "当たりの太さ");
            Property(so, "allowCollision", "手などに当たる");
            Property(so, "allowGrabbing", "つかめる");
            Property(so, "allowPosing", "つかんで固定できる");
            if (so.ApplyModifiedProperties()) SceneView.RepaintAll();
            EditorGUILayout.Space();
            if (GUILayout.Button("ヒエラルキーで選ぶ（細かい設定はインスペクターで）")) Selection.objects = targets.Select(b => (Object)b.gameObject).ToArray();
            EditorGUILayout.LabelField("骨の並びは、シーンビューに黄色で出ます。揺れは Unity を再生すると確かめられます。", _panelText);
        }

        private VRCPhysBone[] Targets(SpringGroup group) =>
            _single > 0 && _single <= group.Bones.Count ? new[] { group.Bones[_single - 1] } : group.Bones.ToArray();

        private static void Slider(SerializedObject so, string name, float min, float max, string label, string tip)
        {
            var p = so.FindProperty(name);
            if (p == null) return;
            // 範囲の外の値が入っているときは、表示しただけで丸めないように範囲を広げる
            if (!p.hasMultipleDifferentValues)
            {
                min = Mathf.Min(min, p.floatValue);
                max = Mathf.Max(max, p.floatValue);
            }
            EditorGUILayout.Slider(p, min, max, new GUIContent(label, tip));
        }

        private static void Property(SerializedObject so, string name, string label)
        {
            var p = so.FindProperty(name);
            if (p != null) EditorGUILayout.PropertyField(p, new GUIContent(label));
        }

        private void DrawCollider(VRCPhysBoneCollider collider)
        {
            EditorGUILayout.LabelField($"当たり・{collider.gameObject.name}", EditorStyles.boldLabel);
            var so = new SerializedObject(collider);
            Property(so, "shapeType", "形");
            Property(so, "radius", "半径（m）");
            Property(so, "height", "長さ（m）");
            Property(so, "position", "位置");
            if (so.ApplyModifiedProperties()) SceneView.RepaintAll();
            var used = _model.Springs.Where(g => g.Bones.Any(b => b.colliders != null && b.colliders.Contains(collider))).Select(g => g.Name).ToList();
            EditorGUILayout.LabelField("使っている揺れ物: " + (used.Count == 0 ? "なし" : string.Join("、", used)), _panelText);
            if (GUILayout.Button("ヒエラルキーで選ぶ")) Selection.activeGameObject = collider.gameObject;
        }

        // ---------------------------------------------------------------------
        // マテリアル（lilToon）
        // ---------------------------------------------------------------------

        private void DrawMaterial(MaterialUse use)
        {
            var m = use.Material;
            var original = RigBoardMaterials.OriginalOf(m);
            var editable = RigBoardMaterials.IsEditable(_model, m);
            EditorGUILayout.LabelField($"マテリアル・{m.name}", EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"シェーダ: {m.shader.name}\n使っている場所: {string.Join("、", use.Slots.Select(s => s.Renderer.gameObject.name).Distinct())}", _panelText);
            if (!editable)
            {
                EditorGUILayout.HelpBox("元のマテリアルなので、このままでは変えられません。複製すると、このアバターだけの色や影に変えられます。", MessageType.Info);
                if (GUILayout.Button("複製して編集する", GUILayout.Height(28f)))
                    _deferred += () => _selectedBlock = "mat:" + RigBoardMaterials.MakeCopy(_model, use).GetInstanceID();
            }
            else if (original != null && GUILayout.Button($"元のマテリアル（{original.name}）に戻す"))
            {
                _deferred += () =>
                {
                    RigBoardMaterials.Replace(use, original, "元のマテリアルに戻す");
                    _selectedBlock = "mat:" + original.GetInstanceID();
                };
            }
            using (new EditorGUI.DisabledScope(!editable))
            {
                Section("基本");
                TextureRow(m, "_MainTex", "テクスチャ");
                ColorRow(m, "_Color", "色");
                HsvRows(m);
                FloatRow(m, "_LightMinLimit", "暗い所での明るさ", 0f, 1f);
                if (Toggle(m, "_UseShadow", "影"))
                {
                    FloatRow(m, "_ShadowStrength", "強さ", 0f, 1f);
                    ColorRow(m, "_ShadowColor", "影の色");
                    FloatRow(m, "_ShadowBorder", "範囲", 0f, 1f);
                    FloatRow(m, "_ShadowBlur", "ぼかし", 0f, 1f);
                }
                // 輪郭線は、輪郭線つきのシェーダのときだけ描かれる
                if (m.shader.name.Contains("Outline") && m.HasProperty("_OutlineWidth"))
                {
                    Section("輪郭線");
                    ColorRow(m, "_OutlineColor", "色");
                    FloatRow(m, "_OutlineWidth", "太さ", 0f, 1f);
                }
                if (Toggle(m, "_UseRim", "リムライト"))
                {
                    ColorRow(m, "_RimColor", "色", true);
                    FloatRow(m, "_RimBorder", "範囲", 0f, 1f);
                    FloatRow(m, "_RimBlur", "ぼかし", 0f, 1f);
                }
                if (Toggle(m, "_UseMatCap", "マットキャップ"))
                {
                    TextureRow(m, "_MatCapTex", "絵");
                    ColorRow(m, "_MatCapColor", "色", true);
                    FloatRow(m, "_MatCapBlend", "強さ", 0f, 1f);
                }
                if (Toggle(m, "_UseEmission", "発光"))
                {
                    TextureRow(m, "_EmissionMap", "絵");
                    ColorRow(m, "_EmissionColor", "色", true);
                    FloatRow(m, "_EmissionBlend", "強さ", 0f, 1f);
                }
            }
            EditorGUILayout.Space();
            if (GUILayout.Button("インスペクターで開く")) Selection.activeObject = m;
        }

        private static void Section(string label)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(label, EditorStyles.boldLabel);
        }

        private static void Edited(Material m, string label)
        {
            Undo.RecordObject(m, "リグボード: " + label);
        }

        private static bool Toggle(Material m, string property, string label)
        {
            // lilToonMulti はシェーダキーワードで切り替わるため、値だけ変えても効かない。インスペクターに任せる
            if (!m.HasProperty(property) || m.shader.name.Contains("Multi")) return false;
            EditorGUILayout.Space();
            var on = m.GetFloat(property) > 0.5f;
            EditorGUI.BeginChangeCheck();
            var next = EditorGUILayout.ToggleLeft(label, on, EditorStyles.boldLabel);
            if (EditorGUI.EndChangeCheck())
            {
                Edited(m, label);
                m.SetFloat(property, next ? 1f : 0f);
                EditorUtility.SetDirty(m);
                GUIUtility.ExitGUI(); // 出す行の数が変わるので、描き直す
            }
            return on;
        }

        private static void FloatRow(Material m, string property, string label, float min, float max)
        {
            if (!m.HasProperty(property)) return;
            var value = m.GetFloat(property);
            EditorGUI.BeginChangeCheck();
            var next = EditorGUILayout.Slider(label, value, Mathf.Min(min, value), Mathf.Max(max, value));
            if (!EditorGUI.EndChangeCheck()) return;
            Edited(m, label);
            m.SetFloat(property, next);
            EditorUtility.SetDirty(m);
        }

        private static void ColorRow(Material m, string property, string label, bool hdr = false)
        {
            if (!m.HasProperty(property)) return;
            EditorGUI.BeginChangeCheck();
            var next = EditorGUILayout.ColorField(new GUIContent(label), m.GetColor(property), true, true, hdr);
            if (!EditorGUI.EndChangeCheck()) return;
            Edited(m, label);
            m.SetColor(property, next);
            EditorUtility.SetDirty(m);
        }

        private static void TextureRow(Material m, string property, string label)
        {
            if (!m.HasProperty(property)) return;
            EditorGUI.BeginChangeCheck();
            var next = (Texture)EditorGUILayout.ObjectField(label, m.GetTexture(property), typeof(Texture), false, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            if (!EditorGUI.EndChangeCheck()) return;
            Edited(m, label);
            m.SetTexture(property, next);
            EditorUtility.SetDirty(m);
        }

        /// <summary>lilToon の色調補正（色相・鮮やかさ・明るさ・ガンマ）</summary>
        private static void HsvRows(Material m)
        {
            if (!m.HasProperty("_MainTexHSVG")) return;
            var v = m.GetVector("_MainTexHSVG");
            EditorGUI.BeginChangeCheck();
            v.x = EditorGUILayout.Slider("色合い", v.x, -0.5f, 0.5f);
            v.y = EditorGUILayout.Slider("鮮やかさ", v.y, 0f, 2f);
            v.z = EditorGUILayout.Slider("明るさ", v.z, 0f, 2f);
            if (!EditorGUI.EndChangeCheck()) return;
            Edited(m, "色調補正");
            m.SetVector("_MainTexHSVG", v);
            EditorUtility.SetDirty(m);
        }

        // ---------------------------------------------------------------------
        // シーンビュー: 選んだ揺れ物の骨を黄色の線で出す
        // ---------------------------------------------------------------------

        private void DrawInScene(SceneView view)
        {
            if (Event.current.type != EventType.Repaint || _selectedBlock == null || !_selectedBlock.StartsWith("pb:")) return;
            var group = _model.Springs.Find(g => "pb:" + g.Key == _selectedBlock);
            if (group == null) return;
            Handles.color = new Color(1f, 0.85f, 0.2f);
            foreach (var bone in Targets(group))
                if (bone != null) DrawChain(RigBoardModel.RootOf(bone), bone);
            Handles.color = Color.white;
        }

        private static void DrawChain(Transform t, VRCPhysBone bone)
        {
            Handles.SphereHandleCap(0, t.position, Quaternion.identity, HandleUtility.GetHandleSize(t.position) * 0.04f, EventType.Repaint);
            foreach (Transform child in t)
            {
                if (bone.ignoreTransforms != null && bone.ignoreTransforms.Contains(child)) continue;
                Handles.DrawAAPolyLine(4f, t.position, child.position);
                DrawChain(child, bone);
            }
        }
    }
}
