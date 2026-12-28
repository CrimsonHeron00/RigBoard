using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    // 衣装・小物のノード。表示の切り替え、着せる、メニューの入切、置き場所、貫通対策
    public sealed partial class RigBoardWindow
    {
        private static readonly Color WearColor = new Color(0.55f, 0.80f, 1f);
        private RigBoardWear _wear = new RigBoardWear();
        [SerializeField] private GameObject _wearSource;
        [SerializeField] private HumanBodyBones _wearBone = HumanBodyBones.Head;

        private static (string Label, HumanBodyBones Bone)[] AttachBones => BoneGroups.SelectMany(g => g.Bones).ToArray();

        private static string WearId(WearItem item) => "wear:" + item.Object.GetInstanceID();

        private void BuildWearNode()
        {
            _wear = RigBoardWear.Read(_avatar);
            var canEdit = !EditorApplication.isPlayingOrWillChangePlaymode;
            var node = new Node { Id = "wear", Category = "衣装・小物", Title = "着ているもの", Color = WearColor, Column = 3, Outputs = new[] { "服・小物" } };
            node.Blocks.Add(new Block { Id = "wear:add", Title = "着せる・付ける…", Color = new Color(0.18f, 0.34f, 0.50f) });
            foreach (var i in _wear.Items)
            {
                var item = i;
                node.Blocks.Add(new Block
                {
                    Id = WearId(item), Title = item.Label + (item.Uploaded ? "" : "（送らない）"), Color = item.Category == "服" ? new Color(0.24f, 0.42f, 0.66f) : CategoryColor(item.Category),
                    Parts = _parts.Of(item), On = item.Shown, SetOn = canEdit ? on => _wear.Show(item, on) : (Action<bool>)null,
                });
            }
            _nodes.Add(node);
            _wires.Add(new Wire { From = node.Id, To = "avatar", In = 6, Color = WearColor });
        }

        private void DrawWearPanel(string id)
        {
            var item = _wear.Items.Find(i => i.Object != null && WearId(i) == id);
            if (item != null) DrawWearItem(item);
            else DrawWearAdd();
        }

        private void DrawWearAdd()
        {
            EditorGUILayout.LabelField("着せる・付ける", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("服や小物のプレハブを、下の欄にドラッグしてください。元のファイルは変えません。", _panelText);
            var next = (GameObject)EditorGUILayout.ObjectField("服・小物", _wearSource, typeof(GameObject), true);
            if (next != null && !EditorUtility.IsPersistent(next) && (next.transform.IsChildOf(_avatar.transform) || _avatar.transform.IsChildOf(next.transform)))
                ShowNotification(new GUIContent("もうアバターに入っています"));
            else _wearSource = next;
            _wearBone = BonePopup("小物なら、付ける骨", _wearBone, false);
            using (new EditorGUI.DisabledScope(_wearSource == null))
                if (GUILayout.Button("アバターに入れる", GUILayout.Height(26f)))
                    _deferred += () =>
                    {
                        var added = _wear.Add(_wearSource, _wearBone, out var outfit);
                        _wearSource = null;
                        Rebuild();
                        var node = _nodes.Find(n => n.Id == "wear");
                        if (node != null) PushDown(node);
                        Select("wear", "wear:" + added.GetInstanceID());
                        if (outfit && added.GetComponentInChildren<ModularAvatarMergeArmature>(true) == null && RigBoardFury.Parts(added, "ArmatureLink").Count == 0) ShowNotification(new GUIContent("骨をつなげませんでした。この服がアバターに対応しているか確かめてください"));
                        else ShowNotification(new GUIContent(outfit ? "着せました（シーンを保存してください）" : "付けました。位置を合わせてください"));
                    };
            EditorGUILayout.LabelField("骨のある服は、Modular Avatar の Setup Outfit で体の骨につなぎます。骨のない小物は、選んだ骨に付いて動きます（MA Bone Proxy）。VRCFury の Armature Link が付いている物は、それをそのまま使います。\n" +
                                       "このアバター用に作られた服を使ってください。体型の違うアバター用の服は、骨をつないでも形が合いません。", _panelText);
        }

        private static HumanBodyBones BonePopup(string label, HumanBodyBones bone, bool none)
        {
            var names = (none ? new[] { "付けない" } : Array.Empty<string>()).Concat(AttachBones.Select(b => b.Label)).ToArray();
            var offset = none ? 1 : 0;
            var index = Array.FindIndex(AttachBones, b => b.Bone == bone);
            index = EditorGUILayout.Popup(label, index < 0 ? none ? 0 : -1 : index + offset, names);
            return index < offset ? HumanBodyBones.LastBone : AttachBones[index - offset].Bone;
        }

        private void DrawWearItem(WearItem item)
        {
            EditorGUILayout.LabelField($"{item.Category}・{item.Label}", EditorStyles.boldLabel);
            var polygons = item.Renderers.Sum(r => PolygonsOf(r));
            var materials = item.Renderers.SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct().ToList();
            EditorGUILayout.LabelField($"{item.Path}\nポリゴン {polygons:N0}・マテリアル {materials.Count} 個", _panelText);
            var shown = EditorGUILayout.Toggle("表示する", item.Shown);
            if (shown != item.Shown) _deferred += () => _wear.Show(item, shown);
            var uploaded = EditorGUILayout.Toggle(new GUIContent("アップロードに含める", "外すと EditorOnly タグを付けます"), item.Uploaded);
            if (uploaded != item.Uploaded) _deferred += () => RigBoardWear.SetUploaded(item, uploaded);
            if (!item.Uploaded) EditorGUILayout.HelpBox("アップロードすると消えます。ゲーム内では、メニューでも出せません。", MessageType.Info);
            else if (!item.Shown && item.Switch == null && item.Fury == null && item.Entry == null && !item.OtherToggle && !item.Gimmick)
                EditorGUILayout.HelpBox("隠れているだけで、データは送られます。ゲームで使わないなら「アップロードに含める」を外すと軽くなります。", MessageType.Info);
            if (item.Gimmick) EditorGUILayout.HelpBox("仕掛けのある物です。隠したり、アップロードから外したりすると、機能も止まることがあります。", MessageType.Warning);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("ゲーム内のメニュー", EditorStyles.boldLabel);
            if (item.Switch != null)
            {
                var others = item.Switch.Targets.Keys.Where(k => k != item.Path).Select(k => k.Split('/').Last()).ToList();
                EditorGUILayout.LabelField($"アバターに元からあるメニュー「{item.Switch.Parameter}」で切り替わります。ここで表示を変えると、メニューの初期値も合わせます。" +
                                           (others.Count > 0 ? "\n一緒に切り替わる物: " + string.Join("、", others) : ""), _panelText);
            }
            else if (item.Fury != null)
            {
                var others = item.Fury.Targets.Keys.Where(k => k != item.Object).Select(k => k.name).ToList();
                EditorGUILayout.LabelField($"VRCFury の入切「{RigBoardMenu.Plain(item.Fury.Name)}」で切り替わります。ここで表示を変えると、最初の値も合わせます。" +
                                           (others.Count > 0 ? "\n一緒に切り替わる物: " + string.Join("、", others) : "") +
                                           (item.Fury.Tags.Count > 0 ? "\n同時に 1 つだけの仲間があります。表示すると、ほかは隠れます。" : ""), _panelText);
                if (item.Fury.ShownAtStart(item.Object) != item.Shown)
                {
                    EditorGUILayout.HelpBox($"今のシーンの表示と違い、ゲームに入ったときは{(item.Shown ? "隠れて" : "見えて")}います。", MessageType.Warning);
                    if (GUILayout.Button("今の表示に合わせる")) _deferred += () => _wear.Show(item, item.Shown);
                }
            }
            else if (item.OtherToggle) EditorGUILayout.LabelField("ほかのメニュー（Modular Avatar・VRCFury）が切り替えています。", _panelText);
            else if (item.Gimmick) EditorGUILayout.LabelField("仕掛けが自分で切り替えるので、ここでは足しません。", _panelText);
            else
            {
                var entry = EditorGUILayout.Toggle("入切をメニューに付ける", item.Entry != null);
                if (entry != (item.Entry != null)) _deferred += () =>
                {
                    if (entry) _wear.AddEntry(item);
                    else RigBoardWear.RemoveEntry(item);
                };
                EditorGUILayout.LabelField($"メニュー「{RigBoardWear.HolderName}」に入ります。最初は今の表示と同じです。同期の容量を 1 ビット使います。", _panelText);
            }

            if (item.Link != null)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("置き場所", EditorStyles.boldLabel);
                var bone = HumanBodyBones.LastBone;
                foreach (var (_, b) in AttachBones)
                    if (_body.Human(b) == item.Link.Target) bone = b;
                if (bone == HumanBodyBones.LastBone) EditorGUILayout.LabelField($"今は「{item.Link.Target.name}」に付いています。", _panelText);
                var next = BonePopup("付ける骨", bone, false);
                if (next != bone && next != HumanBodyBones.LastBone) _deferred += () => { RigBoardFury.SetTarget(item.Link, next); MarkDirty(); };
                EditorGUILayout.LabelField("VRCFury の Armature Link の、つなぐ先を変えます。", _panelText);
            }
            if (item.Movable) DrawPlace(item);
            if (_wear.Body != null && item.Category == "服") DrawShrink(item);

            var lil = materials.Where(m => m.HasProperty("_MainTexHSVG")).ToList();
            if (lil.Count > 0)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("色を変える（lilToon）", EditorStyles.boldLabel);
                foreach (var m in lil)
                    if (GUILayout.Button(m.name)) _deferred += () => Select("materials", "mat:" + m.GetInstanceID());
            }
            EditorGUILayout.Space();
            if (GUILayout.Button("ヒエラルキーで選ぶ")) Selection.activeGameObject = item.Object;
            if (RigBoardWear.CanRemove(item) && GUILayout.Button("アバターから外す") && EditorUtility.DisplayDialog("アバターから外す", $"「{item.Object.name}」をシーンのアバターから外します。元のファイルは残ります。", "外す", "やめる"))
                _deferred += () =>
                {
                    RigBoardWear.Remove(item);
                    Select("wear", "wear:add");
                };
        }

        private static int PolygonsOf(Renderer r)
        {
            var mesh = r is SkinnedMeshRenderer s ? s.sharedMesh : r.TryGetComponent<MeshFilter>(out var f) ? f.sharedMesh : null;
            if (mesh == null) return 0;
            var n = 0L;
            for (int i = 0; i < mesh.subMeshCount; i++) n += mesh.GetIndexCount(i);
            return (int)(n / 3);
        }

        private void DrawPlace(WearItem item)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("置き場所", EditorStyles.boldLabel);
            var t = item.Object.transform;
            var proxy = item.Object.GetComponent<ModularAvatarBoneProxy>();
            var bone = HumanBodyBones.LastBone;
            if (proxy != null && proxy.target != null)
                foreach (var (_, b) in AttachBones)
                    if (_body.Human(b) == proxy.target) bone = b;
            var inBone = !(t.parent == _avatar.transform);
            if (inBone && proxy == null) EditorGUILayout.LabelField($"骨「{t.parent.name}」の中に直接入っています。", _panelText);
            else
            {
                if (proxy != null && proxy.target != null && bone == HumanBodyBones.LastBone) EditorGUILayout.LabelField($"今は「{proxy.target.name}」に付いています。", _panelText);
                EditorGUI.BeginChangeCheck();
                var next = BonePopup("付ける骨", bone, true);
                if (EditorGUI.EndChangeCheck()) _deferred += () => RigBoardWear.Attach(item.Object, next == HumanBodyBones.LastBone ? null : _body.Human(next));
            }
            if (proxy != null && proxy.attachmentMode != BoneProxyAttachmentMode.AsChildKeepWorldPose)
            {
                EditorGUILayout.LabelField("骨の位置にぴったり付く設定なので、位置は動かせないことがあります。", _panelText);
                if (proxy.target != null && GUILayout.Button("今の位置から動かせるようにする")) _deferred += () => RigBoardWear.Attach(item.Object, proxy.target);
            }
            EditorGUI.BeginChangeCheck();
            var position = EditorGUILayout.Vector3Field("位置", t.localPosition);
            var angles = EditorGUILayout.Vector3Field("向き", t.localEulerAngles);
            var scale = EditorGUILayout.Vector3Field("大きさ", t.localScale);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(t, "リグボード: 置き場所");
                t.localPosition = position;
                t.localEulerAngles = angles;
                t.localScale = scale;
                RigBoardBody.Changed(t);
            }
            if (GUILayout.Button("シーンビューで動かす"))
            {
                Selection.activeGameObject = item.Object;
                Tools.current = Tool.Transform;
                if (SceneView.lastActiveSceneView != null) SceneView.lastActiveSceneView.FrameSelected();
            }
        }

        private void DrawShrink(WearItem item)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("体が突き抜けるとき（着ている間だけ体を縮める）", EditorStyles.boldLabel);
            for (int i = 0; i < _wear.Shrinks.Count; i += 3)
                using (new EditorGUILayout.HorizontalScope())
                    foreach (var shape in _wear.Shrinks.Skip(i).Take(3))
                    {
                        var on = _wear.IsShrunk(item, shape);
                        var next = GUILayout.Toggle(on, new GUIContent(RigBoardWear.ShrinkLabel(shape), shape), EditorStyles.miniButton, GUILayout.Width((PanelWidth - 60f) / 3f));
                        if (next != on) _deferred += () => _wear.SetShrink(item, shape, next);
                    }
            EditorGUILayout.LabelField("服に隠れる所だけ選んでください。見えている所を縮めると、体が欠けて見えます（MA Shape Changer）。", _panelText);
        }
    }
}
