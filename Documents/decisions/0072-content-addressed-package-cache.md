# 0072 Verified acquisition into a content-addressed package cache

Status: Accepted (option A)
Date: 2026-11-23 JST
Adopted: 2026-11-23 JST, user response「A」
Implementation status: Implemented 2026-12-03 (AloePackageCache, `aloec repo fetch`, `aloec cache list|verify|clean`, PackageCacheTests, EN/JA package spec and build tools 7.3). Product acceptance: `.local/package-cache-20261203/acceptance.json`.
Rubric: P09 (Verified acquisition and content cache).

## 問題

決定0071でフォルダーのリポジトリと、索引によるSHA-256・メタデータの照合を決めましたが、取得の手順、手元での保管（キャッシュ）、途中失敗・同時実行・オフラインの扱いは未定義でした。

## 決定

1. キャッシュはPC（インストールルート）全体で1つです。保管場所は `<インストールルート>\data\package-cache\sha256\<sha256>.aloepkg` です（インストールルートは既存の `ALOE_INSTALL_ROOT`、既定 `E:\Aloe`）。ファイル名は中身のSHA-256（小文字16進）で、同じ中身は1つだけ保管されます。
2. 取得の手順
   - 索引で選んだアーカイブ（決定0070で解決した名前・版）について、まずキャッシュに同じハッシュのファイルがあるか確認します。
   - なければ、取得元からキャッシュと同じフォルダー内の一時ファイルへコピーしながらSHA-256を計算します。
   - 索引の値と一致した場合だけ、一時ファイルを正式な名前へ一括で置き換えます（同じ名前が既にあれば一時ファイルを消します）。不一致・読み取り失敗・中断の場合は一時ファイルを消し、エラーにします。正式な名前のファイルが壊れた状態で現れることはありません。
3. 使用時の再検証: キャッシュのファイルを使うたびにSHA-256を再計算し、ファイル名と一致しない場合はそのファイルを使わずにエラーにします（手元での破損・改ざんの検出）。`aloe cache verify` で全ファイルを検査し、不一致のものを報告します（自動削除はしません）。
4. 同時実行: 置き換えが一括で行われ、同じ中身は同じ名前になるため、複数のビルドが同時に同じパッケージを取得しても安全です。一時ファイル名には一意な名前を使います。
5. オフライン: `--offline` を付けると、取得元へアクセスせずキャッシュだけを使います。必要なパッケージがキャッシュにない場合はエラーです。索引（`aloe-repo.json`）も、最後に取得したものをキャッシュに保存して使います。
6. 掃除: `aloe cache list` で一覧、`aloe cache clean` で全削除、`aloe cache clean --unused` で、ロックファイル・`package-db.json` から参照されていないものの削除ができます（参照の判定対象は指定したプロジェクト）。自動削除は行いません。
7. キャッシュは取得の高速化と取得元の切断時の継続のためのもので、導入先（`packages-dir`）と `package-db.json` への反映はP10で決めます。

## 受入テスト（実装時）

初回取得とキャッシュの再利用、コピー中のハッシュ計算と不一致時の一時ファイル削除、中断の模擬、使用時の再検証とファイル名不一致のエラー、cache verify、同時取得、`--offline` の成功とキャッシュ不足のエラー、索引のキャッシュ、cache list / clean / clean --unused。両TFM全テスト、Release、英日のビルドツール仕様の追記。

## 実装上の確定事項（2026-12-03）

- 取得は `aloec repo fetch --source <folder>... --name <name> --version <version> [--offline] [--cache <dir>]`、掃除・検査は `aloec cache list|verify|clean [--cache <dir>]` です。`--cache` はキャッシュの場所を変える指定です（既定は `<インストールルート>\data\package-cache`）。
- 取得元の索引の写しは `<キャッシュ>\indexes\<取得元フォルダーの完全パスのSHA-256>.aloe-repo.json` に、取得元の索引を読むたびに保存します。`--offline` では写しのない取得元は無視し、どの写しにもない場合はエラーです。
- オンラインの取得でも、キャッシュの再利用の判断には取得元の索引を読みます（索引のハッシュと同じファイルがあれば再利用）。取得元に接続できない場合は `--offline` を使います。
- `cache verify` は不一致があれば終了コード1を返します。
- `cache clean --unused` の「指定したプロジェクト」は、決定0073のプロジェクトファイルができるまで、`--lock` と `--package-db` で指定したファイルで表します。ロックファイルとはアーカイブ内の `package.abc` / `package.meta.json` のハッシュと名前・版で、索引とは名前・版で照合します。読めない（壊れた）アーカイブは削除せず、`cache verify` の対象として残します。
- 取得済みのアーカイブのメタデータが索引と一致しない場合はエラーにします（アーカイブ自体はハッシュが正しいためキャッシュに残ります）。
- 同時実行時、Windowsは置き換え中・読み取り中のファイルへの置き換えを一時的に拒否するため、索引の写しの保存とキャッシュのファイルの読み取りは短い間隔で再試行します（同じ内容の写しが既にあれば書き込みません）。
