# 0104 直接WASMの object に入れた配列と、公開する関数の境界の文字列・配列・decimal

Status: Accepted
Date: 2026-12-22 JST
Adopted: 2026-12-22 JST, ユーザー「1に着手」（評価基準の外の残りの1つ目）。境界の範囲はユーザーの回答「3種類とも対応」（文字列・配列・decimal）。
Spec: 言語仕様と VM 仕様の直接WASMの注記（13c-1 の注記、文字列と配列の注記、decimal の注記、新しい境界の注記、英日）、VM 仕様の `Syscall ArrayToObject`（英日）、ReadMe（英日）。

## 問題

決定0100の後も、直接WASMには2つの制限が残っていました（2026-12-22、develop 89d6a26 で確認）。

- 配列を `object` に入れると「Direct WASM cannot store int[] in object yet.」というコンパイルエラーでした。VM では配列もヒープの参照で、`object` に入れられます。
- 引数か戻り値に文字列・配列・decimal を持つ関数はエクスポートされず、ホストから呼べませんでした（決定0081 の「境界」、決定0091 13c-3）。

## 設計

### object に入れた配列

- 直接WASMの `object` はレコード（`(array (mut anyref))`）で、配列は種類ごとの別の WasmGC の型です。`int[]` と列挙型の配列、`bool[]`・`byte[]`・`char[]`、クラスの配列と `object[]` は同じ WasmGC の型なので、型名を配列から取り出せません。そこで、配列を `object` に入れる所で、要素 0 が `array:` と配列の実行時の名前（`array:int[]`、`array:class:Point|Circle[]` など）、要素 1 が配列のレコードで包みます。
- コンパイラは、直接WASM向けのときだけ、配列を `object` に入れる所（代入・引数・戻り値・`object[]` の要素・フィールドなど、`RequireAssignable` を通る所）で `PushConst 名前; Syscall ArrayToObject` を出します（新しい syscall 91、CommonLib/Constants/EnumSyscall.cs、CompilerLib/AloeCompiler.cs）。VM はこの名前を捨てて参照をそのまま使います。VM 向けのコードには出さないので、VM の AloeBC と命令数は変わりません。
- `is`・`as`・`ifnot` の対象 `array:` と実行時の名前は、VM と同じく名前の完全な一致で判定し、成功したら要素 1 の配列を取り出します（Aloe2WasmLib/AloeWasmCompiler.Objects.cs の `TryEmitObjectCast`）。`is` の結果を入れる一時変数は、直接WASM向けでは対象の配列の型にします（CompilerLib/AloeCompiler.InterfaceTypes.cs）。`ifnot` の代わりの値は、すでに対象の型の配列なのでそのまま使います。
- `print` は VM の `SourceTypeName` と同じ規則で型名（`int[]`・`Point[]`・`Color[]`・`int[][]`）を表示します（Aloe2WasmLib/AloeWasmCompiler.TypeNames.cs）。
- `==`・`!=` は、`object` が関わるとき、包んだレコードを中の配列に置き換えて同一性で比べます（`EmitArrayOfBox`、Aloe2WasmLib/AloeWasmCompiler.References.cs と Collections.cs）。同じ配列を2回 `object` に入れても等しく、VM と同じです。名前が `array:` で始まるのは包んだ配列だけです（クラス・箱・コレクションの名前は `:` の位置か文字が違います）。
- 包むヘルパーと比べるヘルパーは、配列を `object` に入れるモジュールだけが持ちます。

### 公開する関数の境界

- 引数と戻り値が、スカラー・文字列・decimal・int（列挙型も）・float・bool・byte・char・文字列の配列だけの関数をエクスポートします（Aloe2WasmLib/AloeWasmCompiler.Boundary.cs の `IsExportable`）。WasmGC の参照型のまま渡し、ホストは中身の見えない値として持ちます。他の参照（オブジェクト・struct・Task・コレクション・decimal や struct や配列の配列）は、ホストが作る手段がないので、これまでどおりエクスポートしません。`_start` もスカラーだけのままです。
- ホストが値を作って読むエクスポートを、関数の型が使う種類のものだけ加えます。文字列は決定0086 の4つ、配列は `aloe_array_length` と種類ごとの `aloe_K_array_new`・`_get`・`_set`、decimal は `decimal.GetBits` の形の `aloe_decimal_new(lo, mid, hi, flags)` と `aloe_decimal_bits(decimal, part)` です。
- 値の範囲は Aloe のコードと同じに保ちます。新しい配列は 0（文字列の配列は空の文字列で、null を含みません）、`set` は bool を 0/1、byte を下位8ビット、char を下位16ビットにします。decimal の flags は .NET の `new decimal(int[])` と同じく、スケール 28 以下で他のビットが立っていないものだけを受け付けます。
- 参照の引数を持つ関数は、例外を使わないモジュールでも包み関数を通し、null の引数で trap します（`ExportWrappers`・`EmitExportWrapper`）。範囲外の添字と 0〜3 以外の部分も trap です。

## 検証

- Test_CompilerLib/WasmLimitTests.cs の `ArraysInObjectMatchVm` 6件（int の配列の別名と同一性、スカラーの配列の型名と `is`、decimal・入れ子・クラス・列挙型・`object[]` の配列、`object` の引数と戻り値、`as`・`ifnot`・失敗のメッセージ、フィールドと List）で、VM と直接WASMの出力の一致を確かめます。
- Test_CompilerLib/WasmBoundaryTests.cs の4件で、node から文字列・各種の配列・decimal を作って関数を呼び、結果と、VM で同じ値を表示した出力との一致、範囲の調整、trap を確かめます。他の参照を持つ関数がエクスポートされないことも確かめます。
- Test_CompilerLib/WasmStringArrayTests.cs のエクスポートの一覧のテストは、文字列と配列の関数と、その種類のアクセサーを含む一覧に変えました。Test_CompilerLib/WasmCollectionTests.cs の `object` に入れた配列の拒否のテストは削除しました。
