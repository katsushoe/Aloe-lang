# 0100 直接WASMのクラスのフィールドと object に入れた List・Set・Map

Status: Accepted
Date: 2026-12-20 JST
Adopted: 2026-12-20 JST, ユーザー「1に着手」（評価基準の外の残りの1つ目）.
Spec: 言語仕様と VM 仕様の直接WASMの注記（コレクションの注記と 13c-1 の注記、英日）、ReadMe（英日）。

## 問題

VM では List・Set・Map をクラスのインスタンスのフィールドと `object` に入れられますが、直接WASMではコンパイルエラーでした（2026-12-20、develop 11c08f5 で確認）。フィールドは「Direct WASM cannot store int() in class fields yet.」（11c08f5 でメッセージだけ直したもの）、`object` は「Direct WASM cannot store int() in object yet.」です。struct のフィールドと Task のフィールド、static フィールドには、VM の言語でもコレクションを入れられません。

## 設計

- 直接WASMのコレクションは、要素 0 が VM の実行時の名前（`list:int[]` など）のレコードで、`object` のクラスのオブジェクトや箱と同じ WasmGC の型です。そのため箱に入れずにそのまま格納します。
- クラスのフィールドの読み出し（ObjectFieldGet・ReferenceFieldGet）の第2オペランドは、コレクションのフィールドでは、配列の要素の読み出し（ArrayGet、決定0097 項目5）と同じく、実行時の名前の定数の番号を負の数で示します（CompilerLib/AloeCompiler.WasmObjects.cs の `WasmFieldKindOperand`、Aloe2WasmLib/AloeWasmCompiler.Objects.cs）。VM 向けのコードは 0 のままで、AloeBC の出力は変わりません。
- `object` への格納は、コンパイラの拒否をコレクションには適用しません（CompilerLib/AloeCompiler.cs）。直接WASMの型の検査は、コレクションを `object` として受け取ります（Aloe2WasmLib/AloeWasmCompiler.cs の `RequirePop`）。
- `is`・`as`（`ifnot` を含む）は、List・Set の対象 `array:` と実行時の名前、Map の対象の実行時の名前で、要素 0 の名前を比べます（`CollectionCastTarget`）。
- `print` は、`object` に入ったコレクションを VM の `SourceTypeName` と同じ規則でソースの型（`int()`・`string{}`・`map<string/int>`）として表示します（Aloe2WasmLib/AloeWasmCompiler.TypeNames.cs）。
- `==`・`!=` は、`object` とコレクションを同一性で比べます（Aloe2WasmLib/AloeWasmCompiler.References.cs）。

`object` に配列を入れることは、まだ直接WASMのコンパイルエラーです。

## 検証

Test_CompilerLib/WasmLimitTests.cs の `CollectionsInClassFieldsAndObjectMatchVm` 7件（クラスのフィールドの読み書き・別名・置き換え・delete 後の InvalidReferenceException・継承したメソッド、`object` の List・Set・Map、`object[]`、`object` のフィールド）で VM と直接WASMの出力の一致を確かめます。Test_CompilerLib/WasmCollectionTests.cs の拒否のテストは、`object` に入れた配列に変えました。
