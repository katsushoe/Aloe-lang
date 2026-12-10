# 0089 直接WASMのObject・参照・lock（W13、lockモデルへの移行 段階6）

Status: Accepted
Date: 2026-12-09 JST
Adopted: 2026-12-09 JST, user answers「W13と段階6に着手」「3段階に分ける (推奨)」.
Implementation status: 13a implemented 2026-12-09 (classes, inheritance, virtual / override, interfaces, trait views, constructors, fields, property getters, static fields / properties / methods, `is` / `as`, invalid references and `lock`; Test_CompilerLib/WasmObjectTests.cs; EN/JA language spec and VM spec note `wasm-class-objects`; evidence `.local/wasm-objects-13a-20261209/acceptance.json`). Implementation notes for 13a: (1) instead of one struct type per class (item 2), every object is one WasmGC record type, the `(array (mut anyref))` of exception values (decision 0082), with the class name in element 0 and boxed scalar fields, because AloeBC function metadata has one value kind per slot and no class identity; virtual calls and type tests compare the class name (item 3 otherwise unchanged); (2) `guarded`, `own` and `owners` keep only their compile-time checks (item 6); property setters are still compile errors in direct WASM and wait for a later part. 13b implemented 2026-12-11 under decision 0090. 13c is not started. Each part is committed separately with all tests passing.
Related: 決定0081（直接WASMの文字列・配列）、0082（直接WASMの例外処理）、0083（16の(6)、直接WASMのlock）、0087（tick()での解放）、0088（段階5）. Rubric: W13（Object/reference/GC/async runtime lowering）.

## 問題

直接WASMは、スカラー・文字列・配列・例外・ホスト関数だけを扱います。クラスのオブジェクト、Task、List・Set・Map、Box、struct、decimal を使う関数は変換できず、`lock` は「直接WASMではまだ使えない」というコンパイルエラーです（決定0083の移行の段階6が未着手のため）。

VMのオブジェクトは、フィールドの値が型を実行時に持つ動的な表現で、AloeBC にはクラスごとのフィールドの型がありません。WasmGC の struct 型を作るには、決定0081の文字列・配列と同じく、直接WASM向けのコンパイルで型の情報を足す必要があります。対象の syscall は約60種あり、1回の変更では大きすぎます。

## 決定

1. **3つの段階に分けます。** 段階ごとに判断の詳細・試験・受入記録・commit をそろえます。
   - **13a: クラスのオブジェクトと lock（移行の段階6）。** オブジェクトの生成・フィールド・コンストラクタ・メソッド、`virtual` / `override` と interface・trait の呼び分け、`is` / `as` とキャスト、無効な参照、static のフィールド・property・メソッド、`lock`。
   - **13b: Task と `tick()`。** Task の生成・開始・停止・削除、Task のメソッドの呼び出し（通知）、`tick()` での `run()` の呼び出し（決定0088）と、`run()` から出た例外による `tick()` の失敗。
   - **13c: コレクションと値の型。** List・Set・Map、Box（boxing / unboxing）、struct、decimal、クラスのオブジェクトの配列。
2. **表現は決定0081と同じく WasmGC の参照型です。** 線形メモリは使いません。
   - クラスごとに struct 型を1つ作ります。基底クラスのフィールドを先頭に同じ順で並べ、派生クラスの型は基底クラスの型の subtype にします。
   - フィールドの型は決定0081の対応に従います（int → i64、float → f32、bool・byte・char → i32、enum → i64、string・配列 → その参照）。オブジェクトへの参照は、そのクラスの struct 型への null を許す参照です。
   - クラスのフィールドの型の情報は、決定0081と同じく、直接WASM向けのコンパイルのときだけ AloeBC の型情報に足します。通常のコンパイルの出力は変えません。
3. **呼び出し。** 呼び先が決まっているメソッドは直接呼びます。`virtual` / `override`、interface、trait のメソッドの呼び出しは、VMの InstanceDispatchCall と同じ記述子（クラスと実装の関数の対応）から、実行時のクラスを `ref.test` で調べて呼び先を選びます。
4. **無効な参照は null 参照で表します。** フィールドの読み書き・メソッドの呼び出し・`lock` の対象が null のときは、決定0082の規則で、VMと同じ型名とメッセージの例外（InvalidReferenceException）を投げます。try を含まないモジュールでは、これまでどおりtrapです。キャストの失敗（InvalidCastException）も同じです。
5. **static のフィールドは、クラスごとのグローバル変数です。** 初期化の時点と順序はVMの StaticStateInit と同じにします。
6. **lock（移行の段階6）。** 決定0083の(6)のとおり、コンパイル時の検査（guarded、own など）をそのまま使い、WASMでは別の検査を足しません。直接WASMは1つのスレッドで動くため、lock を待つことはありません。対象が null のときは4の例外を投げ、それ以外は何もしません。lock の対象は文字列・配列を含むすべての参照型で、そこに回数を置く場所がないうえ、1つのスレッドでは再入の回数が実行結果に影響しないためです（決定0083の(6)の「再入の回数だけの実装」を、この理由で回数なしにします）。
7. **メモリの回収は WasmGC に任せます。** VMが `tick()` で行う解放（決定0087）は、WASMでは実行環境のGCが行います。`tick()` の解放と `GC.require()` / `GC.finish()` は、これまでどおり何もしません。
8. **境界は決定0081と同じです。** エクスポートする関数の引数・戻り値はスカラーだけで、オブジェクトはモジュールの内部でだけ使います。
9. **段階ごとに対象外のもの。** 13a では Task（13b）、List・Set・Map・Box・struct・decimal（13c）を使う関数は、これまでどおり変換できないというエラーにします。pipe・filter は W16 で扱います。

## 代替案（不採用）

- 線形メモリに独自のヒープとGCを作る：決定0081で WasmGC を選んでおり、二重の仕組みになるため。
- 1回ですべてを実装する：利用者の回答により、段階に分けます。
- lock の回数をオブジェクトの隠しフィールドに置く：文字列・配列には置けず、1つのスレッドでは結果に影響しないため。

## 受入（実装時）

- 13a: クラス・継承・`virtual` / `override`・interface・trait・static・`is` / `as`・無効な参照・`lock` の試験で、VMと直接WASMの出力が同じになること。オブジェクトを使わないモジュールの出力が変わらないこと。既存の試験がすべて通ること。
- 13b: Task の生成から削除まで、通知、`tick()` の順序と失敗の試験で、VMと直接WASMの出力が同じになること。
- 13c: List・Set・Map・Box・struct・decimal の試験で、VMと直接WASMの出力が同じになること。
