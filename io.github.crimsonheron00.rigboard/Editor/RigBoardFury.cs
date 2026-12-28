using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;

namespace RigBoard
{
    /// <summary>アバターに付いている VRCFury の機能 1 つ</summary>
    public sealed class FuryPart
    {
        public MonoBehaviour Component;
        /// <summary>機能の名前（Toggle・FullController・ArmatureLink・MoveMenuItem など）</summary>
        public string Kind;
        public SerializedObject So;
        /// <summary>機能のデータの場所</summary>
        public string Path;

        public SerializedProperty Get(string name) => So.FindProperty(Path + "." + name);
        public string Text(string name) => Get(name)?.stringValue ?? "";
        public bool Flag(string name) => Get(name)?.boolValue ?? false;
        public IEnumerable<SerializedProperty> List(string name)
        {
            var list = Get(name);
            if (list == null || !list.isArray) yield break;
            for (int i = 0; i < list.arraySize; i++) yield return list.GetArrayElementAtIndex(i);
        }
    }

    /// <summary>VRCFury がメニューに足す項目 1 つ</summary>
    public sealed class FuryItem
    {
        public string Id;
        public FuryPart Part;
        /// <summary>VRCFury が最初に置く道順（/ で区切る。名前の中の / は \/ と書く）</summary>
        public string From;
        /// <summary>「移動」を済ませた後の道順。メニューから外していれば空</summary>
        public string Now;
        public string Kind;
        public Texture2D Icon;
        /// <summary>サブメニューの中身</summary>
        public VRCExpressionsMenu Inside;
        /// <summary>リグボードが付けた「移動」</summary>
        public FuryPart Move;
        public string Name => RigBoardFury.Split(From).LastOrDefault() ?? "";
    }

    /// <summary>VRCFury の入切が動かしている物</summary>
    public sealed class FurySwitch
    {
        public FuryPart Part;
        /// <summary>切り替わる物と、値が「入」のときに表示するか。null は、シーンでの表示と逆にする古い書き方</summary>
        public readonly Dictionary<GameObject, bool?> Targets = new Dictionary<GameObject, bool?>();
        public string Name => Part.Text("name");
        public bool Default => Part.Flag("defaultOn");
        /// <summary>つまみ・自分だけ別の見え方など、入か切かだけでは決まらない物</summary>
        public bool Simple => !Part.Flag("slider") && !Part.Flag("separateLocal") && !Part.Flag("invertRestLogic") && !Part.Flag("securityEnabled");
        public HashSet<string> Tags => new HashSet<string>(Part.Flag("enableExclusiveTag") ? Part.Text("exclusiveTag").Split(',').Select(t => t.Trim()).Where(t => t.Length > 0) : Array.Empty<string>());

        /// <summary>ゲームに入ったときに見えているか</summary>
        public bool ShownAtStart(GameObject g) => Targets[g] is bool on ? on == Default : g.activeSelf != Default;
    }

    /// <summary>VRCFury の Armature Link</summary>
    public sealed class FuryLink
    {
        public FuryPart Part;
        public Transform Bone;
        public Transform Target;
        /// <summary>服のように、中の骨も 1 本ずつ体の骨につなぐ</summary>
        public bool Recursive;
        /// <summary>つなぐ先の骨の位置・向きにぴったり合わせる</summary>
        public bool Snap;
        /// <summary>骨の名前から除いて比べる文字</summary>
        public string Strip = "";
        public string NameOf(Transform t) => Strip.Length > 0 ? t.name.Replace(Strip, "") : t.name;
    }

    /// <summary>
    /// VRCFury の部品のデータを読み書きする。VRCFury が入っていないこともあるので、型を直に使わず名前で扱う。
    /// VRCFury 自体と、配られているファイルは変えない
    /// </summary>
    public static class RigBoardFury
    {
        public const string HolderName = "リグボードの VRCFury";
        private static readonly Type Kind = Type.GetType("VF.Model.VRCFury, VRCFury");
        private static readonly Type MoveKind = Type.GetType("VF.Model.Feature.MoveMenuItem, VRCFury");
        private static readonly Type SocketKind = Type.GetType("VF.Component.VRCFuryHapticSocket, VRCFury");

        /// <summary>VRCFury がこのプロジェクトに入っているか</summary>
        public static bool Installed => Kind != null;
        public static bool CanMove => Kind != null && MoveKind != null;

        // ---------------------------------------------------------------------
        // 読む
        // ---------------------------------------------------------------------

        public static List<FuryPart> Parts(GameObject root, string kind = null)
        {
            var list = new List<FuryPart>();
            if (Kind == null || root == null) return list;
            foreach (var c in root.GetComponentsInChildren(Kind, true).OfType<MonoBehaviour>().Where(RigBoardTool.Live))
            {
                var so = new SerializedObject(c);
                void Add(SerializedProperty p)
                {
                    if (p == null || p.propertyType != SerializedPropertyType.ManagedReference || string.IsNullOrEmpty(p.managedReferenceFullTypename)) return;
                    var name = p.managedReferenceFullTypename.Split('.', ' ').Last();
                    if (kind == null || kind == name) list.Add(new FuryPart { Component = c, Kind = name, So = so, Path = p.propertyPath });
                }
                Add(so.FindProperty("content"));
                // 1 つの部品に機能をいくつも持つ、古い形
                var old = so.FindProperty("config.features");
                for (int i = 0; old != null && i < old.arraySize; i++) Add(old.GetArrayElementAtIndex(i));
            }
            return list;
        }

        /// <summary>VRCFury が持つファイルの参照。参照が空でも、控えの番号から探す</summary>
        private static T Asset<T>(SerializedProperty holder) where T : Object
        {
            var found = holder?.FindPropertyRelative("objRef")?.objectReferenceValue as T;
            if (found != null) return found;
            var guid = holder?.FindPropertyRelative("id")?.stringValue?.Split(':', '|').FirstOrDefault(s => Regex.IsMatch(s, "^[0-9a-f]{32}$"));
            return guid == null ? null : AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guid));
        }

        /// <summary>まるごと足している（Full Controller）メニューと、入れる場所</summary>
        public static IEnumerable<(VRCExpressionsMenu Menu, string Prefix)> Menus(FuryPart full) =>
            full.List("menus").Select(e => (Asset<VRCExpressionsMenu>(e.FindPropertyRelative("menu")), e.FindPropertyRelative("prefix")?.stringValue ?? "")).Where(e => e.Item1 != null);

        public static IEnumerable<(VRCExpressionParameters File, SerializedProperty Holder)> Files(FuryPart full) =>
            full.List("prms").Select(e => e.FindPropertyRelative("parameters")).Select(h => (Asset<VRCExpressionParameters>(h), h)).Where(e => e.Item1 != null && e.Item1.parameters != null);

        /// <summary>FX に足すコントローラーと、動きの場所の頭に付く道順。VRCFury は、近い親から順に場所を探す</summary>
        public static IEnumerable<(RuntimeAnimatorController Controller, string Prefix)> Fx(VRCAvatarDescriptor avatar)
        {
            foreach (var full in Parts(avatar.gameObject, "FullController"))
                foreach (var e in full.List("controllers"))
                {
                    if (e.FindPropertyRelative("type")?.intValue != (int)VRCAvatarDescriptor.AnimLayerType.FX) continue;
                    var controller = Asset<RuntimeAnimatorController>(e.FindPropertyRelative("controller"));
                    if (controller == null) continue;
                    var root = full.Get("rootObjOverride")?.objectReferenceValue as GameObject;
                    for (var t = root != null ? root.transform : full.Component.transform; t != null; t = t.parent)
                    {
                        var path = t == avatar.transform ? "" : AnimationUtility.CalculateTransformPath(t, avatar.transform) + "/";
                        yield return (controller, path);
                        if (t == avatar.transform) break;
                    }
                }
        }

        public static List<FurySwitch> Switches(VRCAvatarDescriptor avatar)
        {
            var list = new List<FurySwitch>();
            foreach (var part in Parts(avatar.gameObject, "Toggle"))
            {
                var s = new FurySwitch { Part = part };
                foreach (var a in part.List("state.actions"))
                {
                    if (a.managedReferenceFullTypename == null || !a.managedReferenceFullTypename.EndsWith(".ObjectToggleAction")) continue;
                    if (!(a.FindPropertyRelative("obj")?.objectReferenceValue is GameObject g)) continue;
                    var mode = a.FindPropertyRelative("mode").intValue;
                    s.Targets[g] = mode == 0 ? true : mode == 1 ? false : (bool?)null;
                }
                list.Add(s);
            }
            return list;
        }

        public static List<FuryLink> Links(GameObject avatar)
        {
            var list = new List<FuryLink>();
            var animator = avatar.GetComponent<Animator>();
            foreach (var part in Parts(avatar, "ArmatureLink"))
            {
                if (!(part.Get("propBone")?.objectReferenceValue is GameObject bone)) continue;
                Transform target = null;
                foreach (var to in part.List("linkTo"))
                {
                    if (to.FindPropertyRelative("useBone").boolValue) target = animator != null && animator.isHuman ? animator.GetBoneTransform((HumanBodyBones)to.FindPropertyRelative("bone").intValue) : null;
                    else if (to.FindPropertyRelative("useObj").boolValue) target = (to.FindPropertyRelative("obj").objectReferenceValue as GameObject)?.transform;
                    else target = avatar.transform;
                    var offset = to.FindPropertyRelative("offset").stringValue;
                    if (target != null && !string.IsNullOrWhiteSpace(offset)) target = target.Find(offset);
                    if (target != null) break;
                }
                if (target == null || target.IsChildOf(bone.transform)) continue;
                var strip = part.Text("removeBoneSuffix");
                if (string.IsNullOrWhiteSpace(strip)) strip = bone.name != target.name && bone.name.Contains(target.name) ? bone.name.Replace(target.name, "") : "";
                list.Add(new FuryLink { Part = part, Bone = bone.transform, Target = target, Recursive = part.Flag("recursive"), Snap = part.Flag("alignPosition") && part.Flag("alignRotation"), Strip = strip });
            }
            return list;
        }

        /// <summary>付ける骨を変える（中の骨をつながない、小物用の Armature Link だけ）</summary>
        public static void SetTarget(FuryLink link, HumanBodyBones bone)
        {
            link.Part.So.Update();
            var list = link.Part.Get("linkTo");
            list.arraySize = 1;
            var to = list.GetArrayElementAtIndex(0);
            to.FindPropertyRelative("useBone").boolValue = true;
            to.FindPropertyRelative("bone").intValue = (int)bone;
            to.FindPropertyRelative("useObj").boolValue = false;
            to.FindPropertyRelative("obj").objectReferenceValue = null;
            to.FindPropertyRelative("offset").stringValue = "";
            link.Part.So.ApplyModifiedProperties();
        }

        // ---------------------------------------------------------------------
        // 入切
        // ---------------------------------------------------------------------

        /// <summary>
        /// ゲームに入ったときの表示を変える。シーンの見た目もそろえる。
        /// 同時に 1 つだけの仲間（Exclusive Tags）があれば、入れたときに、ほかを切る
        /// </summary>
        public static void Show(FurySwitch s, GameObject target, bool on, IEnumerable<FurySwitch> all)
        {
            if (!s.Targets.TryGetValue(target, out var whenOn)) return;
            // 「シーンと逆」の物は、初期値を切のままにして、シーンの表示だけを変える
            var value = whenOn != null && whenOn == on;
            var tags = s.Tags;
            if (value && tags.Count > 0)
                foreach (var other in all.Where(o => o != s && o.Simple && o.Default && o.Tags.Overlaps(tags))) SetDefault(other, false);
            SetDefault(s, value);
            if (whenOn == null) SetActive(target, on);
        }

        private static void SetDefault(FurySwitch s, bool value)
        {
            s.Part.So.Update();
            s.Part.Get("defaultOn").boolValue = value;
            s.Part.So.ApplyModifiedProperties();
            foreach (var t in s.Targets)
                if (t.Value != null) SetActive(t.Key, t.Value == value);
        }

        private static void SetActive(GameObject g, bool on)
        {
            if (g.activeSelf == on) return;
            Undo.RecordObject(g, "リグボード: 表示");
            g.SetActive(on);
            RigBoardBody.Changed(g);
        }

        public static void Write(FuryPart part, string name, bool value)
        {
            part.So.Update();
            part.Get(name).boolValue = value;
            part.So.ApplyModifiedProperties();
        }

        // ---------------------------------------------------------------------
        // メニュー
        // ---------------------------------------------------------------------

        public static string[] Split(string path) => string.IsNullOrWhiteSpace(path) ? Array.Empty<string>() : Regex.Split(path, @"(?<!\\)/").Select(s => s.Replace("\\/", "/")).ToArray();
        public static string Join(IEnumerable<string> names) => string.Join("/", names.Select(n => (n ?? "").Replace("/", "\\/")));

        private static bool Same(string a, string b) => a == b || string.Equals(RigBoardMenu.Plain(a, ""), RigBoardMenu.Plain(b, ""), StringComparison.OrdinalIgnoreCase);

        private static string Moved(string path, FuryPart move)
        {
            var from = Split(move.Text("fromPath"));
            var at = Split(path);
            if (from.Length == 0 || at.Length < from.Length || !from.Zip(at, Same).All(x => x)) return path;
            var to = Split(move.Text("toPath"));
            return to.Length == 0 ? "" : Join(to.Concat(at.Skip(from.Length)));
        }

        private static bool IsOurs(FuryPart move, VRCAvatarDescriptor avatar) => move.Component.gameObject.name == HolderName && move.Component.transform.parent == avatar.transform;

        /// <summary>VRCFury がメニューに足す項目。Full Controller は一番上の階層の項目ごとに 1 つと数える</summary>
        public static List<FuryItem> Items(VRCAvatarDescriptor avatar)
        {
            var list = new List<FuryItem>();
            if (avatar == null) return list;
            var parts = Parts(avatar.gameObject).Where(p => !RigBoardMenu.EditorOnly(p.Component.transform, avatar.transform)).ToList();
            foreach (var p in parts)
            {
                if (p.Kind == "Toggle")
                {
                    var icon = p.Flag("enableIcon") ? Asset<Texture2D>(p.Get("icon")) : null;
                    if (string.IsNullOrWhiteSpace(p.Text("name")) && icon == null) continue;
                    list.Add(new FuryItem { Part = p, From = p.Text("name"), Icon = icon, Kind = p.Flag("slider") ? "つまみ" : p.Flag("holdButton") ? "ボタン" : "入切" });
                }
                if (p.Kind != "FullController") continue;
                foreach (var (menu, prefix) in Menus(p))
                    foreach (var c in menu.controls)
                        list.Add(new FuryItem
                        {
                            Part = p, From = Join(Split(prefix).Append(c.name)), Icon = c.icon, Kind = RigBoardMenu.KindOf(c.type),
                            Inside = c.type == VRCExpressionsMenu.Control.ControlType.SubMenu ? c.subMenu : null,
                        });
            }
            var moves = parts.Where(p => p.Kind == "MoveMenuItem").ToList();
            var count = new Dictionary<string, int>();
            foreach (var item in list)
            {
                var id = item.Part.Component.GetInstanceID() + ":" + item.From;
                count.TryGetValue(id, out var n);
                count[id] = n + 1;
                item.Id = "fury:" + id + (n > 0 ? "#" + n : "");
                foreach (var m in moves.Where(m => !IsOurs(m, avatar))) item.From = item.From.Length > 0 ? Moved(item.From, m) : "";
                item.Now = item.From;
                if (item.From.Length == 0) continue;
                item.Move = moves.Find(m => IsOurs(m, avatar) && m.Text("fromPath") == item.From);
                if (item.Move != null) item.Now = Moved(item.From, item.Move);
            }
            // ほかの「移動」で消されている物は、出ないのが作者の意図なので並べない
            list.RemoveAll(i => i.From.Length == 0 && i.Part.Kind != "Toggle");
            return list;
        }

        /// <summary>SPS など、名前が組み立てのときに決まる項目を足す部品がある</summary>
        public static bool HasSockets(VRCAvatarDescriptor avatar) => SocketKind != null && avatar.GetComponentInChildren(SocketKind, true) != null;

        /// <summary>
        /// 項目の置き場所を変える（to が空ならメニューから外す。From と同じなら元に戻す）。
        /// 元の部品は変えず、VRCFury の「メニューの項目を移す」部品をアバターに足す
        /// </summary>
        public static bool Place(VRCAvatarDescriptor avatar, FuryItem item, string to)
        {
            if (!CanMove || string.IsNullOrWhiteSpace(item.From)) return false;
            Undo.IncrementCurrentGroup();
            var holder = avatar.transform.Find(HolderName);
            if (to == item.From)
            {
                if (item.Move == null) return true;
                Undo.DestroyObjectImmediate(item.Move.Component);
                if (holder != null && holder.childCount == 0 && holder.GetComponents<Component>().Length == 1) Undo.DestroyObjectImmediate(holder.gameObject);
            }
            else
            {
                if (holder == null)
                {
                    var made = new GameObject(HolderName);
                    Undo.RegisterCreatedObjectUndo(made, "リグボード: メニュー");
                    holder = made.transform;
                    holder.SetParent(avatar.transform, false);
                }
                var so = item.Move?.So;
                if (so == null)
                {
                    so = new SerializedObject(Undo.AddComponent(holder.gameObject, Kind));
                    so.FindProperty("content").managedReferenceValue = Activator.CreateInstance(MoveKind, true);
                    so.ApplyModifiedProperties();
                }
                so.Update();
                so.FindProperty("content.fromPath").stringValue = item.From;
                so.FindProperty("content.toPath").stringValue = to;
                so.ApplyModifiedProperties();
            }
            Undo.SetCurrentGroupName("リグボード: メニュー");
            Undo.CollapseUndoOperations(Undo.GetCurrentGroup());
            return true;
        }

        // ---------------------------------------------------------------------
        // パラメータの初期値（GoGoLoco の設定）
        // ---------------------------------------------------------------------

        public static float? Default(GameObject root, string name)
        {
            foreach (var full in Parts(root, "FullController"))
                foreach (var (file, _) in Files(full))
                    if (file.parameters.FirstOrDefault(p => p != null && p.name == name) is VRCExpressionParameters.Parameter found) return found.defaultValue;
            return null;
        }

        /// <summary>初期値を変える。配られているファイルは変えず、写しを作って、アバターに付けた部品の参照だけを差し替える</summary>
        public static void SetDefault(VRCAvatarDescriptor avatar, GameObject root, string name, float value)
        {
            foreach (var full in Parts(root, "FullController"))
                foreach (var (found, holder) in Files(full))
                {
                    var file = found;
                    if (!file.parameters.Any(p => p != null && p.name == name)) continue;
                    var folder = RigBoardMaterials.FolderOf(avatar);
                    if (!AssetDatabase.GetAssetPath(file).StartsWith(folder + "/", StringComparison.Ordinal))
                    {
                        System.IO.Directory.CreateDirectory(folder);
                        AssetDatabase.Refresh();
                        var path = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{RigBoardMaterials.FileName(file.name)}.asset");
                        file = Object.Instantiate(file);
                        AssetDatabase.CreateAsset(file, path);
                        full.So.Update();
                        holder.FindPropertyRelative("objRef").objectReferenceValue = file;
                        // 控えの番号は VRCFury が参照から作り直す。前のファイルの番号が残らないようにする
                        holder.FindPropertyRelative("id").stringValue = "";
                        full.So.ApplyModifiedProperties();
                    }
                    Undo.RecordObject(file, "リグボード: GoGoLoco の設定");
                    foreach (var p in file.parameters.Where(p => p != null && p.name == name)) p.defaultValue = value;
                    EditorUtility.SetDirty(file);
                    AssetDatabase.SaveAssetIfDirty(file);
                    return;
                }
        }

        /// <summary>同期の容量</summary>
        public static int Bits(GameObject root) => Parts(root, "FullController").SelectMany(Files).SelectMany(f => f.File.parameters)
            .Where(p => p != null && p.networkSynced && !string.IsNullOrEmpty(p.name)).GroupBy(p => p.name).Sum(g => VRCExpressionParameters.TypeCost(g.First().valueType));
    }
}
