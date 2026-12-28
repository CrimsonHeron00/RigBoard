# リグボード 仕様書（AI 向け）

この文書は、リグボードのコードを読み書きする AI に向けた手引きです。使い方は [README.md](README.md) を見てください。
主な用途は、アバターに付けるツールやギミックを、この Unity 拡張のノードとして扱えるようにする作業です。

**別のツールやプログラムの中身を、リグボードの形式でノード化するとき**は、この文書ではなく [RIGBOARD-FORMAT.md](RIGBOARD-FORMAT.md) に従ってください。

## 1. リグボードとは

- VRChat アバター用の Unity エディタ拡張。**ノードの中にブロックを内包し、入切や機能の付け外しをしやすくする**もの。
- 最低ライン: リグボードで変えた結果が Unity 上でそのまま働き、**VRChat SDK でそのままアップロードできる**こと。
- 「ビジュアルプログラミング言語」は目指す先の呼び名。今はノードベースの編集画面。

### 分け方の基準

| 単位 | リグボードでの形 |
|---|---|
| ツール・パッケージ・ギミックなど、名前の付いた大枠 | ノード |
| その中の部品・設定・パラメータ | ブロック（入切・付け外しができる） |
| 細かい数値 | ブロックを押したときの右の欄と、`</>` のコード |

### 守ること

1. ほかの人のツールは、**同梱しない・改変しない・コードを写さない**。入っている本体を呼ぶか、そのデータを書き換えるだけにする。規約で解析や同種のツールの公開が禁じられていないかも確かめる。この理由で、Click Recolor への対応は公開版に入れない。
2. **そのツールがプロジェクトに入っているときだけ**ノードを出す。入っていなくても、コンパイルでき、エラーなく動くこと。
3. 操作はリグボードで行い、結果は**そのツールの側のデータ**に書き込む。リグボードだけが知っている設定を増やさない。
4. 元のプレハブ・マテリアル・アニメーションのファイルは書き換えない。変えるのは、シーンのアバターに付いた部品だけ。どうしても必要なときは、先に利用者に確かめる。
5. すべての変更を Ctrl+Z で戻せるようにする。
6. アバターに足す物は、リグボードを外しても動く物だけにする（このパッケージは Editor 専用で、実行時の部品を持たない）。

## 2. 決まりごと

- 会話・コメント・画面の文・コミットの説明は日本語。画面の文は、Unity に詳しくない人が読んで分かる言葉にする。
- C# 9、Unity 2022.3、IMGUI（`EditorWindow`）。名前空間は `RigBoard`、アセンブリは `RigBoard.Editor`。
- `.cs` を足したら `.meta` も一緒に入れる。GUID は新しく作る。
- 必須: VRChat Avatars SDK、Modular Avatar（以下 MA）、lilToon。ほかはすべて「あれば使う」。
- 変更したら、README（ルートとパッケージの中の両方）と `CHANGELOG.md` を直す。
- 個人の名前・メールアドレス・手元のパスを、コード・文書・コミットに書かない。

## 3. ファイルの地図

場所は `io.github.crimsonheron00.rigboard/Editor/`。`RigBoardWindow.*.cs` が画面、それ以外が読み書きの本体。

| ファイル | 役目 |
|---|---|
| `RigBoardWindow.cs` | 窓の本体。`Node`・`Block`・`Wire` の定義、`Rebuild()`、配置、マウス操作、描画 |
| `RigBoardWindow.Panel.cs` | 右の欄の振り分け（`DrawPanelBody`） |
| `RigBoardTool.cs`・`RigBoardWindow.Tool.cs` | **汎用のツールのノード**。自動の検出、部品の付け外し、パラメータのブロック |
| `RigBoardDesk.cs`・`RigBoardWindow.Desk.cs` | **ツールの受付**。入っているツールを自動で探す。ALCOM / VCC の一覧は読むだけで、入れるのは ALCOM に任せる（`Packages` と ALCOM の設定には書き込まない） |
| `RigBoardCatalog.cs`・`RigBoardCatalog.json` | **人気のツールの一覧**と、プレハブのないツールの部品を付ける処理。JSON は `tools/catalog.py update` が `catalog/allow.json` から作るので、手で直さない。週に 1 回、Actions（`catalog.yml`）が新しくする。載せるツールを足すときは、作者本人の一覧の URL・規約・外へ送る物の有無を確かめ、実物を入れて部品を付けてから `allow.json` に足す |
| `RigBoardFields.cs` | 部品の項目を集め、名前と値を短い文字にする |
| `RigBoardCode.cs`・`RigBoardWindow.Code.cs` | 部品の値をコードに展開し、書き戻す。**無料版には入れない**ので、ほかのファイルからは `RigBoardWindow.cs` の `partial void` だけを通して呼ぶ（`tools/listing.py booth` が無料版を作る） |
| `RigBoardGadget.cs`・`RigBoardWindow.Gadget.cs` | **設定の部品を 1 つ持つツールの専用ノード**（WithPhone・ふにゃ指） |
| `RigBoardGimmick.cs`・`RigBoardWindow.Gimmick.cs` | 専用ノードの一覧と共通の部分（付ける・外す・入切・メニューの場所） |
| `RigBoardGoGo.cs`・`RigBoardFaceEmo.cs`・`RigBoardFury.cs` | GoGoLoco・FaceEmo・VRCFury とのやりとり |
| `RigBoardMenu.cs`・`RigBoardWear.cs`・`RigBoardFace.cs` ほか | メニュー・衣装・表情などのノード |
| `RigBoardPlay.cs` | アップロードと同じ組み立てをした分身を動かす |

### 画面の仕組み

- `Rebuild()` がアバターを読み直し、`_nodes` と `_wires` を**毎回すべて作り直す**。約 1 秒ごとにも走るので、重い処理を入れない。
- `Block` の主な欄: `Id`、`Title`、`Detail`（2 行目）、`Tail`（右端の値）、`On`・`SetOn`（スイッチ）、`Press`（押したときの動き）、`IsGroup`・`Open`・`Depth`（開閉と階層）。`Press` がなければ、選んで右の欄に出る。
- 右の欄での変更は、その場で行わず `_deferred += () => …` に入れる。描画の途中で中身が変わると、IMGUI の並びが壊れる。
- 変えた後は `MarkDirty()`。結果や失敗の理由は `Tell(理由か null)` で知らせる。組み立てた分身に影響するなら `AskRebuildPlay()` も呼ぶ。
- 利用者の操作でブロックを選ぶときは `TrySelect`（書き換え中のコードを捨てない）。

## 4. リグボード化の手順

### まず確かめる

1. **コードを足さずに済まないか。** MA・VRCFury・独自の部品を持つツールは、アバターに付いていれば汎用のノードに自動で出る。部品の付け外し、数値の入力、コードの展開もできる。これで足りるなら、何も書かない。
2. 専用のノードを作るのは、次のどれかが要るとき。
   - 付けるときに、プレハブを置くだけでは足りない処理が要る（置くだけなら「ツールの受付」でできる）
   - 欄の名前を分かりやすい日本語にしたい、範囲や選択肢を付けたい
   - 値を変えた後に、ツールの側の仕上げの処理を呼ぶ必要がある

### 調べる

ツールの中身を読んで、次を書き出す。推測で書かない。

- 設定を持つ部品の型の名前（名前空間も含む）と、保存される欄の名前・種類・範囲・既定値
- 付けるためのプレハブと、設定の部品がその**一番上**に付いているか
- ツールのインスペクターが、値を変えた後に何をしているか（ほかの部品へ配る、メニュー名を変えるなど）
- 組み立てのときに上書きされる値はないか（変えても無駄になる欄は出さない）
- 作者の画面に出ていない、確認用の欄（ブロックには出さない）
- 使えるアバターの条件（人型か、指の骨があるかなど）
- MA Parameters の中身と、同期の容量
- 利用規約

### 書く: 設定の部品が 1 つのツール

`RigBoardGadget.All` に 1 つ足すだけで、ノードの表示・付ける・外す・入切・メニューの場所・容量・コードがそろう。

```csharp
new RigBoardGadget("作者の名前空間.設定の部品", "プレハブを探す言葉")
{
    Name = "ツールの名前", Category = "種類", Color = new Color(0.4f, 0.8f, 0.95f),
    Note = "何をする物か。1〜2 文。",
    // 付けられないときは理由を返す。付けられるなら null
    Check = a => a.GetComponent<Animator>() is Animator animator && animator.isHuman ? null : "人型のアバターではないので、付けられません",
    // 値を変えた後の仕上げ。付けた直後は group が null で呼ばれる
    After = (part, group) => Call("作者の名前空間.仕上げのクラス", "メソッド", part),
    Groups = new[]
    {
        // ブロック 1 つ。F(欄の名前, 見出し, 最小, 最大, 説明)
        new GadgetGroup { Id = "swing", Title = "揺れ方", Fields = new[] { F("stiffness", "硬さ", 0f, 1f) } },
        // 入切だけのブロック
        new GadgetGroup { Id = "ignore", Title = "指輪は揺らさない", Switch = true, Fields = new[] { F("isIgnore", "揺らさない") } },
        // MA Parameters の初期値（0〜1）
        new GadgetGroup { Id = "strength", Title = "最初の強さ", Parameter = "パラメータの名前" },
    },
},
```

- `GadgetField` には、ほかに `Choices`（番号の順の選択肢）と `Bone`（人型の骨を選ぶ）がある。
- `Vector3` の欄は、範囲を書かなければ 3 つの数の欄になる。小数の欄はスライダーになるので、範囲を必ず書く。
- 版が違って欄がないときは、そのブロックは出ない。
- `After` で部品以外（子の PhysBone など）が変わるなら、先に `Undo.RecordObjects` を呼び、後で `RigBoardBody.Changed` を呼ぶ。
- ツールが値を配り直す PhysBone は、「揺れ物」のノードに並べない（`RigBoardModel.Read` を参照）。
- `Name` はノードの Id と保存した配置に使うので、後から変えない。

### 書く: それ以外

設定が複数の部品やファイルに分かれている、独自のデータの形を持つ、といった物は、`RigBoardGoGo.cs` や `RigBoardFaceEmo.cs` の作りにならう。読み書きの本体（`RigBoard○○.cs`）と画面（`RigBoardWindow.○○.cs`）を分け、`RigBoardGimmick.Read` に足す。

汎用のノードと二重に出ないようにする。`RigBoardGimmick.Read` が返した物は自動で除かれる。それ以外の専用ノードにするなら、`RigBoardTool.IsToolPart` で除く。

## 5. ほかのツールとつなぐときの注意

- 型は名前で探す（`AppDomain.CurrentDomain.GetAssemblies()`）。値は `SerializedObject` で読み書きする。必須でないパッケージの型を直に書くときは、`RigBoard.Editor.asmdef` の `versionDefines` を足し、`#if` で囲む。
- Unity の「消えた物」は `?.` をすり抜ける。`UnityEngine.Object` は `!= null` で確かめる。
- 直接値を入れたら `RigBoardBody.Changed(部品)` を呼ぶ（プレハブとの違いとして記録される）。`SerializedObject.ApplyModifiedProperties()` なら要らない。
- プレハブの中の GameObject は消さず、`EditorOnly` タグを付けてアップロードから外す（`IsInsidePrefab`）。
- 部品を外すときは `RigBoardTool.Remove` を使う。値は、同じ場所の子「リグボードで外した部品」（`EditorOnly`）に控える。アバターの部品を集める処理では `RigBoardTool.Live` で控えを除く。
- **メニューから外しても、同期の容量は減らない。** 減らすのは、`EditorOnly` にするか、パラメータを Local Only にしたとき。
- 同期の容量の上限は 256。超えた分を VRCFury が圧縮することがあり、組み立てた後の数だけでは元の量が分からない。
- 名前やパスに `/`・改行・`<b>` などのタグが入っていることがある。画面に出すときは `RigBoardMenu.Plain` を通す。

## 6. コードの形

```
種類 "アバターから見た道順" {
  キー  値 値 …   // 説明
}
```

- 種類は部品の型の名前。同じ種類・同じ場所の物には、名前の後ろに ` #2` が付く。
- キーは Unity の保存用の名前。一覧は `parameters[0].defaultValue` の形。
- 値: 数、`on`/`off`、選択肢の名前、`"文字"`、数の並び（位置・色など）。区切りは空白・`,`・かっこ。
- 物への参照と曲線は `//` の行に出すだけで、変えられない。
- `RigBoardCode.Apply` は、先に全部を読んで確かめる。間違いが 1 つでもあれば何も変えない。書いていない項目と、触っていない行はそのままにする。

## 7. 確かめ方

**利用者のプロジェクトで試験をしない。** 写し（`Assets`・`Packages`・`ProjectSettings`・`Library`）を作り、そこで行う。利用者が開いている Unity を止めない。

最低限、次を確かめる。

- [ ] ツールが入っていないプロジェクトでもコンパイルでき、ノードが出ない
- [ ] 付ける → 値を変える → 元に戻す → 外す、がそれぞれでき、Ctrl+Z と Ctrl+Y も効く
- [ ] 値が、ツールの部品（と、仕上げで配る先）に入っている
- [ ] アップロードと同じ組み立て（`RigBoardPlay.Make`）が通り、変えた値が結果に出る
- [ ] 「アップロードに含める」を切ると、組み立てた結果から消える
- [ ] アバターのプレハブの中に最初から入っている場合も動く
- [ ] ツールの元のファイルが変わっていない
- [ ] ノードが重ならず、文が読める（画面を画像で見る）
- [ ] メニュー・衣装・ほかの専用ノードがこれまでどおり動く
- [ ] `python tools/listing.py check` が通る

試験の道具はリポジトリに含めていない。写しの中に `EditorWindow` を操作するスクリプトを置き、Unity を `-executeMethod` で動かすとよい（`-batchmode` では窓を描けない）。別の窓に隠れた窓は描き直されず、`_deferred` が進まないことがある。

報告では、試した物と試していない物を分けて書く。VRChat への実際のアップロードとゲーム内の動きは、利用者にしか確かめられない。

## 8. してはいけないこと

- 頼まれていないコミット・push・公開・リポジトリの設定の変更
- ツールの配布物やアバターの素材を、このリポジトリに入れる
- 通らない試験を、期待値を変えて通す（期待値の誤りだと確かめたときだけ直し、そう報告する）
