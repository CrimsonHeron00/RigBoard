using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace RigBoard
{
    /// <summary>アバターに入っている、名前の付いたツール・ギミック 1 つ（ノード 1 つになる）</summary>
    public sealed class RigBoardTool
    {
        private const string ModularAvatar = "Modular Avatar";
        public const string StashName = "リグボードで外した部品";

        public string Id;
        public string Title;
        public string Category;
        /// <summary>ギミックの本体。パッケージごとにまとめた物（アバターや骨に直接付いた部品）では null</summary>
        public GameObject Object;
        public readonly List<Component> Parts = new List<Component>();
        /// <summary>外してある部品（控えの中にいる）</summary>
        public readonly List<Component> Removed = new List<Component>();

        public bool Uploaded => Object == null || !Object.CompareTag("EditorOnly");

        private static readonly Dictionary<Type, string> ToolNames = new Dictionary<Type, string>();

        private static readonly Dictionary<string, string> KindNames = new Dictionary<string, string>
        {
            { "ModularAvatarMergeAnimator", "動き（アニメーター）" }, { "ModularAvatarParameters", "パラメータ" }, { "ModularAvatarBoneProxy", "骨に付ける" }, { "ModularAvatarMenuItem", "メニューの項目" },
            { "ModularAvatarMenuInstaller", "メニューに足す" }, { "ModularAvatarMenuGroup", "メニューのまとまり" }, { "ModularAvatarMenuInstallTarget", "メニューの置き場所" }, { "ModularAvatarMergeArmature", "服の骨をつなぐ" },
            { "ModularAvatarObjectToggle", "表示の入切" }, { "ModularAvatarShapeChanger", "シェイプを変える" }, { "ModularAvatarBlendshapeSync", "シェイプを合わせる" }, { "ModularAvatarGlobalCollider", "ほかの人にも当たる所" },
            { "ModularAvatarPBBlocker", "揺れ物から外す" }, { "ModularAvatarMeshSettings", "メッシュの設定" }, { "ModularAvatarVisibleHeadAccessory", "一人称でも見せる" }, { "ModularAvatarScaleAdjuster", "骨の大きさ" },
            { "VRCContactReceiver", "接触（受ける側）" }, { "VRCContactSender", "接触（さわる側）" },
        };

        public static string KindName(Component c)
        {
            var name = c.GetType().Name;
            return KindNames.TryGetValue(name, out var label) ? label : RigBoardCatalog.TitleOf(c.GetType()) ?? ObjectNames.NicifyVariableName(Regex.Replace(name, "^(ModularAvatar|VRC)(?=[A-Z])", ""));
        }

        /// <summary>外して控えの中にある部品ではないか</summary>
        public static bool Live(Component c)
        {
            for (var t = c.transform; t != null; t = t.parent)
                if (t.name == StashName) return false;
            return true;
        }

        // ---------------------------------------------------------------------
        // 読む
        // ---------------------------------------------------------------------

        private static string SpaceOf(Component c) => c.GetType().Namespace ?? "";

        /// <summary>ツールの部品か。Unity と VRChat SDK の部品、専用のノードがある物は除く</summary>
        private static bool IsToolPart(Component c)
        {
            if (!(c is MonoBehaviour)) return false;
            var space = SpaceOf(c);
            return !space.StartsWith("UnityEngine") && !space.StartsWith("VRC.") && !space.StartsWith("Suzuryg.FaceEmo") && !space.StartsWith("nadena.dev.ndmf")
                   // Click Recolor は、規約に配慮して扱わない
                   && c.GetType().Assembly.GetName().Name != "VRCCore-Editor" && c.GetType().Name != "ClickRecolor" && c.GetType().Name != "PipelineManager";
        }

        /// <summary>ギミックの中にあれば、一緒に出す SDK の部品（揺れ物と当たりは、専用のノードに出ている）</summary>
        private static bool IsSdkPart(Component c) => c is MonoBehaviour && SpaceOf(c).StartsWith("VRC.") && Regex.IsMatch(c.GetType().Name, "Contact|Constraint");

        /// <summary>部品を配っているパッケージ・フォルダーの名前</summary>
        public static string ToolName(Component c)
        {
            var type = c.GetType();
            if (ToolNames.TryGetValue(type, out var name)) return name;
            name = UnityEditor.PackageManager.PackageInfo.FindForAssembly(type.Assembly)?.displayName;
            if (string.IsNullOrEmpty(name))
            {
                var path = c is MonoBehaviour m ? AssetDatabase.GetAssetPath(MonoScript.FromMonoBehaviour(m)).Split('/') : Array.Empty<string>();
                name = path.Length > 2 ? path[1] : type.Assembly.GetName().Name;
            }
            return ToolNames[type] = name;
        }

        /// <param name="skip">専用のノードがある物（その中の部品は出さない）</param>
        public static List<RigBoardTool> Read(VRCAvatarDescriptor avatar, IEnumerable<GameObject> skip)
        {
            var tools = new List<RigBoardTool>();
            if (avatar == null) return tools;
            var root = avatar.transform;
            var skipped = new HashSet<Transform>(skip.Where(o => o != null).Select(o => o.transform));
            // 骨と、骨を中に持つ物は、ギミックの本体にしない
            var body = new HashSet<Transform>();
            var animator = avatar.GetComponent<Animator>();
            if (animator != null && animator.isHuman)
                for (var b = HumanBodyBones.Hips; b < HumanBodyBones.LastBone; b++)
                    for (var t = animator.GetBoneTransform(b); t != null && t != root; t = t.parent) body.Add(t);

            Transform TopOf(Transform t, out bool own)
            {
                Transform top = null;
                own = true;
                for (; t != null && t != root; t = t.parent)
                {
                    if (skipped.Contains(t) || t.parent == root && t.name.StartsWith("リグボードの")) own = false;
                    if (!body.Contains(t)) top = t;
                    else break;
                }
                for (; t != null && t != root; t = t.parent) own &= !skipped.Contains(t);
                return top;
            }

            var found = new List<(Component Part, Transform Top)>();
            foreach (var c in avatar.GetComponentsInChildren<Component>(true).Where(c => c != null && IsToolPart(c)))
            {
                var at = TopOf(c.transform, out var own);
                if (own) found.Add((c, at));
            }
            var counts = found.Where(f => f.Top != null).GroupBy(f => f.Top).ToDictionary(g => g.Key, g => g.Count());
            foreach (var (c, at) in found)
            {
                // 服のメッシュなどに 1 つだけ付いた部品は、ギミックとは呼べないので、配っているパッケージのノードにまとめる
                var top = at != null && counts[at] == 1 && ToolName(c) == ModularAvatar && !PrefabUtility.IsAnyPrefabInstanceRoot(at.gameObject) ? null : at;
                var live = Live(c);
                RigBoardTool tool;
                // 骨に直接付けた部品を外すと、控えが骨の子になる。それはギミックの本体ではない
                if (top == null || top.name == StashName)
                {
                    var name = ToolName(c);
                    tool = tools.Find(x => x.Object == null && x.Title == name);
                    if (tool == null) tools.Add(tool = new RigBoardTool { Id = "tool:pkg:" + name, Title = name, Category = "ツール" });
                }
                else
                {
                    tool = tools.Find(x => x.Object == top.gameObject);
                    if (tool == null)
                    {
                        var title = RigBoardMenu.Plain(top.name, "").Trim();
                        tools.Add(tool = new RigBoardTool { Id = "tool:" + AnimationUtility.CalculateTransformPath(top, root), Title = title.Length > 0 ? title : top.name, Object = top.gameObject });
                        // 同じ所に同じ名前の物が並んでいることがある
                        for (int i = 2; tools.Exists(x => x != tool && x.Id == tool.Id); i++) tool.Id = "tool:" + AnimationUtility.CalculateTransformPath(top, root) + "#" + i;
                    }
                }
                (live ? tool.Parts : tool.Removed).Add(c);
            }
            foreach (var tool in tools.Where(t => t.Object != null))
            {
                var makers = tool.Parts.Concat(tool.Removed).Select(ToolName).Distinct().Where(n => n != ModularAvatar).ToList();
                tool.Category = makers.Count > 0 ? "ギミック（" + string.Join("・", makers) + "）" : "ギミック";
                tool.Parts.AddRange(tool.Object.GetComponentsInChildren<Component>(true).Where(c => c != null && IsSdkPart(c)));
            }
            return tools.OrderBy(t => t.Object != null ? 0 : 1).ToList();
        }

        /// <summary>入切だけで止められる部品か（SDK の部品。外さなくてよい）</summary>
        public static bool HasSwitch(Component c) => c is Behaviour && IsSdkPart(c);

        // ---------------------------------------------------------------------
        // 付け外し
        // ---------------------------------------------------------------------

        /// <summary>外せない理由。外せるなら null</summary>
        public static string WhyKeep(Component c)
        {
            if (c is ModularAvatarMenuItem || c is ModularAvatarMenuInstaller || c is ModularAvatarMenuGroup || c.GetType().Name == "ModularAvatarMenuInstallTarget")
                return "メニューの部品は、「エクスプレッションメニュー」のノードで外してください。";
            foreach (var other in c.GetComponents<Component>())
                if (other != null && other != c && other.GetType().GetCustomAttributes(typeof(RequireComponent), true).Cast<RequireComponent>()
                        .Any(r => new[] { r.m_Type0, r.m_Type1, r.m_Type2 }.Any(t => t != null && t.IsInstanceOfType(c))))
                    return $"「{KindName(other)}」がこの部品を使っているので、先にそちらを外してください。";
            return null;
        }

        /// <summary>部品を外す。値は、同じ場所の子に作る控え（アップロードには入らない）に取っておく</summary>
        public static string Remove(Component c)
        {
            var why = WhyKeep(c);
            if (why != null) return why;
            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            var stash = new GameObject(StashName) { tag = "EditorOnly" };
            Undo.RegisterCreatedObjectUndo(stash, "リグボード: 部品を外す");
            Undo.SetTransformParent(stash.transform, c.transform, false, "リグボード: 部品を外す");
            var copy = Undo.AddComponent(stash, c.GetType());
            if (copy == null)
            {
                Undo.RevertAllDownToGroup(group);
                return "この部品は外せません";
            }
            EditorUtility.CopySerialized(c, copy);
            Undo.DestroyObjectImmediate(c);
            Undo.SetCurrentGroupName("リグボード: 部品を外す");
            Undo.CollapseUndoOperations(group);
            return null;
        }

        /// <summary>外した部品を、元の場所に付け直す</summary>
        public static string Restore(Component stashed)
        {
            var stash = stashed.gameObject;
            if (stash.name != StashName || stash.transform.parent == null) return "元の場所が見つかりません";
            var target = stash.transform.parent.gameObject;
            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            Component made = null;
            // プレハブの部品だった物は、プレハブの側から戻す（足した部品にしない）
            if (PrefabUtility.IsPartOfPrefabInstance(target))
            {
                var removed = PrefabUtility.GetRemovedComponents(PrefabUtility.GetOutermostPrefabInstanceRoot(target))
                    .FirstOrDefault(r => r.containingInstanceGameObject == target && r.assetComponent != null && r.assetComponent.GetType() == stashed.GetType());
                if (removed != null)
                {
                    var before = target.GetComponents(stashed.GetType());
                    removed.Revert(InteractionMode.UserAction);
                    made = target.GetComponents(stashed.GetType()).Except(before).FirstOrDefault();
                }
            }
            if (made == null) made = Undo.AddComponent(target, stashed.GetType());
            if (made == null)
            {
                Undo.RevertAllDownToGroup(group);
                return "この部品は付け直せません";
            }
            Undo.RecordObject(made, "リグボード: 部品を付け直す");
            EditorUtility.CopySerialized(stashed, made);
            RigBoardBody.Changed(made);
            Undo.DestroyObjectImmediate(stash);
            Undo.SetCurrentGroupName("リグボード: 部品を付け直す");
            Undo.CollapseUndoOperations(group);
            return null;
        }
    }
}
