# Aloe パッケージ仕様書（ドラフト、日本語版）

edit-version: 10\
edit-date: 2026-12-27T21:39:36+09:00

Draft • Japanese • パッケージフォーマット仕様\
（ビルドツール仕様は別文書）

## Chapters

- [0. 概要とスコープ](#ch0)
- [1. 基本概念](#ch1)
- [2. パッケージ構成](#ch2)
- [3. `<package>.meta.json`](#ch3)
- [4. パッケージDB `package-db.json`](#ch4)
- [5. バージョンと互換性](#ch5)
- [6. コンパイラ／ツールとの関係](#ch6)
- [A. 編集ポリシー（生成AI向け）](#appendix)

> この文書は、Aloe 言語および AloeVM を取り巻く **「パッケージ」レベルの仕様**を定義する。\
> ここでいう「パッケージ」とは、Aloe のモジュール群をコンパイルした `.abc` ファイルと、そのメタデータ (`.meta.json`) の組を指す。\
> ビルドツール（例：`aloec`）のコマンドライン仕様やプロジェクトファイル形式は、 <strong>別途「ビルドツール仕様書」</strong>で定義する。

> <a id="implemented-local-resolution"></a>**実装済みのローカル限定範囲（提案0031）：** `aloec package-db resolve --name NAME --version VERSION [--package-db PATH]`は、既存のversion1 JSON索引と読み直したメタデータから、依存先順の決定的なJSON計画を生成します。絶対ファイルパスとSHA256を含み、名前は大文字小文字を区別する序数比較、版は3区分の数値による完全一致（各区分は0を除き先頭ゼロなし）です。同一の依存辺は重複を除きます。ファイル不足・読み取り不能、不正なメタデータ・識別子、不対応の版、循環、同名の版競合では、部分的な計画や入力変更を行わず失敗します。ダウンロード・インストール・コード実行・信頼性判断は行いません。読み取った内容のスナップショットであり、永続lockや後の不変性の保証ではありません。以下の他のパッケージ機能はドラフトです。 [CLIの使用方法](../../ReadMe-ja.md#ローカルパッケージ索引と依存計画)と [提案0031](../decisions/0031-local-exact-package-resolution-plan.md)を参照してください。

---

<a id="ch0"></a>

## 0. 概要とスコープ

### 0.1 この仕様書の目的

- Aloe 向けのパッケージフォーマットを統一し、複数のコンパイラ／ビルドツール／IDE から共通に扱えるようにする。
- バイナリコード (`.abc`) に加えて、型情報・シグニチャ情報・依存関係などを JSON 形式で提供する。
- ソースコードがなくても、`.meta.json` だけで最低限の補完や静的チェックが行えることを目指す。

### 0.2 対象外（この仕様書が扱わないもの）

- Aloe 言語の構文・型システム・ランタイム意味論
  - → 「Aloe 言語仕様書」を参照。
- AloeVM の命令セット・スタック構造・`.abc` ファイルのバイナリレイアウト
  - → 「AloeVM 仕様書」を参照。
- ビルドツール（`aloec` など）のコマンドラインオプションや挙動
  - → 「Aloe ビルドツール仕様書（予定）」で定義する。

### 0.3 安定度とバージョン

本仕様書はドラフトであり、実装経験に応じて変更される可能性がある。\
ただし、**`.meta.json` および `package-db.json` の構造は、一度採用したら安易に破壊的変更を行わない**方針とする。

---

<a id="ch1"></a>

## 1. 基本概念

### 1.1 パッケージ

Aloe における「パッケージ」は、主に次の 2 つのファイルの組で構成される：

- `<package>.abc`
  - AloeVM が直接実行するバイトコードファイル（Aloe ByteCode）。
  - 具体的なバイナリ構造は AloeVM 仕様書で定義される。
- `<package>.meta.json`
  - パッケージ内の公開シンボル（クラス・struct・enum・関数・メソッド・フィルタ・アノテーションなど）のメタ情報。
  - この仕様書で JSON スキーマを定義する。

### 1.2 パッケージ名とバージョン

- パッケージ名は `aloe.system` のような **ドット区切りの小文字名前空間**を推奨する。
- バージョンは慣例的に `MAJOR.MINOR.PATCH` 形式（例：`1.2.0`）とする。
- バージョンレンジの表記（`>=1.0.0 <2.0.0` 等）については、ツール側仕様（ビルドツール仕様書）で詳細を定義する。

### 1.3 パッケージ DB

ビルド時や実行時に参照するための「パッケージデータベース」は、 `package-db.json` という単一の JSON ファイルで表現する。\
これは複数パッケージについて、「どのパスに `.abc` と `.meta.json` が存在するか」を集約したインデックスである。

---

<a id="ch2"></a>

## 2. パッケージ構成

### 2.1 ファイル構成の例

```
myapp.core.abc           // AloeVM が実行するバイトコード
myapp.core.meta.json     // パッケージメタ情報（本仕様書で定義）
myapp.util.abc
myapp.util.meta.json
package-db.json          // パッケージデータベース（4章参照）
```

### 2.2 .abc と .meta.json の関係

- `.abc` … 実際のコードとデータ（AloeVM 仕様書で定義）。
- `.meta.json` … 型・関数シグニチャ・依存関係の「宣言情報」。
  - ツール（コンパイラ・IDE・静的解析器など）は、原則として `.abc` を解釈せず、 `.meta.json` を一次情報として利用する。
  - `.abc` と `.meta.json` は論理的に一体だが、ファイルとしては分離される。

---

<a id="ch3"></a>

## 3. `<package>.meta.json` 仕様

### 3.1 トップレベル構造

```
{
  "formatVersion": 1,
  "package": { ... },
  "source": { ... },
  "dependencies": [ ... ],
  "exports": {
    "types":       [ ... ],
    "functions":   [ ... ],
    "methods":     [ ... ],
    "filters":     [ ... ],
    "annotations": [ ... ]
  }
}
```

- `formatVersion`
  - この JSON フォーマット自体のバージョンを表す整数。
  - 破壊的変更を行う場合のみインクリメントする。

### 3.2 `package` セクション

```
"package": {
  "name": "myapp.core",
  "version": "0.1.0",
  "build": {
    "configuration": "Debug",          // "Debug" / "Release" など
    "compiler": "aloec",               // 使用したコンパイラ名
    "compilerVersion": "0.1.0",        // コンパイラバージョン
    "buildTime": "2025-12-04T09:30:00Z"
  }
}
```

- `name` … パッケージ名。
- `version` … パッケージバージョン。
- `build` … ビルドに関するメタ情報。
  - コンパイラ名やビルド時刻は、ツールのデバッグに役立つが、言語仕様的な意味は持たない。

### 3.3 `source` セクション

```
"source": {
  "files": [
    "src/Main.as",
    "src/App.as"
  ]
}
```

- このパッケージを構成した Aloe ソースファイルの相対パス一覧。
- 利用者がソースにアクセスできない環境では、空配列としてもよい。

### 3.4 `dependencies` セクション

```
"dependencies": [
  {
    "name": "aloe.system",
    "versionRange": ">=0.1.0"
  },
  {
    "name": "myapp.util",
    "versionRange": "0.2.x"
  }
]
```

- `name` … 依存パッケージ名。
- `versionRange` … 要求されるバージョンレンジ（書式は[決定0070の範囲](#transitive-version-ranges)。ビルドツール仕様にも記載）。
- 依存解決は主にビルドツール側の責務だが、その際の元情報として `.meta.json` を利用する。

---

### 3.5 `exports.types`：型情報

```
"exports": {
  "types": [
    {
      "kind": "class",
      "namespace": "MyApp",
      "name": "App",
      "visibility": "public"
    },
    {
      "kind": "enum",
      "namespace": "MyApp.Logging",
      "name": "LogLevel",
      "visibility": "public",
      "underlyingType": "int",
      "members": [
        {
          "name": "Debug",
          "value": 1,
          "bitIndex": null,
          "isAlias": false,
          "documentation": "Debug level"
        },
        {
          "name": "Info",
          "value": 2,
          "bitIndex": null,
          "isAlias": false,
          "documentation": "Information level"
        }
      ]
    },
    {
      "kind": "bitfield-enum",
      "namespace": "MyApp.Logging",
      "name": "LogFlags",
      "visibility": "public",
      "underlyingType": "int",
      "members": [
        {
          "name": "None",
          "value": 1,
          "bitIndex": 0,
          "isAlias": false,
          "documentation": null
        },
        {
          "name": "Info",
          "value": 8,
          "bitIndex": 3,
          "isAlias": false,
          "documentation": null
        }
      ]
    }
  ],
  ...
}
```

#### 3.5.1 共通フィールド

- `kind`
  - `"class"`, `"struct"`, `"interface"`, `"trait"`, `"enum"`, `"bitfield-enum"`, `"annotation"` のいずれか。
- `namespace` … 完全修飾名の名前空間部分（例：`"MyApp.Logging"`）。
- `name` … 型名（例：`"App"`）。
- `visibility` … 現時点では `"public"` または `"internal"`。

#### 3.5.2 enum / bitfield enum の追加フィールド

- `underlyingType`
  - Aloe 言語仕様上、現時点では常に `"int"` とする。
- `members`（配列）
  - `name` … 列挙子名。
  - `value` … 列挙子の実際の `int` 値（暗黙の連番や `b(n)` を展開済み）。
  - `bitIndex`
    - `kind: "bitfield-enum"` のときのみ 0–31 のビット位置。
    - 通常の enum の場合は `null` か省略。
  - `isAlias` … 他の列挙子と同じ `value` を共有する別名なら `true`。
  - `documentation` … 将来的な doc コメント用の文字列（任意）。

---

### 3.6 `exports.functions`：トップレベル関数

```
"functions": [
  {
    "namespace": "MyApp",
    "name": "MainHelper",
    "visibility": "internal",
    "parameters": [
      { "name": "x", "type": "int" },
      { "name": "y", "type": "int" }
    ],
    "returnType": "int",
    "isAsync": false,
    "attributes": []
  }
]
```

- `namespace`, `name`, `visibility` は型と同様。
- `parameters`
  - `name` … パラメータ名。
  - `type` … Aloe 型の文字列表現（例：`"int"`, `"string[]"`, `"MyApp.User"`）。
- `returnType` … 戻り値の型（`"void"` を含む）。
- `isAsync` … `async` 関数であれば `true`。
- `attributes` … 将来拡張用のメタ情報（当面は空配列でよい）。

---

### 3.7 `exports.methods`：メソッド

```
"methods": [
  {
    "ownerType": "MyApp.App",           // 完全修飾型名
    "name": "Run",
    "visibility": "public",
    "isStatic": false,
    "isAsync": false,
    "parameters": [
      { "name": "args", "type": "string[]" }
    ],
    "returnType": "void",
    "attributes": []
  }
]
```

- `ownerType` … `namespace.name` 形式の完全修飾名。
- `name`, `visibility`, `parameters`, `returnType`, `isAsync` は関数と同様。
- `isStatic` … `static method` であれば `true`。
- `extern` … `extern static method`（決定0085）であれば `true`。それ以外は省略または `false`。パッケージには宣言だけが入り、ソース・`package.abc`・メタデータは Aloe のツールだけでコンパイル・pack できる。.NET の実装はパッケージに入れず、組み込み側がアプリケーションと一緒に配布し、完全修飾名 `ownerType.name` で登録する。

---

### 3.8 `exports.filters`：フィルタ

```
"filters": [
  {
    "name": "json<T>",
    "namespace": "aloe.json",
    "visibility": "public",
    "inputType": "pipe<byte>",
    "outputType": "pipe<T>",
    "optionsType": "aloe.json.JsonOptions",
    "attributes": []
  }
]
```

- `name` … フィルタ名（ジェネリックならその表現を含めてもよい）。
- `namespace`, `visibility` … 他と同様。
- `inputType`, `outputType` … 入出力の Aloe 型文字列表現。
- `optionsType` … フィルタのオプション型（bitfield enum 等）があればその完全修飾名、なければ `null`。

---

### 3.9 `exports.annotations`：アノテーション

```
"annotations": []
```

現在の言語にアノテーションはないので、常に空の配列になる（決定0118）。次の項目は、将来アノテーションを加えるときの形である。

- `name`, `namespace`, `visibility` … 他と同様。
- `targetKinds` … このアノテーションを付与できる対象種別（例：`"struct"`, `"class"`, `"method"` など）。
- `description` … 簡単な説明文（任意）。

---

<a id="ch4"></a>

## 4. パッケージ DB `package-db.json`

### 4.1 トップレベル構造

```
{
  "formatVersion": 1,
  "packages": [
    {
      "name": "myapp.core",
      "version": "0.1.0",
      "abcPath": "packages/myapp.core.abc",
      "metaPath": "packages/myapp.core.meta.json",
      "dependencies": [
        { "name": "aloe.system", "versionRange": ">=0.1.0" }
      ]
    }
  ]
}
```

- `formatVersion` … このファイル形式のバージョン。
- `packages` … 利用可能なパッケージの一覧。

### 4.2 各パッケージエントリ

- `name` … パッケージ名。
- `version` … パッケージバージョン。
- `abcPath` … `.abc` ファイルへのパス（`package-db.json` からの相対パス、または絶対パス）。
- `metaPath` … 対応する `.meta.json` へのパス。
- `dependencies` … そのパッケージが必要とする他パッケージの依存関係。
  - 構造は `.meta.json` 内の `dependencies` と同じだが、ビルドや実行時の解決を容易にするためにこちらにも複製しておく。

ビルドツールは通常、`.meta.json` から依存情報を読み取りつつ、 `package-db.json` からパッケージの物理パスを取得する。

---

<a id="ch5"></a>

## 5. バージョンと互換性

### 5.1 `formatVersion` の扱い

- `.meta.json` と `package-db.json` の両方に `formatVersion` が存在する。
- これらは「JSON フォーマット自体」のバージョンであり、Aloe 言語のバージョンとは独立である。
- フィールドの追加など後方互換な変更では、原則として `formatVersion` は据え置きとし、破壊的変更が入る場合のみインクリメントする。

### 5.2 パッケージのバージョン互換性

- パッケージの `version` フィールドは、API の互換性レベルを表すために用いることができる。
- enum メンバーの追加・削除・値変更なども、`.meta.json` の差分から機械的に検出可能であり、将来的には「互換性チェッカー」ツールによる自動検査を想定する。

---

<a id="ch6"></a>

## 6. コンパイラ／ツールとの関係

### 6.1 コンパイラの責務

- Aloe コンパイラは、ソースコードをコンパイルする際に：
  - `<package>.abc`（バイトコード）を出力する。
  - `<package>.meta.json`（本仕様に準拠したメタ情報）を同時に出力する。
- メタ情報には、少なくとも公開シンボル（`public`）に関する情報を含めることが推奨される。

### 6.2 ツールの利用パターン

- ビルドツール：
  - 依存解決のために `.meta.json` の `dependencies` を読み取る。
  - パッケージ検索と解決のために `package-db.json` を利用する。
- IDE / LSP：
  - 補完・シグネチャヘルプのために `exports.types`, `exports.functions`, `exports.methods`, `exports.filters`, `exports.annotations` を参照する。
  - enum / bitfield enum のメンバー一覧と値を表示するために `members` 配列を利用する。
- 静的解析ツール：
  - 破壊的変更の検出や API 互換性チェックに `.meta.json` の差分を利用する。

---

<a id="appendix"></a>

## Appendix: 生成AI向け編集ポリシー（この仕様書専用）

> この節は Aloe パッケージ仕様書を生成 AI で編集する際の内規であり、仕様本文の一部ではない。

> - この文書は「Aloe パッケージ仕様書」の正本として扱う。
> - 将来、英語版を作成する場合も、章構成と意味は日本語版と一致させる。
> - `edit-version` はこの仕様書専用のカウンタであり、Aloe 言語仕様書や AloeVM 仕様書とは別管理とする。
> - 仕様本文（サンプル JSON を含む）の意味が変わる修正を行った場合のみ `edit-version` を +1 する。
> - 既にユーザーが提示した最新版 HTML を常に正とし、それに対する最小限の差分だけを適用する。
> - ビルドツール仕様（`aloec` の引数など）をこの文書に勝手に書き足さない。それらは別途「ビルドツール仕様書」で定義する。

<a id="persistent-local-lock"></a>

### 再現可能なローカルlock（決定0046）

```
aloec package-db lock --name NAME --version 1.2.3 --out aloe.lock.json [--package-db INDEX]
aloec package-db lock --name NAME --version-range ">=1.0.0 <2.0.0" --out aloe.lock.json [--package-db INDEX]
aloec package-db verify-lock --lock aloe.lock.json [--package-db INDEX]
```

作成時は版指定をどちらか1つ必須とし、選択したrootを完全一致で固定します。後から新しい版や無関係な索引項目が増えても更新しません。UTF-8 JSONを原子的に新規作成し、既存ファイルを上書きしません。親ディレクトリは事前に存在する必要があります。作成成功時はlock JSON、検証成功時は現在の完全一致planをJSONで出力します。不一致・欠損・不正入力は非0で終了し、索引・lock・packageを変更しません。

形式はkind=aloe-package-lock、formatVersion=1、完全一致root{name,version}と、依存先を先にした正規DFS順のpackagesです。各項目はname、version、abcSha256、metaSha256、ソート済みの完全一致dependencies{name,version}を持ちます。hashは小文字64桁のSHA256 hexで、パスやURLを含みません。未知・重複・不足フィールド、不正identity/hash、同名packageの重複、循環、欠損・到達不能なグラフ、不正順序は拒否します。現在のローカル索引から固定rootだけを解決し、全identity・依存・内容のhashを比較します。同じバイト内容での移設は許可し、metadataの空白変更もhash不一致とします。推移依存の版範囲・backtracking（[決定0070](#transitive-version-ranges)）、取得とインストールは別件です（決定0071〜0073）。パッケージには署名をしません（決定0078）。APIはCreateLock、CreateRangeLock、WriteLock、ReadLock、VerifyLockです。[決定0046](../decisions/0046-reproducible-local-package-lock.md)を参照してください。

<a id="transitive-version-ranges"></a>

### 推移的な版範囲の解決（決定0070）

```
aloec package-db resolve-ranges --name NAME --version-range RANGE [--max-attempts 10000] [--lock aloe.lock.json] [--package-db INDEX]
aloec package-db update-lock --name NAME --version-range RANGE --out aloe.lock.json [--max-attempts 10000] [--package-db INDEX]
```

ルートの範囲とメタデータの `versionRange` は同じ書き方です。完全一致 `1.2.3`、下限のみ `>=1.2.3`、区間 `>=1.2.3 <2.0.0`（ASCII空白1個、下限を含み上限を含まない）、ワイルドカード `1.x`（= `>=1.0.0 <2.0.0`）と `1.2.x`（= `>=1.2.0 <1.3.0`）です。各部分は決定0031の規則に従います。`^`、`~`、プレリリース・ビルド接尾辞、複数範囲の組み合わせは構文エラーです。

依存関係全体で、同じ名前のパッケージは1つの版だけを選びます。未選択の要求先のうち名前が序数順で最初のものについて、現在のすべての要求を満たす版を新しい順に試し、選んだ版が他の要求と矛盾した場合は直前の選択へ深さ優先で後戻りします。同じ索引からは必ず同じ結果になります。版を1つ試すごとに1回と数え、上限（既定10,000回、`--max-attempts` で変更）を超えると「search limit reached」エラーです。循環依存はエラーです。解決できない場合は、最初に見つかった矛盾を要求の連鎖で表示します（例: `app 1.0.0 → a 1.4.0 requires c >=2.0.0` と `app 1.0.0 → b 0.3.0 requires c >=1.0.0 <2.0.0`）。

結果はformatVersion 3で、requestedName、requestedRange、indexSha256、attempts、lockUsed、root、依存先を先にした正規順のpackagesを持ちます。各packageはname、version、abcPath、metaPath、abcSha256、metaSha256、満たした要求（requiredBy、range。要求元が指定そのものの場合requiredByはnull）、選ばれた依存先を持ちます。時刻は含みません。`--lock` を指定すると、ロックファイルの版だけを候補とし、各版がすべての範囲を満たし、グラフとハッシュが一致することを検証します。不一致はエラーとし、黙って再解決しません。再解決は明示的なコマンド `update-lock` で行い、決定0046の形式のロックファイルを書きます（既存ファイルは原子的に置き換えます）。formatVersion 1（`resolve --version`）、formatVersion 2（`resolve --version-range`）、`lock`、`verify-lock` は完全一致の意味のまま変えません。解決はローカルの索引を読むだけで変更しません。APIはAloePackageVersionRange.Parse、ResolveTransitive、UpdateLockです。[決定0070](../decisions/0070-transitive-version-ranges.md)を参照してください。

<a id="static-folder-repository"></a>

### 静的なフォルダーのパッケージリポジトリ（決定0071）

リポジトリは、`aloe-repo.json` と `<name>/<version>/<name>-<version>.aloepkg` のアーカイブを置くフォルダー（ローカルまたはファイル共有）です。索引はformatVersion 1とpackages配列を持ち、各項目はname、version、file（`/` 区切りの正規の相対パス）、sha256（アーカイブのSHA-256、小文字16進）、dependencies（nameとversionRange。`package.meta.json` の写し）だけを持ちます。版は決定0031、範囲は決定0070に従います。リポジトリのパッケージ名はASCIIの英数字、`_`、`-`、`.` で、`..` を含みません。名前と版の組は一意で、未知・重複・不足のプロパティはエラーです。

`.aloepkg` はZIP形式で、`package.abc`、`package.meta.json`、任意の `README` / `README.md` / `README.txt` のいずれか1つだけを含みます。それ以外の項目はエラーです。日時と属性を固定するため、同じ実行環境では同じ入力から同じアーカイブになります（圧縮後のバイト列は.NETの版により異なる場合があります）。展開後の合計サイズ上限は64 MiBです。第1段階の信頼は「フォルダーを管理する人を信頼する」前提で、アーカイブのSHA-256が索引と一致し、アーカイブ内のメタデータの名前・版・依存関係が索引と一致しなければ使いません。パッケージと索引には署名をしません。信頼は利用者が選んだ取得元の管理者に対するもので、ハッシュは内容の同一性だけを確かめます（決定0078）。複数の取得元は指定順に探して最初に見つかったものを使い、同じ名前・版のSHA-256が取得元によって異なる場合はエラーです。取得元には、同じファイルを同じ構成で置いた `https://` のアドレスも指定できます（[決定0114](../decisions/0114-https-package-sources.md)）。証明書はOSの規則で検証し、転送は `https` のアドレスだけに従います。`https` 以外のアドレスと、利用者名、パスワード、`?`、`#` を含むアドレスはエラーです。公開（`aloec repo add`）はアーカイブをコピーし、同じ名前・版をハッシュの異なるアーカイブで上書きせず、索引を原子的に置き換えます。APIはAloePackageArchive（Create、Pack、Read）とAloePackageRepository（Add、ReadIndex、List、Find、Fetch）です。[決定0071](../decisions/0071-static-folder-package-repository.md)を参照してください。

<a id="package-cache"></a>

### 内容のハッシュで管理するパッケージキャッシュ（決定0072）

取得したアーカイブは、PC全体で1つのキャッシュ `<インストールルート>\data\package-cache\sha256\<sha256>.aloepkg` にSHA-256の名前で保管します。取得元から一時ファイルへハッシュを計算しながらコピーし、リポジトリの索引の値と一致した場合だけハッシュの名前で公開します。一致するファイルがキャッシュにあればコピーせずに再利用します。使うたびにハッシュを再計算し、ファイル名と一致しないファイルは使いません。各取得元の索引を最後に取得した写しも保管し、`--offline` では取得元なしで動作します。その際キャッシュにないパッケージはエラーです。一覧、検証（報告のみ）、全削除、指定したロックファイル・索引から参照されないものの削除は明示的なコマンドで行い、自動削除はしません。packages-dirとpackage-db.jsonへの導入は決定0073で扱います。APIはAloePackageCache（Acquire、Open、List、Verify、Clean、CleanUnused）です。[決定0072](../decisions/0072-content-addressed-package-cache.md)を参照してください。

<a id="project-configuration"></a>

### プロジェクト設定と導入（決定0073）

プロジェクトのルートの `aloe.config.json` のキーは `formatVersion`（1）、`name` と `version`（決定0031の規則）、省略可能な `sources`（決定0071の順序の取得元。フォルダーまたは `https://` のアドレス）、省略可能な `dependencies`（`name` と決定0070の書き方の `versionRange` だけを持つオブジェクト）だけです。不明・重複したキー、不正な値、重複した依存関係、自分自身への依存はエラーです。restoreしたパッケージは `.aloe/packages/<name>/<version>/` と `.aloe/package-db.json` に導入し、プロジェクトのロックファイルは `aloe.lock.json` です。コマンドと失敗時の動作はビルドツール仕様7.4にあります。

<a id="root-range-selection"></a>

### ローカルroot範囲選択（決定0038）

`aloec package-db resolve --name NAME --version-range ">=1.2.0 <2.0.0" [--package-db PATH]` は索引内で範囲に合う最高版を選択します。下限を含み上限を含まない両境界が必須で、下限は上限より小さく、区切りはASCII空白1個のみです。版はASCII数字の3成分で、0以外の先頭ゼロを禁止し、成分の固定整数サイズ制限は設けません。名前は序数で大文字小文字を区別します。他の範囲構文はエラーです。

`--version` と `--version-range` は同時指定できません。完全一致はformatVersion 1を維持します。範囲指定はformatVersion 2でrequestedName、requestedRange、selectedRoot、indexSha256、excludedVersions（指定名の非適合版を序数順）、既存formatVersion 1のplanを返します。選択と依存解決には同じ索引バイトスナップショットを使い、元バイト列をハッシュします。選択版のメタデータを新たに読み、識別子を照合し、推移依存は完全一致のみです。選択版が壊れていても下位版へ切り替えずエラーとし、成功JSONを部分出力しません。候補がない場合もエラーです。制約ソルバー、時刻、外部取得、インストール、索引変更、コード実行、永続lock fileは追加しません。ハッシュはバイトの識別であり発行者の信頼を示しません。
