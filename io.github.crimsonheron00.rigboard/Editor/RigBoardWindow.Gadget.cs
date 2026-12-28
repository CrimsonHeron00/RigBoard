using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    // WithPhone・ふにゃ指のように、設定の部品を 1 つ持つギミックのブロックと右の欄
    public sealed partial class RigBoardWindow
    {
        private void AddGadgetRows(Node node, RigBoardGimmick g, Color color, bool canEdit)
        {
            var part = g.Gadget.PartOf(g.Object);
            if (part == null) return;
            var so = new SerializedObject(part);
            foreach (var x in g.Gadget.Groups)
            {
                var group = x;
                var block = new Block { Id = g.NodeId + "/gad:" + group.Id, Title = group.Title, Color = color };
                if (group.Parameter != null)
                {
                    var value = RigBoardGoGo.Get(g.Object, group.Parameter);
                    if (value == null) continue;
                    block.Tail = $"{value * 100f:0}%";
                }
                else
                {
                    var first = so.FindProperty(group.Fields[0].Name);
                    // 版が違って、欄がないときは出さない
                    if (first == null) continue;
                    if (group.Switch)
                    {
                        block.On = first.boolValue;
                        if (canEdit) block.SetOn = on => WriteGadget(g, group, s => s.FindProperty(group.Fields[0].Name).boolValue = on);
                    }
                    else if (group.Fields.Length == 1 && group.Fields[0].Choices is string[] names) block.Tail = names.ElementAtOrDefault(first.intValue);
                    else block.Tail = g.Gadget.Changed(part, group) ? "調整済み" : "標準";
                }
                node.Blocks.Add(block);
            }
        }

        private void WriteGadget(RigBoardGimmick g, GadgetGroup group, Action<SerializedObject> change)
        {
            var error = g.Gadget.Write(g.Gadget.PartOf(g.Object), group, change);
            AskRebuildPlay();
            Tell(error);
        }

        private void DrawGadget(RigBoardGimmick g, string id)
        {
            var part = g.Gadget.PartOf(g.Object);
            var group = Array.Find(g.Gadget.Groups, x => x.Id == id);
            if (part == null || group == null) return;
            EditorGUILayout.LabelField($"{g.Name}: {group.Title}", EditorStyles.boldLabel);
            if (group.Tip != null) EditorGUILayout.LabelField(group.Tip, _panelText);
            if (group.Parameter != null)
            {
                var old = RigBoardGoGo.Get(g.Object, group.Parameter) ?? 0f;
                var next = EditorGUILayout.Slider("最初の値", old, 0f, 1f);
                if (!Mathf.Approximately(next, old)) _deferred += () =>
                {
                    RigBoardGoGo.Set(g.Object, group.Parameter, next);
                    AskRebuildPlay();
                    MarkDirty();
                };
                EditorGUILayout.LabelField("VRChat は前に使ったときの値を覚えています。アップロードし直しても変わらないときは、ゲーム内でアバターをリセットしてください。", _panelText);
                return;
            }
            var so = new SerializedObject(part);
            EditorGUI.BeginChangeCheck();
            foreach (var f in group.Fields)
            {
                var p = so.FindProperty(f.Name);
                if (p == null) continue;
                var label = new GUIContent(f.Title, f.Tip);
                if (f.Bone)
                {
                    var bone = BonePopup(f.Title, (HumanBodyBones)p.intValue, false);
                    if (bone != HumanBodyBones.LastBone) p.intValue = (int)bone;
                }
                else if (f.Choices != null) p.intValue = EditorGUILayout.Popup(label, p.intValue, f.Choices.Select(c => new GUIContent(c)).ToArray());
                else if (p.propertyType == SerializedPropertyType.Boolean) p.boolValue = EditorGUILayout.Toggle(label, p.boolValue);
                else if (p.propertyType == SerializedPropertyType.Vector3)
                {
                    EditorGUILayout.LabelField(label);
                    p.vector3Value = EditorGUILayout.Vector3Field(GUIContent.none, p.vector3Value);
                }
                else p.floatValue = EditorGUILayout.Slider(label, p.floatValue, f.Min, f.Max);
            }
            if (EditorGUI.EndChangeCheck())
                _deferred += () => WriteGadget(g, group, s =>
                {
                    foreach (var f in group.Fields)
                        if (so.FindProperty(f.Name) is SerializedProperty p) s.CopyFromSerializedProperty(p);
                });
            if (g.Gadget.Changed(part, group) && GUILayout.Button("元の値に戻す")) _deferred += () =>
            {
                var error = g.Gadget.Reset(part, group);
                AskRebuildPlay();
                Tell(error);
            };
            DrawGadgetInspector(g, part);
        }

        private void DrawGadgetInspector(RigBoardGimmick g, Component part)
        {
            if (g.Gadget.Inspector == null) return;
            EditorGUILayout.Space();
            if (GUILayout.Button(new GUIContent(g.Gadget.Inspector, "部品を選んで、インスペクターを開きます。ほかの物を選ぶと、調整は終わります")))
            {
                Selection.activeGameObject = part.gameObject;
                EditorApplication.ExecuteMenuItem("Window/General/Inspector");
            }
        }
    }
}
