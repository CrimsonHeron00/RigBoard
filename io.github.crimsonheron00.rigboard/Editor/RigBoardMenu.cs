using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using nadena.dev.modular_avatar.core;
using nadena.dev.modular_avatar.core.menu;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;

namespace RigBoard
{
    /// <summary>メニューの項目 1 つ</summary>
    public sealed class MenuEntry
    {
        public string Id;
        public string Label;
        /// <summary>書式（&lt;b&gt; など）も含めた、元の名前</summary>
        public string Raw;
        public Texture2D Icon;
        /// <summary>項目の種類（トグル・つまみなど）</summary>
        public string Kind;
        public bool Folder;
        /// <summary>動かせない（元のメニューのまま、または後付けのメニューの中身）</summary>
        public bool Fixed;
        /// <summary>リグボードのメニューでの置き場所。まだ置いていない後付けのメニューは null</summary>
        public GameObject Object;
        /// <summary>自分の項目（名前・絵を変えられる）</summary>
        public ModularAvatarMenuItem Item;
        /// <summary>GoGoLoco など、後付けのメニュー</summary>
        public ModularAvatarMenuInstaller Installer;
        public MenuEntry Parent;
        /// <summary>ゲーム内で並ぶ数（後付けのメニューは、1 つで何個も並ぶことがある）</summary>
        public int Count = 1;
        public List<MenuEntry> Children = new List<MenuEntry>();

        /// <summary>ほかの項目を中へ入れられるサブメニューか</summary>
        public bool CanHold => Folder && !Fixed && Item != null;

        public bool IsUnder(MenuEntry other)
        {
            for (var e = this; e != null; e = e.Parent)
                if (e == other) return true;
            return false;
        }
    }

    /// <summary>
    /// エクスプレッションメニューの並べ替え。始めると、元のメニューを Modular Avatar の部品（Menu Item）に写して並べ、
    /// 後付けのメニュー（Menu Installer）は置き場所（Menu Install Target）だけを作る。元のメニューのファイルは書き換えない
    /// </summary>
    public sealed class RigBoardMenu
    {
        public const string HolderName = "リグボードのメニュー";
        private const string HiddenName = "メニューから外したもの";
        private const string Mark = "RigBoardMenu:";
        private const int MaxDepth = 6;

        public VRCAvatarDescriptor Avatar;
        public readonly List<MenuEntry> Root = new List<MenuEntry>();
        public readonly List<MenuEntry> Removed = new List<MenuEntry>();
        /// <summary>並べ替えを始めた後に足され、行き先が分からなくなった後付けのメニュー（取り込むまでゲーム内に出ない）</summary>
        public readonly List<ModularAvatarMenuInstaller> Lost = new List<ModularAvatarMenuInstaller>();
        /// <summary>FaceEmo などが部品を作り直して、決めた置き場所から外れた後付けのメニュー → 元の置き場所</summary>
        public readonly Dictionary<ModularAvatarMenuInstaller, Component> Detached = new Dictionary<ModularAvatarMenuInstaller, Component>();
        private Transform _holder, _hidden;
        private List<ModularAvatarMenuInstaller> _installers = new List<ModularAvatarMenuInstaller>();
        private HashSet<ModularAvatarMenuInstaller> _placed = new HashSet<ModularAvatarMenuInstaller>();

        public bool Editing => _holder != null;
        /// <summary>リグボードのメニューだけが消され、空のメニューが残っている</summary>
        public bool Broken => !Editing && Avatar != null && IsPlaceholder(Avatar.expressionsMenu);

        // Menu Install Target は公開されていない型なので、名前で扱う
        private static readonly Type TargetType = typeof(ModularAvatarMenuInstaller).Assembly.GetType("nadena.dev.modular_avatar.core.ModularAvatarMenuInstallTarget");
        public static bool Supported => TargetType != null;
        /// <summary>後付けのメニューの、置き場所だけのオブジェクトか</summary>
        public static bool IsPlace(Transform t) => Supported && t.TryGetComponent(TargetType, out _);

        // ---------------------------------------------------------------------
        // 読み取り
        // ---------------------------------------------------------------------

        public static RigBoardMenu Read(VRCAvatarDescriptor avatar)
        {
            var menu = new RigBoardMenu { Avatar = avatar };
            if (avatar == null || !Supported) return menu;
            menu._holder = avatar.transform.Cast<Transform>().FirstOrDefault(t => t.name == HolderName && t.GetComponent<ModularAvatarMenuGroup>() != null);
            menu._hidden = menu._holder != null ? menu._holder.Find(HiddenName) : null;
            foreach (var target in avatar.GetComponentsInChildren(TargetType, true))
            {
                var installer = InstallerOf(target);
                if (installer != null) menu._placed.Add(installer);
            }
            menu._installers = avatar.GetComponentsInChildren<ModularAvatarMenuInstaller>(true)
                .Where(i => i.enabled && !(menu._holder != null && i.transform == menu._holder) && (i.menuToAppend != null || i.GetComponent<MenuSource>() != null) && !EditorOnly(i.transform, avatar.transform)).ToList();
            var loose = menu._installers.Where(i => !menu._placed.Contains(i)).ToList();
            if (menu.Editing)
                foreach (var target in menu._holder.GetComponentsInChildren(TargetType, true).Where(t => InstallerOf(t) == null))
                {
                    var again = loose.Find(i => i.gameObject.name == target.gameObject.name && !menu.Detached.ContainsKey(i));
                    if (again != null) menu.Detached.Add(again, target);
                }
            var root = avatar.expressionsMenu;
            var toRoot = loose.Where(i => i.installTargetMenu == null || i.installTargetMenu == root || menu.Editing && i.installTargetMenu == Original(root)).ToList();
            if (!menu.Editing)
            {
                if (root != null) menu.Root.AddRange(menu.Controls(root, "menu:", new HashSet<VRCExpressionsMenu>()));
                menu.Root.AddRange(toRoot.Where(i => i.installTargetMenu == null).Select(i => menu.Placed(i, null)));
                foreach (var e in menu.Root) Freeze(e);
            }
            else
            {
                var order = avatar.GetComponentsInChildren<ModularAvatarMenuInstaller>(true).ToList();
                var self = order.IndexOf(menu._holder.GetComponent<ModularAvatarMenuInstaller>());
                var alive = toRoot.Where(i => i.installTargetMenu == null || i.installTargetMenu == root).ToList();
                menu.Root.AddRange(alive.Where(i => order.IndexOf(i) < self).Select(i => menu.Placed(i, null)));
                menu.Root.AddRange(menu.Under(menu._holder));
                menu.Root.AddRange(alive.Where(i => order.IndexOf(i) > self).Select(i => menu.Placed(i, null)));
                if (menu._hidden != null) menu.Removed.AddRange(menu.Under(menu._hidden));
                var opened = menu.OpenedMenus();
                menu.Lost.AddRange(loose.Where(i => i.installTargetMenu != null && !alive.Contains(i) && (toRoot.Contains(i) || opened.ContainsKey(i.installTargetMenu)) && !menu.Detached.ContainsKey(i)));
            }
            void Link(MenuEntry e)
            {
                foreach (var c in e.Children)
                {
                    c.Parent = e;
                    Link(c);
                }
            }
            foreach (var e in menu.Root.Concat(menu.Removed)) Link(e);
            return menu;
        }

        internal static bool EditorOnly(Transform t, Transform root)
        {
            for (; t != null && t != root; t = t.parent)
                if (t.CompareTag("EditorOnly")) return true;
            return false;
        }

        private static ModularAvatarMenuInstaller InstallerOf(Component target) =>
            new SerializedObject(target).FindProperty("installer").objectReferenceValue as ModularAvatarMenuInstaller;

        /// <summary>部品に写したサブメニューの、元のファイル → 写した先</summary>
        private Dictionary<VRCExpressionsMenu, Transform> OpenedMenus()
        {
            var map = new Dictionary<VRCExpressionsMenu, Transform>();
            foreach (var item in _holder.GetComponentsInChildren<ModularAvatarMenuItem>(true))
                if (IsFolder(item) && item.Control.subMenu != null && !map.ContainsKey(item.Control.subMenu)) map.Add(item.Control.subMenu, item.transform);
            return map;
        }

        private static bool IsFolder(ModularAvatarMenuItem item) =>
            item.Control != null && item.Control.type == VRCExpressionsMenu.Control.ControlType.SubMenu && item.MenuSource == SubmenuSource.Children && item.menuSource_otherObjectChildren == null;

        internal static string KindOf(VRCExpressionsMenu.Control.ControlType type)
        {
            switch (type)
            {
                case VRCExpressionsMenu.Control.ControlType.Toggle: return "入切";
                case VRCExpressionsMenu.Control.ControlType.SubMenu: return null;
                case VRCExpressionsMenu.Control.ControlType.RadialPuppet: return "つまみ";
                case VRCExpressionsMenu.Control.ControlType.TwoAxisPuppet:
                case VRCExpressionsMenu.Control.ControlType.FourAxisPuppet: return "スティック";
                default: return "ボタン";
            }
        }

        /// <summary>書式を除いた、1 行の名前</summary>
        public static string Plain(string label, string empty = "（名前なし）")
        {
            var plain = Regex.Replace(Regex.Replace(label ?? "", @"</?[a-zA-Z][^<>]*>", ""), @"\s+", " ").Trim();
            return plain.Length > 0 ? plain : empty;
        }

        private static MenuEntry EntryOf(VRCExpressionsMenu.Control c, string label, string id) => new MenuEntry
        {
            Id = id, Raw = label, Label = Plain(label), Icon = c.icon, Kind = KindOf(c.type), Folder = c.type == VRCExpressionsMenu.Control.ControlType.SubMenu,
        };

        /// <summary>メニューのファイルの中身（見るだけ）。輪になっているメニューは途中で止める</summary>
        private List<MenuEntry> Controls(VRCExpressionsMenu menu, string id, HashSet<VRCExpressionsMenu> above)
        {
            var list = new List<MenuEntry>();
            if (menu == null || above.Count >= MaxDepth || !above.Add(menu)) return list;
            for (int i = 0; i < menu.controls.Count; i++)
            {
                var c = menu.controls[i];
                var e = EntryOf(c, c.name, id + "/" + i);
                e.Fixed = true;
                if (e.Folder) e.Children = Controls(c.subMenu, e.Id, above);
                list.Add(e);
            }
            list.AddRange(_installers.Where(i => i.installTargetMenu == menu && !_placed.Contains(i)).Select(i => Placed(i, null, above)));
            above.Remove(menu);
            return list;
        }

        /// <summary>この入れ物の下に並ぶ項目</summary>
        private List<MenuEntry> Under(Transform parent, int depth = 0)
        {
            var list = new List<MenuEntry>();
            if (depth >= 12) return list;
            foreach (Transform t in parent)
            {
                if (t.TryGetComponent<ModularAvatarMenuItem>(out var item))
                {
                    if (item.Control == null) continue;
                    var e = EntryOf(item.Control, string.IsNullOrEmpty(item.label) ? t.name : item.label, "menu:" + t.gameObject.GetInstanceID());
                    e.Object = t.gameObject;
                    e.Item = item;
                    if (e.Folder)
                    {
                        if (item.MenuSource == SubmenuSource.MenuAsset)
                        {
                            e.Children = Controls(item.Control.subMenu, e.Id, new HashSet<VRCExpressionsMenu>());
                            foreach (var c in e.Children) Freeze(c);
                            e.Folder = e.Children.Count > 0;
                        }
                        else e.Children = Under(item.menuSource_otherObjectChildren != null ? item.menuSource_otherObjectChildren.transform : t, depth + 1);
                    }
                    list.Add(e);
                }
                else if (t.TryGetComponent(TargetType, out var target))
                {
                    var installer = InstallerOf(target);
                    if (installer != null) list.Add(Placed(installer, t.gameObject));
                }
            }
            return list;
        }

        /// <summary>後付けのメニュー 1 つ。中身が 1 個なら、その項目の名前で出す</summary>
        private MenuEntry Placed(ModularAvatarMenuInstaller installer, GameObject at, HashSet<VRCExpressionsMenu> above = null)
        {
            var id = "menu:" + (at != null ? at.GetInstanceID() : installer.GetInstanceID());
            List<MenuEntry> inside;
            if (installer.TryGetComponent<ModularAvatarMenuItem>(out var item) && item.Control != null)
            {
                var e = EntryOf(item.Control, string.IsNullOrEmpty(item.label) ? item.gameObject.name : item.label, id + "/0");
                if (e.Folder) e.Children = item.MenuSource == SubmenuSource.MenuAsset
                    ? Controls(item.Control.subMenu, e.Id, above ?? new HashSet<VRCExpressionsMenu>())
                    : Under(item.menuSource_otherObjectChildren != null ? item.menuSource_otherObjectChildren.transform : item.transform, 6);
                inside = new List<MenuEntry> { e };
            }
            else if (installer.TryGetComponent<ModularAvatarMenuGroup>(out var group)) inside = Under(group.targetObject != null ? group.targetObject.transform : group.transform, 6);
            else inside = Controls(installer.menuToAppend, id, above ?? new HashSet<VRCExpressionsMenu>());
            foreach (var e in inside) Freeze(e);
            var single = inside.Count == 1 ? inside[0] : null;
            return new MenuEntry
            {
                Id = id, Raw = single != null ? single.Raw : installer.gameObject.name, Label = single != null ? single.Label : installer.gameObject.name, Icon = single?.Icon, Kind = single?.Kind, Folder = single != null ? single.Folder : inside.Count > 0,
                Children = single != null ? single.Children : inside, Object = at, Installer = installer, Count = inside.Count,
            };
        }

        private static void Freeze(MenuEntry e)
        {
            e.Fixed = true;
            foreach (var c in e.Children) Freeze(c);
        }

        public IEnumerable<MenuEntry> All()
        {
            IEnumerable<MenuEntry> Walk(MenuEntry e) => new[] { e }.Concat(e.Children.SelectMany(Walk));
            return Root.Concat(Removed).SelectMany(Walk);
        }

        public MenuEntry Find(string id) => id == null ? null : All().FirstOrDefault(e => e.Id == id);

        /// <summary>同じ階層に並ぶ項目</summary>
        public List<MenuEntry> Siblings(MenuEntry e) => e.Parent != null ? e.Parent.Children : Removed.Contains(e) ? Removed : Root;

        // ---------------------------------------------------------------------
        // 元のメニューの控え
        // ---------------------------------------------------------------------

        private static bool IsPlaceholder(VRCExpressionsMenu menu)
        {
            if (menu == null) return false;
            var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(menu));
            return importer != null && importer.userData != null && importer.userData.StartsWith(Mark);
        }

        /// <summary>空のメニューが覚えている、元のメニュー</summary>
        private static VRCExpressionsMenu Original(VRCExpressionsMenu placeholder)
        {
            if (!IsPlaceholder(placeholder)) return null;
            var data = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(placeholder)).userData;
            return GlobalObjectId.TryParse(data.Substring(Mark.Length), out var id) ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as VRCExpressionsMenu : null;
        }

        /// <summary>アバターに付けておく空のメニュー。SDK はメニューの欄が空だと受け付けないので、元の控えを兼ねて置く</summary>
        private static VRCExpressionsMenu MakePlaceholder(VRCAvatarDescriptor avatar, VRCExpressionsMenu original)
        {
            var folder = RigBoardMaterials.FolderOf(avatar);
            Directory.CreateDirectory(folder);
            AssetDatabase.Refresh();
            var path = folder + "/元のメニューの控え.asset";
            var old = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(path);
            if (old != null && old.controls.Count == 0 && Original(old) == original) return old;
            path = AssetDatabase.GenerateUniqueAssetPath(path);
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<VRCExpressionsMenu>(), path);
            var importer = AssetImporter.GetAtPath(path);
            importer.userData = Mark + GlobalObjectId.GetGlobalObjectIdSlow(original);
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(path);
        }

        // ---------------------------------------------------------------------
        // 始める・戻す
        // ---------------------------------------------------------------------

        private static GameObject Make(string name, Transform parent)
        {
            var made = new GameObject(string.IsNullOrWhiteSpace(name) ? "項目" : name);
            Undo.RegisterCreatedObjectUndo(made, "リグボード: メニュー");
            made.transform.SetParent(parent, false);
            return made;
        }

        private static void MakeTarget(ModularAvatarMenuInstaller installer, Transform parent)
        {
            var target = Undo.AddComponent(Make(installer.gameObject.name, parent), TargetType);
            var so = new SerializedObject(target);
            so.FindProperty("installer").objectReferenceValue = installer;
            so.ApplyModifiedProperties();
        }

        /// <summary>元のメニューを部品に写し、後付けのメニューの置き場所を作る。始めた直後は、ゲーム内のメニューは前と同じ</summary>
        public void Begin()
        {
            if (Editing || Broken) return;
            Undo.IncrementCurrentGroup();
            var original = Avatar.expressionsMenu;
            var loose = _installers.Where(i => !_placed.Contains(i)).ToList();
            var holder = Make(HolderName, Avatar.transform);
            Undo.AddComponent<ModularAvatarMenuInstaller>(holder);
            Undo.AddComponent<ModularAvatarMenuGroup>(holder);
            var declared = new HashSet<string>(Avatar.expressionParameters != null ? Avatar.expressionParameters.parameters.Select(p => p.name) : Array.Empty<string>());
            var above = new HashSet<VRCExpressionsMenu>();
            void Copy(VRCExpressionsMenu menu, Transform parent)
            {
                above.Add(menu);
                foreach (var c in menu.controls)
                {
                    var item = Undo.AddComponent<ModularAvatarMenuItem>(Make(c.name, parent));
                    item.Control = Clone(c);
                    // 空のままだと、オブジェクトの名前が代わりに出てしまう
                    item.label = string.IsNullOrEmpty(c.name) ? " " : c.name;
                    item.automaticValue = false;
                    // アバターに登録のないパラメータを、同期ありで増やさない
                    item.isSynced = item.isSaved = declared.Contains(c.parameter?.name ?? "");
                    item.MenuSource = SubmenuSource.MenuAsset;
                    // 輪になっているメニューは写しきれないので、元のファイルをそのまま使う
                    if (c.type != VRCExpressionsMenu.Control.ControlType.SubMenu || c.subMenu == null || above.Contains(c.subMenu)) continue;
                    item.MenuSource = SubmenuSource.Children;
                    Copy(c.subMenu, item.transform);
                }
                foreach (var i in loose.Where(i => i.installTargetMenu == menu)) MakeTarget(i, parent);
                above.Remove(menu);
            }
            if (original != null) Copy(original, holder.transform);
            foreach (var i in loose.Where(i => i.installTargetMenu == null)) MakeTarget(i, holder.transform);
            Make(HiddenName, holder.transform);
            if (original != null) SetMenu(MakePlaceholder(Avatar, original));
            Done("メニューの並べ替えを始める");
        }

        /// <summary>リグボードのメニューを外し、元のメニューに戻す。元が見つからなければ何もしない</summary>
        public bool End()
        {
            var menu = Avatar.expressionsMenu;
            var original = Original(menu);
            if (IsPlaceholder(menu) && original == null) return false;
            Undo.IncrementCurrentGroup();
            if (original != null) SetMenu(original);
            if (_holder != null) Undo.DestroyObjectImmediate(_holder.gameObject);
            Done("元のメニューに戻す");
            return true;
        }

        private void SetMenu(VRCExpressionsMenu menu)
        {
            Undo.RecordObject(Avatar, "リグボード: メニュー");
            Avatar.expressionsMenu = menu;
            RigBoardBody.Changed(Avatar);
        }

        private static void Done(string label)
        {
            Undo.SetCurrentGroupName("リグボード: " + label);
            Undo.CollapseUndoOperations(Undo.GetCurrentGroup());
        }

        private static VRCExpressionsMenu.Control Clone(VRCExpressionsMenu.Control c) => new VRCExpressionsMenu.Control
        {
            name = c.name, icon = c.icon, type = c.type != 0 ? c.type : VRCExpressionsMenu.Control.ControlType.Button, value = c.value, style = c.style, subMenu = c.subMenu,
            parameter = new VRCExpressionsMenu.Control.Parameter { name = c.parameter?.name },
            subParameters = (c.subParameters ?? Array.Empty<VRCExpressionsMenu.Control.Parameter>()).Select(p => new VRCExpressionsMenu.Control.Parameter { name = p?.name }).ToArray(),
            labels = (c.labels ?? Array.Empty<VRCExpressionsMenu.Control.Label>()).ToArray(),
        };

        // ---------------------------------------------------------------------
        // 並べ替え
        // ---------------------------------------------------------------------

        /// <summary>まだ置き場所のない後付けのメニューを、今見えている並びのまま取り込む</summary>
        public void Adopt()
        {
            if (!Editing) return;
            // 作り直された物は、元の置き場所へつなぎ直す
            foreach (var pair in Detached)
            {
                var so = new SerializedObject(pair.Value);
                so.FindProperty("installer").objectReferenceValue = pair.Key;
                so.ApplyModifiedProperties();
            }
            // 残った、行き先のない置き場所を片付ける
            foreach (var target in _holder.GetComponentsInChildren(TargetType, true))
                if (InstallerOf(target) == null) Undo.DestroyObjectImmediate(target.gameObject);
            var first = 0;
            var seen = false;
            foreach (var e in Root)
            {
                if (e.Object != null) seen = true;
                if (e.Installer == null || e.Object != null || Detached.ContainsKey(e.Installer)) continue;
                MakeTarget(e.Installer, _holder);
                var made = _holder.GetChild(_holder.childCount - 1);
                made.SetSiblingIndex(seen ? EndOf(_holder) : first++);
            }
            var opened = OpenedMenus();
            foreach (var i in Lost)
            {
                var parent = opened.TryGetValue(i.installTargetMenu, out var folder) ? folder : _holder;
                MakeTarget(i, parent);
                parent.GetChild(parent.childCount - 1).SetSiblingIndex(EndOf(parent));
            }
        }

        /// <summary>この入れ物の一番下（外したものの入れ物よりは上）</summary>
        private int EndOf(Transform parent) => parent == _holder && _hidden != null ? _hidden.GetSiblingIndex() : parent.childCount;

        /// <summary>項目を parent（null なら一番上の階層）へ移す。anchor があればその前か後ろ、なければ最後に置く</summary>
        public bool Place(string id, string parent, string anchor, bool after)
        {
            var before = Find(id);
            var into = Find(parent);
            if (!Editing || before == null || before.Fixed || into != null && (!into.CanHold || into.IsUnder(before))) return false;
            var next = Find(anchor);
            Undo.IncrementCurrentGroup();
            Adopt();
            Move(ObjectOf(before), into != null ? into.Object.transform : _holder, next != null && next != before ? ObjectOf(next) : null, after);
            Done("メニューの並べ替え");
            return true;
        }

        /// <summary>同じ階層の中で 1 つ上・下へ</summary>
        public bool Step(string id, int by)
        {
            var e = Find(id);
            if (e == null) return false;
            var list = Siblings(e);
            var to = list.IndexOf(e) + by;
            if (list == Removed || to < 0 || to >= list.Count) return false;
            return Place(id, e.Parent?.Id, list[to].Id, by > 0);
        }

        /// <summary>メニューから外す。項目はとっておき、いつでも戻せる。動きの仕組みやパラメータは残る</summary>
        public bool Remove(string id)
        {
            var e = Find(id);
            if (!Editing || e == null || e.Fixed) return false;
            Undo.IncrementCurrentGroup();
            Adopt();
            if (_hidden == null) _hidden = Make(HiddenName, _holder).transform;
            Move(ObjectOf(e), _hidden, null, false);
            Done("メニューから外す");
            return true;
        }

        /// <summary>取り込んだ後の置き場所（取り込む前の項目にはないので、後付けのメニューから探す）</summary>
        private Transform ObjectOf(MenuEntry e) => e.Object != null
            ? e.Object.transform
            : _holder.GetComponentsInChildren(TargetType, true).First(t => InstallerOf(t) == e.Installer).transform;

        private void Move(Transform t, Transform parent, Transform anchor, bool after)
        {
            Undo.RegisterChildrenOrderUndo(t.parent, "リグボード: メニュー");
            Undo.RegisterChildrenOrderUndo(parent, "リグボード: メニュー");
            if (t.parent != parent) Undo.SetTransformParent(t, parent, "リグボード: メニュー");
            // 自分を最後へどけてから数えると、前後どちらへ動かしても番号がずれない
            t.SetAsLastSibling();
            t.SetSiblingIndex(anchor != null && anchor.parent == parent ? anchor.GetSiblingIndex() + (after ? 1 : 0) : EndOf(parent));
        }

        /// <summary>空のサブメニューを足す</summary>
        public GameObject AddFolder(string parent)
        {
            if (!Editing) return null;
            var into = Find(parent);
            Undo.IncrementCurrentGroup();
            Adopt();
            var at = into != null && into.CanHold ? into.Object.transform : _holder;
            var made = Make("新しいサブメニュー", at);
            var item = Undo.AddComponent<ModularAvatarMenuItem>(made);
            item.Control = Clone(new VRCExpressionsMenu.Control { name = made.name, type = VRCExpressionsMenu.Control.ControlType.SubMenu });
            item.label = made.name;
            item.automaticValue = false;
            item.MenuSource = SubmenuSource.Children;
            made.transform.SetSiblingIndex(EndOf(at));
            Done("サブメニューを足す");
            return made;
        }

        public void Delete(MenuEntry e)
        {
            if (!e.CanHold || e.Children.Count > 0) return;
            Undo.IncrementCurrentGroup();
            Undo.DestroyObjectImmediate(e.Object);
            Done("サブメニューを消す");
        }

        public static void Edit(MenuEntry e, string label, Texture2D icon)
        {
            Undo.RecordObject(e.Item, "リグボード: メニューの名前・絵");
            e.Item.label = label;
            e.Item.Control.name = label;
            e.Item.Control.icon = icon;
            RigBoardBody.Changed(e.Item);
        }
    }
}
