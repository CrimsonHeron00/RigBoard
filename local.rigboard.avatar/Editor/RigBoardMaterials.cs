using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace RigBoard
{
    /// <summary>
    /// マテリアルの複製。元のマテリアルは書き換えず、Assets/RigBoard/Generated に作った複製だけを変える。
    /// 元がどれかは、複製の .meta の userData に残す
    /// </summary>
    public static class RigBoardMaterials
    {
        public const string Root = "Assets/RigBoard/Generated";
        private const string Mark = "RigBoardSource:";

        public static string FileName(string name) => string.Join("_", name.Trim().Split(Path.GetInvalidFileNameChars()));

        private static string Safe(string name) => Regex.Replace(name, @"[^\p{L}\p{N}_\- ]", "_").Trim();

        public static string FolderOf(VRCAvatarDescriptor avatar)
        {
            var scene = avatar.gameObject.scene.name;
            return $"{Root}/{Safe(string.IsNullOrEmpty(scene) ? "Untitled" : scene)}_{Safe(avatar.gameObject.name)}";
        }

        /// <summary>このアバター専用の複製で、ほかのアバターが使っていないか</summary>
        public static bool IsEditable(RigBoardModel model, Material material)
        {
            var path = AssetDatabase.GetAssetPath(material);
            if (!path.StartsWith(FolderOf(model.Avatar) + "/", System.StringComparison.Ordinal)) return false;
            return !Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Any(r => !r.transform.IsChildOf(model.Avatar.transform) && r.sharedMaterials.Contains(material));
        }

        /// <summary>複製を作り、このアバターで同じマテリアルを使っている場所を全部差し替える</summary>
        public static Material MakeCopy(RigBoardModel model, MaterialUse use)
        {
            var copy = CreateCopy(model.Avatar, use.Material, OriginalOf(use.Material) ?? use.Material);
            Replace(use, copy, "マテリアルを複製");
            return copy;
        }

        /// <summary>複製のファイルを作る。値は values から取り、元が source であることを残す</summary>
        public static Material CreateCopy(VRCAvatarDescriptor avatar, Material values, Material source)
        {
            var folder = FolderOf(avatar);
            Directory.CreateDirectory(folder);
            AssetDatabase.Refresh();
            var name = source != null ? source.name : values.name;
            var copy = new Material(values) { name = name, hideFlags = HideFlags.None };
            var path = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{Safe(name)}.mat");
            AssetDatabase.CreateAsset(copy, path);
            var importer = AssetImporter.GetAtPath(path);
            importer.userData = Mark + GlobalObjectId.GetGlobalObjectIdSlow(source);
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Material>(path);
        }

        /// <summary>リグボードが作った複製か（元のマテリアルが消えていても分かる）</summary>
        public static bool IsCopy(Material material) => AssetDatabase.GetAssetPath(material).StartsWith(Root + "/", System.StringComparison.Ordinal);

        public static Material OriginalOf(Material copy)
        {
            var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(copy));
            if (importer == null || importer.userData == null || !importer.userData.StartsWith(Mark)) return null;
            return GlobalObjectId.TryParse(importer.userData.Substring(Mark.Length), out var id)
                ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as Material
                : null;
        }

        /// <summary>シーン上のレンダラーのマテリアルを差し替える（Ctrl+Z で戻せる。プレハブのファイルは変えない）</summary>
        public static void Replace(MaterialUse use, Material to, string undoName)
        {
            foreach (var slots in use.Slots.GroupBy(s => s.Renderer))
            {
                var so = new SerializedObject(slots.Key);
                var array = so.FindProperty("m_Materials");
                foreach (var slot in slots) array.GetArrayElementAtIndex(slot.Slot).objectReferenceValue = to;
                so.ApplyModifiedProperties();
            }
            Undo.SetCurrentGroupName(undoName);
        }
    }
}
