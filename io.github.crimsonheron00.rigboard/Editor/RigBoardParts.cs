using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace RigBoard
{
    [Flags]
    public enum BodyPart
    {
        None = 0, Head = 1, Chest = 2, Hips = 4, LeftArm = 8, LeftHand = 16, RightArm = 32, RightHand = 64, LeftLeg = 128, LeftFoot = 256, RightLeg = 512, RightFoot = 1024,
        All = 2047,
    }

    /// <summary>骨・メッシュ・シェイプが、体のどの部位に効いているかを調べる</summary>
    public sealed class RigBoardParts
    {
        public static readonly (BodyPart Part, string Label, HumanBodyBones Bone)[] List =
        {
            (BodyPart.Head, "頭", HumanBodyBones.Head), (BodyPart.Chest, "胸", HumanBodyBones.Chest), (BodyPart.Hips, "腰", HumanBodyBones.Hips),
            (BodyPart.RightArm, "右腕", HumanBodyBones.RightLowerArm), (BodyPart.LeftArm, "左腕", HumanBodyBones.LeftLowerArm),
            (BodyPart.RightHand, "右手", HumanBodyBones.RightHand), (BodyPart.LeftHand, "左手", HumanBodyBones.LeftHand),
            (BodyPart.RightLeg, "右脚", HumanBodyBones.RightLowerLeg), (BodyPart.LeftLeg, "左脚", HumanBodyBones.LeftLowerLeg),
            (BodyPart.RightFoot, "右足", HumanBodyBones.RightFoot), (BodyPart.LeftFoot, "左足", HumanBodyBones.LeftFoot),
        };

        private readonly Transform _root;
        private readonly Dictionary<Transform, FuryLink> _links = new Dictionary<Transform, FuryLink>();
        private readonly Dictionary<Transform, BodyPart> _bones = new Dictionary<Transform, BodyPart>();
        private readonly Dictionary<string, BodyPart> _names = new Dictionary<string, BodyPart>();

        // メッシュの中身は変わらないので、調べた結果を使い回す
        private static readonly Dictionary<(int Renderer, int Mesh), BodyPart[]> Vertices = new Dictionary<(int, int), BodyPart[]>();
        private static readonly Dictionary<(int Renderer, int Mesh, string Shape), BodyPart> Found = new Dictionary<(int, int, string), BodyPart>();

        public RigBoardParts(VRCAvatarDescriptor avatar)
        {
            if (avatar == null) return;
            _root = avatar.transform;
            foreach (var link in RigBoardFury.Links(avatar.gameObject)) _links[link.Bone] = link;
            var animator = avatar.GetComponent<Animator>();
            if (animator == null || !animator.isHuman) return;
            for (var b = HumanBodyBones.Hips; b < HumanBodyBones.LastBone; b++)
            {
                var t = animator.GetBoneTransform(b);
                if (t != null) _bones[t] = PartOf(b);
            }
            var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            if (hips == null) return;
            foreach (var t in hips.GetComponentsInChildren<Transform>(true))
                if (!_names.ContainsKey(t.name)) _names[t.name] = Of(t);
        }

        public static BodyPart PartOf(HumanBodyBones bone)
        {
            switch (bone)
            {
                case HumanBodyBones.Head: case HumanBodyBones.Neck: case HumanBodyBones.Jaw: case HumanBodyBones.LeftEye: case HumanBodyBones.RightEye: return BodyPart.Head;
                case HumanBodyBones.Chest: case HumanBodyBones.UpperChest: return BodyPart.Chest;
                case HumanBodyBones.Hips: case HumanBodyBones.Spine: return BodyPart.Hips;
                case HumanBodyBones.LeftShoulder: case HumanBodyBones.LeftUpperArm: case HumanBodyBones.LeftLowerArm: return BodyPart.LeftArm;
                case HumanBodyBones.RightShoulder: case HumanBodyBones.RightUpperArm: case HumanBodyBones.RightLowerArm: return BodyPart.RightArm;
                case HumanBodyBones.LeftUpperLeg: case HumanBodyBones.LeftLowerLeg: return BodyPart.LeftLeg;
                case HumanBodyBones.RightUpperLeg: case HumanBodyBones.RightLowerLeg: return BodyPart.RightLeg;
                case HumanBodyBones.LeftFoot: case HumanBodyBones.LeftToes: return BodyPart.LeftFoot;
                case HumanBodyBones.RightFoot: case HumanBodyBones.RightToes: return BodyPart.RightFoot;
            }
            // 残りは指
            return bone.ToString().StartsWith("Left") ? BodyPart.LeftHand : BodyPart.RightHand;
        }

        /// <summary>この骨・物が付いている部位。親をたどり、MA で付く先が決まっている物はその先を見る</summary>
        public BodyPart Of(Transform t)
        {
            for (int guard = 0; t != null && t != _root && guard < 200; guard++)
            {
                if (_bones.TryGetValue(t, out var part)) return part;
                if (t.TryGetComponent<ModularAvatarBoneProxy>(out var proxy) && proxy.target != null && !proxy.target.IsChildOf(t))
                {
                    t = proxy.target;
                    continue;
                }
                if (_links.TryGetValue(t, out var link))
                {
                    t = link.Target;
                    continue;
                }
                for (var up = _links.Count > 0 ? t.parent : null; up != null && up != _root; up = up.parent)
                    if (_links.TryGetValue(up, out link) && link.Recursive && _names.TryGetValue(link.NameOf(t), out part)) return part;
                var merge = t.GetComponentInParent<ModularAvatarMergeArmature>(true);
                if (merge != null)
                {
                    // 着せた服の骨は、体の同じ名前の骨と同じ部位
                    var name = t.name;
                    if (!string.IsNullOrEmpty(merge.prefix) && name.StartsWith(merge.prefix)) name = name.Substring(merge.prefix.Length);
                    if (!string.IsNullOrEmpty(merge.suffix) && name.EndsWith(merge.suffix)) name = name.Substring(0, name.Length - merge.suffix.Length);
                    if (_names.TryGetValue(name, out part)) return part;
                }
                t = t.parent;
            }
            return BodyPart.None;
        }

        /// <summary>頂点ごとの、一番強く付いて行く部位</summary>
        private BodyPart[] VerticesOf(SkinnedMeshRenderer r)
        {
            var key = (r.GetInstanceID(), r.sharedMesh.GetInstanceID());
            if (Vertices.TryGetValue(key, out var result)) return result;
            var bones = r.bones.Select(Of).ToArray();
            var counts = r.sharedMesh.GetBonesPerVertex();
            var weights = r.sharedMesh.GetAllBoneWeights();
            result = new BodyPart[r.sharedMesh.vertexCount];
            var at = 0;
            for (int v = 0; v < counts.Length; v++)
            {
                // 重みは大きい順に並んでいる
                if (counts[v] > 0 && weights[at].boneIndex < bones.Length) result[v] = bones[weights[at].boneIndex];
                at += counts[v];
            }
            Vertices[key] = result;
            return result;
        }

        /// <summary>メッシュが覆っている部位（ごくわずかに掛かる所は数えない）</summary>
        public BodyPart Of(Renderer r)
        {
            if (!(r is SkinnedMeshRenderer s) || s.sharedMesh == null || s.bones.Length == 0) return Of(r.transform);
            var key = (s.GetInstanceID(), s.sharedMesh.GetInstanceID(), "");
            if (Found.TryGetValue(key, out var parts)) return parts;
            return Found[key] = Main(VerticesOf(s).GroupBy(p => p).ToDictionary(g => g.Key, g => (float)g.Count()), 0.05f);
        }

        /// <summary>シェイプが動かす部位</summary>
        public BodyPart Of(SkinnedMeshRenderer r, string shape)
        {
            var key = (r.GetInstanceID(), r.sharedMesh.GetInstanceID(), shape);
            if (Found.TryGetValue(key, out var parts)) return parts;
            var index = r.sharedMesh.GetBlendShapeIndex(shape);
            var sums = new Dictionary<BodyPart, float>();
            if (index >= 0)
            {
                var moves = new Vector3[r.sharedMesh.vertexCount];
                r.sharedMesh.GetBlendShapeFrameVertices(index, r.sharedMesh.GetBlendShapeFrameCount(index) - 1, moves, null, null);
                var vertices = VerticesOf(r);
                for (int i = 0; i < moves.Length; i++)
                {
                    var length = moves[i].magnitude;
                    if (length < 1e-5f) continue;
                    sums.TryGetValue(vertices[i], out var sum);
                    sums[vertices[i]] = sum + length;
                }
            }
            return Found[key] = Main(sums, 0.1f);
        }

        private static BodyPart Main(Dictionary<BodyPart, float> sums, float threshold)
        {
            var total = sums.Values.Sum();
            return total <= 0f ? BodyPart.None : sums.Where(s => s.Value >= total * threshold).Aggregate(BodyPart.None, (a, s) => a | s.Key);
        }

        public BodyPart Of(WearItem item)
        {
            var parts = item.Renderers.Aggregate(BodyPart.None, (a, r) => a | Of(r));
            // 仕掛けは、中の部品が付く骨で見る
            if (parts == BodyPart.None)
                foreach (var proxy in item.Object.GetComponentsInChildren<ModularAvatarBoneProxy>(true)) parts |= Of(proxy.transform);
            if (parts == BodyPart.None)
                foreach (var link in _links.Values.Where(l => l.Bone.IsChildOf(item.Object.transform))) parts |= Of(link.Bone);
            return parts;
        }

        public static string Names(BodyPart parts)
        {
            if (parts == BodyPart.All) return "全身";
            return string.Join("・", List.Where(p => (parts & p.Part) != 0).Select(p => p.Label));
        }

        public static int Count(BodyPart parts) => List.Count(p => (parts & p.Part) != 0);
    }
}
