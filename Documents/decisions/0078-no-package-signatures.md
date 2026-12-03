# 0078 No package signatures: trust is the source administrator's

Status: Accepted
Date: 2026-12-03 JST
Adopted: 2026-12-03 JST, user response「署名はしない」
Implementation status: No new implementation. The trust model is the one implemented by decisions 0071-0073; this decision closes the open signature question and updates the specifications. Acceptance: `.local/package-trust-20261203/acceptance.json`.
Rubric: P11 (Publisher trust/signature policy and validation). Supersedes the "later HTTPS decision" deferral in 0071 item 4 and its future section.

## 問題

決定0071は、署名と公開者の信頼の方針を後のHTTPS対応の決定へ先送りしていました。そのため P11（公開者の信頼・署名の方針と検証）が未決のまま残っていました。

## 決定

1. パッケージ・索引・アーカイブに署名はしません。鍵の生成・配布・失効の仕組みも設けません。
2. 信頼の単位は取得元です。利用者が `aloe.config.json` の `sources` またはコマンドの `--source` に指定した取得元（フォルダー）を管理する人を信頼します。どの取得元を使うかの判断が、そのまま公開者を信頼する判断です。
3. 検証は決定0071〜0073の内容のとおりです。
   - アーカイブのSHA-256が索引の値と一致し、アーカイブ内の `package.meta.json` の名前・版・依存関係が索引と一致しなければ使いません。
   - 複数の取得元で同じ名前・版のSHA-256が異なる場合はエラーです。
   - キャッシュは使うたびにハッシュを再計算し、名前と内容が一致しないファイルは使いません。
   - `aloe.lock.json` が記録した内容のハッシュと一致しない場合、restore はエラーにし（`update` が必要）、build / run は「run aloec restore」のエラーにします。
   - 導入時にパッケージ側の処理は実行しません（バイトコードとメタデータだけ）。
4. ハッシュは内容の同一性を確かめるもので、公開者が誰かを証明するものではありません。仕様書にもそのように明記します。
5. 将来HTTPSの取得元を追加する場合も、この方針（取得元を信頼し、ハッシュで照合する）を引き継ぎます。署名を導入する場合は、新しい決定が必要です。

## 受入

新しい実装はありません。検証の動作は PackageRepositoryTests（SHA-256・メタデータの不一致、取得元ごとのハッシュの食い違い）、PackageCacheTests、ProjectPackageTests（ロックの不一致、改ざんの検出）で確認済みです。両TFM全テスト、Release、英日のパッケージ仕様の更新。
