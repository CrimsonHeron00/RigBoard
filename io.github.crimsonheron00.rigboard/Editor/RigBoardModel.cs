using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace RigBoard
{
    /// <summary>同じ名前の揺れ物をまとめた組（例: phys_skirt が 14 本）</summary>
    public sealed class SpringGroup
    {
        public string Key;
        public string Name;
        public string Category;
        public readonly List<VRCPhysBone> Bones = new List<VRCPhysBone>();
    }

    /// <summary>アバターで使われているマテリアル 1 つと、使っている場所</summary>
    public sealed class MaterialUse
    {
        public Material Material;
        public readonly List<(Renderer Renderer, int Slot)> Slots = new List<(Renderer, int)>();
    }

    /// <summary>アバターから読み取った中身（読むだけ。書き換えは画面側で行う）</summary>
    public sealed class RigBoardModel
    {
        public static readonly string[] Categories = { "髪", "耳", "尻尾", "体", "服", "小物", "その他" };

        // 上から順に調べる。英字は単語の頭、日本語は部分一致で見る（earring を「耳」、ponytail を「尻尾」にしないための順番）
        private static readonly (string Category, string[] Words)[] Rules =
        {
            ("小物", new[] { "earring", "pierc", "halo", "necklace", "acc", "chain", "glasses", "horn", "ピアス", "小物", "アクセ", "角" }),
            ("髪", new[] { "hair", "kami", "ahoge", "bang", "pony", "twintail", "髪", "アホ毛" }),
            ("尻尾", new[] { "tail", "shippo", "sippo", "尻尾", "しっぽ" }),
            ("耳", new[] { "ear", "mimi", "kemomimi", "耳" }),
            ("服", new[] { "skirt", "cloth", "sleeve", "coat", "cape", "tie", "nectie", "necktie", "ribbon", "frill", "hood", "jacket", "dress", "服", "スカート", "袖", "リボン" }),
            ("体", new[] { "bust", "breast", "chest", "mune", "boob", "ass", "butt", "hip", "thigh", "belly", "leg", "胸", "尻", "腿", "もも" }),
        };

        public VRCAvatarDescriptor Avatar;
        public readonly List<SpringGroup> Springs = new List<SpringGroup>();
        public readonly List<VRCPhysBoneCollider> Colliders = new List<VRCPhysBoneCollider>();
        public readonly List<Renderer> Renderers = new List<Renderer>();
        public readonly List<MaterialUse> Materials = new List<MaterialUse>();

        public static RigBoardModel Read(VRCAvatarDescriptor avatar)
        {
            var model = new RigBoardModel { Avatar = avatar };
            if (avatar == null) return model;
            // ふにゃ指の揺れ物は、ふにゃ指が値を入れ直すので、専用のノードだけで変える
            var fingers = RigBoardGadget.Of("ふにゃ指").PartOf(avatar.gameObject);
            foreach (var bone in avatar.GetComponentsInChildren<VRCPhysBone>(true).Where(b => fingers == null || !b.transform.IsChildOf(fingers.transform)))
            {
                var category = CategoryOf(bone);
                var name = BaseName(ReadableName(bone.transform));
                var key = category + "/" + name;
                var group = model.Springs.Find(g => g.Key == key);
                if (group == null)
                {
                    group = new SpringGroup { Key = key, Name = name, Category = category };
                    model.Springs.Add(group);
                }
                group.Bones.Add(bone);
            }
            model.Colliders.AddRange(avatar.GetComponentsInChildren<VRCPhysBoneCollider>(true));
            foreach (var renderer in avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (!(renderer is SkinnedMeshRenderer) && !(renderer is MeshRenderer)) continue;
                var materials = renderer.sharedMaterials;
                if (materials.All(m => m == null)) continue;
                model.Renderers.Add(renderer);
                for (int i = 0; i < materials.Length; i++)
                {
                    if (materials[i] == null) continue;
                    var use = model.UseOf(materials[i]);
                    if (use == null)
                    {
                        use = new MaterialUse { Material = materials[i] };
                        model.Materials.Add(use);
                    }
                    use.Slots.Add((renderer, i));
                }
            }
            return model;
        }

        public MaterialUse UseOf(Material material) => Materials.Find(m => m.Material == material);

        /// <summary>オブジェクトの名前で分け、分からなければ骨の名前で分ける</summary>
        public static string CategoryOf(VRCPhysBone bone)
        {
            var category = CategoryOf(bone.gameObject.name);
            if (category == null && bone.rootTransform != null) category = CategoryOf(bone.rootTransform.name);
            return category ?? "その他";
        }

        public static string CategoryOf(string name)
        {
            // BustCollider_L → bust / collider / l
            var spaced = Regex.Replace(name, "([a-z])([A-Z])", "$1 $2").ToLowerInvariant();
            var words = Regex.Split(spaced, @"[^\p{L}]+");
            foreach (var (category, keys) in Rules)
                foreach (var key in keys)
                    if (key[0] < 128 ? words.Any(w => w.StartsWith(key, StringComparison.Ordinal)) : spaced.Contains(key))
                        return category;
            return null;
        }

        /// <summary>「───」のような記号だけの名前は、読める名前が出るまで親をさかのぼる</summary>
        private static string ReadableName(Transform t)
        {
            for (var p = t; p != null; p = p.parent)
                if (p.name.Any(char.IsLetterOrDigit)) return p.name;
            return t.name;
        }

        /// <summary>左右と番号を外した名前（phys_bust_L → phys_bust、Skirt_01 → Skirt）</summary>
        public static string BaseName(string name)
        {
            var result = Regex.Replace(name, @"\s*\(\d+\)$", "");
            result = Regex.Replace(result, @"[._\- ]?\d+$", "");
            result = Regex.Replace(result, @"[._\- ](L|R|Left|Right)$", "", RegexOptions.IgnoreCase);
            return result.Length == 0 ? name : result;
        }

        /// <summary>シェイプの一覧の見出し（--Eye--、-mouth-、_____OFF_____ など）なら、記号を外した小文字の名前。見出しでなければ null</summary>
        public static string HeadingOf(string shape) =>
            Regex.IsMatch(shape, @"^([-=_*]{2,}|-[\p{L}\p{N}]|_.+_$)") ? shape.Trim('-', '=', '_', '*', ' ').ToLowerInvariant() : null;

        public static Transform RootOf(VRCPhysBone bone) => bone.rootTransform != null ? bone.rootTransform : bone.transform;
    }
}
