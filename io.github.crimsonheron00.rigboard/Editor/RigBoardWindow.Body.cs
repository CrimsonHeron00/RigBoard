using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    // 体型（シェイプと大きさ）と、アーマチュア（骨）のノード
    public sealed partial class RigBoardWindow
    {
        private static readonly Color BodyColor = new Color(1f, 0.70f, 0.55f);
        private static readonly Color BoneColor = new Color(0.95f, 0.80f, 0.40f);

        private static readonly (string Group, (string Label, HumanBodyBones Bone)[] Bones)[] BoneGroups =
        {
            ("胴・頭", new[] { ("腰", HumanBodyBones.Hips), ("背骨", HumanBodyBones.Spine), ("胸（胴）", HumanBodyBones.Chest), ("首", HumanBodyBones.Neck), ("頭", HumanBodyBones.Head) }),
            ("左腕", new[] { ("左肩", HumanBodyBones.LeftShoulder), ("左上腕", HumanBodyBones.LeftUpperArm), ("左前腕", HumanBodyBones.LeftLowerArm), ("左手", HumanBodyBones.LeftHand) }),
            ("右腕", new[] { ("右肩", HumanBodyBones.RightShoulder), ("右上腕", HumanBodyBones.RightUpperArm), ("右前腕", HumanBodyBones.RightLowerArm), ("右手", HumanBodyBones.RightHand) }),
            ("左脚", new[] { ("左太もも", HumanBodyBones.LeftUpperLeg), ("左すね", HumanBodyBones.LeftLowerLeg), ("左足", HumanBodyBones.LeftFoot) }),
            ("右脚", new[] { ("右太もも", HumanBodyBones.RightUpperLeg), ("右すね", HumanBodyBones.RightLowerLeg), ("右足", HumanBodyBones.RightFoot) }),
        };

        /// <summary>体型のシェイプを、まとめずに並べる数の上限</summary>
        private const int MaxFlatShapes = 20;

        private RigBoardBody _body = new RigBoardBody();
        [SerializeField] private bool _mirror = true;
        [SerializeField] private Transform _pickedBone;

        private void BuildBodyNodes()
        {
            _body = RigBoardBody.Read(_avatar);
            if (_body.Shapes.Count + _body.Scales.Count > 0)
            {
                var node = new Node { Id = "body", Category = "体型", Title = "体と顔の形", Color = BodyColor, Column = 4, Outputs = new[] { "体型" } };
                var scale = new Color(0.62f, 0.36f, 0.22f);
                foreach (var s in _body.Scales)
                    node.Blocks.Add(new Block { Id = "scale:" + s.Label, Title = s.Label + "の大きさ", Tail = $"×{RigBoardBody.Ratio(s.Bones[0]).x:0.00}", Color = scale, Parts = s.Bones.Aggregate(BodyPart.None, (a, b) => a | _parts.Of(b)) });
                Block ShapeBlock(BodyShape s) => new Block { Id = "shape:" + s.Name, Title = s.Label, Tail = $"{_body.Get(s):0}", Color = new Color(0.68f, 0.30f, 0.32f), Parts = ShapeParts(s) };
                var shapes = _body.Shapes.Where(s => !s.Face && !s.Hides).ToList();
                // 多いアバターでは、見出しごとにまとめて閉じておく（ノードが縦に長くなり、ほかが見えなくなるため）
                if (shapes.Count <= MaxFlatShapes) node.Blocks.AddRange(shapes.Select(ShapeBlock));
                else
                    foreach (var section in shapes.GroupBy(s => s.Section)) AddGroup(node, "group:body:" + section.Key, section.Key, section.Select(ShapeBlock).ToList());
                AddGroup(node, "group:body-hide", "隠す・消す", _body.Shapes.Where(s => !s.Face && s.Hides).Select(ShapeBlock).ToList());
                AddGroup(node, "group:face", "顔の作り", _body.Shapes.Where(s => s.Face)
                    .Select(s => new Block { Id = "shape:" + s.Name, Title = s.Label, Tail = $"{_body.Get(s):0}", Color = new Color(0.45f, 0.24f, 0.30f), Parts = BodyPart.Head }).ToList());
                _nodes.Add(node);
                _wires.Add(new Wire { From = node.Id, To = "avatar", In = 1, Color = BodyColor });
            }
            if (_body.Human(HumanBodyBones.Hips) == null) return;
            var bones = new Node { Id = "bones", Category = "アーマチュア", Title = "骨", Color = BoneColor, Column = 4, Outputs = new[] { "骨" } };
            foreach (var (group, list) in BoneGroups)
                AddGroup(bones, "group:" + group, group, list.Where(b => _body.Human(b.Bone) != null).Select(b => new Block
                {
                    Id = "bone:" + b.Bone, Title = b.Label, Tail = $"×{RigBoardBody.Ratio(_body.Human(b.Bone)).x:0.00}", Color = new Color(0.40f, 0.33f, 0.14f), Parts = RigBoardParts.PartOf(b.Bone),
                }).ToList());
            bones.Blocks.Add(new Block { Id = "bone:picked", Title = "ほかの骨を選ぶ…", Tail = _pickedBone != null ? _pickedBone.name : null, Color = new Color(0.40f, 0.33f, 0.14f) });
            _nodes.Add(bones);
            _wires.Add(new Wire { From = bones.Id, To = "avatar", In = 2, Color = BoneColor });
        }

        private BodyPart ShapeParts(BodyShape shape) =>
            shape.Renderers.Aggregate(BodyPart.None, (a, r) => a | _parts.Of(r, shape.Plus) | (shape.Minus != null ? _parts.Of(r, shape.Minus) : BodyPart.None));

        private static void AddGroup(Node node, string id, string title, List<Block> blocks)
        {
            if (blocks.Count == 0) return;
            var open = RigBoardState.instance.OpenGroups.Contains(id);
            node.Blocks.Add(new Block { Id = id, Title = title, Tail = $"{blocks.Count} 個", IsGroup = true, Open = open, Color = Color.Lerp(node.Color, Color.black, 0.55f), Parts = blocks.Aggregate(BodyPart.None, (a, b) => a | b.Parts) });
            if (!open) return;
            foreach (var b in blocks)
            {
                b.Inside = true;
                node.Blocks.Add(b);
            }
        }

        private bool DrawBodyPanel(string id)
        {
            if (id.StartsWith("shape:"))
            {
                var shape = _body.Shapes.Find(s => "shape:" + s.Name == id);
                if (shape != null && shape.Renderers.All(r => r != null)) DrawShape(shape);
                return true;
            }
            if (id.StartsWith("scale:"))
            {
                var scale = _body.Scales.Find(s => "scale:" + s.Label == id);
                if (scale != null && scale.Bones.All(b => b != null)) DrawScale(scale);
                return true;
            }
            if (!id.StartsWith("bone:")) return false;
            Transform bone;
            if (id == "bone:picked")
            {
                EditorGUILayout.LabelField("アーマチュア・ほかの骨", EditorStyles.boldLabel);
                var next = (Transform)EditorGUILayout.ObjectField("骨", _pickedBone, typeof(Transform), true);
                if (next == null || next.IsChildOf(_avatar.transform)) _pickedBone = next;
                bone = _pickedBone;
                if (bone == null) EditorGUILayout.LabelField("ヒエラルキーから、このアバターの骨をドラッグしてください。", _panelText);
            }
            else
            {
                bone = Enum.TryParse<HumanBodyBones>(id.Substring(5), out var human) ? _body.Human(human) : null;
                if (bone != null) EditorGUILayout.LabelField($"アーマチュア・{bone.name}", EditorStyles.boldLabel);
            }
            if (bone != null) DrawBone(bone);
            return true;
        }

        private void DrawShape(BodyShape shape)
        {
            EditorGUILayout.LabelField($"体型・{shape.Label}", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            var value = EditorGUILayout.Slider(shape.Label, _body.Get(shape), shape.Minus != null ? -100f : 0f, 100f);
            if (EditorGUI.EndChangeCheck()) _body.Set(shape, value);
            if (GUILayout.Button("0 にする")) _body.Set(shape, 0f);
            EditorGUILayout.LabelField("一緒に変わるメッシュ: " + string.Join("、", shape.Renderers.Select(r => r.name).Distinct()), _panelText);
            if (shape.Drive != null) DriveNote(shape.Drive);
        }

        private void DriveNote(MenuDrive drive)
        {
            EditorGUILayout.HelpBox($"アバターのメニュー「{drive.Parameter}」と連動しています。変えると、メニューの初期値も同じ形になる位置（今 {drive.Default * 100f:0}%）へ動きます。\n" +
                                    "アップロード済みのアバターでは、前の値が VRChat に残っていることがあります。そのときは、ゲーム内のメニューでアバターをリセットしてください。", MessageType.Info);
        }

        private void DrawScale(BodyScale scale)
        {
            EditorGUILayout.LabelField($"体型・{scale.Label}の大きさ", EditorStyles.boldLabel);
            var now = RigBoardBody.Ratio(scale.Bones[0]).x;
            EditorGUI.BeginChangeCheck();
            var value = EditorGUILayout.Slider("倍率", now, Mathf.Min(0.5f, now), Mathf.Max(2f, now));
            if (EditorGUI.EndChangeCheck())
                foreach (var b in scale.Bones) _body.SetRatio(b, Vector3.one * value);
            if (GUILayout.Button("元の大きさに戻す"))
                foreach (var b in scale.Bones) _body.SetRatio(b, Vector3.one);
            var note = "骨ごと大きさを変えます。シェイプより大きく変えられますが、別に着せた服は合わなくなることがあります。";
            if (scale.Label == "頭") note += "目線の位置（View Position）も一緒に動きます。";
            EditorGUILayout.LabelField(note, _panelText);
            EditorGUILayout.LabelField("変える骨: " + string.Join("、", scale.Bones.Select(b => b.name)), _panelText);
            // 子の骨をメニューが動かしているとき（K02 の Head.Scale など）は、その初期値もここで変えられるようにする
            foreach (var drive in scale.Bones.SelectMany(b => b.Cast<Transform>()).Select(_body.ScaleDriveOf).Where(d => d != null).Distinct().Take(1).ToList()) MenuSlider(drive);
        }

        private void MenuSlider(MenuDrive drive)
        {
            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            var value = EditorGUILayout.Slider($"メニュー {drive.Parameter}", drive.Default, 0f, 1f);
            if (EditorGUI.EndChangeCheck()) _body.SetDefault(drive, value);
            EditorGUILayout.LabelField("アバターのメニューの初期値です（上の倍率と掛け合わせになります）。", _panelText);
        }

        private void DrawBone(Transform bone)
        {
            var drive = _body.ScaleDriveOf(bone);
            if (drive != null)
            {
                EditorGUILayout.HelpBox("この骨の大きさは、アバターのメニューが動かしています。下の初期値で変えてください。", MessageType.Info);
                MenuSlider(drive);
                return;
            }
            var opposite = _body.Opposite(bone);
            if (opposite != null) _mirror = EditorGUILayout.Toggle("左右いっしょに", _mirror);
            var targets = new List<Transform> { bone };
            if (opposite != null && _mirror) targets.Add(opposite);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("大きさ（先につながる骨も一緒に変わる）", EditorStyles.boldLabel);
            var ratio = RigBoardBody.Ratio(bone);
            EditorGUI.BeginChangeCheck();
            var all = EditorGUILayout.Slider("全体", ratio.x, Mathf.Min(0.5f, ratio.x), Mathf.Max(2f, ratio.x));
            if (EditorGUI.EndChangeCheck())
                foreach (var t in targets) _body.SetRatio(t, Vector3.one * all);
            EditorGUI.BeginChangeCheck();
            var axes = EditorGUILayout.Vector3Field("軸ごと", ratio);
            if (EditorGUI.EndChangeCheck() && axes.x > 0.01f && axes.y > 0.01f && axes.z > 0.01f)
                foreach (var t in targets) _body.SetRatio(t, axes);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("この骨だけの大きさ（先の骨は変えない）", EditorStyles.boldLabel);
            var adjuster = bone.GetComponent<ModularAvatarScaleAdjuster>();
            var own = adjuster != null ? adjuster.Scale : Vector3.one;
            EditorGUI.BeginChangeCheck();
            own = EditorGUILayout.Vector3Field("軸ごと", own);
            if (EditorGUI.EndChangeCheck() && own.x > 0.01f && own.y > 0.01f && own.z > 0.01f)
                foreach (var t in targets)
                {
                    var a = t.GetComponent<ModularAvatarScaleAdjuster>();
                    if (a == null) a = Undo.AddComponent<ModularAvatarScaleAdjuster>(t.gameObject);
                    Undo.RecordObject(a, "リグボード: この骨だけの大きさ");
                    a.Scale = own;
                    RigBoardBody.Changed(a);
                }
            EditorGUILayout.LabelField("Modular Avatar の Scale Adjuster を使います。太ももだけ太くする、などに向いています。", _panelText);
            EditorGUILayout.Space();
            if (GUILayout.Button("元に戻す"))
                foreach (var t in targets)
                {
                    _body.SetRatio(t, Vector3.one);
                    var a = t.GetComponent<ModularAvatarScaleAdjuster>();
                    if (a != null && !PrefabUtility.IsPartOfPrefabInstance(a) || a != null && PrefabUtility.IsAddedComponentOverride(a)) Undo.DestroyObjectImmediate(a);
                }
            if (GUILayout.Button("ヒエラルキーで選ぶ")) Selection.activeGameObject = bone.gameObject;
        }
    }
}
