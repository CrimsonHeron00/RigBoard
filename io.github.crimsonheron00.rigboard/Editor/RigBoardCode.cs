using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using static RigBoard.RigBoardFields;

namespace RigBoard
{
    /// <summary>コードで見せる部品 1 つ（「種類 "名前" { … }」のブロックになる）</summary>
    public sealed class CodePart
    {
        public string Kind;
        public string Name;
        public Component Component;
        /// <summary>1 つのまとまり（parameters[3] など）だけを見せるとき、その名前</summary>
        public string Row;
    }

    /// <summary>
    /// 部品の値を、コードにして見せ、書き換えたコードを部品へ書き戻す。
    ///   種類 "名前" {
    ///     キー  値 値 …   // コメント
    ///   }
    /// 区切りは空白・「,」・かっこ。間違いが 1 つでもあれば、何も変えない
    /// </summary>
    public static class RigBoardCode
    {
        private readonly struct Token
        {
            public readonly string Text;
            public readonly bool Quoted;

            public Token(string text, bool quoted)
            {
                Text = text;
                Quoted = quoted;
            }
        }

        // ---------------------------------------------------------------------
        // 部品の項目
        // ---------------------------------------------------------------------

        private static List<SerializedProperty> Fields(CodePart part, SerializedObject so)
        {
            var fields = RigBoardFields.Fields(so);
            if (part.Row != null) fields.RemoveAll(f => RowKey(KeyOf(f.propertyPath)) != part.Row);
            return fields;
        }

        /// <summary>値を読んで入れる。だめなら、その理由</summary>
        private static string Read(SerializedProperty p, List<Token> values)
        {
            string Count(int n) => $"値を {n} 個書いてください";
            bool Floats(int n, out float[] v)
            {
                v = new float[n];
                if (values.Count != n) return false;
                for (int i = 0; i < n; i++)
                    if (values[i].Quoted || !float.TryParse(values[i].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || float.IsNaN(v[i]) || float.IsInfinity(v[i])) return false;
                return true;
            }
            float[] f;
            switch (p.propertyType)
            {
                case SerializedPropertyType.Boolean:
                    if (values.Count != 1) return Count(1);
                    switch (values[0].Text.ToLowerInvariant())
                    {
                        case "on": case "true": case "1": p.boolValue = true; return null;
                        case "off": case "false": case "0": p.boolValue = false; return null;
                        default: return "on か off で書いてください";
                    }
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.LayerMask:
                    if (values.Count != 1 || !long.TryParse(values[0].Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole)) return "整数を 1 つ書いてください";
                    if (p.propertyType == SerializedPropertyType.LayerMask || p.type == "int")
                    {
                        if (whole < int.MinValue || whole > int.MaxValue) return "数が大きすぎます";
                        p.intValue = (int)whole;
                    }
                    else p.longValue = whole;
                    return null;
                case SerializedPropertyType.Float:
                    if (!Floats(1, out f)) return "数を 1 つ書いてください";
                    p.floatValue = f[0];
                    return null;
                case SerializedPropertyType.Enum:
                    if (values.Count != 1) return Count(1);
                    var index = Array.IndexOf(p.enumNames, values[0].Text);
                    if (index >= 0) p.enumValueIndex = index;
                    else if (p.enumValueIndex < 0 && int.TryParse(values[0].Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) p.intValue = number;
                    else return "選べるのは " + string.Join("・", p.enumNames.Take(12)) + (p.enumNames.Length > 12 ? " など" : "") + " です";
                    return null;
                case SerializedPropertyType.String:
                    if (values.Count != 1) return "\"…\" で囲んで 1 つ書いてください";
                    p.stringValue = values[0].Text;
                    return null;
                case SerializedPropertyType.Vector2:
                    if (!Floats(2, out f)) return "数を 2 つ書いてください";
                    p.vector2Value = new Vector2(f[0], f[1]);
                    return null;
                case SerializedPropertyType.Vector3:
                    if (!Floats(3, out f)) return "数を 3 つ書いてください";
                    p.vector3Value = new Vector3(f[0], f[1], f[2]);
                    return null;
                case SerializedPropertyType.Vector4:
                    if (!Floats(4, out f)) return "数を 4 つ書いてください";
                    p.vector4Value = new Vector4(f[0], f[1], f[2], f[3]);
                    return null;
                case SerializedPropertyType.Quaternion:
                    if (!Floats(4, out f)) return "数を 4 つ書いてください";
                    p.quaternionValue = new Quaternion(f[0], f[1], f[2], f[3]);
                    return null;
                case SerializedPropertyType.Color:
                    if (!Floats(4, out f)) return "数を 4 つ（赤 緑 青 不透明度）書いてください";
                    p.colorValue = new Color(f[0], f[1], f[2], f[3]);
                    return null;
                default: return "ここでは変えられない項目です";
            }
        }

        // ---------------------------------------------------------------------
        // 書き出す
        // ---------------------------------------------------------------------

        /// <summary>同じ名前の部品が重なったら、番号を付けて見分ける</summary>
        public static List<CodePart> Parts(IEnumerable<Component> components, Transform root)
        {
            var list = new List<CodePart>();
            foreach (var c in components.Where(c => c != null))
            {
                var name = (c.transform == root ? root.name : AnimationUtility.CalculateTransformPath(c.transform, root)).Replace('"', '\'');
                var part = new CodePart { Kind = c.GetType().Name, Name = name, Component = c };
                for (int i = 2; list.Exists(x => x.Kind == part.Kind && x.Name == part.Name); i++) part.Name = name + " #" + i;
                list.Add(part);
            }
            return list;
        }

        /// <summary>コードにする。limit 字を超えたら、途中でやめて null</summary>
        public static string Write(List<CodePart> parts, int limit = int.MaxValue)
        {
            var text = new StringBuilder();
            foreach (var part in parts)
            {
                if (text.Length > 0) text.Append('\n');
                text.Append($"{part.Kind} \"{part.Name}\" {{\n");
                var fields = Fields(part, new SerializedObject(part.Component));
                var width = fields.Count == 0 ? 0 : Mathf.Min(40, fields.Max(f => KeyOf(f.propertyPath).Length));
                string element = null;
                foreach (var f in fields)
                {
                    if (text.Length > limit) return null;
                    var key = KeyOf(f.propertyPath);
                    // 一覧の要素が変わる所に、どれのことか分かる見出しを付ける
                    var head = Regex.Match(key, @"^\w+\[\d+\]").Value;
                    if (head.Length > 0 && head != element && f.propertyType == SerializedPropertyType.String && f.stringValue.Length > 0) text.Append($"  // {f.stringValue.Replace('\n', ' ')}\n");
                    element = head;
                    var value = Value(f);
                    text.Append(value != null ? $"  {key.PadRight(width)}  {value}\n" : $"  // {key}: {Show(f).Replace('\n', ' ')}\n");
                }
                text.Append("}\n");
                if (text.Length > limit) return null;
            }
            return text.ToString();
        }

        // ---------------------------------------------------------------------
        // 読み込む
        // ---------------------------------------------------------------------

        /// <summary>コードの値を部品へ書く。errors があれば何も変えていない。変えた部品とキーを返す</summary>
        public static List<(Component Component, List<string> Keys)> Apply(List<CodePart> parts, string text, List<string> errors)
        {
            var changes = new List<(SerializedObject Object, Component Component, List<string> Keys)>();
            var seen = new HashSet<CodePart>();
            Dictionary<string, SerializedProperty> fields = null;
            SerializedObject so = null;
            CodePart part = null;
            var inside = false;
            var opened = 0;
            var keys = new List<string>();
            var written = new HashSet<string>();

            void Close()
            {
                if (part != null && keys.Count > 0) changes.Add((so, part.Component, keys));
                keys = new List<string>();
                part = null;
                inside = false;
            }

            var lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                void Error(string message) => errors.Add($"{i + 1} 行目: {message}");
                var tokens = Tokenize(lines[i], out var broken);
                if (broken != null)
                {
                    Error(broken);
                    continue;
                }
                if (tokens.Count == 0) continue;
                var last = tokens[tokens.Count - 1];
                if (!last.Quoted && last.Text == "{")
                {
                    if (inside) errors.Add($"{opened} 行目: 「}}」で閉じていません");
                    Close();
                    inside = true;
                    opened = i + 1;
                    written.Clear();
                    if (tokens.Count != 3 || !tokens[1].Quoted)
                    {
                        Error("種類 \"名前\" { の形で書いてください");
                        continue;
                    }
                    part = parts.Find(p => p.Kind == tokens[0].Text && p.Name == tokens[1].Text);
                    if (part == null) Error($"{tokens[0].Text} \"{tokens[1].Text}\" は、このノードにありません（種類と名前は変えられません）");
                    else if (!seen.Add(part))
                    {
                        Error("同じ部品が 2 回書かれています");
                        part = null;
                    }
                    else
                    {
                        so = new SerializedObject(part.Component);
                        fields = Fields(part, so).ToDictionary(f => KeyOf(f.propertyPath));
                    }
                    continue;
                }
                if (tokens.Count == 1 && !last.Quoted && last.Text == "}")
                {
                    if (!inside) Error("対応する「{」がありません");
                    Close();
                    continue;
                }
                if (!inside)
                {
                    Error("「{」と「}」の外には書けません");
                    continue;
                }
                if (tokens.Any(t => !t.Quoted && (t.Text == "{" || t.Text == "}")))
                {
                    Error("「{」「}」は、行の終わりか、1 行に 1 つだけ書いてください");
                    continue;
                }
                if (part == null) continue; // 見出しの間違いは知らせてある
                var key = tokens[0].Text;
                if (!fields.TryGetValue(key, out var field))
                {
                    Error($"「{key}」という項目はありません");
                    continue;
                }
                if (!written.Add(key))
                {
                    Error($"「{key}」が 2 回書かれています");
                    continue;
                }
                var before = Value(field);
                if (before == null)
                {
                    Error($"「{key}」は、ここでは変えられません");
                    continue;
                }
                // 触っていない行は、書き直さない（プレハブとの違いを増やさない）
                var now = Tokenize(before, out _);
                if (now.Select(t => t.Text).SequenceEqual(tokens.Skip(1).Select(t => t.Text))) continue;
                var error = Read(field, tokens.Skip(1).ToList());
                if (error != null) Error($"「{key}」: {error}");
                else if (Value(field) != before) keys.Add(key);
            }
            if (inside) errors.Add($"{opened} 行目: 「}}」で閉じていません");
            Close();

            var result = new List<(Component, List<string>)>();
            if (errors.Count > 0 || changes.Count == 0) return result;
            Undo.IncrementCurrentGroup();
            foreach (var c in changes)
            {
                c.Object.ApplyModifiedProperties();
                result.Add((c.Component, c.Keys));
            }
            Undo.SetCurrentGroupName("リグボード: コードを反映");
            return result;
        }

        private static List<Token> Tokenize(string line, out string error)
        {
            error = null;
            var tokens = new List<Token>();
            var word = new StringBuilder();
            void Flush()
            {
                if (word.Length > 0) tokens.Add(new Token(word.ToString(), false));
                word.Clear();
            }
            for (int i = 0; i < line.Length; i++)
            {
                var c = line[i];
                if (c == '"')
                {
                    Flush();
                    var end = line.IndexOf('"', i + 1);
                    if (end < 0)
                    {
                        error = "「\"」が閉じていません";
                        return tokens;
                    }
                    tokens.Add(new Token(line.Substring(i + 1, end - i - 1), true));
                    i = end;
                }
                else if (c == '/' && i + 1 < line.Length && line[i + 1] == '/') break;
                else if (char.IsWhiteSpace(c) || c == ',' || c == '(' || c == ')') Flush();
                else if (c == '{' || c == '}')
                {
                    Flush();
                    tokens.Add(new Token(c.ToString(), false));
                }
                else word.Append(c);
            }
            Flush();
            return tokens;
        }
    }
}
