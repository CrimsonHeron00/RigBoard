using System;
using System.Collections.Generic;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace RigBoard
{
    /// <summary>
    /// 全身の絵と顔の見本に、アップロードのときに変わる見た目を付け足すための差し込み口。このままでは何もしない。
    /// 使うときは、この型を継いだ物を Make に入れる
    /// </summary>
    public class RigBoardPaint : IDisposable
    {
        public static Func<VRCAvatarDescriptor, RigBoardPaint> Make = _ => new RigBoardPaint();
        /// <summary>値が変わったら、絵を描き直す</summary>
        public static Func<VRCAvatarDescriptor, long> Signature = _ => 0L;

        /// <summary>分身のマテリアルを差し替える</summary>
        public virtual void Apply(GameObject clone) { }

        /// <summary>マテリアル 1 つを書き換える</summary>
        public virtual void Swap(Material material) { }

        /// <summary>全身の絵に付ける目印（名前・分身の上の場所・面の向き）</summary>
        public virtual List<(string Id, Vector3 Position, Vector3 Normal)> Marks(GameObject clone) => new List<(string, Vector3, Vector3)>();

        public virtual void Dispose() { }
    }
}
