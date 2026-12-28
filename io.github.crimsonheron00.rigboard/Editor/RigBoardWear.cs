using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using nadena.dev.modular_avatar.core;
using nadena.dev.modular_avatar.core.editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;

namespace RigBoard
{
    /// <summary>アバターに元からあるメニューの入切（K02 の Top など）。初期値が、ゲーム内での最初の表示になる</summary>
    public sealed class WearSwitch
    {
        public string Parameter;
        public ModularAvatarParameters Holder;
        public int Index;
        /// <summary>切り替わる物と、値が「入」のときに表示するか</summary>
        public readonly Dictionary<string, bool> Targets = new Dictionary<string, bool>();
        public bool Default => Holder.parameters[Index].defaultValue > 0.5f;
    }

    /// <summary>服・小物 1 つ</summary>
    public sealed class WearItem
    {
        public GameObject Object;
        public string Path;
        public string Label;
        public string Category;
        /// <summary>服の骨を体の骨につなぐ物（MA Merge Armature・VRCFury の Armature Link）が付いている</summary>
        public bool Outfit;
        /// <summary>仕掛け（アニメーター）を持っている。隠すと機能も止まる</summary>
        public bool Gimmick;
        /// <summary>置き場所を変えられる（体の骨で形が決まるメッシュではない）</summary>
        public bool Movable;
        public WearSwitch Switch;
        /// <summary>リグボードが付けたメニューの入切</summary>
        public ModularAvatarObjectToggle Entry;
        /// <summary>VRCFury の入切</summary>
        public FurySwitch Fury;
        /// <summary>VRCFury の Armature Link（小物用。中の骨をつながない物）</summary>
        public FuryLink Link;
        /// <summary>ほかの人・ツールが付けた入切で、ここでは変えられない物</summary>
        public bool OtherToggle;
        public readonly List<Renderer> Renderers = new List<Renderer>();

        public bool Shown => Object.activeSelf;
        public bool Uploaded => !Object.CompareTag("EditorOnly");
    }

    public sealed class RigBoardWear
    {
        public const string HolderName = "リグボードの衣装";
        public static readonly string[] Categories = { "服", "髪", "耳", "尻尾", "小物" };

        public VRCAvatarDescriptor Avatar;
        public readonly List<WearItem> Items = new List<WearItem>();
        public readonly List<WearSwitch> Switches = new List<WearSwitch>();
        public List<FurySwitch> Furies = new List<FurySwitch>();
        /// <summary>貫通対策の「縮める」シェイプを持つ体</summary>
        public SkinnedMeshRenderer Body;
        public readonly List<string> Shrinks = new List<string>();

        private static readonly Dictionary<string, string> Labels = new Dictionary<string, string>
        {
            { "top", "上着" }, { "tops", "上着" }, { "skirt", "スカート" }, { "shoes", "靴" }, { "tail", "尻尾" }, { "twintail", "ツインテール" }, { "socks", "靴下" }, { "gloves", "手袋" },
        };

        private static readonly Dictionary<string, string> ShrinkLabels = new Dictionary<string, string>
        {
            { "hip", "腰" }, { "ass", "お尻" }, { "spine", "お腹" }, { "chest", "胸まわり" }, { "chest2", "胸まわり 2" }, { "neck", "首" }, { "bust", "胸" }, { "shoulder", "肩" }, { "upperarm", "上腕" },
            { "elbo", "ひじ" }, { "elbow", "ひじ" }, { "lowerarm", "前腕" }, { "wrist", "手首" }, { "hand", "手" }, { "upperleg", "太もも" }, { "knee", "ひざ" }, { "lowerleg", "すね" }, { "ankle", "足首" }, { "foot", "足" }, { "toe", "つま先" }, { "earing", "耳飾りの所" },
        };

        public static string ShrinkLabel(string name)
        {
            var stem = Regex.Replace(name, "^shrink[_ ]?", "", RegexOptions.IgnoreCase);
            return ShrinkLabels.TryGetValue(stem.ToLowerInvariant(), out var label) ? label : stem;
        }

        // ---------------------------------------------------------------------
        // 読む
        // ---------------------------------------------------------------------

        /// <summary>コントローラーが入切する物（中身は変わらないので、読んだ結果を使い回す）</summary>
        private static readonly Dictionary<AnimatorController, List<(string Parameter, string Path, bool WhenOn)>> Cache = new Dictionary<AnimatorController, List<(string, string, bool)>>();

        public static void ForgetCache() => Cache.Clear();

        private static List<(string Parameter, string Path, bool WhenOn)> SwitchesOf(AnimatorController controller)
        {
            if (Cache.TryGetValue(controller, out var found)) return found;
            found = new List<(string, string, bool)>();
            foreach (var machine in controller.layers.Select(l => l.stateMachine).Where(m => m != null))
            {
                var into = machine.anyStateTransitions.Cast<AnimatorTransitionBase>().Concat(machine.entryTransitions).Concat(machine.states.SelectMany(s => s.state.transitions))
                    .Where(t => t.destinationState != null && t.conditions.Length == 1
                                && (t.conditions[0].mode == AnimatorConditionMode.If || t.conditions[0].mode == AnimatorConditionMode.IfNot));
                foreach (var t in into)
                {
                    if (!(t.destinationState.motion is AnimationClip clip)) continue;
                    var on = t.conditions[0].mode == AnimatorConditionMode.If;
                    foreach (var b in AnimationUtility.GetCurveBindings(clip))
                    {
                        if (b.type != typeof(GameObject) || b.propertyName != "m_IsActive") continue;
                        var entry = (t.conditions[0].parameter, b.path, AnimationUtility.GetEditorCurve(clip, b).Evaluate(clip.length) > 0.5f == on);
                        if (!found.Contains(entry)) found.Add(entry);
                    }
                }
            }
            // 入と切で同じ表示になる物は、その値で切り替わるとは言えないので外す
            found = found.GroupBy(f => (f.Parameter, f.Path)).Where(g => g.Count() == 1).Select(g => g.First()).ToList();
            Cache[controller] = found;
            return found;
        }

        public static RigBoardWear Read(VRCAvatarDescriptor avatar)
        {
            var wear = new RigBoardWear { Avatar = avatar };
            if (avatar == null) return wear;
            wear.ReadBody();
            wear.ReadSwitches();
            wear.ReadItems();
            return wear;
        }

        private static IEnumerable<string> ShapeNames(Mesh mesh) => Enumerable.Range(0, mesh.blendShapeCount).Select(mesh.GetBlendShapeName);

        private void ReadBody()
        {
            var best = 0;
            foreach (var r in Avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (r.sharedMesh == null) continue;
                var names = ShapeNames(r.sharedMesh).Where(n => n.StartsWith("shrink", StringComparison.OrdinalIgnoreCase)).ToList();
                if (names.Count <= best) continue;
                best = names.Count;
                Body = r;
                Shrinks.Clear();
                // 左右別の物は、両方まとめた物があれば省く
                Shrinks.AddRange(names.Where(n => !Regex.IsMatch(n, "_(L|R)$") || !names.Contains(n.Substring(0, n.Length - 2))));
            }
        }

        private void ReadSwitches()
        {
            var holders = Avatar.GetComponentsInChildren<ModularAvatarParameters>(true).Where(RigBoardTool.Live).ToArray();
            foreach (var merge in Avatar.GetComponentsInChildren<ModularAvatarMergeAnimator>(true).Where(RigBoardTool.Live))
            {
                if (!(merge.animator is AnimatorController controller)) continue;
                var list = SwitchesOf(controller);
                if (list.Count == 0) continue;
                var prefix = "";
                if (merge.pathMode == MergeAnimatorPathMode.Relative)
                {
                    var root = merge.relativePathRoot.Get(merge);
                    prefix = PathOf(root != null ? root.transform : merge.transform);
                    if (prefix.Length > 0) prefix += "/";
                }
                foreach (var group in list.GroupBy(s => s.Parameter))
                    foreach (var holder in holders)
                    {
                        var index = holder.parameters.FindIndex(p => p.nameOrPrefix == group.Key && !p.isPrefix && p.syncType == ParameterSyncType.Bool);
                        if (index < 0) continue;
                        var s = Switches.Find(x => x.Holder == holder && x.Index == index);
                        if (s == null) Switches.Add(s = new WearSwitch { Parameter = group.Key, Holder = holder, Index = index });
                        foreach (var (_, path, whenOn) in group) s.Targets[prefix + path] = whenOn;
                        break;
                    }
            }
        }

        private string PathOf(Transform t) => AnimationUtility.CalculateTransformPath(t, Avatar.transform);

        private void ReadItems()
        {
            var root = Avatar.transform;
            var animator = Avatar.GetComponent<Animator>();
            var hips = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
            Transform armature = hips;
            while (armature != null && armature.parent != root) armature = armature.parent;

            var toggles = Avatar.GetComponentsInChildren<ModularAvatarObjectToggle>(true).Where(RigBoardTool.Live).ToArray();
            Furies = RigBoardFury.Switches(Avatar);
            var links = RigBoardFury.Links(Avatar.gameObject);
            var fulls = RigBoardFury.Parts(Avatar.gameObject, "FullController");
            foreach (var r in Avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (r == Avatar.VisemeSkinnedMesh || r == Body) continue;
                var top = r.transform;
                if (armature != null && top.IsChildOf(armature))
                {
                    // 骨に直接置いた小物。まとまり（プレハブ）があればその根元
                    var prefab = PrefabUtility.GetNearestPrefabInstanceRoot(r.gameObject);
                    if (prefab != null && prefab != Avatar.gameObject && prefab.transform != armature && prefab.transform.IsChildOf(armature) && !hips.IsChildOf(prefab.transform)) top = prefab.transform;
                }
                else
                    while (top.parent != null && top.parent != root) top = top.parent;
                if (top == root) continue;
                var item = Items.Find(i => i.Object == top.gameObject);
                if (item == null)
                {
                    item = new WearItem { Object = top.gameObject, Path = PathOf(top) };
                    item.Outfit = top.GetComponentInChildren<ModularAvatarMergeArmature>(true) != null || links.Any(l => l.Recursive && l.Part.Component.transform.IsChildOf(top));
                    item.Link = links.Find(l => !l.Recursive && l.Bone.IsChildOf(top));
                    item.Gimmick = top.GetComponentInChildren<ModularAvatarMergeAnimator>(true) != null || top.GetComponentInChildren<ModularAvatarParameters>(true) != null || fulls.Any(f => f.Component.transform.IsChildOf(top));
                    item.Switch = Switches.Find(s => s.Targets.ContainsKey(item.Path));
                    foreach (var toggle in toggles)
                    {
                        if (!toggle.Objects.Any(o => o.Object != null && o.Object.Get(toggle) == item.Object)) continue;
                        if (IsOurs(toggle)) item.Entry = toggle;
                        else item.OtherToggle = true;
                    }
                    var fury = Furies.Where(f => f.Targets.ContainsKey(item.Object)).ToList();
                    // 2 つ以上の入切が動かす物は、どちらの初期値で決まるか分からないので、ここでは変えない
                    if (fury.Count == 1 && fury[0].Simple && item.Switch == null && item.Entry == null && !item.OtherToggle) item.Fury = fury[0];
                    else if (fury.Count > 0) item.OtherToggle = true;
                    var name = item.Switch?.Parameter;
                    item.Label = name != null ? Labels.TryGetValue(name.ToLowerInvariant(), out var label) ? label : name : item.Object.name;
                    // 1 つの入切で複数の物が動くときは、見分けられるように元の名前も出す
                    if (item.Switch != null && item.Switch.Targets.Count > 1) item.Label += "・" + item.Object.name;
                    var category = item.Outfit ? "服" : RigBoardModel.CategoryOf(item.Object.name) ?? (name != null ? RigBoardModel.CategoryOf(name) : null);
                    item.Category = Categories.Contains(category) ? category : "小物";
                    Items.Add(item);
                }
                item.Renderers.Add(r);
            }
            foreach (var item in Items)
                item.Movable = !item.Outfit && !item.Gimmick && item.Link == null && item.Renderers.All(r => !(r is SkinnedMeshRenderer s) || s.bones.All(b => b == null || b.IsChildOf(item.Object.transform)));
            var sorted = Items.OrderBy(i => Array.IndexOf(Categories, i.Category)).ToList();
            Items.Clear();
            Items.AddRange(sorted);
        }

        private bool IsOurs(Component c) => c.transform.parent != null && c.transform.parent.parent == Avatar.transform && c.transform.parent.name == HolderName;

        // ---------------------------------------------------------------------
        // 表示・アップロード
        // ---------------------------------------------------------------------

        /// <summary>表示を切り替える。メニューが動かしている物は、メニューの初期値も合わせる（ゲームに入ったときに戻らないように）</summary>
        public void Show(WearItem item, bool on)
        {
            if (item.Switch != null)
            {
                var value = item.Switch.Targets[item.Path] == on;
                Undo.RecordObject(item.Switch.Holder, "リグボード: 表示");
                var config = item.Switch.Holder.parameters[item.Switch.Index];
                config.defaultValue = value ? 1f : 0f;
                config.hasExplicitDefaultValue = true;
                item.Switch.Holder.parameters[item.Switch.Index] = config;
                RigBoardBody.Changed(item.Switch.Holder);
                foreach (var target in item.Switch.Targets)
                {
                    var t = Avatar.transform.Find(target.Key);
                    if (t != null) SetActive(t.gameObject, target.Value == value);
                }
            }
            if (item.Fury != null) RigBoardFury.Show(item.Fury, item.Object, on, Furies);
            SetActive(item.Object, on);
            if (item.Entry != null) Configure(item);
        }

        private static void SetActive(GameObject g, bool on)
        {
            if (g.activeSelf == on) return;
            Undo.RecordObject(g, "リグボード: 表示");
            g.SetActive(on);
            RigBoardBody.Changed(g);
        }

        /// <summary>アップロードに含めるか（含めない物は EditorOnly タグを付ける。VRChat 側で消える）</summary>
        public static void SetUploaded(WearItem item, bool on)
        {
            Undo.RecordObject(item.Object, "リグボード: アップロードに含める");
            item.Object.tag = on ? "Untagged" : "EditorOnly";
            RigBoardBody.Changed(item.Object);
        }

        // ---------------------------------------------------------------------
        // メニューの入切（MA Menu Item + Object Toggle）
        // ---------------------------------------------------------------------

        public void AddEntry(WearItem item)
        {
            if (item.Entry != null) return;
            var holder = Avatar.transform.Find(HolderName);
            if (holder == null)
            {
                var made = new GameObject(HolderName);
                Undo.RegisterCreatedObjectUndo(made, "リグボード: メニューに入切");
                holder = made.transform;
                holder.SetParent(Avatar.transform, false);
                Undo.AddComponent<ModularAvatarMenuInstaller>(made);
                var root = Undo.AddComponent<ModularAvatarMenuItem>(made);
                root.Control = new VRCExpressionsMenu.Control { name = HolderName, type = VRCExpressionsMenu.Control.ControlType.SubMenu };
                root.MenuSource = SubmenuSource.Children;
            }
            var used = holder.GetComponentsInChildren<ModularAvatarMenuItem>(true).Select(m => m.Control?.parameter?.name).ToList();
            var parameter = "RigBoard/Wear/" + item.Object.name;
            for (int i = 2; used.Contains(parameter); i++) parameter = $"RigBoard/Wear/{item.Object.name} {i}";
            var child = new GameObject(item.Label);
            Undo.RegisterCreatedObjectUndo(child, "リグボード: メニューに入切");
            child.transform.SetParent(holder, false);
            var menu = Undo.AddComponent<ModularAvatarMenuItem>(child);
            menu.Control = new VRCExpressionsMenu.Control
            {
                name = item.Label, type = VRCExpressionsMenu.Control.ControlType.Toggle, value = 1f, parameter = new VRCExpressionsMenu.Control.Parameter { name = parameter },
            };
            menu.isSynced = menu.isSaved = true;
            menu.automaticValue = false;
            item.Entry = Undo.AddComponent<ModularAvatarObjectToggle>(child);
            Configure(item);
        }

        /// <summary>「入 = 表示」になるように、今の表示に合わせて組む（切ったとき・入れたときだけ、今と逆にする）</summary>
        private static void Configure(WearItem item)
        {
            var shown = item.Object.activeSelf;
            var menu = item.Entry.GetComponent<ModularAvatarMenuItem>();
            Undo.RecordObjects(new Object[] { item.Entry, menu }, "リグボード: メニューの入切");
            item.Entry.Inverted = shown;
            item.Entry.Objects = new List<ToggledObject> { new ToggledObject { Object = new AvatarObjectReference(item.Object), Active = !shown } };
            menu.isDefault = shown;
            RigBoardBody.Changed(item.Entry);
            RigBoardBody.Changed(menu);
        }

        public static void RemoveEntry(WearItem item)
        {
            if (item.Entry == null) return;
            var holder = item.Entry.transform.parent;
            Undo.DestroyObjectImmediate(item.Entry.gameObject);
            if (holder.childCount == 0) Undo.DestroyObjectImmediate(holder.gameObject);
            item.Entry = null;
        }

        // ---------------------------------------------------------------------
        // 着せる・付ける・外す
        // ---------------------------------------------------------------------

        private Transform Bone(HumanBodyBones bone)
        {
            var animator = Avatar.GetComponent<Animator>();
            return animator != null && animator.isHuman ? animator.GetBoneTransform(bone) : null;
        }

        /// <summary>服や小物をアバターに入れる。骨のある服は MA の Setup Outfit（VRCFury の Armature Link が付いていれば、そのまま）、それ以外は選んだ骨に付ける。戻り値は入れた物</summary>
        public GameObject Add(GameObject source, HumanBodyBones bone, out bool outfit)
        {
            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            GameObject added;
            if (EditorUtility.IsPersistent(source))
            {
                added = (GameObject)PrefabUtility.InstantiatePrefab(source, Avatar.transform);
                Undo.RegisterCreatedObjectUndo(added, "リグボード: 着せる");
            }
            else
            {
                added = source;
                Undo.SetTransformParent(added.transform, Avatar.transform, "リグボード: 着せる");
            }
            var bones = added.GetComponentsInChildren<SkinnedMeshRenderer>(true).SelectMany(r => r.bones).Where(b => b != null).ToList();
            var hips = added.GetComponentsInChildren<Transform>(true).Any(t => Regex.IsMatch(t.name, "hips?|pelvis", RegexOptions.IgnoreCase));
            var links = RigBoardFury.Parts(added, "ArmatureLink");
            outfit = added.GetComponentInChildren<ModularAvatarMergeArmature>(true) != null || links.Any(l => l.Flag("recursive")) || links.Count == 0 && bones.Count > 0 && hips;
            if (outfit)
            {
                Undo.RecordObject(added.transform, "リグボード: 着せる");
                added.transform.localPosition = Vector3.zero;
                added.transform.localRotation = Quaternion.identity;
                RigBoardBody.Changed(added.transform);
                // 作者が先に付けている物は、そのまま使う
                if (links.Count == 0 && added.GetComponentInChildren<ModularAvatarMergeArmature>(true) == null) SetupOutfit.SetupOutfitUI(added);
            }
            else if (links.Count == 0 && added.GetComponentInChildren<ModularAvatarBoneProxy>(true) == null)
            {
                var target = Bone(bone);
                var renderers = added.GetComponentsInChildren<Renderer>(true);
                // 自分の原点で作られた小物は、付ける骨の所へ運ぶ。体に合わせて置いてある物は動かさない
                if (target != null && renderers.Length > 0)
                {
                    var bounds = renderers[0].bounds;
                    foreach (var r in renderers.Skip(1)) bounds.Encapsulate(r.bounds);
                    if (Vector3.Distance(bounds.center, Avatar.transform.position) < 0.3f)
                    {
                        Undo.RecordObject(added.transform, "リグボード: 着せる");
                        added.transform.position = target.position;
                        RigBoardBody.Changed(added.transform);
                    }
                }
                Attach(added, target);
            }
            Undo.SetCurrentGroupName("リグボード: 着せる");
            Undo.CollapseUndoOperations(group);
            return added;
        }

        /// <summary>今の見た目の位置のまま、骨に付いて動くようにする（MA Bone Proxy）。null なら外す</summary>
        public static void Attach(GameObject g, Transform bone)
        {
            var proxy = g.GetComponent<ModularAvatarBoneProxy>();
            if (bone == null)
            {
                if (proxy != null) Undo.DestroyObjectImmediate(proxy);
                return;
            }
            if (proxy == null) proxy = Undo.AddComponent<ModularAvatarBoneProxy>(g);
            Undo.RecordObject(proxy, "リグボード: 付ける骨");
            proxy.attachmentMode = BoneProxyAttachmentMode.AsChildKeepWorldPose;
            proxy.target = bone;
            RigBoardBody.Changed(proxy);
        }

        /// <summary>アバターから取り外せるか（後から足した物だけ。元からある物は隠すだけにする）</summary>
        public static bool CanRemove(WearItem item)
        {
            var g = item.Object;
            return PrefabUtility.IsAddedGameObjectOverride(g) || PrefabUtility.IsOutermostPrefabInstanceRoot(g) || item.Outfit && !PrefabUtility.IsPartOfPrefabInstance(g);
        }

        public static void Remove(WearItem item)
        {
            RemoveEntry(item);
            Undo.DestroyObjectImmediate(item.Object);
        }

        // ---------------------------------------------------------------------
        // 貫通対策（着ている間だけ体を縮める。MA Shape Changer）
        // ---------------------------------------------------------------------

        public bool IsShrunk(WearItem item, string shape)
        {
            var changer = item.Object.GetComponent<ModularAvatarShapeChanger>();
            return changer != null && changer.Shapes.Any(s => s.ShapeName == shape && s.Object != null && s.Object.Get(changer) == Body.gameObject);
        }

        public void SetShrink(WearItem item, string shape, bool on)
        {
            var changer = item.Object.GetComponent<ModularAvatarShapeChanger>();
            if (changer == null)
            {
                if (!on) return;
                changer = Undo.AddComponent<ModularAvatarShapeChanger>(item.Object);
            }
            Undo.RecordObject(changer, "リグボード: 体を縮める");
            changer.Shapes.RemoveAll(s => s.ShapeName == shape && s.Object != null && s.Object.Get(changer) == Body.gameObject);
            if (on) changer.Shapes.Add(new ChangedShape { Object = new AvatarObjectReference(Body.gameObject), ShapeName = shape, ChangeType = ShapeChangeType.Set, Value = 100f });
            RigBoardBody.Changed(changer);
            if (changer.Shapes.Count == 0) Undo.DestroyObjectImmediate(changer);
        }
    }
}
