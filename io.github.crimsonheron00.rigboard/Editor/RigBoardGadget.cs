using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace RigBoard
{
    /// <summary>設定の欄 1 つ。値は、その拡張の部品の同じ名前の欄に入る</summary>
    public sealed class GadgetField
    {
        public string Name;
        public string Title;
        public string Tip;
        public float Min, Max;
        /// <summary>選択肢の名前（番号の順）</summary>
        public string[] Choices;
        /// <summary>人型の骨を選ぶ欄</summary>
        public bool Bone;
    }

    /// <summary>設定のまとまり（ノードのブロック 1 つ）</summary>
    public sealed class GadgetGroup
    {
        public string Id;
        public string Title;
        public string Tip;
        public GadgetField[] Fields;
        /// <summary>入切だけのブロック（欄は 1 つ）</summary>
        public bool Switch;
        /// <summary>部品の欄ではなく、メニューのパラメータの初期値（0〜1）</summary>
        public string Parameter;
    }

    /// <summary>
    /// 設定を持つ部品が 1 つ付いているギミック（WithPhone・ふにゃ指）。設定は、その部品へ直接書き込む。
    /// 入っていないこともあるので、型を直に使わず名前で探す
    /// </summary>
    public sealed class RigBoardGadget
    {
        public string Name;
        public string Category;
        public Color Color;
        public string Note;
        public GadgetGroup[] Groups;
        /// <summary>付けられるか。付けられなければ、その理由</summary>
        public Func<VRCAvatarDescriptor, string> Check = _ => null;
        /// <summary>設定を変えた後にすること</summary>
        public Action<Component, GadgetGroup> After = (_, __) => { };
        /// <summary>シーンの取っ手で合わせる画面が、部品のインスペクターにある</summary>
        public string Inspector;

        private readonly string _type, _search;
        private Type _kind;
        private bool _looked;
        private List<GameObject> _prefabs;

        private RigBoardGadget(string type, string search)
        {
            _type = type;
            _search = search;
        }

        private static Type Look(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

        private Type Kind
        {
            get
            {
                // スクリプトが増減すると読み込み直されるので、1 回だけ探せばよい
                if (!_looked) _kind = Look(_type);
                _looked = true;
                return _kind;
            }
        }

        /// <summary>このプロジェクトに入っているか</summary>
        public bool Installed => Kind != null;

        public Component PartOf(GameObject root) => Kind == null || root == null ? null : root.GetComponentInChildren(Kind, true);

        /// <summary>アバターに付けられるプレハブ</summary>
        public List<GameObject> Prefabs() => _prefabs ?? (_prefabs = AssetDatabase.FindAssets(_search + " t:Prefab").Select(AssetDatabase.GUIDToAssetPath).OrderBy(p => p.Length).ThenBy(p => p)
            .Select(AssetDatabase.LoadAssetAtPath<GameObject>).Where(p => p != null && Kind != null && p.TryGetComponent(Kind, out _)).ToList());

        public static void Forget()
        {
            foreach (var g in All) g._prefabs = null;
        }

        public static RigBoardGadget Of(string name) => Array.Find(All, g => g.Name == name);

        // ---------------------------------------------------------------------
        // 読み書き
        // ---------------------------------------------------------------------

        /// <summary>配られたときの値と違うか</summary>
        public bool Changed(Component part, GadgetGroup group)
        {
            var original = Original(part);
            if (original == null || group.Fields == null) return false;
            var now = new SerializedObject(part);
            var then = new SerializedObject(original);
            return group.Fields.Any(f => now.FindProperty(f.Name) is SerializedProperty a && then.FindProperty(f.Name) is SerializedProperty b && !SerializedProperty.DataEquals(a, b));
        }

        private Component Original(Component part)
        {
            var prefab = Prefabs().FirstOrDefault();
            return prefab != null ? prefab.GetComponent(Kind) : null;
        }

        /// <summary>配られたときの値に戻す</summary>
        public string Reset(Component part, GadgetGroup group)
        {
            var original = Original(part);
            if (original == null) return "元のプレハブが見つかりません";
            var then = new SerializedObject(original);
            return Write(part, group, so =>
            {
                foreach (var f in group.Fields)
                    if (then.FindProperty(f.Name) is SerializedProperty p) so.CopyFromSerializedProperty(p);
            });
        }

        /// <summary>設定を書き込む。うまくいかなければ、その理由</summary>
        public string Write(Component part, GadgetGroup group, Action<SerializedObject> change)
        {
            Undo.IncrementCurrentGroup();
            var so = new SerializedObject(part);
            change(so);
            so.ApplyModifiedProperties();
            var error = Finish(part, group);
            Undo.SetCurrentGroupName($"リグボード: {Name}の設定");
            Undo.CollapseUndoOperations(Undo.GetCurrentGroup());
            return error;
        }

        /// <summary>付けた直後や設定の後に、その拡張が自分の画面でしている仕上げをする</summary>
        public string Finish(Component part, GadgetGroup group)
        {
            try
            {
                After(part, group);
                return null;
            }
            catch (Exception e)
            {
                Debug.LogException(e is TargetInvocationException && e.InnerException != null ? e.InnerException : e);
                return $"{Name} の仕上げに失敗しました。Console の赤い文を見てください";
            }
        }

        private static void Call(string type, string method, Component part) =>
            Look(type)?.GetMethod(method, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(null, new object[] { part });

        // ---------------------------------------------------------------------
        // WithPhone・ふにゃ指
        // ---------------------------------------------------------------------

        private static GadgetField F(string name, string title, float min = 0f, float max = 0f, string tip = null) => new GadgetField { Name = name, Title = title, Min = min, Max = max, Tip = tip };

        private static readonly string[] Turns = { "-90°", "0°", "90°", "180°" };

        // ふにゃ指は、この 30 本の骨の長さを使う
        private static readonly HumanBodyBones[] FingerBones = Enumerable.Range((int)HumanBodyBones.LeftThumbProximal, 30).Select(i => (HumanBodyBones)i).ToArray();

        private static bool HasFingers(VRCAvatarDescriptor avatar)
        {
            var animator = avatar.GetComponent<Animator>();
            return animator != null && animator.isHuman && FingerBones.All(b => animator.GetBoneTransform(b) != null);
        }

        public static readonly RigBoardGadget[] All =
        {
            new RigBoardGadget("VRCPhoneTool.VRCPhonePenSettings", "WithPhone")
            {
                Name = "WithPhone", Category = "スマホ", Color = new Color(0.40f, 0.80f, 0.95f),
                Note = "場所は、アップロードのときに WithPhone がアバターの体から自動で決めます。ずれて見えるときだけ、ここで直してください。",
                Inspector = "WithPhone の画面で、見ながら合わせる",
                Check = a => a.GetComponent<Animator>() is Animator animator && animator.isHuman ? null : "人型のアバターではないので、付けられません",
                After = (part, group) => { if (group != null && group.Id == "language") Call("VRCPhoneTool.VRCPhonePenSettingsEditor", "ApplyMenuLanguage", part); },
                Groups = new[]
                {
                    new GadgetGroup { Id = "hand", Title = "左手に持つ位置", Tip = "メニューの「左手に持つ」の場所を、自動の位置からずらします。横・棒の向き・画面の裏の向きの順です。", Fields = new[] { F("handOffset", "位置のずれ（m）"), F("handRotation", "向きのずれ（度）") } },
                    new GadgetGroup { Id = "face", Title = "目の前に固定の位置", Tip = "メニューの「目の前に固定」の場所をずらします。右・上・前の順です。", Fields = new[] { F("faceOffset", "位置のずれ（m）"), F("faceRotation", "向きのずれ（度）") } },
                    new GadgetGroup { Id = "pen", Title = "ペンモードの位置", Tip = "デスクトップ用のペンモードで、スマホを出す場所です。右・上・前の順です。", Fields = new[] { F("offset", "位置のずれ（m）"), F("tilt", "傾き（度）", -45f, 45f, "+ で上の端が奥へ倒れます"), F("penHover", "指を浮かせる（m）", 0f, 0.03f, "指が画面を突き抜けて見えるときは大きくします") } },
                    new GadgetGroup { Id = "tip", Title = "指先の判定", Tip = "画面に触れる点が、指の先から外れるときに直します（長い爪・手袋など）。", Fields = new[] { F("tipLength", "右手: 前後（m）", -0.03f, 0.03f, "+ で指の先の方へ"), F("tipUp", "右手: 上下（m）", -0.03f, 0.03f, "+ で手の甲の方へ"), F("tipLengthLeft", "左手: 前後（m）", -0.03f, 0.03f, "+ で指の先の方へ"), F("tipUpLeft", "左手: 上下（m）", -0.03f, 0.03f, "+ で手の甲の方へ") } },
                    new GadgetGroup { Id = "glow", Title = "通知の光る玉", Tip = "メッセージが届いたときに光る玉の場所です。右・上・前の順です。", Fields = new[] { new GadgetField { Name = "notifyBone", Title = "付ける骨", Bone = true }, F("notifyOffset", "骨からのずれ（m）") } },
                    new GadgetGroup { Id = "language", Title = "メニューの言葉", Fields = new[] { new GadgetField { Name = "language", Title = "言葉", Choices = new[] { "日本語", "English" } } } },
                },
            },
            new RigBoardGadget("cotoshop.softfingers.SoftFingersComponent", "SoftFingers")
            {
                Name = "ふにゃ指", Category = "指の揺れ物", Color = new Color(1f, 0.76f, 0.62f),
                Note = "指が、さわられるとやわらかく曲がるようになります。",
                Check = a => HasFingers(a) ? null : "このアバターには、ふにゃ指に必要な指の骨がそろっていません",
                After = (part, group) =>
                {
                    // 設定を 10 本の PhysBone に配るのは、ふにゃ指の本体が行う（ふにゃ指の画面を開いたときと同じ）
                    var bones = part.GetComponentsInChildren<VRCPhysBone>(true);
                    Undo.RecordObjects(bones, "リグボード: ふにゃ指の設定");
                    Call("cotoshop.softfingers.Apply", "Run", part);
                    foreach (var b in bones) RigBoardBody.Changed(b);
                },
                Groups = new[]
                {
                    new GadgetGroup { Id = "strength", Title = "最初のやわらかさ", Tip = "ゲームに入ったときの値です。0 で、ふにゃ指が切れた状態になります。ゲーム内のメニューで変えられます。", Parameter = "SoftFingers_Strength" },
                    new GadgetGroup { Id = "swing", Title = "揺れ方", Tip = "戻る力は、メニューのやわらかさで変わるので、ここにはありません。", Fields = new[] { F("pbMomentum", "弾み", 0f, 1f), F("pbStiffness", "硬さ", 0f, 1f, "元の形を保とうとする力"), F("pbGravity", "重力", 0f, 1f), F("pbGravityFalloff", "重力の弱まり", 0f, 1f, "重力が 0 のときは効きません"), F("pbImmobile", "体の動きにつられない", 0f, 1f) } },
                    new GadgetGroup { Id = "bend", Title = "人差し指〜小指の曲がり", Fields = new[] { F("indexBendLimit", "曲がる角度", 0f, 90f), F("indexBendBackLimit", "反る角度", 0f, 90f), F("indexSpreadLimit", "広がる角度", 0f, 90f) } },
                    new GadgetGroup { Id = "thumb", Title = "親指の曲がり", Fields = new[] { F("thumbBendLimit", "曲がる角度", 0f, 90f), F("thumbBendBackLimit", "反る角度", 0f, 90f), F("thumbSpreadLimit", "広がる角度", 0f, 90f) } },
                    new GadgetGroup { Id = "axis", Title = "曲がる向き", Tip = "指が横や逆に曲がるアバターで直します。シーンビューで、指の骨の扇の向きを見ながら合わせてください。", Fields = new[]
                    {
                        new GadgetField { Name = "indexRollRough_R", Title = "右手: 4 本の指", Choices = Turns }, F("indexRollFine_R", "　微調整（度）", -45f, 45f), F("isReverseIndexSpread_R", "　広がりを逆に"),
                        new GadgetField { Name = "indexRollRough_L", Title = "左手: 4 本の指", Choices = Turns }, F("indexRollFine_L", "　微調整（度）", -45f, 45f), F("isReverseIndexSpread_L", "　広がりを逆に"),
                        new GadgetField { Name = "thumbRollRough_R", Title = "右手: 親指", Choices = Turns }, F("thumbRollFine_R", "　微調整（度）", -45f, 45f),
                        new GadgetField { Name = "thumbRollRough_L", Title = "左手: 親指", Choices = Turns }, F("thumbRollFine_L", "　微調整（度）", -45f, 45f),
                    } },
                    new GadgetGroup { Id = "ignore", Title = "指輪・ネイルは揺らさない", Tip = "指に付けた物を、揺れの計算から外します。", Switch = true, Fields = new[] { F("isIgnoreAdditionalItems", "揺らさない") } },
                },
            },
        };
    }
}
