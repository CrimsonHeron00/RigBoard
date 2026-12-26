using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace RigBoard
{
    /// <summary>
    /// きっかけ 1 つ（メニュー、左手・右手の形）。表情への線は、表情の側にある割り当て
    /// （RigBoardFace の Left・Right・InMenu）をそのまま読み書きする。線だけの保存データは持たない
    /// </summary>
    public sealed class RigBoardTrigger
    {
        public enum Source { Menu, LeftHand, RightHand }

        /// <summary>全部のきっかけ。並びは優先の順（上ほど優先。RigBoardFaceRig の組み込みと同じ）</summary>
        public static readonly RigBoardTrigger[] All = new[] { new RigBoardTrigger(Source.Menu, 0) }
            .Concat(Enumerable.Range(1, 7).Select(g => new RigBoardTrigger(Source.LeftHand, g)))
            .Concat(Enumerable.Range(1, 7).Select(g => new RigBoardTrigger(Source.RightHand, g))).ToArray();

        public readonly Source From;
        /// <summary>手の形の番号（1 = グー 〜 7 = 親指）。メニューでは 0</summary>
        public readonly int Gesture;

        private RigBoardTrigger(Source from, int gesture)
        {
            From = from;
            Gesture = gesture;
        }

        public string Id => "trigger:" + From + Gesture;
        public string Label => From == Source.Menu ? "メニューで選ぶ" : (From == Source.LeftHand ? "左手 " : "右手 ") + RigBoardFaceRig.Gestures[Gesture];

        /// <summary>このきっかけで、その表情が出るか</summary>
        public bool Fires(RigBoardFace face) => From == Source.Menu ? face.InMenu : ((From == Source.LeftHand ? face.Left : face.Right) & 1 << Gesture) != 0;

        /// <summary>線をつなぐ。1 つの手の形に表情は 1 つなので、手の形はほかの表情から付け替わる</summary>
        public void Connect(List<RigBoardFace> faces, RigBoardFace face)
        {
            if (From != Source.Menu)
            {
                RigBoardFaceRig.Assign(faces, face, From == Source.LeftHand, Gesture, true);
                return;
            }
            Undo.RecordObject(face, "リグボード: 線をつなぐ");
            face.InMenu = true;
            EditorUtility.SetDirty(face);
        }

        /// <summary>線を外す。ほかの表情への線は変えない</summary>
        public void Disconnect(RigBoardFace face)
        {
            Undo.RecordObject(face, "リグボード: 線を外す");
            if (From == Source.Menu) face.InMenu = false;
            else if (From == Source.LeftHand) face.Left &= ~(1 << Gesture);
            else face.Right &= ~(1 << Gesture);
            EditorUtility.SetDirty(face);
        }
    }
}
