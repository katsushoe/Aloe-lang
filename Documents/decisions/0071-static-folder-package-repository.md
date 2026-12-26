# 0071 Static folder package repository

Status: Accepted (option A)
Date: 2026-11-23 JST
Adopted: 2026-11-23 JST, user response「A」
Implementation status: Implemented 2026-12-03 (AloePackageArchive, AloePackageRepository, `aloec pack`, `aloec repo add|list|verify`, PackageRepositoryTests, EN/JA package spec and build tools 6.4). Product acceptance: `.local/package-repository-20261203/acceptance.json`.
Superseded in part: HTTPS sources are supported since decision 0114 (item 1 of this decision rejected them).
Rubric: P08 (External registry protocol and metadata retrieval). Publisher trust/signatures (P11): no signatures, decided by 0078.

## 問題

ビルドツール仕様は `aloe restore` / `aloe install` の `--source <url-or-path>` と `aloe pack` を定義していますが、取得元に何がどの形式で置かれるか、`pack` のアーカイブの形式、信頼の扱い、複数の取得元の優先順位は未定義でした。

## 決定

1. リポジトリは静的なファイル置き場です。第1段階ではフォルダー（ローカル・ファイル共有）だけに対応します。`--source` にURLを指定した場合は「未対応」のエラーです。
2. リポジトリの構成

   ```
   <repo>/
     aloe-repo.json
     <name>/<version>/<name>-<version>.aloepkg
   ```

   - `aloe-repo.json`（索引）: `formatVersion: 1` と、各パッケージの `name`、`version`、`file`（リポジトリからの相対パス、区切りは `/`）、`sha256`（アーカイブのSHA-256、小文字16進）、`dependencies`（名前と `versionRange`。`.meta.json` の写し）の配列。名前と版の組は一意です。
   - 版の書き方は決定0031の3つの数字、範囲の書き方は決定0070に従います。
3. アーカイブ（`.aloepkg`）は `aloe pack` の出力で、ZIP形式の中に `package.abc` と `package.meta.json` を含みます（任意で `README` 等の文書）。ZIPの付加情報（日時・権限）は決定0057と同じく固定し、同じ入力から同じアーカイブを作ります。展開後の合計サイズ上限は既定64 MiBです。
4. 信頼（第1段階）: フォルダーを管理する人を信頼する前提とします。取得したアーカイブのSHA-256を索引の値と照合し、一致しなければエラーにして使いません（改ざん・破損の検出）。アーカイブ内の `package.meta.json` の名前・版・依存関係が索引と一致することも検証します。署名はしません（決定0078）。
5. 複数の取得元: `--source` を複数指定した場合は指定順に探し、最初に見つかったものを使います。同じ名前・版が複数の取得元にあり、SHA-256が異なる場合はエラーです（取り違えの防止）。
6. 公開: `aloe repo add --repo <folder> <package.aloepkg>` が、アーカイブを所定の場所へコピーし、索引を作り直します。既存の同じ名前・版をハッシュの異なるアーカイブで上書きすることは拒否します（同じハッシュなら何もしません）。アップロード、認証、検索APIは設けません。
7. 索引の書き換えは、一時ファイルに完全に書いてから置き換える方式とし、書き込み途中の索引を他の利用者が読まないようにします。
8. 取得したものの検証済みの保存（キャッシュ）と、`packages-dir`・`package-db.json` への反映はP09・P10で決めます。

## 将来のHTTPS対応（本決定の範囲外）

同じ構成をHTTPSの静的な配信に置けるようにします。信頼の方針は決定0078（署名はせず、取得元を信頼してハッシュで照合する）を引き継ぎます。

## 受入テスト（実装時）

索引とアーカイブの形式、`pack` の決定性、`repo add` による登録・同一ハッシュの再登録・異なるハッシュの上書き拒否、索引の置き換えの安全性、SHA-256不一致と `package.meta.json` 不一致のエラー、複数の取得元の順序とハッシュ不一致のエラー、URL指定の未対応エラー、展開サイズ上限。両TFM全テスト、Release、英日のパッケージ仕様とビルドツール仕様の追記。

## 実装上の確定事項（2026-12-03）

- コマンドは `aloec pack --meta <file.meta.json> [--abc <file.abc>] --output <file.aloepkg> [--readme <README>] [--format zip]`、`aloec repo add --repo <folder> <package.aloepkg>`、`aloec repo list --source <folder>...`、`aloec repo verify --source <folder>... --name <name> --version <version>` です。`pack` の `--format` は `zip` のみで、既存の出力ファイルは上書きしません。
- アーカイブの項目は `package.abc`、`package.meta.json`、任意の `README` / `README.md` / `README.txt` のいずれか1つだけです。それ以外の項目・重複・どちらかの欠落はエラーです。日時は1980-01-01、属性は0に固定します。圧縮後のバイト列は同じ.NETの実行環境で同じになります（.NETの版をまたいだ一致は保証しません。決定0057と同じ）。
- 索引の `file` は正規の相対パス `<name>/<version>/<name>-<version>.aloepkg` に限ります（`..` 等によるリポジトリ外の参照を防ぐため）。リポジトリで扱うパッケージ名はASCIIの英数字、`_`、`-`、`.` で、`..` を含まないものに限ります。
- 複数の取得元のハッシュ不一致を検出するため、見つかった後も残りの取得元の索引を読みます。
- `repo add` は、索引に未登録でも同じ場所に内容の異なるファイルが既にあれば拒否します。
