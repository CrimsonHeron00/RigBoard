using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace RigBoard
{
    /// <summary>ノードの置き場所と大きさ</summary>
    [Serializable]
    public sealed class NodeLayout
    {
        public string Id;
        public float X;
        public float Y;
        /// <summary>0: 開いた状態 / 1: 折りたたみ（入口と出口だけ）/ 2: 最小化（1 行）</summary>
        public int State;
        /// <summary>前に描いたときの高さ。伸びたら下のノードをよける</summary>
        public float Height;
    }

    /// <summary>
    /// 画面の状態の保存先（UserSettings/RigBoard.asset）。アバターやシーンには何も書き込まない
    /// </summary>
    [FilePath("UserSettings/RigBoard.asset", FilePathAttribute.Location.ProjectFolder)]
    public sealed class RigBoardState : ScriptableSingleton<RigBoardState>
    {
        public List<NodeLayout> Layouts = new List<NodeLayout>();
        public List<string> OpenGroups = new List<string>();
        /// <summary>受付からノードに取り出したツール（アバターの名前|場所）</summary>
        public List<string> Picked = new List<string>();

        public void SaveNow() => Save(true);
    }
}
