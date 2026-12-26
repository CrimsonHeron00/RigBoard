"""配布に使う物を作る。

  python tools/listing.py check             公開できる状態か調べ、版の番号を出す
  python tools/listing.py pack 出力先        zip と、一覧に載せる情報を作る
  python tools/listing.py page 情報の場所 出力先  ALCOM / VCC が読む一覧と、配布ページを作る
"""
import hashlib
import html
import json
import os
import re
import sys
import urllib.parse
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


def package():
    # ID の名前（. を含む）のフォルダだけを見る。作った物の置き場は数えない
    found = [p for p in ROOT.glob("*/package.json") if "." in p.parent.name]
    if len(found) != 1:
        sys.exit(f"package.json のあるフォルダが 1 つではありません: {found}")
    return found[0].parent, json.loads(found[0].read_text(encoding="utf-8"))


def repo():
    # 例: someone/RigBoard（GitHub Actions が入れてくれる）
    owner, name = os.environ["GITHUB_REPOSITORY"].split("/")
    return owner, name


def check():
    folder, info = package()
    errors = []
    if info["name"].startswith("local."):
        errors.append("パッケージの ID が自分用（local.～）のままです")
    if folder.name != info["name"]:
        errors.append("フォルダの名前と ID が違います")
    if not re.fullmatch(r"\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?", info["version"]):
        errors.append("版の番号の形が違います")
    if f"## {info['version']}\n" not in (ROOT / "CHANGELOG.md").read_text(encoding="utf-8"):
        errors.append(f"CHANGELOG.md に {info['version']} の節がありません")
    for path in [ROOT / "README.md", *folder.rglob("*.md")]:
        if re.search(r"@(OWNER|REPO|PACKAGE)@", path.read_text(encoding="utf-8")):
            errors.append(f"{path.name} に仮の名前が残っています")
    for path in folder.rglob("*"):
        if path.suffix != ".meta" and not Path(f"{path}.meta").exists():
            errors.append(f".meta がありません: {path.relative_to(ROOT)}")
    if errors:
        sys.exit("\n".join(errors))
    print(info["version"])


def pack(out):
    folder, info = package()
    out = Path(out)
    out.mkdir(parents=True, exist_ok=True)
    file = f"{info['name']}-{info['version']}.zip"
    with zipfile.ZipFile(out / file, "w", zipfile.ZIP_DEFLATED) as z:
        for path in sorted(p for p in folder.rglob("*") if p.is_file()):
            z.write(path, path.relative_to(folder).as_posix())
    owner, name = repo()
    info["url"] = f"https://github.com/{owner}/{name}/releases/download/v{info['version']}/{file}"
    info["zipSHA256"] = hashlib.sha256((out / file).read_bytes()).hexdigest()
    (out / "package.json").write_text(json.dumps(info, ensure_ascii=False, indent=2), encoding="utf-8")


def page(source, out):
    out = Path(out)
    out.mkdir(parents=True, exist_ok=True)
    owner, name = repo()
    _, info = package()
    url = f"https://{owner.lower()}.github.io/{name}/index.json"
    packages = {}
    for path in Path(source).rglob("package.json"):
        released = json.loads(path.read_text(encoding="utf-8"))
        packages.setdefault(released["name"], {"versions": {}})["versions"][released["version"]] = released
    if not packages:
        sys.exit("公開した版が見つかりません")
    listing = {"name": "リグボード", "id": f"io.github.{owner.lower()}.{name.lower()}", "url": url, "author": info["author"]["name"], "packages": packages}
    (out / "index.json").write_text(json.dumps(listing, ensure_ascii=False, indent=2), encoding="utf-8")
    add = "vcc://vpm/addRepo?url=" + urllib.parse.quote(url, safe="")
    (out / "index.html").write_text(f"""<!DOCTYPE html>
<html lang="ja"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
<title>{html.escape(info['displayName'])}</title>
<style>
body {{ font: 16px/1.8 system-ui, sans-serif; color: #e7eaf0; background: #0e1117; max-width: 640px; margin: 0 auto; padding: 48px 20px }}
a {{ color: #8fc7ff }} code {{ background: #1b212b; padding: 4px 8px; border-radius: 6px; word-break: break-all }}
.add {{ display: inline-block; background: #2f7d4f; color: #fff; padding: 10px 22px; border-radius: 10px; text-decoration: none; font-weight: bold }}
</style>
<h1>{html.escape(info['displayName'])}</h1>
<p>{html.escape(info['description'])}</p>
<p><a class="add" href="{html.escape(add)}">ALCOM / VCC に追加</a></p>
<p>ボタンで開かないときは、ALCOM の「パッケージ」のリポジトリの追加に、この URL を入れてください。</p>
<p><code>{html.escape(url)}</code></p>
<p>最新版 {html.escape(info['version'])}・開発中・MIT / Ruby License<br><a href="https://github.com/{owner}/{name}">使い方・更新履歴・不具合の報告（GitHub）</a></p>
</html>
""", encoding="utf-8")


if __name__ == "__main__":
    commands = {"check": check, "pack": pack, "page": page}
    if len(sys.argv) < 2 or sys.argv[1] not in commands:
        sys.exit(__doc__)
    commands[sys.argv[1]](*sys.argv[2:])
