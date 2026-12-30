using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace RigBoard
{
    /// <summary>おすすめのツール 1 つ</summary>
    public sealed class CatalogTool
    {
        public string Id;
        public string Title;
        public string Kind;
        public string Note;
        /// <summary>どんなときに使うか、要らないのはどんなときか、入れた後にすること</summary>
        public string When;
        public string Skip;
        public readonly List<string> How = new List<string>();
        public string Author;
        public string Version;
        /// <summary>作者が配っている一覧の URL。ALCOM に最初から入っている物は null</summary>
        public string Listing;
        public string Link;
        public long Downloads;
        /// <summary>すすめる部品（型の名前、呼び名、アバター本体に付けるか）</summary>
        public readonly List<(string Type, string Title, bool Root)> Parts = new List<(string, string, bool)>();
    }

    /// <summary>ツールが配っている、アバターに付けられる部品 1 つ</summary>
    public sealed class DeskPart
    {
        public Type Type;
        public string Title;
        /// <summary>アバター本体に付ける物</summary>
        public bool Root;
        /// <summary>おすすめの一覧で、はじめに付ける物とした部品</summary>
        public bool Pick;
    }

    /// <summary>
    /// 人気のツールの一覧（ダウンロード数の多い順）と、プレハブがないツールの部品を付ける処理。
    /// 一覧はパッケージに入っている。新しい物は、ボタンを押したときだけ GitHub から読む
    /// </summary>
    public static class RigBoardCatalog
    {
        private const string Url = "https://raw.githubusercontent.com/CrimsonHeron00/RigBoard/main/io.github.crimsonheron00.rigboard/Editor/RigBoardCatalog.json";
        private const string Saved = "Library/RigBoard/Catalog.json";
        private const int Limit = 1024 * 1024;

        private static List<CatalogTool> _tools;
        private static string _updated = "";
        private static Dictionary<string, string> _titles;
        private static UnityWebRequest _request;

        /// <summary>一覧を作った日（2026-01-31 の形）</summary>
        public static string Updated => Tools != null ? _updated : "";
        public static bool Loading => _request != null;

        public static List<CatalogTool> Tools
        {
            get
            {
                if (_tools != null) return _tools;
                var own = AssetDatabase.FindAssets("RigBoardCatalog").Select(AssetDatabase.GUIDToAssetPath).FirstOrDefault(p => p.EndsWith("/RigBoardCatalog.json"));
                _tools = Parse(Text(own), out var date) ?? new List<CatalogTool>();
                _updated = date ?? "";
                // 前に読んだ物のほうが古いこともある（リグボードを新しくした後など）
                var saved = Parse(Text(Saved), out var later);
                if (saved != null && string.CompareOrdinal(later, _updated) > 0) (_tools, _updated) = (saved, later);
                return _tools;
            }
        }

        /// <summary>すすめる部品なら、日本語の呼び名</summary>
        public static string TitleOf(Type type)
        {
            if (_titles == null) _titles = Tools.SelectMany(t => t.Parts).GroupBy(p => p.Type).ToDictionary(g => g.Key, g => g.First().Title);
            return _titles.TryGetValue(type.FullName ?? "", out var title) ? title : null;
        }

        public static CatalogTool Find(string id) => Tools.Find(t => t.Id == id);

        private static string Text(string file)
        {
            try
            {
                return file != null && File.Exists(file) ? File.ReadAllText(file) : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>一覧として読めなければ null。試験からも呼ぶ</summary>
        public static List<CatalogTool> Parse(string json, out string date)
        {
            date = null;
            if (string.IsNullOrEmpty(json) || json.Length > Limit) return null;
            JObject root;
            try
            {
                root = JToken.Parse(json) as JObject;
            }
            catch (Newtonsoft.Json.JsonException)
            {
                return null;
            }
            if (root == null) return null;
            // 日付は、読んだときに日時の型になっていることがある
            date = root["updated"] is JValue d ? d.Value is DateTime at ? at.ToString("yyyy-MM-dd") : d.Value as string : null;
            if (date == null || !Regex.IsMatch(date, @"^\d{4}-\d{2}-\d{2}$") || !(root["tools"] is JArray tools)) return null;
            string Word(JToken t) => t != null && t.Type == JTokenType.String && ((string)t).Trim() is var s && s.Length > 0 ? s : null;
            string Web(JToken t) => Uri.TryCreate(Word(t) ?? "", UriKind.Absolute, out var u) && u.Scheme == "https" ? Word(t) : null;
            var found = new List<CatalogTool>();
            foreach (var t in tools.OfType<JObject>())
            {
                if (!(Word(t["id"]) is string id) || !(Word(t["title"]) is string title)) continue;
                var tool = new CatalogTool
                {
                    Id = id, Title = title, Kind = Word(t["kind"]) ?? "ツール", Note = Word(t["note"]), When = Word(t["when"]), Skip = Word(t["skip"]), Author = Word(t["author"]), Version = Word(t["version"]),
                    Listing = Web(t["listing"]), Link = Web(t["link"]), Downloads = t["downloads"]?.Type == JTokenType.Integer ? (long)t["downloads"] : 0,
                };
                if (t["parts"] is JArray parts)
                    foreach (var p in parts.OfType<JObject>())
                        if (Word(p["type"]) is string type) tool.Parts.Add((type, Word(p["title"]) ?? type.Split('.').Last(), p["root"]?.Type == JTokenType.Boolean && (bool)p["root"]));
                if (t["how"] is JArray how) tool.How.AddRange(how.Select(Word).Where(h => h != null));
                found.Add(tool);
            }
            return found.Count > 0 ? found : null;
        }

        /// <summary>新しい一覧を GitHub から読む。終わると、うまくいったかどうかを知らせる</summary>
        public static void Fetch(Action<bool> done)
        {
            if (_request != null) return;
            _request = UnityWebRequest.Get(Url);
            _request.timeout = 20;
            _request.SendWebRequest().completed += _ =>
            {
                var text = _request.result == UnityWebRequest.Result.Success && _request.downloadedBytes <= Limit ? _request.downloadHandler.text : null;
                _request.Dispose();
                _request = null;
                var ok = Parse(text, out var _) != null;
                if (ok)
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(Saved));
                        File.WriteAllText(Saved, text);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        ok = false;
                    }
                    _tools = null;
                    _titles = null;
                }
                done(ok);
            };
        }

        /// <summary>3583526 → 358万</summary>
        public static string Count(long n) => n >= 10000 ? n / 10000 + "万" : n > 0 ? n.ToString("N0") : "";

        // ---------------------------------------------------------------------
        // 部品
        // ---------------------------------------------------------------------

        /// <summary>アバター用のツールの部品には、アップロードのときに外れる印（IEditorOnly）が付いている</summary>
        public static bool IsPart(Type type) => type != null && typeof(MonoBehaviour).IsAssignableFrom(type) && type.GetInterfaces().Any(i => i.Name == "IEditorOnly" || i.Name == "INDMFEditorOnly");

        /// <summary>パッケージ（Packages/…）ごとの、手で付けられる部品</summary>
        public static Dictionary<string, List<DeskPart>> PartsByPackage()
        {
            var packages = new Dictionary<System.Reflection.Assembly, string>();
            var result = new Dictionary<string, List<DeskPart>>();
            foreach (var type in TypeCache.GetTypesDerivedFrom<MonoBehaviour>())
            {
                // 名前が Internal で始まる物は、ツールが中で使う部品（AAO など）
                if (type.IsAbstract || type.Name.StartsWith("Internal") || type.IsNested || type.IsGenericTypeDefinition || !IsPart(type) || type.IsDefined(typeof(ObsoleteAttribute), false)) continue;
                // メニューの名前が空の部品は、作者が「手で付けない物」としている
                var menu = type.GetCustomAttributes(typeof(AddComponentMenu), false).Cast<AddComponentMenu>().FirstOrDefault()?.componentMenu?.Split('/').Last().Trim();
                if (menu != null && menu.Length == 0) continue;
                if (!packages.TryGetValue(type.Assembly, out var id)) packages[type.Assembly] = id = PackageInfo.FindForAssembly(type.Assembly)?.name;
                if (id == null) continue;
                if (!result.TryGetValue(id, out var list)) result[id] = list = new List<DeskPart>();
                var pick = Find(id)?.Parts.FirstOrDefault(p => p.Type == type.FullName) ?? default;
                list.Add(new DeskPart { Type = type, Title = pick.Title ?? menu ?? ObjectNames.NicifyVariableName(type.Name), Root = pick.Root, Pick = pick.Type != null });
            }
            foreach (var list in result.Values) list.Sort((a, b) => a.Pick != b.Pick ? (a.Pick ? -1 : 1) : EditorUtility.NaturalCompare(a.Title, b.Title));
            return result;
        }

        /// <summary>そこに付けられない理由。付けられるなら null</summary>
        public static string WhyNot(DeskPart part, GameObject at)
        {
            // 1 つしか付けられない部品を重ねると、Unity が英語の窓を出して止まるので、先に調べる
            for (var t = part.Type; t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                if (t.IsDefined(typeof(DisallowMultipleComponent), false) && at.GetComponent(t) != null) return $"「{at.name}」には、もう付いています";
            foreach (var need in part.Type.GetCustomAttributes(typeof(RequireComponent), true).Cast<RequireComponent>().SelectMany(r => new[] { r.m_Type0, r.m_Type1, r.m_Type2 }))
                if (need != null && need != typeof(Transform) && at.GetComponent(need) == null)
                    return typeof(Renderer).IsAssignableFrom(need) ? "この部品は、メッシュに付けます。ヒエラルキーで服や体のメッシュを選び、「選んでいる物」に付けてください" : $"この部品は、「{need.Name}」が付いた物に付けます。ヒエラルキーで選び、「選んでいる物」に付けてください";
            return null;
        }

        /// <summary>部品を付ける。だめなら null と、その理由</summary>
        /// <param name="at">null なら、アバターの下に新しい入れ物を作る</param>
        public static Component Place(DeskPart part, GameObject avatar, GameObject at, out string error)
        {
            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            if (at == null)
            {
                at = new GameObject(GameObjectUtility.GetUniqueNameForSibling(avatar.transform, part.Title));
                Undo.RegisterCreatedObjectUndo(at, "リグボード: 部品を付ける");
                Undo.SetTransformParent(at.transform, avatar.transform, false, "リグボード: 部品を付ける");
            }
            error = WhyNot(part, at);
            var made = error == null ? Undo.AddComponent(at, part.Type) : null;
            if (made == null)
            {
                error = error ?? "この部品は付けられませんでした";
                Undo.RevertAllDownToGroup(group);
                return null;
            }
            Undo.SetCurrentGroupName($"リグボード: {part.Title} を付ける");
            Undo.CollapseUndoOperations(group);
            return made;
        }
    }
}
