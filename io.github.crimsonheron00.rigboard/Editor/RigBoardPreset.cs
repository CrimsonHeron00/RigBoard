using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace RigBoard
{
    /// <summary>
    /// リグボードで変えられる値をまとめて控えたもの。場所はアバターから見た道順で持つ。
    /// 色などを変えたマテリアルは、値ごとこのファイルの中に複製しておく（後で複製を変えても、控えは変わらない）
    /// </summary>
    public sealed class RigBoardPreset : ScriptableObject
    {
        public const string Folder = RigBoardMaterials.Root + "/Presets";
        public const string BackupName = "（自動）読み込む前";

        [Flags]
        public enum Parts
        {
            Body = 1,
            Springs = 2,
            Materials = 4,
            All = 7,
        }

        [Serializable]
        public sealed class Values
        {
            public string Path;
            /// <summary>同じオブジェクトに同じ部品が複数あるときの番号</summary>
            public int Index;
            public float[] Numbers;
        }

        [Serializable]
        public sealed class Bone
        {
            public string Path;
            public Vector3 Scale;
            public bool Adjusted;
            public Vector3 Own = Vector3.one;
        }

        [Serializable]
        public sealed class Shape
        {
            public string Path;
            public string Name;
            public float Weight;
        }

        [Serializable]
        public sealed class Menu
        {
            public string Path;
            public string Parameter;
            public float Value;
        }

        [Serializable]
        public sealed class Slot
        {
            public string Path;
            public int Index;
            public Material Material;
            /// <summary>複製したマテリアルなら、控えたときの値と、複製する前の元</summary>
            public Material Snapshot;
            public Material Original;
        }

        public string AvatarName;
        public string SavedAt;
        public Vector3 ViewPosition;
        public List<Bone> Bones = new List<Bone>();
        public List<Shape> Shapes = new List<Shape>();
        public List<Menu> Menus = new List<Menu>();
        public List<Values> Springs = new List<Values>();
        public List<Values> Colliders = new List<Values>();
        public List<Slot> Slots = new List<Slot>();

        private static readonly string[] SpringFields =
        {
            "m_Enabled", "pull", "spring", "stiffness", "gravity", "gravityFalloff", "immobile", "radius", "allowCollision", "allowGrabbing", "allowPosing",
        };

        private static readonly string[] ColliderFields = { "shapeType", "radius", "height", "position" };

        // ---------------------------------------------------------------------
        // 道順（同じ名前の兄弟がいるときは、番号を付けて区別する）
        // ---------------------------------------------------------------------

        private sealed class Places
        {
            private readonly Dictionary<string, Transform> _byPath = new Dictionary<string, Transform>();
            private readonly Dictionary<Transform, string> _paths = new Dictionary<Transform, string>();

            public Places(Transform root) => Add(root, "");

            private void Add(Transform t, string path)
            {
                _byPath[path] = t;
                _paths[t] = path;
                var seen = new Dictionary<string, int>();
                foreach (Transform child in t)
                {
                    seen.TryGetValue(child.name, out var n);
                    seen[child.name] = n + 1;
                    Add(child, path + "/" + child.name + (n > 0 ? "#" + n : ""));
                }
            }

            public string Of(Component c) => _paths[c.transform];
            public Transform Find(string path) => _byPath.TryGetValue(path, out var t) ? t : null;

            public T Find<T>(string path, int index) where T : Component
            {
                var t = Find(path);
                if (t == null) return null;
                var list = t.GetComponents<T>();
                return index < list.Length ? list[index] : null;
            }
        }

        // ---------------------------------------------------------------------
        // 控える
        // ---------------------------------------------------------------------

        public void Capture(RigBoardModel model, RigBoardBody body)
        {
            var avatar = model.Avatar;
            var places = new Places(avatar.transform);
            AvatarName = avatar.gameObject.name;
            SavedAt = DateTime.Now.ToString("yyyy/MM/dd HH:mm");
            ViewPosition = avatar.ViewPosition;
            foreach (var old in Slots.Select(s => s.Snapshot).Where(m => m != null).Distinct().ToList()) DestroyImmediate(old, true);
            Bones.Clear();
            Shapes.Clear();
            Menus.Clear();
            Springs.Clear();
            Colliders.Clear();
            Slots.Clear();

            var hips = body.Human(HumanBodyBones.Hips);
            if (hips != null)
                foreach (var t in hips.GetComponentsInChildren<Transform>(true))
                {
                    var own = t.GetComponent<ModularAvatarScaleAdjuster>();
                    Bones.Add(new Bone { Path = places.Of(t), Scale = t.localScale, Adjusted = own != null, Own = own != null ? own.Scale : Vector3.one });
                }
            foreach (var shape in body.Shapes)
                foreach (var r in shape.Renderers)
                    foreach (var name in new[] { shape.Plus, shape.Minus })
                    {
                        var i = name == null ? -1 : r.sharedMesh.GetBlendShapeIndex(name);
                        if (i >= 0) Shapes.Add(new Shape { Path = places.Of(r), Name = name, Weight = r.GetBlendShapeWeight(i) });
                    }
            foreach (var drive in body.Drives)
                Menus.Add(new Menu { Path = places.Of(drive.Holder), Parameter = drive.Parameter, Value = drive.Default });
            foreach (var bone in model.Springs.SelectMany(g => g.Bones)) Springs.Add(ReadValues(bone, places, SpringFields));
            foreach (var collider in model.Colliders) Colliders.Add(ReadValues(collider, places, ColliderFields));

            var snapshots = new Dictionary<Material, Material>();
            foreach (var use in model.Materials)
            {
                var original = RigBoardMaterials.OriginalOf(use.Material);
                var copied = RigBoardMaterials.IsCopy(use.Material);
                if (copied)
                {
                    var snapshot = new Material(use.Material) { name = use.Material.name, hideFlags = HideFlags.HideInHierarchy };
                    AssetDatabase.AddObjectToAsset(snapshot, this);
                    snapshots[use.Material] = snapshot;
                }
                foreach (var (renderer, slot) in use.Slots)
                    Slots.Add(new Slot { Path = places.Of(renderer), Index = slot, Material = use.Material, Original = original, Snapshot = copied ? snapshots[use.Material] : null });
            }
            EditorUtility.SetDirty(this);
            AssetDatabase.SaveAssetIfDirty(this);
        }

        private static Values ReadValues<T>(T component, Places places, string[] fields) where T : Component
        {
            var so = new SerializedObject(component);
            var numbers = new List<float>();
            foreach (var field in fields)
            {
                var p = so.FindProperty(field);
                switch (p.propertyType)
                {
                    case SerializedPropertyType.Float: numbers.Add(p.floatValue); break;
                    case SerializedPropertyType.Boolean: numbers.Add(p.boolValue ? 1f : 0f); break;
                    case SerializedPropertyType.Vector3: numbers.AddRange(new[] { p.vector3Value.x, p.vector3Value.y, p.vector3Value.z }); break;
                    default: numbers.Add(p.intValue); break;
                }
            }
            return new Values { Path = places.Of(component), Index = Array.IndexOf(component.GetComponents<T>(), component), Numbers = numbers.ToArray() };
        }

        // ---------------------------------------------------------------------
        // 戻す
        // ---------------------------------------------------------------------

        /// <summary>値を戻す。Ctrl+Z 1 回で全部取り消せる。戻り値は、今のアバターに場所が見つからなかった数</summary>
        public int Apply(RigBoardModel model, RigBoardBody body, Parts parts)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("リグボード: プリセットを読み込む");
            var group = Undo.GetCurrentGroup();
            var places = new Places(model.Avatar.transform);
            var missing = 0;
            if ((parts & Parts.Body) != 0) missing += ApplyBody(model.Avatar, body, places);
            if ((parts & Parts.Springs) != 0)
            {
                foreach (var v in Springs) missing += WriteValues(places.Find<VRCPhysBone>(v.Path, v.Index), v, SpringFields);
                foreach (var v in Colliders) missing += WriteValues(places.Find<VRCPhysBoneCollider>(v.Path, v.Index), v, ColliderFields);
            }
            if ((parts & Parts.Materials) != 0) missing += ApplyMaterials(model, places);
            Undo.CollapseUndoOperations(group);
            return missing;
        }

        private int ApplyBody(VRCAvatarDescriptor avatar, RigBoardBody body, Places places)
        {
            var missing = 0;
            Undo.RecordObject(avatar, "リグボード");
            avatar.ViewPosition = ViewPosition;
            RigBoardBody.Changed(avatar);
            foreach (var bone in Bones)
            {
                var t = places.Find(bone.Path);
                if (t == null)
                {
                    missing++;
                    continue;
                }
                if (t.localScale != bone.Scale)
                {
                    Undo.RecordObject(t, "リグボード");
                    t.localScale = bone.Scale;
                    RigBoardBody.Changed(t);
                }
                var own = t.GetComponent<ModularAvatarScaleAdjuster>();
                if (own == null && !bone.Adjusted) continue;
                if (own == null) own = Undo.AddComponent<ModularAvatarScaleAdjuster>(t.gameObject);
                // 控えたときに無かった物は、消さずに 1 倍にする（プレハブに元からある物を壊さないように）
                Undo.RecordObject(own, "リグボード");
                own.Scale = bone.Adjusted ? bone.Own : Vector3.one;
                RigBoardBody.Changed(own);
            }
            foreach (var shape in Shapes)
            {
                var t = places.Find(shape.Path);
                var r = t != null ? t.GetComponent<SkinnedMeshRenderer>() : null;
                var i = r != null && r.sharedMesh != null ? r.sharedMesh.GetBlendShapeIndex(shape.Name) : -1;
                if (i < 0)
                {
                    missing++;
                    continue;
                }
                Undo.RecordObject(r, "リグボード");
                r.SetBlendShapeWeight(i, shape.Weight);
                RigBoardBody.Changed(r);
            }
            foreach (var menu in Menus)
            {
                var drive = body.Drives.Find(d => d.Parameter == menu.Parameter && places.Of(d.Holder) == menu.Path);
                if (drive == null)
                {
                    missing++;
                    continue;
                }
                Undo.RecordObject(drive.Holder, "リグボード");
                var config = drive.Holder.parameters[drive.Index];
                config.defaultValue = menu.Value;
                config.hasExplicitDefaultValue = true;
                drive.Holder.parameters[drive.Index] = config;
                RigBoardBody.Changed(drive.Holder);
            }
            return missing;
        }

        private static int WriteValues(Component component, Values values, string[] fields)
        {
            if (component == null) return 1;
            var so = new SerializedObject(component);
            var i = 0;
            foreach (var field in fields)
            {
                var p = so.FindProperty(field);
                switch (p.propertyType)
                {
                    case SerializedPropertyType.Float: p.floatValue = values.Numbers[i++]; break;
                    case SerializedPropertyType.Boolean: p.boolValue = values.Numbers[i++] > 0.5f; break;
                    case SerializedPropertyType.Vector3: p.vector3Value = new Vector3(values.Numbers[i++], values.Numbers[i++], values.Numbers[i++]); break;
                    default: p.intValue = Mathf.RoundToInt(values.Numbers[i++]); break;
                }
            }
            so.ApplyModifiedProperties();
            return 0;
        }

        private int ApplyMaterials(RigBoardModel model, Places places)
        {
            var missing = 0;
            var restored = new Dictionary<Material, Material>();
            foreach (var slots in Slots.GroupBy(s => s.Path))
            {
                var t = places.Find(slots.Key);
                var renderer = t != null ? t.GetComponent<Renderer>() : null;
                if (renderer == null)
                {
                    missing += slots.Count();
                    continue;
                }
                var so = new SerializedObject(renderer);
                var array = so.FindProperty("m_Materials");
                foreach (var slot in slots)
                {
                    var material = slot.Material;
                    if (slot.Snapshot != null)
                    {
                        if (!restored.TryGetValue(slot.Snapshot, out material)) restored[slot.Snapshot] = material = Restore(model, slot);
                    }
                    if (material == null || slot.Index >= array.arraySize)
                    {
                        missing++;
                        continue;
                    }
                    array.GetArrayElementAtIndex(slot.Index).objectReferenceValue = material;
                }
                so.ApplyModifiedProperties();
            }
            return missing;
        }

        /// <summary>複製の値を、控えたときに戻す。複製が消えているか、ほかのアバターの物なら、新しく複製を作る</summary>
        private static Material Restore(RigBoardModel model, Slot slot)
        {
            if (slot.Material == null || !RigBoardMaterials.IsEditable(model, slot.Material))
                return RigBoardMaterials.CreateCopy(model.Avatar, slot.Snapshot, slot.Original);
            Undo.RecordObject(slot.Material, "リグボード");
            slot.Material.shader = slot.Snapshot.shader;
            slot.Material.CopyPropertiesFromMaterial(slot.Snapshot);
            slot.Material.renderQueue = slot.Snapshot.renderQueue;
            EditorUtility.SetDirty(slot.Material);
            return slot.Material;
        }

        // ---------------------------------------------------------------------
        // ファイル
        // ---------------------------------------------------------------------

        public static List<RigBoardPreset> All()
        {
            if (!AssetDatabase.IsValidFolder(Folder)) return new List<RigBoardPreset>();
            return AssetDatabase.FindAssets("t:" + nameof(RigBoardPreset), new[] { Folder })
                .Select(g => AssetDatabase.LoadAssetAtPath<RigBoardPreset>(AssetDatabase.GUIDToAssetPath(g)))
                .Where(p => p != null).OrderBy(p => p.name == BackupName).ThenBy(p => p.name, StringComparer.CurrentCulture).ToList();
        }

        /// <summary>新しいプリセットを作る。同じ名前があるときは、上書きせず番号を付ける</summary>
        public static RigBoardPreset Create(string name, RigBoardModel model, RigBoardBody body)
        {
            Directory.CreateDirectory(Folder);
            AssetDatabase.Refresh();
            var preset = CreateInstance<RigBoardPreset>();
            AssetDatabase.CreateAsset(preset, AssetDatabase.GenerateUniqueAssetPath($"{Folder}/{RigBoardMaterials.FileName(name)}.asset"));
            preset.Capture(model, body);
            return preset;
        }

        /// <summary>読み込む直前の状態を控える（1 つだけ。毎回上書き）</summary>
        public static void Backup(RigBoardModel model, RigBoardBody body)
        {
            var old = AssetDatabase.LoadAssetAtPath<RigBoardPreset>($"{Folder}/{BackupName}.asset");
            if (old != null) old.Capture(model, body);
            else Create(BackupName, model, body);
        }
    }
}
