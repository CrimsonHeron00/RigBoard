"""「ツールの受付」に出す、おすすめの一覧を作る。

  python tools/catalog.py update    候補を集めて数え、catalog/ の candidates.md と、パッケージの中の RigBoardCatalog.json を新しくする

候補は、公開されている VPM の一覧から集める。順位は、GitHub の Release のダウンロード数。同じならスターの数。
アクセス数は持ち主しか見られないので使わない。RigBoardCatalog.json に載るのは、catalog/allow.json に書いた物だけ。
GITHUB_TOKEN があれば使う（なくても動くが、数えられるのは上位だけになる）。
"""
import concurrent.futures
import datetime
import json
import os
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
HERE = ROOT / "catalog"
SOURCE = "https://raw.githubusercontent.com/kurotu/vpm-catalog/HEAD/repositories.txt"
# ALCOM / VCC に最初から入っている一覧（追加リポジトリに足さなくてよい）
OFFICIAL = ["https://vrchat-community.github.io/vpm-listing-curated/index.json"]
OUT = next(ROOT.glob("io.github.*/Editor")) / "RigBoardCatalog.json"
AGENT = {"User-Agent": "vpm-catalog-reader"}
BASE = re.compile(r"^(com\.vrchat\.|com\.unity\.)")
AVATAR = {"com.vrchat.avatars", "nadena.dev.modular-avatar", "nadena.dev.ndmf", "com.vrcfury.vrcfury"}
LIMIT = 16 * 1024 * 1024


def get(url, api=False):
    if not url.startswith("https://"):
        raise ValueError("https ではありません")
    headers = dict(AGENT)
    token = os.environ.get("GITHUB_TOKEN")
    if api and token:
        headers["Authorization"] = "Bearer " + token
    with urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=30) as r:
        data = r.read(LIMIT + 1)
    if len(data) > LIMIT:
        raise ValueError("大きすぎます")
    return data.decode("utf-8-sig")


def lines(path):
    text = path.read_text(encoding="utf-8") if path.exists() else ""
    return [x.split("#")[0].strip() for x in text.splitlines() if x.split("#")[0].strip()]


def number(version):
    m = re.match(r"(\d+)\.(\d+)\.(\d+)", version or "")
    return tuple(map(int, m.groups())) if m else (0, 0, 0)


def text(value, limit=300):
    return re.sub(r"\s+", " ", value).strip()[:limit] if isinstance(value, str) else ""


def web(value):
    return value if isinstance(value, str) and value.startswith("https://") else ""


def listing(url):
    """一覧 1 つから、アバター用のパッケージの最新版を取り出す"""
    try:
        data = json.loads(get(url))
    except (OSError, ValueError):
        return []
    found = []
    packages = data.get("packages") if isinstance(data, dict) else None
    for name, package in (packages if isinstance(packages, dict) else {}).items():
        versions = package.get("versions") if isinstance(package, dict) else None
        usable = [v for v in (versions if isinstance(versions, dict) else {}).values() if isinstance(v, dict) and isinstance(v.get("version"), str) and "-" not in v["version"].split("+")[0]]
        if BASE.match(name) or not usable:
            continue
        new = max(usable, key=lambda v: number(v["version"]))
        needs = {**(new.get("vpmDependencies") or {}), **(new.get("dependencies") or {})}
        author = new.get("author")
        repo = new.get("repository")
        links = [new.get("url"), repo.get("url") if isinstance(repo, dict) else repo, new.get("documentationUrl"), new.get("changelogUrl"), author.get("url") if isinstance(author, dict) else ""]
        github = next((m for m in (re.match(r"https://github\.com/([\w.-]+/[\w.-]+?)(?:\.git)?(?:/|$)", x) for x in links if isinstance(x, str)) if m), None)
        found.append({
            "id": name, "title": text(new.get("displayName"), 80) or name, "version": new["version"], "description": text(new.get("description")),
            "author": text(author.get("name") if isinstance(author, dict) else author, 80), "link": web(new.get("documentationUrl")) or (f"https://github.com/{github[1]}" if github else ""),
            "listing": url, "github": github[1] if github else "", "avatar": bool(AVATAR & set(needs)), "world": "com.vrchat.worlds" in needs and "com.vrchat.avatars" not in needs,
        })
    return found


def stars(repos):
    """スターの数。検索を使うと、50 個ずつまとめて調べられる"""
    result = {}
    todo = [repos[i:i + 50] for i in range(0, len(repos), 50)]
    while todo:
        batch = todo.pop(0)
        query = urllib.parse.quote(" ".join("repo:" + r for r in batch))
        try:
            found = json.loads(get(f"https://api.github.com/search/repositories?per_page=100&q={query}", True))["items"]
        except urllib.error.HTTPError as e:
            if e.code == 422 and len(batch) > 1:  # 消えたリポジトリが混ざると断られることがある
                todo += [batch[:len(batch) // 2], batch[len(batch) // 2:]]
            elif e.code in (403, 429):
                print("検索の回数の上限に達しました。残りは前の数を使います")
                break
            found = []
        except (OSError, ValueError, KeyError):
            found = []
        result.update({r["full_name"].lower(): r["stargazers_count"] for r in found})
        time.sleep(2.2 if os.environ.get("GITHUB_TOKEN") else 6.2)
    return result


def downloads(repo):
    """Release に置いた zip と unitypackage のダウンロード数の合計。調べられなければ None"""
    total = 0
    try:
        for page in range(1, 11 if os.environ.get("GITHUB_TOKEN") else 2):
            releases = json.loads(get(f"https://api.github.com/repos/{repo}/releases?per_page=100&page={page}", True))
            total += sum(a["download_count"] for r in releases for a in r["assets"] if a["name"].lower().endswith((".zip", ".unitypackage")))
            if len(releases) < 100:
                break
    except urllib.error.HTTPError as e:
        return 0 if e.code == 404 else None
    except (OSError, ValueError, KeyError):
        return None
    return total


def update():
    allow = json.loads((HERE / "allow.json").read_text(encoding="utf-8"))
    counts_file = HERE / "counts.json"
    counts = json.loads(counts_file.read_text(encoding="utf-8")) if counts_file.exists() else {}
    before = json.loads(OUT.read_text(encoding="utf-8")) if OUT.exists() else {"tools": []}
    urls = sorted(set(re.findall(r"https://\S+", get(SOURCE))) | set(lines(HERE / "extra.txt")) | {a["listing"] for a in allow if a["listing"]} | set(OFFICIAL))
    with concurrent.futures.ThreadPoolExecutor(16) as pool:
        every = [p for found in pool.map(listing, urls) for p in found]
    best = {}
    for p in every:
        if p["id"] not in best or number(best[p["id"]]["version"]) < number(p["version"]):
            best[p["id"]] = p
    # 載せる物は、作者の一覧にある内容を使う（ほかの人がまとめ直した一覧の内容は使わない）
    own = {(p["id"], p["listing"]): p for p in every}
    deny = [re.compile(x, re.I) for x in lines(HERE / "deny.txt")]
    known = {a["id"]: a for a in allow}
    packages = [p for p in best.values() if not p["world"] and not any(d.search(p["id"] + " " + p["github"]) for d in deny)]
    for p in packages:
        p["github"] = known.get(p["id"], p)["github"]
    print(f"一覧 {len(urls)} 個、パッケージ {len(best)} 個、候補 {len(packages)} 個")

    repos = sorted({p["github"].lower() for p in packages if p["github"]} | {a["github"].lower() for a in allow})
    for repo, n in stars(repos).items():
        counts.setdefault(repo, {})["stars"] = n
    avatar = {p["github"].lower() for p in packages if p["avatar"]}
    first = [a["github"].lower() for a in allow]
    rest = sorted((r for r in repos if r not in first), key=lambda r: (r not in avatar, -counts.get(r, {}).get("stars", 0)))
    order = (first + rest)[:600 if os.environ.get("GITHUB_TOKEN") else 45]
    with concurrent.futures.ThreadPoolExecutor(8) as pool:
        for repo, n in zip(order, pool.map(downloads, order)):
            if n is not None:
                counts.setdefault(repo, {})["downloads"] = n
    counts = {k: counts[k] for k in sorted(counts) if k in repos}
    counts_file.write_text(json.dumps(counts, ensure_ascii=False, indent=0) + "\n", encoding="utf-8", newline="\n")

    def count(repo, what):
        return counts.get(repo.lower(), {}).get(what, 0)

    old = {t["id"]: t for t in before["tools"]}
    tools = []
    for a in allow:
        p = own.get((a["id"], a["listing"])) or next((own[k] for k in ((a["id"], u) for u in OFFICIAL) if k in own), None)
        if p is None and a["id"] not in old:
            print("一覧から読めませんでした:", a["id"])
            continue
        p = p or old[a["id"]]
        tools.append({
            "id": a["id"], "title": p["title"], "kind": a["kind"], "note": a["note"], "author": p["author"], "version": p["version"], "listing": a["listing"],
            "link": f"https://github.com/{a['github']}", "downloads": count(a["github"], "downloads"), "stars": count(a["github"], "stars"), "parts": a.get("parts", []),
            "when": a["when"], "skip": a["skip"], "how": a["how"],
        })
    tools.sort(key=lambda t: (-t["downloads"], -t["stars"]))
    if tools != before["tools"]:
        OUT.write_text(json.dumps({"updated": datetime.date.today().isoformat(), "tools": tools}, ensure_ascii=False, indent=1) + "\n", encoding="utf-8", newline="\n")

    seen, table = set(), []
    for p in sorted(packages, key=lambda p: (-count(p["github"], "downloads"), -count(p["github"], "stars"), p["id"] not in known, p["id"])):
        if p["github"].lower() in seen or p["id"] not in known and not p["avatar"] and count(p["github"], "stars") < 100:
            continue
        if p["github"]:
            seen.add(p["github"].lower())
        table.append(p)

    def cell(value):
        return re.sub(r"[|<>\[\]`@]", " ", str(value))
    rows = [f"| {'○' if p['id'] in known else ''} | {cell(p['title'])} | {count(p['github'], 'downloads'):,} | {count(p['github'], 'stars'):,} | {cell(p['id'])} | {cell(p['github'])} |" for p in table[:150]]
    (HERE / "candidates.md").write_text("\n".join([
        "# 対応の候補（自動で作った表）", "",
        "ダウンロード数の多い順です。○ は、もう「ツールの受付」のおすすめに載っている物です。載せるときは、規約と中身を確かめてから `allow.json` に足します。", "",
        "- ダウンロード数は、GitHub の Release に置かれた zip と unitypackage の合計です。ほかの場所で配っている物（VRCFury など）は、実際より少なく出ます。同じリポジトリのツールは、合わせた数です。",
        "- 0 は、まだ数えていない物も含みます。",
        "- 候補は [vpm-catalog](https://github.com/kurotu/vpm-catalog)（Apache-2.0）の一覧から集めています。", "",
        "| 対応 | 名前 | ダウンロード | スター | ID | リポジトリ |", "|---|---|---:|---:|---|---|", *rows, ""]), encoding="utf-8", newline="\n")
    print(f"おすすめ {len(tools)} 個、表 {min(150, len(table))} 行")


if __name__ == "__main__":
    if sys.argv[1:] != ["update"]:
        sys.exit(__doc__)
    update()
