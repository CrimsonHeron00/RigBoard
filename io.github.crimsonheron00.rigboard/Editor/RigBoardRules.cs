using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace RigBoard
{
    /// <summary>条件 1 つ:「左手がこの形、かつ、右手がこの形」なら、この表情を出す</summary>
    [Serializable]
    public sealed class RigBoardCondition
    {
        public string Id;
        /// <summary>手の形の番号のビット。同じ手に 2 つ以上あれば「そのどれか」</summary>
        public int Left;
        public int Right;
        /// <summary>選んだ手の形「以外」なら当てはまる（何もしていない手も含む）</summary>
        public bool LeftNot;
        public bool RightNot;
        public RigBoardFace Face;

        /// <summary>両手と表情がそろい、アバターに組み込める</summary>
        public bool Ready => Left != 0 && Right != 0 && Face != null;

        public bool Fits(int left, int right) => (Left & 1 << left) != 0 != LeftNot && (Right & 1 << right) != 0 != RightNot;
    }

    /// <summary>条件のノードの中身。つなぎかけの条件も残せるように、表情とは別のファイルに持つ。並びは優先の順（上ほど優先）</summary>
    public sealed class RigBoardRules : ScriptableObject
    {
        public List<RigBoardCondition> Conditions = new List<RigBoardCondition>();
        /// <summary>FaceEmo へ反映する前に、最初に使われていたパターン（外すときに戻す）</summary>
        [HideInInspector] public string FaceEmoUsual;
        /// <summary>FaceEmo へ反映した表情の目印</summary>
        [HideInInspector] public string FaceEmoSignature;

        private static string PathOf(VRCAvatarDescriptor avatar) => RigBoardFaceRig.FolderOf(avatar) + "/リグボードの条件.asset";

        /// <summary>まだ条件を作っていなければ null</summary>
        public static RigBoardRules Load(VRCAvatarDescriptor avatar) => AssetDatabase.LoadAssetAtPath<RigBoardRules>(PathOf(avatar));

        public static RigBoardRules LoadOrCreate(VRCAvatarDescriptor avatar)
        {
            var rules = Load(avatar);
            if (rules != null) return rules;
            Directory.CreateDirectory(RigBoardFaceRig.FolderOf(avatar));
            AssetDatabase.Refresh();
            rules = CreateInstance<RigBoardRules>();
            AssetDatabase.CreateAsset(rules, PathOf(avatar));
            return rules;
        }

        /// <summary>取り消せる形で中身を変える</summary>
        public void Change(string label, Action change)
        {
            Undo.RecordObject(this, "リグボード: " + label);
            change();
            EditorUtility.SetDirty(this);
        }

        public RigBoardCondition Add()
        {
            var made = new RigBoardCondition { Id = Guid.NewGuid().ToString("N").Substring(0, 8) };
            Change("条件を足す", () => Conditions.Add(made));
            return made;
        }
    }
}
