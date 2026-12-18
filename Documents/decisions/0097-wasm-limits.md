# 0097 直接WASMの制限を減らす

Status: Accepted
Date: 2026-12-18 JST
Adopted: 2026-12-18 JST, user「直接WASMの制限を減らす作業を始めて」（範囲と順番は下の設計のとおり Claude Code が決め、実行時の機能（入力など）はホストとの取り決めが要るため別に決める）.
Related: 0089（直接WASMの Object・参照、13a〜13c）、0091（13c）、0093（pipe と filter、shuffle・AES・zip/tar は対象外）、0096
Spec: 言語仕様 scalar-class-property-setters・interface-property-contracts・wasm-class-objects ほか（英日）。

## 問題

決定0089〜0096 の後も、直接WASMでは VM で動くコードの一部がコンパイルエラーになります（2026-12-18、develop 98fa54f で確認）。

## 範囲と順番（Claude Code、2026-12-18）

1. プロパティの set（クラスと interface）。
2. `main` の呼び出し、`ifnot` を使うキャストの代替。
3. 配列・オブジェクト・例外の `print`（VM と同じ文字）。
4. List・Set・Map をラムダが取り込むこと、関数型の引数と戻り値に使うこと。
5. struct・decimal を `object` に入れること、スカラー・文字列・参照以外を要素にした配列。
6. `print`・`log`・`exit` 以外の実行時の機能（入力など）。ホストとの取り決め（import）が要るので、着手前にユーザーに確認する。

対象外: shuffle・AES・zip/tar（決定0093）。

各項目は VM と直接WASMで同じ出力になることをテストで確かめ、項目ごとにコミットの承認を得ます。

## 実装の状況

1. 2026-12-18 実装: クラスのプロパティの set（CompilerLib/AloeCompiler.PropertySetters.cs の拒否を削除。set は通常の関数呼び出し）と interface のプロパティの set（Aloe2WasmLib/AloeWasmCompiler.Objects.cs の拒否を削除。get と同じ振り分けの補助関数）。テスト Test_CompilerLib/WasmLimitTests.cs。
2. （一部）2026-12-18 実装: `ifnot` を使うキャストの代替と、スカラーの同じ型以外へのキャスト（CompilerLib/AloeCompiler.Casts.cs の拒否を削除し、VM と同じ PrimitiveCast・PrimitiveTryCast を出す。型の合わないスカラーの PrimitiveTryCast は失敗として既定値と false を積み、`ifnot` の代替が動く。Aloe2WasmLib/AloeWasmCompiler.Boxes.cs）。テスト WasmLimitTests の5件。`main` の呼び出しは、VM の言語でも書けない（`main()` は「Expected a literal, local variable, or parenthesized expression.」のコンパイルエラー）ため、直接WASMの制限ではありません。CompilerLib/AloeCompiler.cs の直接WASM向けの検査は到達しない防御として残します（2026-12-18 確認）。
