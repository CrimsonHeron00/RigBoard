using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;
using VRC.SDKBase.Editor.BuildPipeline;
using VRC.SDKBase.Validation.Performance;
using VRC.SDKBase.Validation.Performance.Stats;
using Object = UnityEngine.Object;

namespace RigBoard
{
    /// <summary>軽さチェック。段階の計算は VRChat SDK に任せ、何が重いかの内訳を足す</summary>
    [Serializable]
    public sealed class RigBoardPerf
    {
        // 組み込みの後に Unity がスクリプトを読み直すことがあるので、結果は保存できる形で持つ
        [Serializable]
        public sealed class Row
        {
            [SerializeField] private string _kind;
            [SerializeField] private float _next = -1f;
            public Kind Kind
            {
                get => Array.Find(Kinds, k => k.Id == _kind);
                set => _kind = value.Id;
            }
            public float Value;
            public PerformanceRating Rating;
            /// <summary>1 つ上の段階の上限（一番良い段階なら null）</summary>
            public float? Next
            {
                get => _next < 0f ? (float?)null : _next;
                set => _next = value ?? -1f;
            }
            public PerformanceRating NextRating;
        }

        public sealed class Kind
        {
            public string Id;
            public AvatarPerformanceCategory Category;
            public string Label;
            public string Unit;
            public string Hint;
            public Func<AvatarPerformanceStats, float> Value;
            public Func<AvatarPerformanceStatsLevel, float> Limit;
        }

        private static float Longest(Bounds b) => Mathf.Max(b.size.x, b.size.y, b.size.z);

        private static Kind Make(string id, AvatarPerformanceCategory category, string label, string unit, Func<AvatarPerformanceStats, float> value, Func<AvatarPerformanceStatsLevel, float> limit, string hint) =>
            new Kind { Id = id, Category = category, Label = label, Unit = unit, Value = value, Limit = limit, Hint = hint };

        public static readonly Kind[] Kinds =
        {
            Make("poly", AvatarPerformanceCategory.PolyCount, "ポリゴン", "", s => s.polyCount ?? 0, l => l.polyCount, "多い服や小物を外すと減ります。隠すだけでは減りません。"),
            Make("material", AvatarPerformanceCategory.MaterialCount, "マテリアル", "個", s => s.materialCount ?? 0, l => l.materialCount, "メッシュごとの数の合計です。使わない服や小物を外すと減ります。"),
            Make("skinned", AvatarPerformanceCategory.SkinnedMeshCount, "動くメッシュ", "個", s => s.skinnedMeshCount ?? 0, l => l.skinnedMeshCount, "体や服など、骨で動くメッシュの数です。"),
            Make("mesh", AvatarPerformanceCategory.MeshCount, "動かないメッシュ", "個", s => s.meshCount ?? 0, l => l.meshCount, "小物など、形の変わらないメッシュの数です。"),
            Make("texture", AvatarPerformanceCategory.TextureMegabytes, "テクスチャの容量", "MB", s => s.textureMegabytes ?? 0, l => l.textureMegabytes, "大きい絵は、インポート設定の Max Size を半分にすると、容量がおよそ 1/4 になります（元のファイルの設定が変わります）。"),
            Make("bone", AvatarPerformanceCategory.BoneCount, "骨", "本", s => s.boneCount ?? 0, l => l.boneCount, "着せた服の骨も足されます。"),
            Make("pb", AvatarPerformanceCategory.PhysBoneComponentCount, "揺れ物の数", "個", s => s.physBone?.componentCount ?? 0, l => l.physBone.componentCount, "要らない揺れ物は、左の揺れ物ノードから切れます。"),
            Make("pbt", AvatarPerformanceCategory.PhysBoneTransformCount, "揺れる骨", "本", s => s.physBone?.transformCount ?? 0, l => l.physBone.transformCount, "骨の多い揺れ物を切ると減ります。"),
            Make("pbc", AvatarPerformanceCategory.PhysBoneColliderCount, "揺れ物の当たり", "個", s => s.physBone?.colliderCount ?? 0, l => l.physBone.colliderCount, "揺れ物が使っている当たりの数です。"),
            Make("pbk", AvatarPerformanceCategory.PhysBoneCollisionCheckCount, "当たりの計算", "回", s => s.physBone?.collisionCheckCount ?? 0, l => l.physBone.collisionCheckCount, "「揺れる骨 × 当たり」の数です。当たりの多い揺れ物を見直すと、大きく減ります。"),
            Make("aabb", AvatarPerformanceCategory.AABB, "見た目の範囲", "m", s => s.aabb.HasValue ? Longest(s.aabb.Value) : 0f, l => Longest(l.aabb), "描く範囲の大きさです。仕掛けが、わざと広げていることがあります。"),
            Make("audio", AvatarPerformanceCategory.AudioSourceCount, "音", "個", s => s.audioSourceCount ?? 0, l => l.audioSourceCount, "音の出る仕掛けの数です。"),
            Make("constraint", AvatarPerformanceCategory.ConstraintsCount, "コンストレイント", "個", s => s.constraintsCount ?? 0, l => l.constraintsCount, ""),
            Make("depth", AvatarPerformanceCategory.ConstraintDepth, "コンストレイントの深さ", "段", s => s.constraintDepth ?? 0, l => l.constraintDepth, ""),
            Make("contact", AvatarPerformanceCategory.ContactCount, "コンタクト", "個", s => s.contactCount ?? 0, l => l.contactCount, ""),
            Make("animator", AvatarPerformanceCategory.AnimatorCount, "アニメーター", "個", s => s.animatorCount ?? 0, l => l.animatorCount, ""),
            Make("particle", AvatarPerformanceCategory.ParticleSystemCount, "パーティクル", "個", s => s.particleSystemCount ?? 0, l => l.particleSystemCount, ""),
            Make("light", AvatarPerformanceCategory.LightCount, "ライト", "個", s => s.lightCount ?? 0, l => l.lightCount, ""),
            Make("collider", AvatarPerformanceCategory.PhysicsColliderCount, "物理の当たり", "個", s => s.physicsColliderCount ?? 0, l => l.physicsColliderCount, ""),
        };

        public PerformanceRating Overall;
        public bool Mobile;
        /// <summary>重い順</summary>
        public List<Row> Rows = new List<Row>();
        /// <summary>同期の容量（組み込んだ後の値だけ）</summary>
        public int? SyncBits
        {
            get => _syncBits < 0 ? (int?)null : _syncBits;
            set => _syncBits = value ?? -1;
        }
        [SerializeField] private int _syncBits = -1;

        public static string RatingLabel(PerformanceRating r)
        {
            switch (r)
            {
                case PerformanceRating.Excellent: return "とても軽い";
                case PerformanceRating.Good: return "軽い";
                case PerformanceRating.Medium: return "ふつう";
                case PerformanceRating.Poor: return "重い";
                case PerformanceRating.VeryPoor: return "とても重い";
                default: return "—";
            }
        }

        public static string Format(Kind kind, float value) => (kind.Id == "texture" || kind.Id == "aabb" ? value.ToString("0.#") : value.ToString("N0")) + (kind.Unit.Length > 0 ? " " + kind.Unit : "");

        public static RigBoardPerf Measure(GameObject avatar, bool mobile)
        {
            var stats = new AvatarPerformanceStats(mobile);
            AvatarPerformance.CalculatePerformanceStats(avatar.name, avatar, stats, mobile);
            var perf = new RigBoardPerf { Overall = stats.GetPerformanceRatingForCategory(AvatarPerformanceCategory.Overall), Mobile = mobile };
            foreach (var kind in Kinds)
            {
                var row = new Row { Kind = kind, Value = kind.Value(stats), Rating = stats.GetPerformanceRatingForCategory(kind.Category) };
                if (row.Rating > PerformanceRating.Excellent)
                {
                    row.NextRating = row.Rating - 1;
                    row.Next = kind.Limit(AvatarPerformanceStats.GetStatLevelForRating(row.NextRating, mobile));
                }
                perf.Rows.Add(row);
            }
            var sorted = perf.Rows.OrderByDescending(r => r.Rating).ToList(); // 同じ段階の中は、上の表の順
            perf.Rows.Clear();
            perf.Rows.AddRange(sorted);
            return perf;
        }

        /// <summary>写しに、アップロードと同じ組み込み（MA・VRCFury・AAO など）をしてから測る。アバターは変えない。失敗したら null</summary>
        public static RigBoardPerf MeasureBuilt(VRCAvatarDescriptor avatar, bool mobile)
        {
            var clone = Object.Instantiate(avatar.gameObject);
            clone.name = avatar.gameObject.name + "(Clone)";
            try
            {
                EditorUtility.DisplayProgressBar("リグボード", "アップロードと同じ形に組み立てて、測っています…", 0.5f);
                if (!VRCBuildPipelineCallbacks.OnPreprocessAvatar(clone) || clone == null) return null;
                var perf = Measure(clone, mobile);
                var parameters = clone.GetComponent<VRCAvatarDescriptor>().expressionParameters;
                if (parameters != null) perf.SyncBits = parameters.CalcTotalCost();
                return perf;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                if (clone != null) Object.DestroyImmediate(clone);
                VRCBuildPipelineCallbacks.OnPostprocessAvatar();
            }
        }

        // ---------------------------------------------------------------------
        // 内訳
        // ---------------------------------------------------------------------

        public struct Share
        {
            public string Name;
            public float Value;
            public string Text;
            public Object Target;
        }

        private static bool Uploaded(Transform t)
        {
            for (; t != null; t = t.parent)
                if (t.CompareTag("EditorOnly")) return false;
            return true;
        }

        private static int Polygons(Renderer r)
        {
            var mesh = MeshOf(r);
            if (mesh == null) return 0;
            var n = 0L;
            for (int i = 0; i < mesh.subMeshCount; i++) n += mesh.GetIndexCount(i);
            return (int)(n / 3);
        }

        private static Mesh MeshOf(Renderer r) => r is SkinnedMeshRenderer s ? s.sharedMesh : r.TryGetComponent<MeshFilter>(out var f) ? f.sharedMesh : null;

        /// <summary>重い順の内訳</summary>
        public static List<Share> Details(Kind kind, RigBoardModel model, int count = 8)
        {
            var root = model.Avatar.transform;
            Transform Top(Transform t)
            {
                var from = t;
                while (t.parent != null && t.parent != root) t = t.parent;
                // 骨の中に置いた物は、その物の名前で出す
                return t.GetComponentInChildren<Renderer>(true) == null || model.Avatar.GetComponent<Animator>() is Animator a && a.isHuman && a.GetBoneTransform(HumanBodyBones.Hips).IsChildOf(t) ? from : t;
            }
            List<Share> Group<T>(IEnumerable<T> list, Func<T, float> value) where T : Component =>
                list.Where(c => Uploaded(c.transform)).GroupBy(c => Top(c.transform)).Select(g => new Share { Name = g.Key.name, Value = g.Sum(value), Target = g.Key.gameObject }).ToList();
            var renderers = root.GetComponentsInChildren<Renderer>(true).Where(r => r is SkinnedMeshRenderer || r is MeshRenderer).ToList();
            var shares = new List<Share>();
            switch (kind.Id)
            {
                case "poly": shares = Group(renderers, r => Polygons(r)); break;
                case "material": shares = Group(renderers, r => Mathf.Min(r.sharedMaterials.Length, MeshOf(r) != null ? MeshOf(r).subMeshCount : 0)) /* SDK と同じく、メッシュの区切りより多い枠は数えない */; break;
                case "skinned": shares = Group(renderers.OfType<SkinnedMeshRenderer>(), r => 1f); break;
                case "mesh": shares = Group(renderers.OfType<MeshRenderer>(), r => 1f); break;
                case "audio": shares = Group(root.GetComponentsInChildren<AudioSource>(true), a => 1f); break;
                case "aabb":
                    shares = renderers.Where(r => Uploaded(r.transform)).Select(r => new Share { Name = r.name, Value = Longest(r.bounds), Target = r.gameObject }).Where(s => s.Value > 1f).ToList();
                    break;
                case "pb":
                case "pbt":
                case "pbk":
                    shares = model.Springs.Select(g =>
                    {
                        var bones = g.Bones.Where(b => Uploaded(b.transform)).ToList();
                        return new Share { Name = g.Category + "・" + g.Name, Target = bones.Count > 0 ? bones[0] : null, Value = bones.Sum(b => kind.Id == "pb" ? 1f : kind.Id == "pbk" ? Segments(b) * b.colliders.Count(c => c != null) : Chain(b)) };
                    }).ToList();
                    break;
                case "pbc":
                    // SDK と同じく、揺れ物が使っている当たりだけを数える
                    var used = new HashSet<Component>(model.Springs.SelectMany(g => g.Bones).Where(b => Uploaded(b.transform)).SelectMany(b => b.colliders).Where(c => c != null));
                    shares = model.Colliders.Where(c => used.Contains(c)).Select(c => new Share { Name = c.gameObject.name, Value = 1f, Target = c }).ToList();
                    break;
                case "texture": shares = Textures(renderers.Where(r => Uploaded(r.transform))); break;
            }
            return shares.Where(s => s.Value > 0f && s.Target != null).OrderByDescending(s => s.Value).Take(count)
                .Select(s =>
                {
                    s.Text = s.Text ?? Format(kind, s.Value);
                    return s;
                }).ToList();
        }

        /// <summary>揺れる骨の数（根元から先まで。除外した枝は数えない）</summary>
        private static int Chain(VRCPhysBone bone)
        {
            int Count(Transform t)
            {
                if (bone.ignoreTransforms != null && bone.ignoreTransforms.Contains(t)) return 0;
                var n = 1;
                foreach (Transform child in t) n += Count(child);
                return n;
            }
            return Count(RigBoardModel.RootOf(bone));
        }

        /// <summary>当たりを調べる骨の数。SDK と同じく、先のない骨と、枝分かれで動かない骨は数えない</summary>
        private static int Segments(VRCPhysBone bone)
        {
            int Count(Transform t)
            {
                var children = t.Cast<Transform>().Where(c => bone.ignoreTransforms == null || !bone.ignoreTransforms.Contains(c)).ToList();
                var still = children.Count == 0 ? bone.endpointPosition == Vector3.zero : children.Count > 1 && bone.multiChildType == VRC.Dynamics.VRCPhysBoneBase.MultiChildType.Ignore;
                return (still ? 0 : 1) + children.Sum(Count);
            }
            return Count(RigBoardModel.RootOf(bone));
        }

        /// <summary>ゲームの中での大きさ。エディターの使用量は、編集用の控えの分だけ多く出るので使わない</summary>
        private static float Bytes(Texture2D t)
        {
            var block = (float)GraphicsFormatUtility.GetBlockSize(t.graphicsFormat);
            int w = (int)GraphicsFormatUtility.GetBlockWidth(t.graphicsFormat), h = (int)GraphicsFormatUtility.GetBlockHeight(t.graphicsFormat);
            var sum = 0f;
            for (int i = 0; i < t.mipmapCount; i++)
                sum += Mathf.Ceil(Mathf.Max(1, t.width >> i) / (float)w) * Mathf.Ceil(Mathf.Max(1, t.height >> i) / (float)h) * block;
            return sum;
        }

        private static List<Share> Textures(IEnumerable<Renderer> renderers)
        {
            var seen = new HashSet<Texture2D>();
            foreach (var m in renderers.SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct())
                foreach (var name in m.GetTexturePropertyNames())
                    if (m.GetTexture(name) is Texture2D t && AssetDatabase.Contains(t)) seen.Add(t);
            return seen.Select(t => (Texture: t, Size: Bytes(t) / 1048576f))
                .Select(t => new Share { Name = t.Texture.name, Value = t.Size, Text = $"{t.Size:0.#} MB（{t.Texture.width}×{t.Texture.height}）", Target = t.Texture }).ToList();
        }

        // ---------------------------------------------------------------------
        // 自動の最適化（AAO: Avatar Optimizer の Trace And Optimize）
        // ---------------------------------------------------------------------

        public static Type OptimizerType => TypeCache.GetTypesDerivedFrom<MonoBehaviour>().FirstOrDefault(t => t.FullName == "Anatawa12.AvatarOptimizer.TraceAndOptimize");

        public static void SetOptimizer(VRCAvatarDescriptor avatar, bool on)
        {
            var component = avatar.GetComponent(OptimizerType);
            if (on && component == null) Undo.AddComponent(avatar.gameObject, OptimizerType);
            else if (!on && component != null) Undo.DestroyObjectImmediate(component);
        }
    }
}
