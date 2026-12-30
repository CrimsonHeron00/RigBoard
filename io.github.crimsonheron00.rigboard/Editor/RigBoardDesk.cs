using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace RigBoard
{
    /// <summary>プロジェクトに入っているツール 1 つ（パッケージか、Assets の直下のフォルダー）</summary>
    public sealed class DeskTool
    {
        /// <summary>場所（Packages/… か Assets/…）。見分けにも使う</summary>
        public string Folder;
        public string Title;
        public string Version;
        public string Description;
        public string Link;
        /// <summary>アバターに付けられるプレハブ</summary>
        public readonly List<string> Prefabs = new List<string>();
        /// <summary>アバターに直接付けられる部品</summary>
        public List<DeskPart> Parts = new List<DeskPart>();
        /// <summary>ツールが足している、Unity のメニュー（Tools/… など）</summary>
        public List<string> Commands = new List<string>();
        public string Id => Folder.StartsWith("Packages/") ? Folder.Substring(9) : null;

        public bool Has(string path) => path != null && path.StartsWith(Folder + "/", StringComparison.Ordinal);
    }

    /// <summary>ALCOM の追加リポジトリにあって、まだ入っていないパッケージ</summary>
    public sealed class DeskOffer
    {
        public string Id;
        public string Title;
        public string Version;
        public string Description;
        public string Author;
        public string Link;
        public string Repository;
    }

    /// <summary>
    /// 「ツールの受付」の中身。入っているツールは、プロジェクトのファイルから探す。
    /// まだ入っていない物は、ALCOM / VCC がこの PC に保存している一覧を読む（読むだけ。ネットにはつながない）。
    /// 入れるのは ALCOM に任せ、ここからはパッケージに手を出さない
    /// </summary>
    public static class RigBoardDesk
    {
        private const string Own = "io.github.crimsonheron00.rigboard";
        private const string Want = "RigBoard.Desk.Want";
        private const string Listed = "RigBoard.Desk.Listed";

        private static List<DeskTool> _tools;
        private static IEnumerator<string> _scan;
        private static bool _stale = true;
        private static HashSet<string> _installed;
        private static Task<List<DeskOffer>> _reading;
        private static List<DeskOffer> _offers;
        private static long _stamp;

        /// <summary>ツールが増減したかもしれないときだけ、探し直す（表情や色の調整でファイルができただけなら、探さない）</summary>
        private sealed class Watch : AssetPostprocessor
        {
            private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] from)
            {
                if (imported.Concat(deleted).Concat(moved).Concat(from).Any(p => !p.StartsWith("Assets/RigBoard/") && (p.EndsWith(".prefab") || p.EndsWith(".cs") || p.EndsWith("/package.json")))) _stale = true;
            }
        }

        /// <summary>規約に配慮して、名前も出さない物</summary>
        private static bool Hidden(string id) => Regex.IsMatch(id, "click-recolor|tocolo", RegexOptions.IgnoreCase);

        /// <summary>ほかのツールの土台になる物。受付には出さない</summary>
        private static bool Base(string id) => id == Own || id == "nadena.dev.ndmf" || id == "com.vrcfury.temp" || id.StartsWith("com.unity.") || id.StartsWith("com.vrchat.") || Hidden(id);

        // ---------------------------------------------------------------------
        // 入っているツール
        // ---------------------------------------------------------------------

        /// <summary>探し終わるまでは、前に見つけた物（最初は、プレハブをまだ調べていない一覧）</summary>
        public static List<DeskTool> Tools
        {
            get
            {
                Look();
                return _tools;
            }
        }

        /// <summary>探し終わったか</summary>
        public static bool Ready
        {
            get
            {
                Look();
                return _scan == null;
            }
        }

        private static void Look()
        {
            if (!_stale) return;
            _stale = false;
            _installed = new HashSet<string>();
            var found = new List<DeskTool>();
            foreach (var p in PackageInfo.GetAllRegisteredPackages())
            {
                _installed.Add(p.name);
                if (Base(p.name) || p.source == UnityEditor.PackageManager.PackageSource.BuiltIn) continue;
                found.Add(new DeskTool
                {
                    Folder = "Packages/" + p.name, Title = string.IsNullOrEmpty(p.displayName) ? p.name : p.displayName, Version = p.version, Description = p.description,
                    Link = Web(p.documentationUrl) ?? Web(p.author?.url),
                });
            }
            if (_tools == null) _tools = found.ToList();
            if (_scan == null) EditorApplication.update += Step;
            _scan = Scan(found);
        }

        /// <summary>プレハブが多いと時間がかかるので、画面が止まらないように少しずつ進める</summary>
        private static void Step()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (_scan != null && watch.ElapsedMilliseconds < 8)
                if (!_scan.MoveNext()) _scan = null;
            if (_scan == null) EditorApplication.update -= Step;
        }

        private static IEnumerator<string> Scan(List<DeskTool> found)
        {
            var scripts = new Dictionary<string, bool>();
            var known = new Dictionary<string, bool>();
            var avatars = new Dictionary<string, bool>();
            var folders = found.Select(t => t.Folder).Append("Assets").ToArray();
            foreach (var path in AssetDatabase.FindAssets("t:Prefab", folders).Select(AssetDatabase.GUIDToAssetPath).Distinct())
            {
                yield return path;
                // リグボードと FaceEmo が作った物は、配られたツールではない
                if (path.StartsWith("Assets/RigBoard/") || path.StartsWith("Assets/Suzuryg/") || !Fits(path, scripts, known, 0) || IsAvatar(path, avatars, 0)) continue;
                var tool = found.Find(t => t.Has(path));
                if (tool == null)
                {
                    var parts = path.Split('/');
                    if (parts.Length < 3) continue; // Assets に直に置いたプレハブは、どのツールの物か分からない
                    found.Add(tool = new DeskTool { Folder = "Assets/" + parts[1], Title = parts[1] });
                }
                tool.Prefabs.Add(path);
            }
            var byPackage = RigBoardCatalog.PartsByPackage();
            foreach (var t in found)
                if (t.Id != null && byPackage.TryGetValue(t.Id, out var list)) t.Parts = list;
            yield return null;
            var commands = Commands();
            foreach (var t in found)
                if (commands.TryGetValue(t.Folder, out var list)) t.Commands = list;
            foreach (var t in found) t.Prefabs.Sort((a, b) => a.Length != b.Length ? a.Length - b.Length : string.CompareOrdinal(a, b));
            found.Sort((a, b) => EditorUtility.NaturalCompare(a.Title, b.Title));
            _tools = found;
        }

        /// <summary>ツールの場所ごとの、ツールが足しているメニュー。右クリックだけの物（CONTEXT・Assets）と、作者が開発に使う物（Help・Debug）は除く</summary>
        private static Dictionary<string, List<string>> Commands()
        {
            var folders = new Dictionary<System.Reflection.Assembly, string>();
            var found = new Dictionary<string, List<(string Path, int Order)>>();
            foreach (var method in TypeCache.GetMethodsWithAttribute<MenuItem>())
            {
                var assembly = method.DeclaringType.Assembly;
                if (!folders.TryGetValue(assembly, out var folder)) folders[assembly] = folder = FolderOf(assembly);
                if (folder == null) continue;
                foreach (var item in method.GetCustomAttributes(typeof(MenuItem), false).Cast<MenuItem>())
                {
                    if (item.validate || item.menuItem == null || Regex.IsMatch(item.menuItem, @"^(CONTEXT|Assets|Help|internal:)|\b(Debug|Tests?)\b", RegexOptions.IgnoreCase)) continue;
                    // 末尾のショートカット（「 %#g」など）は、名前に入らない
                    var path = Regex.Replace(item.menuItem, @"\s+[%#&_^]\S*$", "").Trim();
                    if (!found.TryGetValue(folder, out var list)) found[folder] = list = new List<(string, int)>();
                    if (path.Contains("/") && list.All(x => x.Path != path)) list.Add((path, item.priority));
                }
            }
            return found.ToDictionary(f => f.Key, f => f.Value.OrderBy(x => x.Path.StartsWith("GameObject/")).ThenBy(x => x.Order).ThenBy(x => x.Path, StringComparer.Ordinal).Select(x => x.Path).ToList());
        }

        /// <summary>そのプログラムが入っている、ツールの場所（Packages/… か Assets/…）</summary>
        private static string FolderOf(System.Reflection.Assembly assembly)
        {
            var package = PackageInfo.FindForAssembly(assembly);
            if (package != null) return "Packages/" + package.name;
            var parts = UnityEditor.Compilation.CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(assembly.GetName().Name)?.Split('/');
            return parts != null && parts.Length > 2 ? parts[0] + "/" + parts[1] : null;
        }

        /// <summary>アバターに付けると働く部品が入ったプレハブか。プレハブは開かず、使っているスクリプトの一覧だけで見分ける</summary>
        private static bool Fits(string prefab, Dictionary<string, bool> scripts, Dictionary<string, bool> known, int depth)
        {
            if (known.TryGetValue(prefab, out var fits)) return fits;
            known[prefab] = false; // 輪になっていても止まるように
            foreach (var path in AssetDatabase.GetDependencies(prefab, false))
            {
                if (path == prefab) continue;
                if (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) fits |= depth < 8 && Fits(path, scripts, known, depth + 1);
                else if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                {
                    if (!scripts.TryGetValue(path, out var part)) scripts[path] = part = IsPart(path);
                    fits |= part;
                }
                if (fits) break;
            }
            return known[prefab] = fits;
        }

        private static bool IsPart(string script)
        {
            if (script.Split('/') is var at && at.Length > 1 && Hidden(at[1])) return false;
            return RigBoardCatalog.IsPart(AssetDatabase.LoadAssetAtPath<MonoScript>(script)?.GetClass());
        }

        /// <summary>アバター本体のプレハブか。開くと重いので、ファイルの中に VRCAvatarDescriptor の印があるかで見分ける</summary>
        private static bool IsAvatar(string prefab, Dictionary<string, bool> known, int depth)
        {
            if (known.TryGetValue(prefab, out var avatar)) return avatar;
            known[prefab] = false;
            foreach (var path in AssetDatabase.GetDependencies(prefab, false))
            {
                if (path == prefab) continue;
                if (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) avatar |= depth < 8 && IsAvatar(path, known, depth + 1);
                else if (path.EndsWith("/VRCSDK3A.dll", StringComparison.OrdinalIgnoreCase)) avatar |= HasDescriptor(prefab);
                if (avatar) break;
            }
            return known[prefab] = avatar;
        }

        private static bool HasDescriptor(string prefab)
        {
            try
            {
                return File.ReadLines(prefab).Any(line => line.Contains("fileID: 542108242, guid: 67cc4cb7839cd3741b63733d5adf0442"));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static string Web(string url) => url != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http") ? url : null;

        // ---------------------------------------------------------------------
        // ALCOM / VCC の一覧
        // ---------------------------------------------------------------------

        private static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VRChatCreatorCompanion");

        /// <summary>ALCOM か VCC を使ったことがあるか</summary>
        public static bool HasManager => File.Exists(Path.Combine(Home, "settings.json"));

        /// <summary>まだ読んでいる途中なら null</summary>
        public static List<DeskOffer> Offers
        {
            get
            {
                if (_reading == null) Reread();
                if (_reading.IsCompleted && _offers == null) _offers = _reading.Status == TaskStatus.RanToCompletion ? _reading.Result : new List<DeskOffer>();
                Look();
                return _offers?.Where(o => !_installed.Contains(o.Id)).ToList();
            }
        }

        /// <summary>人気の順に、まだ入っていない物</summary>
        public static List<CatalogTool> Popular
        {
            get
            {
                Look();
                return RigBoardCatalog.Tools.Where(t => !_installed.Contains(t.Id) && !Base(t.Id)).ToList();
            }
        }

        /// <summary>ALCOM の側で一覧が変わっていたら、読み直す（窓に戻ったときに呼ぶ）</summary>
        public static bool Refresh()
        {
            if (_reading == null || !_reading.IsCompleted || Stamp() == _stamp) return false;
            Reread();
            return true;
        }

        private static long Stamp()
        {
            try
            {
                var repos = new DirectoryInfo(Path.Combine(Home, "Repos"));
                var files = repos.Exists ? repos.GetFiles("*.json") : Array.Empty<FileInfo>();
                return files.Append(new FileInfo(Path.Combine(Home, "settings.json"))).Where(f => f.Exists).Aggregate(17L, (sum, f) => sum * 31 + f.LastWriteTimeUtc.Ticks);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return 0;
            }
        }

        private static void Reread()
        {
            _stamp = Stamp();
            _offers = null;
            var home = Home;
            var unity = Application.unityVersion;
            // 一覧は大きい（数 MB の物がある）ので、裏で読む
            _reading = Task.Run(() => Read(home, unity));
        }

        /// <summary>試験からも呼ぶ</summary>
        public static List<DeskOffer> Read(string home, string unity)
        {
            var best = new Dictionary<string, DeskOffer>();
            var files = new List<(string File, string Name)>();
            if (Json(Path.Combine(home, "settings.json")) is JObject settings && settings["userRepos"] is JArray repos)
                foreach (var r in repos.OfType<JObject>())
                    if (Text(r["localPath"]) is string file) files.Add((file, Text(r["name"])));
            files.Add((Path.Combine(home, "Repos", "vrc-curated.json"), null));
            foreach (var (file, given) in files)
            {
                var root = Json(file);
                if (!((Child(root, "repo") ?? root) is JObject repo) || !(repo["packages"] is JObject packages)) continue;
                var name = Text(repo["name"]) ?? given ?? Path.GetFileNameWithoutExtension(file);
                foreach (var package in packages.Properties())
                {
                    if (Base(package.Name) || !(Child(package.Value, "versions") is JObject versions)) continue;
                    var newest = versions.Properties().Select(v => v.Value as JObject).Where(v => v != null && Usable(v, unity)).OrderByDescending(v => Number(Text(v["version"]))).FirstOrDefault();
                    if (newest == null) continue;
                    var version = Text(newest["version"]);
                    if (best.TryGetValue(package.Name, out var old) && Number(old.Version).CompareTo(Number(version)) >= 0) continue;
                    var author = newest["author"];
                    best[package.Name] = new DeskOffer
                    {
                        Id = package.Name, Title = Text(newest["displayName"]) ?? package.Name, Version = version, Description = Text(newest["description"]), Repository = name,
                        Author = author is JObject a ? Text(a["name"]) : Text(author), Link = Web(Text(newest["documentationUrl"])) ?? Web(author is JObject b ? Text(b["url"]) : null),
                    };
                }
            }
            return best.Values.OrderBy(o => o.Repository, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static JToken Json(string file)
        {
            try
            {
                return File.Exists(file) ? JToken.Parse(File.ReadAllText(file)) : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is Newtonsoft.Json.JsonException)
            {
                return null; // 書き込みの途中か、壊れた一覧。ほかの一覧は出す
            }
        }

        private static JToken Child(JToken t, string name) => (t as JObject)?[name];

        private static string Text(JToken t) => t != null && t.Type == JTokenType.String && ((string)t).Trim() is var s && s.Length > 0 ? s : null;

        /// <summary>1.2.3 の数の部分</summary>
        private static Version Number(string version)
        {
            var m = Regex.Match(version ?? "", @"^(\d{1,9})\.(\d{1,9})\.(\d{1,9})");
            return m.Success ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)) : new Version(0, 0, 0);
        }

        /// <summary>試し版・取り下げた版・新しい Unity 用・ワールド用は出さない</summary>
        private static bool Usable(JObject v, string unity)
        {
            var version = Text(v["version"]);
            if (version == null || version.Split('+')[0].Contains("-") || Child(v["vrc-get"], "yanked") is JToken y && y.Type != JTokenType.Null && !(y.Type == JTokenType.Boolean && !(bool)y)) return false;
            if (Text(v["unity"]) is string need && Number(need + ".0").CompareTo(Number(Regex.Match(unity, @"^\d+\.\d+").Value + ".0")) > 0) return false;
            return !(v["vpmDependencies"] is JObject d) || d["com.vrchat.worlds"] == null || d["com.vrchat.avatars"] != null;
        }

        // ---------------------------------------------------------------------
        // ALCOM へ渡す
        // ---------------------------------------------------------------------

        /// <summary>ALCOM の画面を出す。ALCOM には「このパッケージを入れる」という受け口がないので、名前はコピーして渡す</summary>
        public static void OpenManager(string id, string title)
        {
            SessionState.SetString(Want, id);
            EditorGUIUtility.systemCopyBuffer = title;
            Application.OpenURL("vcc://vpm/open");
        }

        /// <summary>追加リポジトリの URL を ALCOM へ渡す（足すかどうかは、ALCOM の画面で決める）。だめなら、その理由</summary>
        public static string AddRepository(string url)
        {
            var link = LinkOf(url, out var error);
            if (link != null) Application.OpenURL(link);
            return error;
        }

        public static string LinkOf(string url, out string error)
        {
            error = null;
            url = (url ?? "").Trim();
            // 配布ページのボタンのリンクを、そのまま貼ってもよい
            var m = Regex.Match(url, @"^vcc://vpm/addRepo\?url=([^&]+)$", RegexOptions.IgnoreCase);
            if (m.Success) url = Uri.UnescapeDataString(m.Groups[1].Value);
            if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https") return "vcc://vpm/addRepo?url=" + Uri.EscapeDataString(url);
            error = "https:// で始まる、一覧の URL（index.json など）を入れてください";
            return null;
        }

        /// <summary>おすすめのツールを配っている一覧を、ALCOM へ渡す。足されたら Added で分かる</summary>
        public static string AddRepository(CatalogTool tool)
        {
            var error = AddRepository(tool.Listing);
            if (error == null) SessionState.SetString(Listed, tool.Id);
            return error;
        }

        /// <summary>頼んだ一覧が ALCOM に足されていたら、1 回だけ返す（ツールは、まだ入っていない）</summary>
        public static CatalogTool Added()
        {
            var id = SessionState.GetString(Listed, "");
            if (id.Length == 0 || Offers?.Any(o => o.Id == id) != true) return null;
            SessionState.EraseString(Listed);
            return RigBoardCatalog.Find(id);
        }

        /// <summary>ALCOM に頼んだツールが入っていたら、1 回だけ返す（入ると Unity が読み込み直すので、頼んだことは SessionState に残す）</summary>
        public static DeskTool Arrived()
        {
            var id = SessionState.GetString(Want, "");
            if (id.Length == 0 || !Ready) return null;
            var tool = Tools.Find(t => t.Folder == "Packages/" + id);
            if (tool != null) SessionState.EraseString(Want);
            return tool;
        }
    }
}
