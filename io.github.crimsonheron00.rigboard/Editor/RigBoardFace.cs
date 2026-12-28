using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;

namespace RigBoard
{
    /// <summary>リグボードで作る表情 1 つ。書いていない値は「今の顔」のまま</summary>
    public sealed class RigBoardFace : ScriptableObject
    {
        [Serializable]
        public struct Value
        {
            /// <summary>アニメーションでの名前（blendShape.eye_smile、material._Color2nd.a など）</summary>
            public string Property;
            public float Number;
        }

        public List<Value> Values = new List<Value>();
        /// <summary>出す手の形。VRChat の番号（1 = グー 〜 7 = 親指）のビット</summary>
        public int Left;
        public int Right;
        public bool InMenu;
        public bool HoldBlink = true;
        public bool HoldMouth;
        public AnimationClip Clip;

        public bool Has(string property) => Values.Exists(v => v.Property == property);

        public void Set(string property, float number)
        {
            Values.RemoveAll(v => v.Property == property);
            Values.Add(new Value { Property = property, Number = number });
        }

        public Dictionary<string, float> ToTable() => Values.GroupBy(v => v.Property).ToDictionary(g => g.Key, g => g.Last().Number);
    }

    /// <summary>顔のメッシュから読んだ、表情に使えるものと、アバターに元からある表情</summary>
    public sealed class RigBoardFaceRig
    {
        public sealed class Shape
        {
            public string Name;
            public string Label;
            public string Section;
            public string Property => "blendShape." + Name;
        }

        public const string HolderName = "リグボードの表情";
        public const string Parameter = "RigBoard/Face";
        public static readonly string[] Gestures = { "", "グー", "パー", "指さし", "ピース", "ロック", "銃", "親指" };

        public VRCAvatarDescriptor Avatar;
        public SkinnedMeshRenderer Face;
        public string Path;
        public readonly List<Shape> Shapes = new List<Shape>();
        /// <summary>アバターに元からある表情（動かない、顔のシェイプを使うクリップ）</summary>
        public readonly List<AnimationClip> Clips = new List<AnimationClip>();
        /// <summary>ほかの表情やまばたきが動かす値。上に重ねるときに、これも書いて混ざらないようにする</summary>
        public readonly HashSet<string> Touched = new HashSet<string>();
        public readonly HashSet<string> Blink = new HashSet<string>();

        private static readonly Dictionary<string, string> Words = new Dictionary<string, string>
        {
            { "close", "閉じる" }, { "smile", "笑い" }, { "smile2", "笑い 2" }, { "sad", "悲しみ" }, { "angry", "怒り" }, { "scornful", "冷たい目" }, { "doya", "ドヤ" }, { "nagomi", "なごみ" },
            { "surprise", "驚き" }, { "pull", "あっかんべー" }, { "wink", "ウィンク" }, { "wink2", "ウィンク 2" }, { "none", "消す" }, { "jitome", "ジト目" }, { "kyoton", "きょとん" }, { "kira", "キラキラ" },
            { "guru", "ぐるぐる" }, { "star", "星" }, { "heart", "ハート" }, { "hilight_none", "ハイライトなし" }, { "hilight_none2", "ハイライトなし 2" }, { "down", "下へ" }, { "up", "上へ" },
            { "width", "横幅" }, { "widh", "横に広げる" }, { "dark", "暗く" }, { "serious", "真剣" }, { "question", "疑問" }, { "kiss", "キス" }, { "sassy", "生意気" }, { "triangle", "三角" },
            { "tehe", "てへ" }, { "pero", "ぺろ" }, { "a", "あ" }, { "i", "い" }, { "u", "う" }, { "e", "え" }, { "o", "お" }, { "sweat1", "汗 1" }, { "sweat2", "汗 2" }, { "sweat3", "汗 3" }, { "tear", "涙" },
            { "tang_up", "舌を上へ" }, { "tang_down", "舌を下へ" }, { "tang_angle_up", "舌先を上へ" }, { "tang_angle_down", "舌先を下へ" }, { "tang_angle", "舌先" },
            { "narrow", "細める" }, { "surprised", "驚き" }, { "anger", "怒り" }, { "sorrow", "悲しみ" }, { "hachu", "はちゅ目" }, { "pien", "ぴえん" }, { "round", "丸く" },
            { "right", "右へ" }, { "left", "左へ" }, { "teary", "うるうる" }, { "white", "白目" },
        };

        private static readonly Dictionary<string, string> Sections = new Dictionary<string, string>
        {
            { "eye", "目" }, { "comiceye", "コミック目" }, { "pupil", "瞳" }, { "brow", "眉" }, { "mouth", "口" }, { "ex", "汗・涙" }, { "mmd", "MMD 用" }, { "eye_adjustment", "瞳" }, { "highlights", "ハイライト" }, { "eyebrows", "眉" }, { "eyelid_shadow", "まぶたの影" },
            { "teeth", "歯" }, { "tongue", "舌" }, { "ears", "耳" }, { "body", "顔の作り・顔色" }, { "", "そのほか" },
        };

        private static string LabelOf(string name)
        {
            var m = Regex.Match(name, @"^[A-Za-z]+_(.+?)([._][LR])?$");
            if (!m.Success || !Words.TryGetValue(m.Groups[1].Value.ToLowerInvariant(), out var label)) return name;
            return label + (m.Groups[2].Value.EndsWith("L") ? "・左" : m.Groups[2].Value.EndsWith("R") ? "・右" : "");
        }

        public static RigBoardFaceRig Read(VRCAvatarDescriptor avatar)
        {
            var rig = new RigBoardFaceRig { Avatar = avatar };
            if (avatar == null || avatar.VisemeSkinnedMesh == null || avatar.VisemeSkinnedMesh.sharedMesh == null) return rig;
            rig.Face = avatar.VisemeSkinnedMesh;
            rig.Path = AnimationUtility.CalculateTransformPath(rig.Face.transform, avatar.transform);
            var mesh = rig.Face.sharedMesh;
            var section = "";
            var fixedShapes = new HashSet<string>(); // 顔の作りと口パク。表情では触らない
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                var name = mesh.GetBlendShapeName(i);
                var heading = RigBoardModel.HeadingOf(name);
                if (heading != null)
                {
                    section = heading;
                    fixedShapes.Add("blendShape." + name);
                    continue;
                }
                var viseme = name.StartsWith("vrc.v_") || avatar.VisemeBlendShapes != null && avatar.VisemeBlendShapes.Contains(name);
                if (viseme || section.Contains("custom") || section.Contains("カスタム")) fixedShapes.Add("blendShape." + name);
                else if (!name.StartsWith("vrc."))
                    rig.Shapes.Add(new Shape { Name = name, Label = section == "body" ? name : LabelOf(name), Section = Sections.TryGetValue(section, out var s) ? s : section });
            }

            var look = avatar.customEyeLookSettings;
            if (avatar.enableEyeLook && look.eyelidType == VRCAvatarDescriptor.EyelidType.Blendshapes && look.eyelidsSkinnedMesh == rig.Face && look.eyelidsBlendshapes != null)
                foreach (var i in look.eyelidsBlendshapes.Take(1))
                    if (i >= 0 && i < mesh.blendShapeCount) rig.Blink.Add("blendShape." + mesh.GetBlendShapeName(i));

            foreach (var (controller, prefix) in Controllers(avatar))
                foreach (var clip in controller.animationClips.Where(c => c != null).Distinct())
                {
                    if (AssetDatabase.GetAssetPath(clip).StartsWith(FolderOf(avatar) + "/")) continue; // FaceEmo に反映した、リグボードの表情
                    var bindings = AnimationUtility.GetCurveBindings(clip).Where(b => prefix + b.path == rig.Path && b.type != typeof(GameObject)).ToList();
                    if (!bindings.Any(b => b.propertyName.StartsWith("blendShape.") && !fixedShapes.Contains(b.propertyName))) continue;
                    bool moving = false, shows = false;
                    foreach (var b in bindings)
                    {
                        if (fixedShapes.Contains(b.propertyName) || !b.propertyName.StartsWith("blendShape.") && !b.propertyName.StartsWith("material.")) continue;
                        var curve = AnimationUtility.GetEditorCurve(clip, b);
                        if (curve == null || curve.length == 0) continue;
                        rig.Touched.Add(b.propertyName);
                        if (curve.keys.Any(k => !Mathf.Approximately(k.value, curve[0].value)))
                        {
                            moving = true;
                            if (b.propertyName.StartsWith("blendShape.")) rig.Blink.Add(b.propertyName);
                        }
                        else if (b.propertyName.StartsWith("blendShape.") && curve[0].value > 0.5f) shows = true;
                    }
                    // FaceEmo が自動で作り直すクリップは、元のクリップと重なるので並べない
                    if (!moving && shows && !clip.name.StartsWith("zAutogenerated") && !rig.Clips.Contains(clip)) rig.Clips.Add(clip);
                }
            // 同じ名前（FaceEmo が取り込んだ写しなど）は、値を多く持つ方だけにする
            var unique = rig.Clips.GroupBy(c => c.name).Select(g => g.OrderByDescending(c => rig.ValuesOf(c).Count).First()).OrderBy(c => c.name, StringComparer.Ordinal).ToList();
            rig.Clips.Clear();
            rig.Clips.AddRange(unique);
            return rig;
        }

        /// <summary>FX に入るコントローラーと、その中のクリップの場所の頭に付く道順</summary>
        private static IEnumerable<(RuntimeAnimatorController Controller, string Prefix)> Controllers(VRCAvatarDescriptor avatar)
        {
            if (avatar.customizeAnimationLayers)
                foreach (var layer in avatar.baseAnimationLayers)
                    if (layer.type == VRCAvatarDescriptor.AnimLayerType.FX && layer.animatorController != null) yield return (layer.animatorController, "");
            foreach (var merge in avatar.GetComponentsInChildren<ModularAvatarMergeAnimator>(true).Where(RigBoardTool.Live))
            {
                if (merge.animator == null || merge.layerType != VRCAvatarDescriptor.AnimLayerType.FX || merge.gameObject.name == HolderName) continue;
                var prefix = "";
                if (merge.pathMode == MergeAnimatorPathMode.Relative)
                {
                    var root = merge.relativePathRoot.Get(merge);
                    prefix = AnimationUtility.CalculateTransformPath(root != null ? root.transform : merge.transform, avatar.transform);
                    if (prefix.Length > 0) prefix += "/";
                }
                yield return (merge.animator, prefix);
            }
            foreach (var fury in RigBoardFury.Fx(avatar)) yield return fury;
        }

        public EditorCurveBinding Binding(string property) => EditorCurveBinding.FloatCurve(Path, typeof(SkinnedMeshRenderer), property);

        /// <summary>表情を付けていないとき（シーンでの今の顔）の値</summary>
        public float Base(string property)
        {
            if (!property.StartsWith("blendShape.")) return AnimationUtility.GetFloatValue(Avatar.gameObject, Binding(property), out var value) ? value : 0f;
            var i = Face.sharedMesh.GetBlendShapeIndex(property.Substring(11));
            return i < 0 ? 0f : Face.GetBlendShapeWeight(i);
        }

        /// <summary>クリップの、この顔に使える値</summary>
        public Dictionary<string, float> ValuesOf(AnimationClip clip)
        {
            var known = new HashSet<string>(Shapes.Select(s => s.Property));
            var result = new Dictionary<string, float>();
            foreach (var b in AnimationUtility.GetCurveBindings(clip))
            {
                // ほかの場所（別の階層の Body など）を動かすクリップでも、メッシュの名前が同じなら使う
                if (b.path.Split('/').Last() != Face.name || !known.Contains(b.propertyName) && !b.propertyName.StartsWith("material.")) continue;
                var curve = AnimationUtility.GetEditorCurve(clip, b);
                if (curve != null && curve.length > 0) result[b.propertyName] = curve[curve.length - 1].value;
            }
            return result;
        }

        // ---------------------------------------------------------------------
        // 作った表情のファイル
        // ---------------------------------------------------------------------

        public static string FolderOf(VRCAvatarDescriptor avatar) => RigBoardMaterials.FolderOf(avatar) + "/Faces";

        public static List<RigBoardFace> All(VRCAvatarDescriptor avatar)
        {
            var folder = FolderOf(avatar);
            if (!AssetDatabase.IsValidFolder(folder)) return new List<RigBoardFace>();
            return AssetDatabase.FindAssets("t:" + nameof(RigBoardFace), new[] { folder })
                .Select(g => AssetDatabase.LoadAssetAtPath<RigBoardFace>(AssetDatabase.GUIDToAssetPath(g)))
                .Where(f => f != null).OrderBy(f => f.name, StringComparer.CurrentCulture).ToList();
        }

        public RigBoardFace Create(string name, Dictionary<string, float> values)
        {
            var folder = FolderOf(Avatar);
            Directory.CreateDirectory(folder);
            AssetDatabase.Refresh();
            var face = ScriptableObject.CreateInstance<RigBoardFace>();
            foreach (var v in values) face.Set(v.Key, v.Value);
            AssetDatabase.CreateAsset(face, AssetDatabase.GenerateUniqueAssetPath($"{folder}/{RigBoardMaterials.FileName(name)}.asset"));
            return face;
        }

        /// <summary>手の形を割り当てる。1 つの手の形に表情は 1 つなので、ほかの表情からは外す</summary>
        public static void Assign(List<RigBoardFace> faces, RigBoardFace face, bool left, int gesture, bool on)
        {
            Undo.RecordObjects(faces.ToArray<UnityEngine.Object>(), "リグボード: 手の形");
            foreach (var f in faces)
            {
                var keep = f == face && on ? 1 << gesture : 0;
                if (left) f.Left = f.Left & ~(1 << gesture) | keep;
                else f.Right = f.Right & ~(1 << gesture) | keep;
                EditorUtility.SetDirty(f);
            }
        }

        // ---------------------------------------------------------------------
        // アバターに組み込む（元の表情の上に重ねる。FaceEmo や元のファイルは変えない）
        // ---------------------------------------------------------------------

        private static string ControllerPath(VRCAvatarDescriptor avatar) => FolderOf(avatar) + "/" + HolderName + ".controller";

        public static ModularAvatarMergeAnimator HolderOf(VRCAvatarDescriptor avatar) =>
            avatar.GetComponentsInChildren<ModularAvatarMergeAnimator>(true).FirstOrDefault(m => m.gameObject.name == HolderName);

        /// <summary>書き出すときの全部の値</summary>
        private Dictionary<string, float> FullValues(RigBoardFace face)
        {
            var values = face.ToTable();
            foreach (var property in Touched.Concat(face.HoldBlink ? Blink : Enumerable.Empty<string>()))
                if (!values.ContainsKey(property)) values[property] = Base(property);
            if (!face.HoldBlink)
                foreach (var property in Blink) values.Remove(property);
            return values;
        }

        /// <summary>組み込んだ内容の目印。今の内容と違えば「まだ反映していない」と分かる</summary>
        private string Signature(List<RigBoardFace> faces)
        {
            var text = new System.Text.StringBuilder();
            foreach (var f in faces.Where(Used))
            {
                text.Append($"\n{f.name}|{f.Left}|{f.Right}|{f.InMenu}|{f.HoldBlink}|{f.HoldMouth}|");
                foreach (var v in FullValues(f).OrderBy(v => v.Key, StringComparer.Ordinal)) text.Append(v.Key).Append('=').Append(v.Value.ToString("0.###")).Append(';');
            }
            foreach (var c in ReadyConditions(faces)) text.Append($"\n条件|{(c.LeftNot ? "以外" : "")}{c.Left}|{(c.RightNot ? "以外" : "")}{c.Right}|{c.Face.name}");
            return "RigBoardFace:" + Hash128.Compute(text.ToString());
        }

        private bool Used(RigBoardFace f) => f.Left != 0 || f.Right != 0 || f.InMenu || ReadyConditions(new List<RigBoardFace> { f }).Count > 0;

        public bool UpToDate(List<RigBoardFace> faces)
        {
            var importer = AssetImporter.GetAtPath(ControllerPath(Avatar));
            var holder = HolderOf(Avatar);
            if (!faces.Any(Used)) return holder == null;
            return holder != null && importer != null && importer.userData == Signature(faces);
        }

        // ---------------------------------------------------------------------
        // FaceEmo を使っているアバターでは、FaceEmo の設定へ書き込む
        // ---------------------------------------------------------------------

        /// <summary>反映した内容の目印。FaceEmo が作る動きで変わる値（元からある表情が触る値）は入れない</summary>
        private string FaceEmoSignature(List<RigBoardFace> faces)
        {
            var text = new System.Text.StringBuilder();
            foreach (var f in faces.Where(Used))
            {
                text.Append($"\n{f.name}|{f.Left}|{f.Right}|{f.InMenu}|{f.HoldBlink}|{f.HoldMouth}|");
                foreach (var v in f.ToTable().OrderBy(v => v.Key, StringComparer.Ordinal)) text.Append(v.Key).Append('=').Append(v.Value.ToString("0.###")).Append(';');
            }
            foreach (var c in ReadyConditions(faces)) text.Append($"\n条件|{(c.LeftNot ? "以外" : "")}{c.Left}|{(c.RightNot ? "以外" : "")}{c.Right}|{c.Face.name}");
            return Hash128.Compute(text.ToString()).ToString();
        }

        public bool UpToDateInFaceEmo(List<RigBoardFace> faces, GameObject launcher)
        {
            var ours = RigBoardFaceEmo.HasOurs(launcher);
            if (HolderOf(Avatar) != null) return false;
            if (!faces.Any(Used)) return !ours;
            var rules = RigBoardRules.Load(Avatar);
            return ours && rules != null && rules.FaceEmoSignature == FaceEmoSignature(faces) && RigBoardFaceEmo.Applied(launcher) && Avatar.transform.Find("FaceEmoPrefab") != null;
        }

        /// <summary>表情を FaceEmo へ書き込み、アバターに適用する。戻り値は、できなかった理由（できたら null）と、反映した数</summary>
        public (string Error, int Count) InstallToFaceEmo(List<RigBoardFace> faces, GameObject launcher)
        {
            var used = faces.Where(Used).ToList();
            if (used.Count == 0 && !RigBoardFaceEmo.HasOurs(launcher))
            {
                Remove();
                return (null, 0);
            }
            foreach (var face in used) Export(face);
            var rules = RigBoardRules.LoadOrCreate(Avatar);
            var usual = rules.FaceEmoUsual;
            var error = RigBoardFaceEmo.WriteFaces(launcher, used, ReadyConditions(used), ref usual);
            if (error != null) return (error, 0);
            rules.FaceEmoUsual = usual;
            EditorUtility.SetDirty(rules);
            error = RigBoardFaceEmo.Apply(launcher);
            if (error == null)
            {
                rules.FaceEmoSignature = FaceEmoSignature(faces);
                Remove(); // 前に重ねていた分が残ると、FaceEmo の表情が隠れる
            }
            AssetDatabase.SaveAssetIfDirty(rules);
            return (error, used.Count);
        }

        public void Remove()
        {
            var holder = HolderOf(Avatar);
            if (holder != null) Undo.DestroyObjectImmediate(holder.gameObject);
        }

        /// <summary>表情をアバターに組み込む。使う表情がなければ外す。戻り値は組み込んだ数</summary>
        public int Install(List<RigBoardFace> faces)
        {
            var used = faces.Where(Used).ToList();
            if (used.Count == 0)
            {
                Remove();
                return 0;
            }
            foreach (var face in used) Export(face);
            var controller = BuildController(used);

            var merge = HolderOf(Avatar);
            if (merge == null)
            {
                var made = new GameObject(HolderName);
                Undo.RegisterCreatedObjectUndo(made, "リグボード: 表情を反映");
                made.transform.SetParent(Avatar.transform, false);
                merge = Undo.AddComponent<ModularAvatarMergeAnimator>(made);
            }
            Undo.RecordObject(merge, "リグボード: 表情を反映");
            merge.animator = controller;
            merge.layerType = VRCAvatarDescriptor.AnimLayerType.FX;
            merge.pathMode = MergeAnimatorPathMode.Absolute;
            merge.matchAvatarWriteDefaults = true;
            merge.layerPriority = 1000; // ほかの表情より後（上）に重ねる
            RigBoardBody.Changed(merge);
            BuildMenu(merge.gameObject, used.Where(f => f.InMenu).ToList());
            foreach (var face in faces) AssetDatabase.SaveAssetIfDirty(face);
            var rules = RigBoardRules.Load(Avatar);
            if (rules != null) AssetDatabase.SaveAssetIfDirty(rules);
            return used.Count;
        }

        public AnimationClip Export(RigBoardFace face)
        {
            var clip = face.Clip;
            if (clip == null)
            {
                clip = new AnimationClip();
                var path = AssetDatabase.GetAssetPath(face);
                AssetDatabase.CreateAsset(clip, AssetDatabase.GenerateUniqueAssetPath(path.Substring(0, path.Length - ".asset".Length) + ".anim"));
                face.Clip = clip;
                EditorUtility.SetDirty(face);
            }
            clip.ClearCurves();
            var values = FullValues(face).ToList();
            AnimationUtility.SetEditorCurves(clip, values.Select(v => Binding(v.Key)).ToArray(), values.Select(v => AnimationCurve.Constant(0f, 1f / 60f, v.Value)).ToArray());
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssetIfDirty(clip);
            AssetDatabase.SaveAssetIfDirty(face);
            return clip;
        }

        private AnimatorController BuildController(List<RigBoardFace> faces)
        {
            // 同じファイルを使い回す（シーンからの参照が切れないように、中身だけ作り直す）
            var path = ControllerPath(Avatar);
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            if (controller == null)
            {
                controller = new AnimatorController();
                AssetDatabase.CreateAsset(controller, path);
            }
            else
            {
                controller.layers = Array.Empty<AnimatorControllerLayer>();
                controller.parameters = Array.Empty<AnimatorControllerParameter>();
                foreach (var old in AssetDatabase.LoadAllAssetsAtPath(path))
                    if (old != null && old != controller) UnityEngine.Object.DestroyImmediate(old, true);
            }
            controller.AddParameter(Parameter, AnimatorControllerParameterType.Int);
            controller.AddParameter("GestureLeft", AnimatorControllerParameterType.Int);
            controller.AddParameter("GestureRight", AnimatorControllerParameterType.Int);
            controller.AddLayer(HolderName);
            var layers = controller.layers;
            layers[0].defaultWeight = 1f;
            controller.layers = layers;
            var machine = controller.layers[0].stateMachine;

            // 何もしない状態。下の表情（FaceEmo や元の表情）がそのまま出る
            var wait = machine.AddState("待機", new Vector3(300f, 0f));
            machine.defaultState = wait;
            var release = machine.AddState("解除", new Vector3(300f, 60f));
            Track(release, VRC_AnimatorTrackingControl.TrackingType.Tracking, VRC_AnimatorTrackingControl.TrackingType.Tracking);

            var menu = faces.Where(f => f.InMenu).ToList();
            var states = new List<AnimatorState>();
            foreach (var face in faces)
            {
                var state = machine.AddState(face.name.Replace('.', '_'), new Vector3(600f, states.Count * 60f));
                state.motion = face.Clip;
                Track(state, face.HoldBlink ? VRC_AnimatorTrackingControl.TrackingType.Animation : VRC_AnimatorTrackingControl.TrackingType.Tracking,
                    face.HoldMouth ? VRC_AnimatorTrackingControl.TrackingType.Animation : VRC_AnimatorTrackingControl.TrackingType.Tracking);
                states.Add(state);
                if (face.InMenu) Conditions(machine.AddAnyStateTransition(state), new[] { (AnimatorConditionMode.Equals, menu.IndexOf(face) + 1, Parameter) });
            }

            // 左手の形ごとに、右手の形で何が出るかを調べて線にする。名指しされていない左手の形は、まとめて 1 つに扱う
            var conditions = ReadyConditions(faces);
            var named = Bits(faces.Aggregate(0, (a, f) => a | f.Left) | conditions.Aggregate(0, (a, c) => a | c.Left));
            void Go(int winner, (AnimatorConditionMode, int, string)[] when)
            {
                if (winner >= 0) Conditions(machine.AddAnyStateTransition(states[winner]), when);
                else // 出す表情がなければ、出ている表情を解除する（待機中は何もしない）
                    foreach (var state in states) Conditions(state.AddTransition(release), when);
            }
            foreach (var left in named.Append(0))
            {
                var hand = new[] { (AnimatorConditionMode.Equals, 0, Parameter) }
                    .Concat(left != 0 ? new[] { (AnimatorConditionMode.Equals, left, "GestureLeft") } : named.Select(l => (AnimatorConditionMode.NotEqual, l, "GestureLeft"))).ToList();
                var usual = Winner(faces, conditions, left, 0);
                var special = Enumerable.Range(1, 7).Where(r => Winner(faces, conditions, left, r) != usual).ToList();
                var others = hand.Concat(special.Select(r => (AnimatorConditionMode.NotEqual, r, "GestureRight"))).ToArray();
                Go(usual, others);
                foreach (var r in special) Go(Winner(faces, conditions, left, r), hand.Append((AnimatorConditionMode.Equals, r, "GestureRight")).ToArray());
            }
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssetIfDirty(controller);
            var importer = AssetImporter.GetAtPath(path);
            importer.userData = Signature(faces);
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
        }

        /// <summary>その両手の形で出る表情の番号。優先は 条件（上から）→ 左手 → 右手。なければ -1</summary>
        private static int Winner(List<RigBoardFace> faces, List<RigBoardCondition> conditions, int left, int right)
        {
            var condition = conditions.Find(c => c.Fits(left, right));
            if (condition != null) return faces.IndexOf(condition.Face);
            var byLeft = left == 0 ? -1 : faces.FindIndex(f => (f.Left & 1 << left) != 0);
            return byLeft >= 0 || right == 0 ? byLeft : faces.FindIndex(f => (f.Right & 1 << right) != 0);
        }

        private List<RigBoardCondition> ReadyConditions(List<RigBoardFace> faces)
        {
            var rules = RigBoardRules.Load(Avatar);
            return rules == null ? new List<RigBoardCondition>() : rules.Conditions.Where(c => c.Ready && faces.Contains(c.Face)).ToList();
        }

        private static List<int> Bits(int mask) => Enumerable.Range(1, 7).Where(g => (mask & 1 << g) != 0).ToList();

        private static void Conditions(AnimatorStateTransition t, (AnimatorConditionMode Mode, int Value, string Name)[] conditions)
        {
            t.hasExitTime = false;
            t.hasFixedDuration = true;
            t.duration = 0.1f;
            t.canTransitionToSelf = false;
            foreach (var (mode, value, name) in conditions) t.AddCondition(mode, value, name);
        }

        private static void Track(AnimatorState state, VRC_AnimatorTrackingControl.TrackingType eyes, VRC_AnimatorTrackingControl.TrackingType mouth)
        {
            var control = state.AddStateMachineBehaviour<VRCAnimatorTrackingControl>();
            control.trackingEyes = eyes;
            control.trackingMouth = mouth;
        }

        /// <summary>メニューに使う同期の容量（ビット）</summary>
        public static int MenuBits(int count) => count == 0 ? 0 : Mathf.Max(2, Mathf.CeilToInt(Mathf.Log(count + 1, 2f)));

        private static void BuildMenu(GameObject holder, List<RigBoardFace> faces)
        {
            foreach (var child in holder.transform.Cast<Transform>().ToList()) Undo.DestroyObjectImmediate(child.gameObject);
            var old = new Component[] { holder.GetComponent<ModularAvatarMenuItem>(), holder.GetComponent<ModularAvatarParameters>() };
            foreach (var c in old)
                if (c != null) Undo.DestroyObjectImmediate(c);
            // メニューのノードで決めた置き場所が外れないように、メニューに足す部品は作り直さずに使い続ける
            var installer = holder.GetComponent<ModularAvatarMenuInstaller>();
            if (faces.Count == 0)
            {
                if (installer != null) Undo.DestroyObjectImmediate(installer);
                return;
            }
            var parameters = Undo.AddComponent<ModularAvatarParameters>(holder);
            parameters.parameters.Add(new ParameterConfig
            {
                nameOrPrefix = Parameter, remapTo = "", syncType = ParameterSyncType.Int, bitWidth = MenuBits(faces.Count), saved = false, defaultValue = 0f, hasExplicitDefaultValue = true,
            });
            if (installer == null) Undo.AddComponent<ModularAvatarMenuInstaller>(holder);
            var root = Undo.AddComponent<ModularAvatarMenuItem>(holder);
            root.Control = new VRCExpressionsMenu.Control { name = HolderName, type = VRCExpressionsMenu.Control.ControlType.SubMenu };
            root.MenuSource = SubmenuSource.Children;
            for (int i = 0; i < faces.Count; i++)
            {
                var child = new GameObject(faces[i].name);
                Undo.RegisterCreatedObjectUndo(child, "リグボード: 表情を反映");
                child.transform.SetParent(holder.transform, false);
                var item = Undo.AddComponent<ModularAvatarMenuItem>(child);
                item.Control = new VRCExpressionsMenu.Control
                {
                    name = faces[i].name, type = VRCExpressionsMenu.Control.ControlType.Toggle, value = i + 1,
                    parameter = new VRCExpressionsMenu.Control.Parameter { name = Parameter },
                };
                item.isSaved = false;
                item.automaticValue = false;
            }
        }
    }
}
