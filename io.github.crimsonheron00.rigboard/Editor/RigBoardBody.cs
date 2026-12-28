using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace RigBoard
{
    /// <summary>アバターのメニュー（ラジアル）が動かしている値。メニューの初期値が、ゲーム内での最初の形になる</summary>
    public sealed class MenuDrive
    {
        public string Parameter;
        public AnimationClip Clip;
        public ModularAvatarParameters Holder;
        public int Index;
        /// <summary>クリップの動かす先を、アバターから見た場所にしたもの</summary>
        public readonly List<(string Path, EditorCurveBinding Binding)> Targets = new List<(string, EditorCurveBinding)>();

        public float Default => Holder.parameters[Index].defaultValue;

        public float Evaluate(string path, string property, float parameter)
        {
            foreach (var (p, binding) in Targets)
                if (p == path && binding.propertyName == property)
                    return AnimationUtility.GetEditorCurve(Clip, binding).Evaluate(parameter * Clip.length);
            return 0f;
        }
    }

    /// <summary>体型のスライダー 1 本（bust_small と bust_big のような組は、-100〜100 の 1 本にまとめる）</summary>
    public sealed class BodyShape
    {
        public string Name;
        public string Label;
        public string Plus;
        public string Minus;
        public bool Face;
        /// <summary>体や服の一部を隠すためのシェイプ（Shoulder_OFF、sandal_OFF など）</summary>
        public bool Hides;
        /// <summary>シェイプの一覧での見出し（なければ「そのほか」）</summary>
        public string Section;
        public MenuDrive Drive;
        public readonly List<SkinnedMeshRenderer> Renderers = new List<SkinnedMeshRenderer>();
    }

    /// <summary>まとめて大きさを変える骨（頭・胸・お尻など）</summary>
    public sealed class BodyScale
    {
        public string Label;
        public readonly List<Transform> Bones = new List<Transform>();
    }

    public sealed class RigBoardBody
    {
        public VRCAvatarDescriptor Avatar;
        public Animator Animator;
        public readonly List<BodyShape> Shapes = new List<BodyShape>();
        public readonly List<BodyScale> Scales = new List<BodyScale>();
        public readonly List<MenuDrive> Drives = new List<MenuDrive>();

        private static readonly Dictionary<string, string> Labels = new Dictionary<string, string>
        {
            { "bust", "胸" }, { "breast", "胸" }, { "bust_down", "胸の下がり" }, { "ass", "お尻" }, { "hip", "腰" }, { "thigh", "太もも" }, { "crotch", "股の幅" },
            { "HairFront", "前髪" }, { "HairEriasi", "襟足" }, { "waist", "ウエスト" }, { "belly", "お腹" }, { "Heel1", "ヒール 1" }, { "Heel2", "ヒール 2" }, { "Heel3", "ヒール 3" },
            { "facetype", "顔つき（子ども ↔ 大人）" }, { "eye_in", "目を寄せる" }, { "eye_out", "目を離す" }, { "eye", "目の大きさ" }, { "cheek", "ほほ" }, { "jaw", "あご" },
            { "nose", "鼻の大きさ" }, { "nose_up", "鼻を上へ" }, { "nose_down", "鼻を下へ" }, { "brow", "眉の大きさ" }, { "brow_up", "眉を上へ" }, { "brow_down", "眉を下へ" },
            { "brow_in", "眉を寄せる" }, { "brow_out", "眉を離す" }, { "brow_angle", "眉の角度" }, { "mouth", "口の大きさ" }, { "mouth_up", "口を上へ" }, { "mouth_down", "口を下へ" },
            { "mouth_front", "口を前へ" }, { "mouth_back", "口を後ろへ" }, { "pupil", "瞳の大きさ" }, { "ear", "耳の大きさ" },
        };

        private static readonly Dictionary<string, string> Sections = new Dictionary<string, string>
        {
            { "", "そのほか" }, { "more", "そのほか" }, { "body", "体" }, { "bodys", "体" }, { "clothes", "服" }, { "slim_heels", "細くする・ヒール" }, { "medium", "太さ（中）" }, { "large", "太さ（大）" },
            { "nail", "爪" }, { "hair", "髪" }, { "hair_front", "前髪" }, { "hair_side", "横髪" }, { "hair_back", "後ろ髪" }, { "hair_ahoge", "アホ毛" }, { "dog_ear", "耳" }, { "ears", "耳" },
        };

        public static RigBoardBody Read(VRCAvatarDescriptor avatar)
        {
            var body = new RigBoardBody { Avatar = avatar };
            if (avatar == null) return body;
            body.Animator = avatar.GetComponent<Animator>();
            body.ReadDrives();
            body.ReadShapes();
            body.ReadScales();
            return body;
        }

        // ---------------------------------------------------------------------
        // メニューが動かしている値
        // ---------------------------------------------------------------------

        private void ReadDrives()
        {
            var holders = Avatar.GetComponentsInChildren<ModularAvatarParameters>(true).Where(RigBoardTool.Live).ToArray();
            foreach (var merge in Avatar.GetComponentsInChildren<ModularAvatarMergeAnimator>(true).Where(RigBoardTool.Live))
            {
                if (!(merge.animator is AnimatorController controller)) continue;
                var prefix = "";
                if (merge.pathMode == MergeAnimatorPathMode.Relative)
                {
                    var root = merge.relativePathRoot.Get(merge);
                    prefix = PathOf(root != null ? root.transform : merge.transform);
                    if (prefix.Length > 0) prefix += "/";
                }
                foreach (var state in controller.layers.SelectMany(l => l.stateMachine.states).Select(s => s.state))
                {
                    if (!state.timeParameterActive || !(state.motion is AnimationClip clip)) continue;
                    foreach (var holder in holders)
                    {
                        var index = holder.parameters.FindIndex(p => p.nameOrPrefix == state.timeParameter && !p.isPrefix);
                        if (index < 0) continue;
                        var drive = new MenuDrive { Parameter = state.timeParameter, Clip = clip, Holder = holder, Index = index };
                        foreach (var b in AnimationUtility.GetCurveBindings(clip))
                            if (b.propertyName.StartsWith("blendShape.") || b.propertyName.StartsWith("m_LocalScale."))
                                drive.Targets.Add((prefix + b.path, b));
                        if (drive.Targets.Count > 0) Drives.Add(drive);
                        break;
                    }
                }
            }
        }

        public string PathOf(Transform t) => AnimationUtility.CalculateTransformPath(t, Avatar.transform);

        public MenuDrive ScaleDriveOf(Transform t)
        {
            var path = PathOf(t);
            return Drives.Find(d => d.Targets.Any(x => x.Path == path && x.Binding.propertyName == "m_LocalScale.x"));
        }

        /// <summary>メニューの初期値を変え、シーンの見た目も、ゲームに入ったときと同じ形にそろえる</summary>
        public void SetDefault(MenuDrive drive, float value)
        {
            Undo.RecordObject(drive.Holder, "リグボード: メニューの初期値");
            var config = drive.Holder.parameters[drive.Index];
            config.defaultValue = value;
            config.hasExplicitDefaultValue = true;
            drive.Holder.parameters[drive.Index] = config;
            Changed(drive.Holder);
            foreach (var target in drive.Targets.GroupBy(t => t.Path))
            {
                var t = Avatar.transform.Find(target.Key);
                if (t == null) continue;
                foreach (var (path, binding) in target)
                {
                    var v = drive.Evaluate(path, binding.propertyName, value);
                    if (binding.propertyName.StartsWith("blendShape."))
                    {
                        if (t.TryGetComponent<SkinnedMeshRenderer>(out var r)) SetWeight(r, binding.propertyName.Substring(11), v);
                        continue;
                    }
                    Undo.RecordObject(t, "リグボード: 大きさ");
                    var scale = t.localScale;
                    scale["xyz".IndexOf(binding.propertyName[binding.propertyName.Length - 1])] = v;
                    t.localScale = scale;
                    Changed(t);
                }
            }
        }

        // ---------------------------------------------------------------------
        // シェイプ
        // ---------------------------------------------------------------------

        private void ReadShapes()
        {
            var face = Avatar.VisemeSkinnedMesh;
            var names = new Dictionary<string, (bool Face, string Section, List<SkinnedMeshRenderer> Renderers)>();
            var order = new List<string>();
            foreach (var r in Avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (r.sharedMesh == null) continue;
                var section = "";
                for (int i = 0; i < r.sharedMesh.blendShapeCount; i++)
                {
                    var name = r.sharedMesh.GetBlendShapeName(i);
                    var heading = RigBoardModel.HeadingOf(name);
                    if (heading != null)
                    {
                        section = heading;
                        continue;
                    }
                    // 顔は表情が多いので、「Custom」の見出しの下（顔の作り）だけ。縮める用のシェイプは服の貫通対策なので出さない
                    if (r == face && !section.Contains("custom") && !section.Contains("カスタム")) continue;
                    if (name.StartsWith("vrc.") || name.StartsWith("shrink", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!names.TryGetValue(name, out var entry))
                    {
                        names[name] = entry = (r == face, Sections.TryGetValue(section, out var title) ? title : section, new List<SkinnedMeshRenderer>());
                        order.Add(name);
                    }
                    entry.Renderers.Add(r);
                }
            }
            var used = new HashSet<string>();
            foreach (var name in order)
            {
                if (!used.Add(name)) continue;
                var shape = new BodyShape { Name = name, Plus = name, Face = names[name].Face, Section = names[name].Section, Hides = Regex.IsMatch(name, @"[._ ]off([._ ][A-Z])?$", RegexOptions.IgnoreCase) };
                foreach (var (plus, minus) in new[] { ("_big", "_small"), ("_L", "_S"), ("_adult", "_child") })
                {
                    string stem = null;
                    if (name.EndsWith(plus)) stem = name.Substring(0, name.Length - plus.Length);
                    else if (name.EndsWith(minus)) stem = name.Substring(0, name.Length - minus.Length);
                    if (stem == null || !names.ContainsKey(stem + plus) || !names.ContainsKey(stem + minus)) continue;
                    used.Add(stem + plus);
                    used.Add(stem + minus);
                    shape.Name = stem;
                    shape.Plus = stem + plus;
                    shape.Minus = stem + minus;
                }
                shape.Label = Labels.TryGetValue(shape.Name, out var label) ? label : shape.Name;
                shape.Renderers.AddRange(names[shape.Plus].Renderers);
                if (shape.Minus != null) shape.Renderers.AddRange(names[shape.Minus].Renderers.Except(shape.Renderers).ToList());
                shape.Drive = Drives.Find(d => d.Targets.Any(t => t.Binding.propertyName == "blendShape." + shape.Plus));
                Shapes.Add(shape);
            }
        }

        public float Get(BodyShape shape)
        {
            if (shape.Drive != null) return ValueAt(shape, shape.Drive.Default);
            foreach (var r in shape.Renderers)
            {
                var v = Weight(r, shape.Plus) - (shape.Minus != null ? Weight(r, shape.Minus) : 0f);
                if (Mathf.Abs(v) > 0.001f) return v;
            }
            return 0f;
        }

        private static float ValueAt(BodyShape shape, float parameter)
        {
            var d = shape.Drive;
            var path = d.Targets.First(t => t.Binding.propertyName == "blendShape." + shape.Plus).Path;
            return d.Evaluate(path, "blendShape." + shape.Plus, parameter) - (shape.Minus != null ? d.Evaluate(path, "blendShape." + shape.Minus, parameter) : 0f);
        }

        public void Set(BodyShape shape, float value)
        {
            // 同じ名前のシェイプを持つ服も一緒に変える（体だけ大きくして、服を突き抜けないように）
            foreach (var r in shape.Renderers)
            {
                SetWeight(r, shape.Plus, Mathf.Max(0f, value));
                if (shape.Minus != null) SetWeight(r, shape.Minus, Mathf.Max(0f, -value));
            }
            if (shape.Drive == null) return;
            // その値になるメニューの位置を探す
            float best = 0f, error = float.MaxValue;
            for (int i = 0; i <= 400; i++)
            {
                var e = Mathf.Abs(ValueAt(shape, i / 400f) - value);
                if (e >= error) continue;
                error = e;
                best = i / 400f;
            }
            SetDefault(shape.Drive, best);
        }

        private static float Weight(SkinnedMeshRenderer r, string name)
        {
            var i = r.sharedMesh.GetBlendShapeIndex(name);
            return i < 0 ? 0f : r.GetBlendShapeWeight(i);
        }

        private static void SetWeight(SkinnedMeshRenderer r, string name, float value)
        {
            var i = r.sharedMesh != null ? r.sharedMesh.GetBlendShapeIndex(name) : -1;
            if (i < 0) return;
            Undo.RecordObject(r, "リグボード: 体型");
            r.SetBlendShapeWeight(i, value);
            Changed(r);
        }

        // ---------------------------------------------------------------------
        // 骨の大きさ
        // ---------------------------------------------------------------------

        public Transform Human(HumanBodyBones bone) => Animator != null && Animator.isHuman ? Animator.GetBoneTransform(bone) : null;

        private void ReadScales()
        {
            var hips = Human(HumanBodyBones.Hips);
            if (hips == null) return;
            void Add(string label, IEnumerable<Transform> bones)
            {
                var scale = new BodyScale { Label = label };
                scale.Bones.AddRange(bones.Where(b => b != null));
                if (scale.Bones.Count > 0) Scales.Add(scale);
            }
            IEnumerable<Transform> Named(string words) =>
                hips.GetComponentsInChildren<Transform>(true).Where(t => Regex.IsMatch(t.name, $@"^({words})[._ \-]?(L|R|Left|Right)$", RegexOptions.IgnoreCase));
            Add("頭", new[] { Human(HumanBodyBones.Head) });
            Add("胸", Named("bust|breast|mune|boob|oppai"));
            Add("お尻", Named("ass|butt|buttock|oshiri"));
            Add("手", new[] { Human(HumanBodyBones.LeftHand), Human(HumanBodyBones.RightHand) });
            Add("足", new[] { Human(HumanBodyBones.LeftFoot), Human(HumanBodyBones.RightFoot) });
        }

        /// <summary>元のプレハブでの大きさ（プレハブでなければ 1）</summary>
        public static Vector3 BaseScale(Transform t)
        {
            var source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(t);
            return source != null ? source.localScale : Vector3.one;
        }

        public static Vector3 Ratio(Transform t)
        {
            var b = BaseScale(t);
            var s = t.localScale;
            return new Vector3(s.x / b.x, s.y / b.y, s.z / b.z);
        }

        public void SetRatio(Transform t, Vector3 ratio)
        {
            var head = Human(HumanBodyBones.Head);
            var before = t.localScale;
            Undo.RecordObject(t, "リグボード: 骨の大きさ");
            t.localScale = Vector3.Scale(BaseScale(t), ratio);
            Changed(t);
            // 頭の大きさに合わせて、VRChat の目線の位置も動かす（首の付け根から見た比で）
            if (t != head || Mathf.Approximately(before.y, 0f) || Mathf.Approximately(before.z, 0f)) return;
            Undo.RecordObject(Avatar, "リグボード: 目線の位置");
            var pivot = head.position - Avatar.transform.position;
            var offset = Avatar.ViewPosition - pivot;
            Avatar.ViewPosition = pivot + new Vector3(offset.x, offset.y * t.localScale.y / before.y, offset.z * t.localScale.z / before.z);
            Changed(Avatar);
        }

        /// <summary>左右の反対側の骨（.L ↔ .R、Left ↔ Right）</summary>
        public Transform Opposite(Transform t)
        {
            var name = Regex.Replace(t.name, @"([._ \-])(L|R)(?=$|[._ \-,])", m => m.Groups[1].Value + (m.Groups[2].Value == "L" ? "R" : "L"));
            if (name == t.name) name = Regex.Replace(t.name, "Left|Right", m => m.Value == "Left" ? "Right" : "Left");
            if (name == t.name) return null;
            var hips = Human(HumanBodyBones.Hips);
            return hips == null ? null : hips.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == name);
        }

        public static void Changed(UnityEngine.Object o)
        {
            EditorUtility.SetDirty(o);
            PrefabUtility.RecordPrefabInstancePropertyModifications(o);
        }
    }
}
