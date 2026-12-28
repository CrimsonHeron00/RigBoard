using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace RigBoard
{
    /// <summary>専用のノードで出すギミック（GoGoLoco・FaceEmo・WithPhone・ふにゃ指）</summary>
    public sealed class RigBoardGimmick
    {
        public const string GoGoLoco = "GoGoLoco";
        public const string FaceEmo = "FaceEmo";

        public string Name;
        /// <summary>アバターに付いている本体。まだ付いていなければ null</summary>
        public GameObject Object;
        /// <summary>FaceEmo の設定画面を開くためのオブジェクト（アバターの外にある）</summary>
        public GameObject Launcher;

        /// <summary>設定の部品を 1 つ持つ物（WithPhone・ふにゃ指）。そうでなければ null</summary>
        public RigBoardGadget Gadget => RigBoardGadget.Of(Name);

        public string NodeId => "gimmick:" + Name;
        /// <summary>VRCFury 版か（メニューも設定も VRCFury の部品が持っている）</summary>
        public bool Fury => Object != null && Object.GetComponentInChildren<ModularAvatarMenuInstaller>(true) == null && RigBoardFury.Parts(Object, "FullController").Count > 0;
        public bool Uploaded => !Object.CompareTag("EditorOnly");

        /// <summary>FaceEmo がこのプロジェクトに入っているか</summary>
        public static bool HasFaceEmo => LauncherType != null;
        // FaceEmo は入っていないこともあるので、型を直に使わず名前で探す
        private static readonly Type LauncherType = Type.GetType("Suzuryg.FaceEmo.Components.FaceEmoLauncherComponent, jp.suzuryg.face-emo.components.Runtime");

        private static string _gogo;
        /// <summary>GoGoLoco がこのプロジェクトに入っているか。スクリプトを持たないので、本体の動きのファイルで見分ける</summary>
        public static bool HasGoGoLoco
        {
            get
            {
                // 見つけた場所は覚えておくが、消されたらすぐ分かるように、あるかどうかは毎回確かめる
                if (_gogo == null || _gogo.Length > 0 && AssetDatabase.GetMainAssetTypeAtPath(_gogo) == null)
                    _gogo = AssetDatabase.FindAssets("GoLocoAction t:AnimatorController").Select(AssetDatabase.GUIDToAssetPath).FirstOrDefault(p => AssetDatabase.GetMainAssetTypeAtPath(p) != null) ?? "";
                return _gogo.Length > 0;
            }
        }

        private sealed class Watch : AssetPostprocessor
        {
            private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
            {
                _gogo = null;
                RigBoardGoGo.Forget();
                RigBoardGadget.Forget();
            }
        }

        /// <summary>GoGoLoco が、後付けの部品ではなく、アバターの設定に直接入っている（ここでは設定を変えない）</summary>
        public bool Direct;

        /// <summary>そのアバターを受け持つ FaceEmo の設定。なければ null</summary>
        public static GameObject LauncherOf(VRCAvatarDescriptor avatar)
        {
            if (!HasFaceEmo || avatar == null) return null;
            var launcher = UnityEngine.Object.FindObjectsByType(LauncherType, FindObjectsInactive.Include, FindObjectsSortMode.InstanceID).OfType<MonoBehaviour>().FirstOrDefault(c => TargetOf(c) == avatar);
            return launcher != null ? launcher.gameObject : null;
        }

        /// <summary>
        /// 専用のノードで出すギミック。本体がプロジェクトに入っていないものは、アバターに部品があっても出さない。
        /// 入っていれば、まだアバターに付いていなくても出す（ノードから付けられる）
        /// </summary>
        public static List<RigBoardGimmick> Read(VRCAvatarDescriptor avatar)
        {
            var list = new List<RigBoardGimmick>();
            if (avatar == null) return list;
            if (HasGoGoLoco)
            {
                var gogo = avatar.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t != avatar.transform && IsGoGo(t));
                var direct = gogo == null && avatar.expressionParameters != null && avatar.expressionParameters.parameters != null && avatar.expressionParameters.parameters.Any(p => p.name == "Go/Float" || p.name == "Go/Locomotion");
                list.Add(new RigBoardGimmick { Name = GoGoLoco, Object = gogo != null ? gogo.gameObject : null, Direct = direct });
            }
            foreach (var gadget in RigBoardGadget.All.Where(x => x.Installed)) list.Add(new RigBoardGimmick { Name = gadget.Name, Object = gadget.PartOf(avatar.gameObject)?.gameObject });
            if (!HasFaceEmo) return list;
            var face = avatar.transform.Find("FaceEmoPrefab");
            list.Add(new RigBoardGimmick { Name = FaceEmo, Object = face != null ? face.gameObject : null, Launcher = LauncherOf(avatar) });
            return list;
        }

        private static bool IsGoGo(Transform t) =>
            (t.name != RigBoardMenu.HolderName && Regex.IsMatch(t.name, @"go\s*go\s*loco", RegexOptions.IgnoreCase) && t.GetComponents<Component>().Length > 1 && !RigBoardMenu.IsPlace(t))
            || t.TryGetComponent<ModularAvatarParameters>(out var p) && p.parameters.Any(x => x.nameOrPrefix == "Go/Locomotion" || x.nameOrPrefix == "Go/Float");

        private static UnityEngine.Object TargetOf(MonoBehaviour launcher)
        {
            var setting = new SerializedObject(launcher).FindProperty("AV3Setting")?.objectReferenceValue;
            return setting == null ? null : new SerializedObject(setting).FindProperty("TargetAvatar")?.objectReferenceValue;
        }

        /// <summary>このギミックが使う同期の容量（部品に書いてある分）</summary>
        public int Bits => Object == null ? 0 : Fury ? RigBoardFury.Bits(Object) : Object.GetComponentsInChildren<ModularAvatarParameters>(true).Where(RigBoardTool.Live).SelectMany(p => p.parameters)
            .GroupBy(p => p.nameOrPrefix).Sum(g => BitsOf(g.First()));

        /// <summary>パラメータ 1 つが使う同期の容量</summary>
        public static int BitsOf(ParameterConfig p) => p.isPrefix || p.localOnly || p.syncType == ParameterSyncType.NotSynced ? 0 : p.syncType == ParameterSyncType.Bool ? 1 : p.bitWidth >= 2 && p.bitWidth <= 8 ? p.bitWidth : 8;

        /// <summary>このギミックが足しているメニュー</summary>
        public bool Owns(MenuEntry e) => Object != null && e.Installer != null && e.Installer.transform.IsChildOf(Object.transform);

        public bool Owns(FuryItem i) => Object != null && i.Part.Component.transform.IsChildOf(Object.transform);

        /// <summary>アップロードに含めるか。外しても、部品と設定はそのまま残る</summary>
        public void SetUploaded(bool on)
        {
            Undo.RecordObject(Object, "リグボード: " + Name + "の入切");
            Object.tag = on ? "Untagged" : "EditorOnly";
            RigBoardBody.Changed(Object);
        }
    }
}
