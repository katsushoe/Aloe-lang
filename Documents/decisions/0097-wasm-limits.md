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
3. 2026-12-18 実装: 配列・オブジェクト・例外などの `print`。VM は `object#番号`（ヒープの通し番号）と `<Struct>` を表示していて、番号は無関係な割り当てで変わり、直接WASMには番号がないため、ユーザー決定「型名の表示に変える」により VM と直接WASMの両方を型名の表示に変えました。静的な型名（配列・List・Set・Map・pipe・関数の値・struct）、オブジェクト自身のクラス名（class・interface・object）、箱の中の値の型名、例外の TypeName、無効な参照は `null` です。新しい syscall `TypeNameText`（90、CommonLib/Constants/EnumSyscall.cs、RuntimeLib/AloeVm.TypeNames.cs、Aloe2WasmLib/AloeWasmCompiler.TypeNames.cs）を、コンパイラが `Print` の前に出します（CompilerLib/AloeCompiler.Print.cs）。Task の表示（`task#番号`）と `AloeValue.ToString` は変えていません。テスト WasmLimitTests の `WasmLimit_Print*` 8件。
4. 2026-12-19 実装: ラムダによる List・Set・Map の取り込みと、それらを引数・戻り値に持つ関数型の呼び出し。関数の値の呼び出しの型の表記に、コレクションの実行時の名前（`list:int[]` など）を書けるようにし（CompilerLib/AloeCompiler.FunctionValues.cs の `WasmKindName`、Aloe2WasmLib/AloeWasmCompiler.FunctionValues.cs の `SignatureKind`）、取り込んだコレクションは関数の値のフィールドにそのまま参照で入れます（別名は VM と同じく共有）。取り込みの `ObjectFieldSet` は第2オペランドを 1 にして、クラスのフィールドへの代入と区別します。クラスのフィールドに置くコレクションと入れ子のコレクションは、直接WASMでは従来どおり使えません。AloeBC の出力は変わりません。テスト WasmLimitTests の `CollectionsWorkWithFunctionValues` 8件と `CollectionResultUsedDirectlyMatchesVm`。
5. 2026-12-19 実装: decimal を `object` に入れることと、要素が decimal・struct・例外・配列・List の配列・List・Set・Map。新しい型の種類 `ReferenceArray`（30、CommonLib/Constants/EnumValueKind.cs、WasmGC の型はオブジェクトの配列と同じ `(array (mut anyref))`）を使い、要素の型は直接WASM向けの `ArrayGet` の第2オペランドで表します（VM 向けのコードは 0 のままで、AloeBC の出力は変わりません。CompilerLib/AloeCompiler.WasmObjects.cs、Aloe2WasmLib/AloeWasmCompiler.ReferenceArrays.cs）。入れ子の配列・List の要素は、VM と同じく有効な参照でなければなりません。struct を `object` に入れることは VM の言語でもできない（「Type mismatch: expected Object, found Struct.」）ため、直接WASMの制限ではありません（2026-12-19 確認）。テスト WasmLimitTests の `ReferenceElementsMatchVm` 12件。別のセッションの未コミットの実装を引き継ぎ、配列の配列から読んだ `object[]`・クラスの配列で補助関数が作られない誤りを直しました（Aloe2WasmLib/AloeWasmCompiler.Boxes.cs の `UsesObjectArrays`）。
