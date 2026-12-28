using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

namespace RigBoard
{
    /// <summary>
    /// ポーズを付けるための分身。骨と見た目だけを複製し、シーンには保存しない。
    /// 本物のアバターは、終わるまで隠すだけで、ポーズも値も変えない
    /// </summary>
    public sealed class RigBoardPoser : IDisposable
    {
        /// <summary>手足 1 本（根元・中間・先）の IK</summary>
        public sealed class Limb
        {
            public string Label;
            public bool IsLeg;
            public Transform Upper, Lower, End;
            /// <summary>先を持っていく所と向き、ひじ・ひざを向ける所</summary>
            public Vector3 Target, Hint;
            public Quaternion Rotation;
            /// <summary>まっすぐで曲がる向きが決まらないときの向き</summary>
            public Vector3 DefaultBend;

            /// <summary>今の形から、目標を読み直す</summary>
            public void Read()
            {
                Target = End.position;
                Rotation = End.rotation;
                var axis = (End.position - Upper.position).normalized;
                var bend = Vector3.ProjectOnPlane(Lower.position - Upper.position, axis);
                var length = Vector3.Distance(Upper.position, Lower.position);
                if (bend.magnitude < length * 0.05f) bend = Vector3.ProjectOnPlane(DefaultBend, axis);
                Hint = Lower.position + bend.normalized * length * 0.8f;
            }

            /// <summary>2 本の骨の IK。届かないときは伸ばしきり、骨の長さは変えない</summary>
            public void Solve()
            {
                var root = Upper.position;
                var a = Vector3.Distance(root, Lower.position);
                var b = Vector3.Distance(Lower.position, End.position);
                var to = Target - root;
                if (a < 1e-5f || b < 1e-5f || to.sqrMagnitude < 1e-8f) return;
                var dir = to.normalized;
                var d = Mathf.Clamp(to.magnitude, Mathf.Abs(a - b) + 1e-4f, (a + b) * 0.9995f);
                var bend = Vector3.ProjectOnPlane(Hint - root, dir);
                if (bend.sqrMagnitude < 1e-8f) bend = Vector3.ProjectOnPlane(DefaultBend, dir);
                if (bend.sqrMagnitude < 1e-8f) bend = Vector3.Cross(dir, Vector3.right);
                var x = (a * a - b * b + d * d) / (2f * d);
                var y = Mathf.Sqrt(Mathf.Max(0f, a * a - x * x));
                var joint = root + dir * x + bend.normalized * y;
                Upper.rotation = Quaternion.FromToRotation(Lower.position - root, joint - root) * Upper.rotation;
                Lower.rotation = Quaternion.FromToRotation(End.position - Lower.position, root + dir * d - Lower.position) * Lower.rotation;
                End.rotation = Rotation;
            }
        }

        public readonly GameObject Clone;
        public readonly Animator Animator;
        public readonly List<Limb> Limbs = new List<Limb>();
        private readonly GameObject _original;
        private readonly List<GameObject> _wasHidden = new List<GameObject>();
        private HumanPoseHandler _handler;

        public bool Alive => Clone != null && Animator != null;

        /// <summary>骨と見た目だけの分身を、原点・正面向きで作る（まだ動かしていない。使う側で SetActive する）</summary>
        public static GameObject MakeClone(VRCAvatarDescriptor avatar)
        {
            GameObject clone;
            // 動いていない入れ物の中で複製し、部品のスクリプトが動き出す前に外す
            var holder = new GameObject("RigBoard temp") { hideFlags = HideFlags.HideAndDontSave };
            holder.SetActive(false);
            try
            {
                clone = Object.Instantiate(avatar.gameObject, holder.transform);
                clone.name = avatar.gameObject.name + " (RigBoard)";
                clone.SetActive(false);
                AttachOutfits(clone);
                AdjustScales(clone);
                Strip(clone);
                clone.transform.SetParent(null, false);
            }
            finally
            {
                Object.DestroyImmediate(holder);
            }
            foreach (var t in clone.GetComponentsInChildren<Transform>(true)) t.gameObject.hideFlags = HideFlags.HideAndDontSave;
            // 書き出す値がずれないように、原点・正面向きで作業する
            clone.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            // 編集中の Unity は、骨を動かしてもメッシュの形をすぐには作り直さないので、描くたびに作り直させる
            foreach (var r in clone.GetComponentsInChildren<SkinnedMeshRenderer>(true)) r.forceMatrixRecalculationPerRender = true;
            return clone;
        }

        public RigBoardPoser(VRCAvatarDescriptor avatar)
        {
            Clone = MakeClone(avatar);
            Clone.SetActive(true);
            Animator = Clone.GetComponent<Animator>();
            Animator.runtimeAnimatorController = null;
            _handler = new HumanPoseHandler(Animator.avatar, Clone.transform);
            AddLimb("左手", false, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand);
            AddLimb("右手", false, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand);
            AddLimb("左足", true, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot);
            AddLimb("右足", true, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot);
            ReadLimbs();

            _original = avatar.gameObject;
            var visibility = SceneVisibilityManager.instance;
            foreach (var t in _original.GetComponentsInChildren<Transform>(true))
                if (visibility.IsHidden(t.gameObject)) _wasHidden.Add(t.gameObject);
            visibility.Hide(_original, true);
        }

        public void Dispose()
        {
            _handler?.Dispose();
            _handler = null;
            if (Clone != null) Object.DestroyImmediate(Clone);
            if (_original == null) return;
            SceneVisibilityManager.instance.Show(_original, true);
            foreach (var g in _wasHidden)
                if (g != null) SceneVisibilityManager.instance.Hide(g, false);
        }

        /// <summary>
        /// アップロードのときに Modular Avatar が骨につなぐ服・小物を、分身でも骨につなぐ。
        /// 名前が本体の骨と重なるとヒト型の骨を取り違えるので、つないだ骨は名前を変える
        /// </summary>
        private static void AttachOutfits(GameObject clone)
        {
            var moves = new List<(Transform Child, Transform Parent, bool Snap)>();
            void Match(Transform from, Transform to, string prefix, string suffix)
            {
                moves.Add((from, to, false));
                foreach (Transform child in from)
                {
                    var name = child.name;
                    if (!name.StartsWith(prefix) || !name.EndsWith(suffix) || name.Length <= prefix.Length + suffix.Length) continue;
                    var match = to.Find(name.Substring(prefix.Length, name.Length - prefix.Length - suffix.Length));
                    if (match != null) Match(child, match, prefix, suffix);
                }
            }
            foreach (var merge in clone.GetComponentsInChildren<ModularAvatarMergeArmature>(true))
            {
                var target = merge.mergeTargetObject;
                if (target != null && !target.transform.IsChildOf(merge.transform)) Match(merge.transform, target.transform, merge.prefix ?? "", merge.suffix ?? "");
            }
            foreach (var proxy in clone.GetComponentsInChildren<ModularAvatarBoneProxy>(true))
            {
                var target = proxy.target;
                if (target == null || target.IsChildOf(proxy.transform)) continue;
                moves.Add((proxy.transform, target, proxy.attachmentMode == BoneProxyAttachmentMode.AsChildAtRoot || proxy.attachmentMode == BoneProxyAttachmentMode.Unset));
            }
            // VRCFury の Armature Link。中の骨もつなぐ物は、同じ名前の骨へ 1 本ずつ付ける
            foreach (var link in RigBoardFury.Links(clone))
            {
                void Pair(Transform from, Transform to)
                {
                    moves.Add((from, to, link.Snap));
                    if (!link.Recursive) return;
                    foreach (Transform child in from)
                    {
                        var name = link.NameOf(child);
                        var match = name.Length > 0 ? to.Find(name) : null;
                        if (match != null) Pair(child, match);
                    }
                }
                Pair(link.Bone, link.Target);
            }
            foreach (var (child, parent, snap) in moves)
            {
                if (parent.IsChildOf(child)) continue;
                child.SetParent(parent, true);
                if (snap) child.SetPositionAndRotation(parent.position, parent.rotation);
                child.name = "RigBoard_" + child.name;
            }
        }

        /// <summary>
        /// 「この骨だけの大きさ」（Scale Adjuster）は、アップロードのときに形になる物なので、分身では自分で形にする。
        /// Modular Avatar と同じく、着せた服の骨には効かない（服の骨にも付いていれば、そちらが効く）
        /// </summary>
        private static void AdjustScales(GameObject clone)
        {
            var map = new Dictionary<Transform, Transform>();
            foreach (var a in clone.GetComponentsInChildren<ModularAvatarScaleAdjuster>(true))
            {
                var t = new GameObject("RigBoard_Scale").transform;
                t.SetParent(a.transform, false);
                t.localScale = a.Scale;
                map[a.transform] = t;
            }
            if (map.Count == 0) return;
            foreach (var r in clone.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                r.bones = r.bones.Select(b => b != null && map.TryGetValue(b, out var to) ? to : b).ToArray();
        }

        /// <summary>骨・メッシュ・Animator・コンストレイント（ひねり補助の骨）だけを残す</summary>
        private static void Strip(GameObject clone)
        {
            bool Keep(Component c) => c == null || c is Transform || c is Animator && c.gameObject == clone || c is SkinnedMeshRenderer || c is MeshRenderer || c is MeshFilter
                                      || c is UnityEngine.Animations.IConstraint || c.GetType().Name.StartsWith("VRC") && c.GetType().Name.EndsWith("Constraint");
            // ほかの部品に必要とされている部品は先に消せないので、消せる物から順に消す
            for (int pass = 0; pass < 8; pass++)
            {
                var rest = clone.GetComponentsInChildren<Component>(true).Where(c => !Keep(c)).ToList();
                if (rest.Count == 0) return;
                foreach (var c in rest)
                {
                    if (c == null) continue;
                    var needed = c.GetComponents<Component>().Any(o => o != null && o != c && o.GetType().GetCustomAttributes(typeof(RequireComponent), true).Cast<RequireComponent>()
                        .Any(r => new[] { r.m_Type0, r.m_Type1, r.m_Type2 }.Any(t => t != null && t.IsInstanceOfType(c))));
                    if (!needed) Object.DestroyImmediate(c);
                }
            }
        }

        private void AddLimb(string label, bool leg, HumanBodyBones upper, HumanBodyBones lower, HumanBodyBones end)
        {
            Limbs.Add(new Limb
            {
                Label = label, IsLeg = leg, DefaultBend = leg ? Vector3.forward : Vector3.back,
                Upper = Animator.GetBoneTransform(upper), Lower = Animator.GetBoneTransform(lower), End = Animator.GetBoneTransform(end),
            });
        }

        /// <summary>動かした形を、シーンビューにすぐ出す</summary>
        public static void Redraw()
        {
            EditorApplication.QueuePlayerLoopUpdate();
            SceneView.RepaintAll();
        }

        public void ReadLimbs()
        {
            foreach (var l in Limbs) l.Read();
        }

        /// <summary>腰や背骨を動かした後に呼ぶ。固定する手足は元の場所へ戻し、ほかは体に付いて行く</summary>
        public void AfterBodyMove(bool pinHands, bool pinFeet)
        {
            foreach (var l in Limbs)
                if (l.IsLeg ? pinFeet : pinHands) l.Solve();
                else l.Read();
        }

        public HumanPose Capture()
        {
            var pose = new HumanPose();
            _handler.GetHumanPose(ref pose);
            return pose;
        }

        public void Apply(HumanPose pose)
        {
            _handler.SetHumanPose(ref pose);
            ReadLimbs();
        }

        /// <summary>クリップの、ある時刻のポーズを取り込む</summary>
        public void Sample(AnimationClip clip, float time)
        {
            clip.SampleAnimation(Clone, time);
            var pose = Capture();
            Clone.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            Apply(pose);
        }

        /// <summary>指の握り（0 = 開く / 1 = 握る）</summary>
        public static void Grip(ref HumanPose pose, bool left, float grip)
        {
            var side = left ? "Left " : "Right ";
            for (int i = 0; i < HumanTrait.MuscleCount; i++)
            {
                var name = HumanTrait.MuscleName[i];
                if (name.StartsWith(side) && name.EndsWith("Stretched") && RigBoardMotion.Attribute(name) != name) pose.muscles[i] = Mathf.Lerp(0.7f, -0.9f, grip);
            }
        }

        public static float GripOf(HumanPose pose, bool left)
        {
            var i = Array.IndexOf(HumanTrait.MuscleName, left ? "Left Middle 1 Stretched" : "Right Middle 1 Stretched");
            return Mathf.InverseLerp(0.7f, -0.9f, pose.muscles[i]);
        }
    }
}
