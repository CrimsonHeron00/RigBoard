using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace RigBoard
{
    /// <summary>
    /// GoGoLoco の設定。アバターに付けた部品（MA Parameters、VRCFury 版は Full Controller）の初期値を読み書きする。
    /// プレハブの元のファイルは変えず、シーンの側の上書きにする
    /// </summary>
    public static class RigBoardGoGo
    {
        public sealed class Setting
        {
            public string Name;
            public string Title;
            /// <summary>オン・オフの設定（そうでなければ、番号で形を選ぶ）</summary>
            public bool Switch;
            /// <summary>値が 0 のときに「使う」になる</summary>
            public bool ZeroIsOn;
            public string Tip;
        }

        public static readonly Setting[] Settings =
        {
            new Setting { Name = "Go/StandIdle", Title = "立ち方", Tip = "止まって立っているときの形" },
            new Setting { Name = "Go/CrouchIdle", Title = "しゃがみ方", Tip = "しゃがんで止まっているときの形" },
            new Setting { Name = "Go/ProneIdle", Title = "伏せ方", Tip = "一番低い姿勢で止まっているときの形" },
            new Setting { Name = "Go/Locomotion", Title = "歩く・走る動き", Switch = true, ZeroIsOn = true, Tip = "オフにすると、移動しても止まった形のまま滑るように動きます" },
            new Setting { Name = "Go/Jump&Fall", Title = "ジャンプ・落ちる動き", Switch = true, ZeroIsOn = true, Tip = "オフにすると、ジャンプや落下で体の形が変わりません" },
            new Setting { Name = "Go/StandType", Title = "浮いて移動する", Switch = true, Tip = "GoGoLoco のメニューの「Hovering」です" },
            new Setting { Name = "Go/StandIdleMirror", Title = "立ち方を左右反転", Switch = true },
            new Setting { Name = "Go/CrouchIdleMirror", Title = "しゃがみ方を左右反転", Switch = true },
            new Setting { Name = "Go/ProneIdleMirror", Title = "伏せ方を左右反転", Switch = true },
        };

        public sealed class Choice
        {
            public int Value;
            public string Label;
            public Texture2D Icon;
        }

        private static (ModularAvatarParameters Part, int Index) Find(GameObject gogo, string name)
        {
            foreach (var part in gogo.GetComponentsInChildren<ModularAvatarParameters>(true).Where(RigBoardTool.Live))
            {
                var index = part.parameters.FindIndex(p => !p.isPrefix && p.nameOrPrefix == name);
                if (index >= 0) return (part, index);
            }
            return (null, -1);
        }

        /// <summary>初期値。その設定がない版なら null</summary>
        public static float? Get(GameObject gogo, string name)
        {
            var (part, index) = Find(gogo, name);
            return part == null ? RigBoardFury.Default(gogo, name) : part.parameters[index].defaultValue;
        }

        public static void Set(GameObject gogo, string name, float value)
        {
            var (part, index) = Find(gogo, name);
            if (part == null)
            {
                RigBoardFury.SetDefault(gogo.GetComponentInParent<VRCAvatarDescriptor>(true), gogo, name, value);
                return;
            }
            Undo.RecordObject(part, "リグボード: 最初の値");
            var p = part.parameters[index];
            p.defaultValue = value;
            p.hasExplicitDefaultValue = true;
            part.parameters[index] = p;
            RigBoardBody.Changed(part);
        }

        /// <summary>GoGoLoco のメニューにある選択肢。名前と絵も、そのメニューの物を使う</summary>
        public static List<Choice> Choices(GameObject gogo, string name)
        {
            var found = new Dictionary<int, Choice> { [0] = new Choice { Value = 0, Label = "標準" } };
            var seen = new HashSet<VRCExpressionsMenu>();
            void Walk(VRCExpressionsMenu menu)
            {
                if (menu == null || !seen.Add(menu)) return;
                foreach (var c in menu.controls)
                {
                    var value = Mathf.RoundToInt(c.value);
                    if (c.type != VRCExpressionsMenu.Control.ControlType.SubMenu && c.parameter?.name == name && (!found.TryGetValue(value, out var old) || old.Icon == null))
                        found[value] = new Choice { Value = value, Label = value == 0 ? "標準" : RigBoardMenu.Plain(c.name, "").Trim() is var text && text.Length > 0 ? text : value + " 番", Icon = c.icon };
                    Walk(c.subMenu);
                }
            }
            foreach (var installer in gogo.GetComponentsInChildren<ModularAvatarMenuInstaller>(true)) Walk(installer.menuToAppend);
            foreach (var full in RigBoardFury.Parts(gogo, "FullController"))
                foreach (var (menu, _) in RigBoardFury.Menus(full)) Walk(menu);
            return found.Values.OrderBy(c => c.Value).ToList();
        }

        /// <summary>アバターに付けられるプレハブ（Modular Avatar 用と、VRCFury が入っていれば VRCFury 用も）。よく使う方（All）を先にする</summary>
        public static List<GameObject> Prefabs() => _prefabs ?? (_prefabs = AssetDatabase.FindAssets("GogoLoco t:Prefab").Select(AssetDatabase.GUIDToAssetPath)
            .Where(p => p.EndsWith("(Modular Avatar).prefab") || RigBoardFury.Installed && p.EndsWith("(VRCFury).prefab"))
            .OrderBy(p => p.EndsWith("(VRCFury).prefab") ? 1 : 0).ThenBy(p => p.Contains(" All ") ? 0 : 1).ThenBy(p => p)
            .Select(AssetDatabase.LoadAssetAtPath<GameObject>).Where(p => p != null).ToList());
        private static List<GameObject> _prefabs;
        /// <summary>ファイルが増減したら、次に使うときに探し直す</summary>
        public static void Forget() => _prefabs = null;
    }
}
