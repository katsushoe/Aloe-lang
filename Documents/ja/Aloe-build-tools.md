# Aloe ビルドツール仕様書（ドラフト、日本語版）

edit-version: 9\
edit-date: 2026-10-21T17:12:00+09:00

Draft • Japanese • CLI / ビルドフロー仕様\
（パッケージフォーマット仕様は別文書）

## Chapters

- [0. 概要と位置づけ](#ch0)
- [1. 基本構造と用語](#ch1)
- [2. グローバルオプション](#ch2)
- [3. `compile` コマンド](#ch3)
- [4. `build` コマンド](#ch4)
- [5. `run` コマンド](#ch5)
- [6. `pack` コマンド](#ch6)
- [7. 依存パッケージ（`restore` / `install`）](#ch7)
- [8. `package-db` サブコマンド](#ch8)
- [9. 静的チェック（`check` / `lint` / `format` / `lsp`）](#ch9)
- [A. 編集ポリシー（生成AI向け）](#appendix)

> この文書は、Aloe 言語および AloeVM を利用したプロジェクトをビルド・実行するための **公式コマンドラインツール `aloe`** の仕様を定義する。\
> パッケージフォーマット（`.abc` / `.meta.json` / `package-db.json`）自体の構造は、別文書「Aloe パッケージ仕様書」で定義され、本書では引用のみ行う。

---

<a id="ch0"></a>

## 0. 概要と位置づけ

### 0.1 目的

- Aloe のソースコードをビルド・実行するための標準 CLI を定義する。
- 複数の IDE / エディタ / CI から共通に利用できるよう、コマンド・引数の意味を安定して提供する。
- パッケージ仕様書で定義される `.meta.json` / `package-db.json` を前提としつつ、それらの生成・更新の責務をビルドツール側に整理する。

### 0.2 スコープ

本仕様書が扱うのは次の範囲である。

- `aloe` コマンドの基本構造とグローバルオプション
- `compile` / `build` / `run` / `pack` のコマンド仕様
- 依存パッケージ取得（`restore` / `install`）の仕様
- `package-db` サブコマンドによる `package-db.json` 操作の仕様
- 静的チェック（`check` / `lint` / `format` / `lsp`）のコマンド枠組み

以下は本仕様書の対象外とする。

- Aloe 言語の構文・型システム・実行意味論
  - → 「Aloe 言語仕様書」を参照。
- AloeVM のバイトコード形式（AloeBC）やオペコード仕様
  - → 「AloeVM 仕様書」を参照。
- `.meta.json` と `package-db.json` の JSON 構造
  - → 「Aloe パッケージ仕様書」を参照。

### 0.3 安定度

本仕様書はドラフトであり、実装経験に応じて変更される可能性がある。\
ただし、すでに広く使われているコマンド名・オプションについては、可能な限り後方互換を保つよう配慮する。

---

<a id="ch1"></a>

## 1. 基本構造と用語

### 1.1 コマンドライン構造

```
aloe [グローバルオプション] <command> [コマンドオプション] [引数...]
```

- `aloe`
  - Aloe 向けの公式ビルドツール兼ランチャー。
- `<command>`
  - 実行するサブコマンド名。例：`compile`, `build`, `run` など。
- グローバルオプション
  - 全コマンド共通で利用できるオプション。
  - コマンド名の前後どちらに置いてもよい（実装依存で順序を制限してもよい）。

### 1.2 想定される基本シナリオ

- 単一ファイルを直接コンパイルする：

  ```
  aloe compile main.aloe -o main.abc
  ```
- プロジェクト定義に従ってビルドする：

  ```
  aloe build
  ```
- ビルドしてから実行する：

  ```
  aloe run src/Main.aloe --args "foo bar"
  ```
- 依存パッケージを取得する：

  ```
  aloe restore
  ```

---

<a id="ch2"></a>

## 2. グローバルオプション

グローバルオプションは、全てのサブコマンドで共通に使用できるオプションである。一部のサブコマンドでは無視される場合もあるが、エラーとはしない。

### 2.1 一覧

- `-h`, `--help`
  - ヘルプを表示して終了する。
  - サブコマンドの後に指定した場合、そのコマンド固有のヘルプを表示してもよい。
- `--version`
  - Aloe CLI 自体のバージョンを表示して終了する。
  - 表示内容は少なくとも `ALOE_VERSION` と整合していることが望ましい。
- `-v`, `--verbose`
  - 詳細なログを標準エラー出力に出す。
  - 複数回指定（例：`-vv`）でより詳細なレベルにするかどうかは実装依存。
- `-q`, `--quiet`
  - 最小限の出力のみにする。
  - `--verbose` と同時に指定された場合の優先順位は実装依存だが、どちらかに統一した挙動をとること。
- `--no-color`
  - カラー出力を無効化する。
- `--package-db <path>`
  - 使用する `package-db.json` のパスを明示的に指定する。
  - 未指定時は、カレントディレクトリやユーザーごとの標準パスなど、実装が定める探索パスに従って自動検出する。
- `--config <path>`
  - プロジェクト設定ファイル（例：`aloe.config.json`）のパス。
  - 未指定時の既定値やファイル形式は将来の仕様追加で定義する。
- `--working-dir <path>`
  - 作業ディレクトリ（ワークスペースルート）を指定する。
  - 省略時はプロセスのカレントディレクトリ。

---

<a id="ch3"></a>

## 3. `compile` コマンド

### 3.1 概要

`compile` は、1 つ以上の Aloe ソースファイルから直接 `.abc` および `.meta.json` を生成するためのコマンドである。\
主に小規模なサンプルや、プロジェクトファイルを用意しない簡易コンパイル用途を想定する。

### 3.2 形式

```
aloe compile [options] <input-files...>
```

### 3.3 オプション

- `-o`, `--out <path>`
  - 出力する `.abc` ファイルのパス。
  - 省略時はパッケージ名から自動決定する（例：`myapp.core.abc`）。
- `--meta-out <path>`
  - 出力する `.meta.json` のパス。
  - 省略時は `.abc` と同じディレクトリに `<package>.meta.json` を出力する。
- `--package-name <name>`
  - パッケージ名（例：`myapp.core`）。
  - `.meta.json` の `package.name` に保存される。
- `--package-version <version>`
  - パッケージのバージョン（例：`0.1.0`）。
  - `.meta.json` の `package.version` に保存される。
- `--configuration <config>`
  - ビルド構成（例：`Debug`, `Release`）。
  - `.meta.json` の `package.build.configuration` に保存される。
- `--output-dir <dir>`
  - `.abc` / `.meta.json` の出力ディレクトリをまとめて指定する。
  - `-o` / `--meta-out` が指定されている場合は、そちらが優先される。
- `-I`, `--import-dir <dir>`
  - 依存パッケージを探索するディレクトリを追加する。複数回指定可能。
  - 各ディレクトリ内の `.abc` / `.meta.json` / `package-db.json` の扱いは実装依存だが、いずれにせよパッケージ仕様書に準拠する必要がある。
- `--no-package-db`
  - `package-db.json` を探索・参照しない。
  - 依存解決は `--import-dir` 等の明示指定のみを用いる。
- `--emit-meta-only`
  - `.abc` を出力せず、`.meta.json` のみを生成する。
- `--emit-abc-only`
  - `.meta.json` を出力せず、`.abc` のみを生成する。
  - ツール連携の観点から、通常は `.meta.json` の出力を推奨する。

---

<a id="ch4"></a>

## 4. `build` コマンド

### 4.1 概要

`build` は、プロジェクト定義・ワークスペース定義に従って Aloe ソースコード一式をビルドするコマンドである。\
複数パッケージの依存関係を解決しながらビルドすることを想定する。

### 4.2 形式

```
aloe build [options] [path/to/project]
```

- `path/to/project` を省略した場合、`--working-dir` またはカレントディレクトリをプロジェクトルートとして扱う。

### 4.3 オプション

- `--configuration <config>`
  - ビルド構成（`Debug` / `Release` 等）。
  - プロジェクト設定ファイルに定義された構成を上書きしてビルドする。
- `--no-deps`
  - 依存パッケージのビルドを行わず、指定されたプロジェクトのみビルドする。
- `--force`
  - インクリメンタルビルドを無視し、常にフルビルドを行う。
- `--out-dir <dir>`
  - ビルド成果物（`.abc` / `.meta.json` 等）の出力ディレクトリをまとめて指定する。
- `--update-package-db`
  - ビルド完了後、対象パッケージの情報を `package-db.json` に自動登録・更新する。
  - `--package-db` が指定されている場合、そのパスのファイルを更新対象とする。

---

<a id="ch5"></a>

## 5. `run` コマンド

### 5.1 概要

`run` は、指定されたソースファイルまたはプロジェクトをビルドし、直後に AloeVM 上で実行するためのコマンドである。\
すでにビルド済みの `.abc` を直接実行する実装も許容される。

### 5.2 形式

```
aloe run [options] <main-file.or.project>
```

### 5.3 オプション

- `--args "<arg1 arg2 ...>"`
  - メイン関数（例：`function main(args: string[]): int`）に渡す引数を空白区切りで指定する。
  - 引数のパースやエスケープ規則は実装のプラットフォーム（シェル）に依存する。
- `--no-build`
  - 再ビルドを行わず、既存のビルド成果物（`.abc` 等）を用いて実行する。
  - ビルド成果物が存在しない場合の挙動（エラーとする等）は実装仕様で定義する。
- `--configuration <config>`
  - 実行前にビルドする場合のビルド構成。（`Debug` / `Release` 等）

---

<a id="ch6"></a>

## 6. `pack` コマンド

### 6.1 概要

`pack` は、ビルド済みの `.abc` / `.meta.json` 等から配布用パッケージ（アーカイブ）を作成するコマンドである。\
パッケージ形式そのもの（`.zip` 等）は本仕様書の範囲外とし、最低限のインターフェースのみを定義する。

### 6.2 形式

```
aloe pack [options] [project-or-meta]
```

### 6.3 オプション

- `--format <fmt>`
  - パッケージ形式。例：`zip`, `dir`。
  - 規定値は `zip` とする。
- `--output <path>`
  - 生成するパッケージファイルのパス。
- `--include-source`
  - ビルド元のソースコードをパッケージに同梱する。
- `--no-meta`
  - `.meta.json` をパッケージに含めない。
  - ツール連携・ IDE サポートの観点から、通常は `.meta.json` を含めることを推奨する。

### 6.4 実装済みのアーカイブとフォルダーのリポジトリ（決定0071）

```
aloec pack --meta pkg.meta.json [--abc pkg.abc] --output pkg.aloepkg [--readme README.md] [--format zip]
aloec repo add --repo <folder> <package.aloepkg>
aloec repo list --source <folder|https-url> [--source <folder|https-url>...] [--name <pattern>]
aloec repo verify --source <folder|https-url> [--source <folder|https-url>...] --name <name> --version <version>
```

- `pack` は `package.abc`、`package.meta.json`、任意の `README` / `README.md` / `README.txt` だけをこの順に含むZIP形式の `.aloepkg` を書く。日時（1980-01-01）と属性を固定し、同じ入力から同じアーカイブを作る。`--abc` の既定値はメタデータのパスの `.meta.json` を `.abc` に替えたもの。`--format` は `zip` のみ対応し、既存の出力ファイルは上書きしない。
- `repo add` はアーカイブを `name/version/name-version.aloepkg` へコピーし、`aloe-repo.json` を原子的に書き直す。名前・版・SHA-256が同じなら何もせず、SHA-256が異なる場合は拒否する。
- `--source` は複数指定でき、指定順に探して最初に見つかったものを使う。同じ名前・版のSHA-256が取得元によって異なる場合はエラー。取得元にはフォルダーのほか、同じファイルを同じ構成で置いた `https://` のアドレスを指定できる（決定0114）。ほかの種類のアドレスと、認証が必要な取得元は使えない。`repo add` の対象はフォルダーだけ。
- `repo verify` はアーカイブを読み、SHA-256と `package.meta.json` が索引と一致することを検証する。キャッシュと導入は決定0072・0073で定める。

---

<a id="ch7"></a>

## 7. 依存パッケージ（`restore` / `install`）

### 7.1 `restore` コマンド

`restore` は、プロジェクト設定で宣言された依存パッケージを一括取得するためのコマンドである。\
具体的な依存宣言の方法（設定ファイル形式など）は今後の仕様で定義する。

#### 7.1.1 形式

```
aloe restore [options] [project]
```

#### 7.1.2 オプション

- `--source <url-or-path>`
  - 取得元のパッケージリポジトリまたはローカルパス。
  - 複数指定できるかどうかは実装に委ねる。
- `--packages-dir <dir>`
  - パッケージのインストール先ディレクトリ。
  - 省略時はユーザー環境毎の既定ディレクトリを利用する。
- `--no-package-db-update`
  - インストール後に `package-db.json` を自動更新しない。
  - この場合、ユーザーもしくは他ツールが別途 `package-db.json` を更新する必要がある。

### 7.2 `install` コマンド

`install` は、特定のパッケージを個別にインストールするためのコマンドである。\
多くの場合、開発者が明示的に追加したいパッケージを指定する用途を想定する。

#### 7.2.1 形式

```
aloe install [options] <package>[@version]
```

#### 7.2.2 オプション

- `--source <url-or-path>`
  - 取得元のパッケージリポジトリまたはローカルパス。
- `--packages-dir <dir>`
  - インストール先ディレクトリ。
- `--global`
  - ユーザー共通のグローバル領域にインストールする。
  - グローバル領域のパスは実装仕様で定義される。

### 7.3 実装済みのパッケージキャッシュ（決定0072）

```
aloec repo fetch --source <folder|https-url> [--source <folder|https-url>...] --name <name> --version <version> [--offline] [--cache <dir>]
aloec cache list [--cache <dir>]
aloec cache verify [--cache <dir>]
aloec cache clean [--cache <dir>]
aloec cache clean --unused [--lock <aloe.lock.json>]... [--package-db <package-db.json>]... [--cache <dir>]
```

- キャッシュはPC全体で1つで、`<インストールルート>\data\package-cache\sha256\<sha256>.aloepkg` に置く（インストールルートは `ALOE_INSTALL_ROOT`、既定 `E:\Aloe`。`--cache` で場所を変更できる）。ファイル名はアーカイブのSHA-256で、同じ中身は1つだけ保管する。
- `repo fetch` は索引のハッシュと同じファイルがキャッシュにあれば再利用する。なければキャッシュと同じフォルダー内の一意な名前の一時ファイルへSHA-256を計算しながらコピーし、索引の値と一致した場合だけハッシュの名前で公開する。不一致・読み取り失敗・中断では一時ファイルを消す。同じパッケージの同時取得も安全。
- キャッシュのファイルは使うたびにハッシュを再計算し、ファイル名と一致しなければ使わない。`cache verify` はそのようなファイルを報告して終了コード1を返す。自動削除はしない。
- `--offline` は取得元を読まず、各取得元の索引を最後に取得した写しとキャッシュのアーカイブだけを使う。キャッシュにない場合はエラー。
- `cache clean` はキャッシュのアーカイブと索引をすべて削除する。`cache clean --unused` は、指定したロックファイル（名前・版・内容のハッシュ）または索引（名前・版）から参照されるものを残し、残りを削除する。プロジェクトはこれらのファイルの指定で表す（決定0073のプロジェクトでは、その `aloe.lock.json` と `.aloe/package-db.json`）。

### 7.4 実装済みのプロジェクトの restore / install / remove / update（決定0073）

```
aloec restore [project] [--source <folder|https-url>]... [--packages-dir <dir>] [--no-package-db-update] [--offline] [--cache <dir>]
aloec install <name>[@<range>] [--project <dir>] [--source <folder|https-url>]... [--global] [restoreのオプション]
aloec remove <name> [--project <dir>] [restoreのオプション]
aloec update [name] [--project <dir>] [restoreのオプション]
```

- プロジェクトは `aloe.config.json`（形式はパッケージ仕様）があるフォルダーです。`--source` を指定すると設定の `sources` の代わりに使います。どちらもない場合はエラーです。
- `restore` は `aloe.lock.json` があればその版を使い（版とハッシュが一致しない場合は `update` が必要）、なければ決定0070で解決してロックファイルを作成します。アーカイブは決定0072のキャッシュ経由で取得し、`.aloe/packages/<name>/<version>/package.abc` と `package.meta.json` に展開し、`--no-package-db-update` がなければ `.aloe/package-db.json` を更新します。ハッシュが一致する導入済みのものは展開し直さず、変更されたものは展開し直します。
- `install` は依存関係を追加（既にあれば範囲を更新）し、関係する部分だけを再解決します。`@範囲` を省略すると、解決した版の `<major>.x` を記録します。`remove` は依存関係を外し、使われなくなったパッケージを削除します。`update` はロックファイルを無視して、指定したパッケージまたは全体を再解決します。
- 展開は一時フォルダーで行い、すべて成功した場合だけ導入先・`package-db.json`・ロックファイル・設定ファイルを切り替えます。失敗した場合は前の状態のまま残ります。
- `aloec build` / `aloec run` はソースファイルから上へ最も近い `aloe.config.json` を探し、ロックファイルと変更のない導入済みパッケージを要求します（別の導入先は `--packages-dir`）。満たさない場合は「run aloec restore」のエラーになります。依存関係のないプロジェクトにはロックファイルは不要です。
- パッケージはバイトコードとメタデータだけで、導入時にパッケージ側の処理は実行しません。`install --global` はツールとその依存関係を `<インストールルート>\data\global-packages` に導入し、プロジェクトの解決には使いません。

---

<a id="ch8"></a>

## 8. `package-db` サブコマンド

### 8.1 概要

`package-db` サブコマンド群は、パッケージ仕様書で定義される `package-db.json` の内容を直接操作するためのユーティリティである。\
ここでは基本的なインターフェースのみを定義し、細かな運用ルールは実装に委ねる。

すべてのサブコマンドは `--package-db <path>` を受け付ける。省略時はカレントディレクトリの `package-db.json` を使用する。更新前にformatVersion 1の索引を検証し、原子的に置き換える。不正JSONまたは未対応の項目がある場合はエラーとし、索引を変更しない。

### 8.2 `list`

```
aloe package-db list [options]
```

- `--name <pattern>`
  - パッケージ名でフィルタする。
  - `*` は0文字以上、`?` は1文字に一致する。序数・大文字小文字区別ありで照合する。
  - パッケージ名、版の序数順で並べ、name・version・abcPath・metaPathの順にタブ区切りで出力する。DBがない場合は空索引として扱う。

### 8.3 `add`

```
aloe package-db add [options]
```

- `--name <name>`
  - パッケージ名。
- `--version <version>`
  - パッケージバージョン。
- `--abc <path>`
  - 対応する `.abc` ファイルへのパス。
- `--meta <path>`
  - 対応する `.meta.json` へのパス。

4つの値はすべて必須。参照ファイルが存在し、拡張子が `.abc` と `.meta.json` であることを確認する。メタデータはformatVersion 1で、package name/versionがオプションと完全一致しなければならない。依存配列は索引へコピーする。同一name/versionは重複登録として拒否する。可能な場合、パスはDBディレクトリ相対のスラッシュ区切りで保存する。既存の各項目にもdependencies配列が必要。更新対象は索引だけで、参照先のパッケージファイルは変更しない。

### 8.4 `remove`

```
aloe package-db remove [options]
```

- `--name <name>`
  - パッケージ名。
- `--version <version>`
  - パッケージバージョン。

name/versionの完全一致が必要。項目の削除はJSON索引だけに反映し、参照先のパッケージファイルは保持する。

### 8.5 版範囲、`resolve-ranges` と `update-lock`

```
aloec package-db resolve-ranges --name <name> --version-range <range> [--max-attempts <n>] [--lock <lock>]
aloec package-db update-lock --name <name> --version-range <range> --out <lock> [--max-attempts <n>]
```

- 範囲の書き方（ルートと `versionRange` で共通）: `1.2.3`、`>=1.2.3`、`>=1.2.3 <2.0.0`（空白1個）、`1.x` = `>=1.0.0 <2.0.0`、`1.2.x` = `>=1.2.0 <1.3.0`。`^`、`~`、プレリリース・ビルド接尾辞、複数範囲の組み合わせはエラー。
- `resolve-ranges` は名前ごとに1つの版を、条件を満たす最新版から順に選び、決定的な深さ優先の後戻り探索を行い、formatVersion 3のJSONを出力する。解決できない場合は矛盾した要求の連鎖を出力する。
- `--max-attempts` は正の整数（既定10,000）。超えた場合は「search limit reached」エラー。
- `--lock` はロックファイルの版だけを使い、範囲・グラフ・ハッシュを検証する。不一致はエラーとし再解決しない。`update-lock` は再解決してロックファイルを作成または置き換える。
- 詳細な規則はパッケージ仕様（決定0070）に記載。

---

<a id="ch9"></a>

## 9. 静的チェック（`check` / `lint` / `format` / `lsp`）

### 9.1 概要

本章では、静的解析や API 互換性チェックのためのコマンド枠組みを定義する。\
具体的な検査内容・警告の種類などの詳細は将来の仕様で追加される。

### 9.2 `check`

```
aloe check [options] [project]
```

- プロジェクト定義と依存パッケージに基づき、解析上のエラーを検査する。
- 戻り値（終了コード）によって、エラーの有無を示す。

### 9.3 `lint`

```
aloe lint [options] [paths...]
```

- 指定されたファイル群に対して構文・スタイル上の問題を検査する。
- 現時点では警告レベル・ルールセットの仕様は未定義とし、将来的に拡張される余地を残す。

### 9.4 API 差分チェック（案）

```
aloe check --api-diff <old-meta> <new-meta>
```

- 2 つの `.meta.json` を比較し、破壊的変更の有無を検査する用途を想定する。
- 判定ルール（何を破壊的とみなすか）は、パッケージ仕様書と共に定義・調整される。

<a id="format"></a>

### 9.5 `format`（決定0110）

```
aloec format <source.aloe|folder>... [--check]
```

- Aloe のソースファイルを整形し、上書きする。フォルダーを指定すると、その下のすべての `.aloe` を整形する。リンクと、名前が `.` で始まるフォルダー（導入済みパッケージが入る `.aloe` など）は対象外とする。
- 字下げを1段4文字の空白にし、字句の間の空白をそろえ、行末の空白を消し、連続する空行を1行にまとめ、ファイルの末尾を改行で終える。書き方を選ぶ設定はない。
- 行をつなげたり分けたりはしない。字句とコメントは変えない。`//` コメントの前の空白は残すので、そろえたコメントはそろったままになる。BOM と改行の種類（LF・CRLF）も残す。
- `--check` はファイルを変えず、整形が必要なファイルを一覧にする。
- かっこの対応が取れない、文字列・文字・ブロックコメントが閉じていない、Aloe にない文字がある、UTF-8 として正しくない、のどれかに当たるファイルは標準エラーに報告し、変えない。残りのファイルの整形は続ける。
- 終了コードは、失敗したファイルがある時と、`--check` で整形が必要なファイルがある時に1、それ以外は0とする。

<a id="lsp"></a>

### 9.6 `lsp`（決定0111～0113）

```
aloec lsp
```

- エディター用の Language Server Protocol サーバーを、標準入出力で動かす。`Editors/VSCode` の VS Code 拡張が起動する。
- 開いているファイルと、その `import` 先のエラーと警告を報告する。保存していなくても、エディターの内容を使う。関数ごとに最初のエラーだけを報告する。宣言、`import`、かっこ、文字列のエラーは、その1件だけを報告する。`main` は求めない。
- 9.5 の規則で、文書全体を整形する。
- 名前の上で、その宣言を表示し（hover）、宣言の場所を返す（definition）。対象は、ソースで宣言した関数、型、メンバー、変数、引数と、`import` や修飾名の最後の名前とする。組み込みの名前と標準ライブラリの名前は対象外とする。
- ファイルの宣言の一覧（documentSymbol）を、型とメンバーの階層で返す。エラーのあるファイルでも返す。
- カーソルの位置に書ける名前を返す（completion）。`.` の後では、その式の型のメンバーのうち、そこから使えるものを返す。それ以外では、有効な変数、ファイルで見える宣言、組み込みの名前、予約語を、場所に合わせて返す。新しい名前を付ける所、コメント、文字列、`import` と `namespace` の行では返さない。同じ関数の前の部分や、宣言にエラーがある間は、メンバーと変数を返せないことがある。
- `initializationOptions` に `sourceRoot`（フォルダー）と `packageRoots`（フォルダーの一覧）を指定できる。意味は `--source-root`、`--package-root` と同じとする。`sourceRoot` がなければ、ファイルのフォルダーから名前空間の分のフォルダーを除いたものを、そのファイルのソースルートとする。
- 位置は UTF-16 で数える。文書は全体を同期する。

---

<a id="appendix"></a>

## Appendix: 生成AI向け編集ポリシー（この仕様書専用）

> この節は Aloe ビルドツール仕様書を生成 AI で編集する際の内規であり、仕様本文の一部ではない。

> - この文書は「Aloe ビルドツール仕様書」の正本として扱う。
> - 将来英語版を作成する場合も、章構成と意味は日本語版と一致させる。
> - `edit-version` はこの仕様書専用のカウンタであり、Aloe 言語仕様書・AloeVM 仕様書・ Aloe パッケージ仕様書とは別管理とする。
> - 仕様本文（コマンド・オプション・例など）の意味が変わる修正を行った場合のみ、 `edit-version` を +1 する。
> - ユーザーが直前に提示した最新版 HTML を常に正本とし、それに対する最小限の差分だけを適用する。
> - パッケージフォーマット（`.meta.json` / `package-db.json`）の JSON 構造は、必ず「Aloe パッケージ仕様書」側で定義し、本書に二重定義しない。
> - ターゲット切り替え（`--target` 等）に関するオプションは、現時点では本仕様書に追加しない。追加する場合はユーザーと合意した上で改版する。
