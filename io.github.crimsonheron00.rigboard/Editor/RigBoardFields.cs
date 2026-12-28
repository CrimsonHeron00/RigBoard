using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;

namespace RigBoard
{
    /// <summary>部品の中の項目を集め、名前と値を短い文字にする（パラメータのブロックと、コードの展開の両方で使う）</summary>
    public static class RigBoardFields
    {
        private const int MaxFields = 8000;

        /// <summary>コードに書くキー（parameters.Array.data[0].defaultValue → parameters[0].defaultValue）</summary>
        public static string KeyOf(string path) => path == "m_Enabled" ? "enabled" : path.Replace(".Array.data[", "[");

        /// <summary>値を持つ項目を、部品に書いてある順に集める。まとまり（構造体・一覧）は中へ入る</summary>
        public static List<SerializedProperty> Fields(SerializedObject so)
        {
            var list = new List<SerializedProperty>();
            if (so.FindProperty("m_Enabled") is SerializedProperty enabled) list.Add(enabled);
            var p = so.GetIterator();
            var enter = true;
            while (list.Count < MaxFields && p.NextVisible(enter))
            {
                enter = p.propertyType == SerializedPropertyType.Generic || p.propertyType == SerializedPropertyType.ManagedReference;
                // Modular Avatar が自分で付ける、版の記録
                if (p.name == "_modularAvatarVersionTag")
                {
                    enter = false;
                    continue;
                }
                if (enter || p.propertyPath == "m_Script" || p.propertyPath == "m_Enabled" || p.propertyType == SerializedPropertyType.ArraySize) continue;
                list.Add(p.Copy());
            }
            return list;
        }

        /// <summary>部品の項目を、右の欄で一緒に出すまとまりに分ける（一覧の要素 1 つ・構造体 1 つ・単独の値）</summary>
        public static string RowKey(string key)
        {
            var m = Regex.Match(key, @"^\w+\[\d+\]");
            if (m.Success) return m.Value;
            var dot = key.IndexOf('.');
            return dot < 0 ? key : key.Substring(0, dot);
        }

        private static string N(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        private static string N(params float[] v) => string.Join(" ", v.Select(x => N(x)));

        /// <summary>値の書き方。ここでは変えられない種類なら null</summary>
        public static string Value(SerializedProperty p)
        {
            switch (p.propertyType)
            {
                case SerializedPropertyType.Boolean: return p.boolValue ? "on" : "off";
                case SerializedPropertyType.Integer: return p.longValue.ToString(CultureInfo.InvariantCulture);
                case SerializedPropertyType.LayerMask: return p.intValue.ToString(CultureInfo.InvariantCulture);
                case SerializedPropertyType.Float: return N(p.floatValue);
                case SerializedPropertyType.Enum:
                    var i = p.enumValueIndex;
                    return i >= 0 && i < p.enumNames.Length ? p.enumNames[i] : p.intValue.ToString(CultureInfo.InvariantCulture);
                case SerializedPropertyType.String: return p.stringValue.IndexOfAny(new[] { '"', '\n', '\r' }) >= 0 ? null : "\"" + p.stringValue + "\"";
                case SerializedPropertyType.Vector2: return N(p.vector2Value.x, p.vector2Value.y);
                case SerializedPropertyType.Vector3: return N(p.vector3Value.x, p.vector3Value.y, p.vector3Value.z);
                case SerializedPropertyType.Vector4: return N(p.vector4Value.x, p.vector4Value.y, p.vector4Value.z, p.vector4Value.w);
                case SerializedPropertyType.Quaternion: return N(p.quaternionValue.x, p.quaternionValue.y, p.quaternionValue.z, p.quaternionValue.w);
                case SerializedPropertyType.Color: return N(p.colorValue.r, p.colorValue.g, p.colorValue.b, p.colorValue.a);
                default: return null;
            }
        }

        /// <summary>変えられない種類も含めて、値を短く見せる</summary>
        public static string Show(SerializedProperty p)
        {
            switch (p.propertyType)
            {
                case SerializedPropertyType.ObjectReference: return p.objectReferenceValue != null ? p.objectReferenceValue.name : "なし";
                case SerializedPropertyType.AnimationCurve: return "曲線";
                case SerializedPropertyType.String: return p.stringValue.Replace('\n', ' ');
                case SerializedPropertyType.Float: return p.floatValue.ToString("0.###");
                default: return Value(p) ?? "";
            }
        }
    }
}
