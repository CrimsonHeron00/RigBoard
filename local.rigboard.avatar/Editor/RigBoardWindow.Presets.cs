using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    // プリセット（今の値をまとめて保存・読み込み）の欄。上の「プリセット」で開く
    public sealed partial class RigBoardWindow
    {
        [SerializeField] private bool _showPresets;
        [SerializeField] private string _presetName = "";
        [SerializeField] private RigBoardPreset.Parts _presetParts = RigBoardPreset.Parts.All;
        private List<RigBoardPreset> _presets;

        private void TogglePresets()
        {
            var show = !_showPresets;
            Select(null, null);
            _showPresets = show;
            _presets = null;
        }

        private void DrawPresetPanel()
        {
            if (_presets == null || _presets.Any(p => p == null)) _presets = RigBoardPreset.All();
            EditorGUILayout.LabelField("プリセット", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("今の体型・骨・揺れ物・当たり・マテリアルを、まとめて保存します。", _panelText);
            _presetName = EditorGUILayout.TextField("名前", _presetName);
            using (new EditorGUI.DisabledScope(_presetName.Trim().Length == 0))
                if (GUILayout.Button("今の状態を保存", GUILayout.Height(26f)))
                    _deferred += () =>
                    {
                        var made = RigBoardPreset.Create(_presetName.Trim(), _model, _body);
                        _presetName = "";
                        _presets = null;
                        GUI.FocusControl(null);
                        ShowNotification(new GUIContent($"「{made.name}」を保存しました"));
                    };

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("読み込むもの", EditorStyles.boldLabel);
            PartToggle(RigBoardPreset.Parts.Body, "体型・骨");
            PartToggle(RigBoardPreset.Parts.Springs, "揺れ物・当たり");
            PartToggle(RigBoardPreset.Parts.Materials, "マテリアル");

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("保存したもの", EditorStyles.boldLabel);
            if (_presets.Count == 0) EditorGUILayout.LabelField("まだありません。改変を始める前の状態を「元のまま」などの名前で保存しておくと安心です。", _panelText);
            foreach (var item in _presets)
            {
                var preset = item;
                var backup = preset.name == RigBoardPreset.BackupName;
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    if (backup) EditorGUILayout.LabelField(preset.name, EditorStyles.boldLabel);
                    else
                    {
                        EditorGUI.BeginChangeCheck();
                        var title = EditorGUILayout.DelayedTextField(preset.name);
                        if (EditorGUI.EndChangeCheck() && title.Trim().Length > 0)
                            _deferred += () =>
                            {
                                if (AssetDatabase.RenameAsset(AssetDatabase.GetAssetPath(preset), RigBoardMaterials.FileName(title)).Length > 0)
                                    ShowNotification(new GUIContent("その名前は使えません（同じ名前があるかもしれません）"));
                                _presets = null;
                            };
                    }
                    EditorGUILayout.LabelField($"{preset.AvatarName}・{preset.SavedAt}", _panelText);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        using (new EditorGUI.DisabledScope(_presetParts == 0))
                            if (GUILayout.Button("読み込む")) _deferred += () => LoadPreset(preset);
                        if (backup) continue;
                        if (GUILayout.Button("今の状態で上書き", GUILayout.Width(120f)))
                            _deferred += () =>
                            {
                                if (!EditorUtility.DisplayDialog("プリセットの上書き", $"「{preset.name}」を、今の状態で上書きします。前の中身には戻せません。", "上書きする", "やめる")) return;
                                preset.Capture(_model, _body);
                            };
                        if (GUILayout.Button("消す", GUILayout.Width(50f)))
                            _deferred += () =>
                            {
                                if (!EditorUtility.DisplayDialog("プリセットを消す", $"「{preset.name}」を消します。アバターの今の状態は変わりません。", "消す", "やめる")) return;
                                AssetDatabase.MoveAssetToTrash(AssetDatabase.GetAssetPath(preset));
                                _presets = null;
                            };
                    }
                }
            }
            EditorGUILayout.LabelField("読み込む直前の状態は「" + RigBoardPreset.BackupName + "」に残ります。Ctrl+Z でも戻せます。\n服や小物の表示・非表示、作ったモーションは入りません。", _panelText);
        }

        private void PartToggle(RigBoardPreset.Parts part, string label)
        {
            var on = EditorGUILayout.ToggleLeft(label, (_presetParts & part) != 0);
            _presetParts = on ? _presetParts | part : _presetParts & ~part;
        }

        private void LoadPreset(RigBoardPreset preset)
        {
            StopPosing(); // 分身は前の体型のままなので、いったん終える
            Rebuild();
            // 「読み込む前」そのものを読むときは、上書きすると中身が消えるので控えない
            if (preset.name != RigBoardPreset.BackupName) RigBoardPreset.Backup(_model, _body);
            var missing = preset.Apply(_model, _body, _presetParts);
            _presets = null;
            SceneView.RepaintAll();
            ShowNotification(new GUIContent(missing == 0
                ? $"「{preset.name}」を読み込みました"
                : $"「{preset.name}」を読み込みました\n（今のアバターに無い {missing} 個は飛ばしました）"));
        }
    }
}
