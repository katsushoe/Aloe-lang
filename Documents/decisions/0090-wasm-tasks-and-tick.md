# 0090 直接WASMの Task と tick()（W13 の 13b）

Status: Accepted
Date: 2026-12-10 JST
Adopted: 2026-12-10 JST, user answers: 1「VMと同じにする」, 2「内部専用の例外で実装」, 3「一致させる」 (all recommended options).
Implementation status: Implemented 2026-12-11 (Aloe2WasmLib/AloeWasmCompiler.Tasks.cs; Test_CompilerLib/WasmTaskTests.cs; EN/JA language spec and VM spec note `wasm-tasks`; evidence `.local/wasm-tasks-13b-20261211/acceptance.json`). Implementation notes: (1) the record header also holds the slot and the type index, and the snapshot of tick() keeps the records themselves, so a Task deleted during tick() is skipped by its state; (2) user catch clauses skip the internal deletion exception, and while a deletion is unwinding they handle an error only if their try began after the deletion started (a global clock stamped at each try), which gives the VM rule that only catches inside the cleanup see new errors; (3) a nested entry of the deleted Task passes the unwinding to its caller, and the outermost entry ends it; (4) Task entries must return void, and a Task method is chosen by the receiver's type name in one generated function per method name and argument kinds.
Parent: 0089（直接WASMの Object・参照・lock）の段階 13b。Related: 0051（Task）、0082（直接WASMの例外）、0088（Task と tick() の今の規則）。
Rubric: W13（13b）。

## 問題

直接WASMでは、Task を使う関数は変換できず（「Direct WASM source compilation does not support Tasks.」）、`tick()` は何もしません。決定0089 は 13b として、Task の生成・開始・停止・削除、Task のメソッドの呼び出し、`tick()` での `run()` の呼び出しと、`run()` の例外による `tick()` の失敗を、VMと同じ結果で直接WASMへ変換すると決めています。

## 調査結果（2026-12-10、develop e2fa775）

- **Task の表現（VM）**: Task は型ごとのプール（128件ずつのチャンク）のスロットに置かれ、識別子（1から増える整数）・状態（Stopped / Running / Deleted）・実行中の入口の数・フィールドを持ちます（`AloeTaskPool`）。削除したスロットは型ごとのスタック（後入れ先出し）に戻り、次の生成で再利用されます。実行中の入口がある間に削除した Task は、入口がすべて終わってからスロットを戻します。
- **`tick()` の順序**: `tick()` の開始時に、生きている Task の一覧と Running の一覧を写し取り、型の宣言順・スロットの番号順に `run()` を1回ずつ呼びます（`AloeTaskScheduler.Tick`）。途中で削除された Task は飛ばし、途中で生成された Task は呼びません。途中で止めた Task も、開始時に Running なら呼びます。このため、出力の順序はスロットの再利用のされ方に左右されます。
- **失敗**: `run()` の例外は `tick()` からそのまま呼び出し元へ伝わり、書いた内容は戻しません（決定0088の5）。コンストラクタが例外で終わると、その Task は削除されます。
- **自分の削除**: Task のメソッドの中で自分を削除すると（`TaskDeleteAndUnwind`）、その入口までのフレームを巻き戻し、途中の `finally` だけを実行し、利用者の catch では捕まりません（決定0051）。巻き戻しの途中の `finally` の例外は、そのまま呼び出し元へ伝わります。
- **値として見えるもの**: Task の値の文字列表現は `task#識別子` です（`AloeValue.ToString`）。直接WASMでも同じ番号を出すには、識別子の採番をVMと同じにする必要があります。
- **直接WASMの今の仕組み**: クラスのオブジェクトは WasmGC の記録（`(array (mut anyref))`、要素0がクラス名）で、例外は決定0082の try_table と1つの tag です。モジュールに例外がなければ例外の層は出力しません。

## 提案（推奨案）

1. **Task は、クラスのオブジェクトと同じ記録で表します。** 要素0に型名、続けて識別子・状態・実行中の入口の数・フィールドを置きます。フィールドの値の表現は 13a と同じです。Task の参照どうしの `==` は参照の一致です。
2. **スロットの割り当てをVMと同じにします。** 型ごとに「スロットの表」と「空きスロットのスタック」をモジュールのグローバル変数に持ち、生成・削除・入口の終了での戻し方をVMと同じ手順にします。識別子も1から同じ順に採番します。これで `tick()` の順序と `task#番号` がVMと一致します。
3. **`tick()` は、生成した内部関数を呼びます。** 開始時に生きている Task と Running の一覧を写し取り、型の宣言順・スロットの番号順に `run()` を呼びます。`run()` の例外は決定0082の規則でそのまま伝え、try を含まないモジュールではtrapです。`GC.require()` / `GC.finish()` は今までどおり何もしません。
4. **Task のメソッドの呼び出しとコンストラクタは、呼んだ場所で実行します**（決定0088の4）。入口の前後で実行中の入口の数を増減します。コンストラクタの例外ではその Task を削除してから例外を伝えます。削除済みの Task の操作は、VMと同じ型名とメッセージの InvalidReferenceException です。
5. **自分の削除は、内部専用の例外で巻き戻します。** 決定0082の tag で特別な型名（利用者の例外型と衝突しない名前）の記録を投げます。`finally` の巻き戻しは今のとおりこれを通し（実行してから投げ直す）、利用者の catch（型を書かない `catch` を含む）は型名を比べて捕まえません。Task の入口の関数がこれを受け取り、正常に戻ります。自分の削除を含むモジュールは、例外の層を出力します。
6. **範囲外。** VMの診断用の `LastFailure`（ホストAPI）と、Task の並列実行・Tick をまたぐ実行（決定0088で後回し）は扱いません。エクスポートの境界はスカラーだけのまま（決定0089の8）です。Task を使わないモジュールの出力は変えません。

## ユーザーの決定

1. **スロットの割り当てをVMと完全に同じにします**（ユーザー決定）。
   - 不採用：生成順の単純な一覧にする。実装は小さくなりますが、削除と生成を繰り返すと `tick()` の順序と `task#番号` がVMと食い違い、受入条件（VMと同じ出力）を満たせません。
2. **自分の削除を内部専用の例外で実装します**（ユーザー決定）。
   - 不採用：自分の削除を直接WASMではコンパイルエラーにする。実装は小さくなりますが、決定0089の 13b の範囲（削除まで）から外れます。
3. **`task#番号` の文字列表現まで一致させます**（ユーザー決定）。

## 受入（実装時）

Task の生成・開始・停止・削除、スロットの再利用のあとの `tick()` の順序、`tick()` の途中での生成・削除・停止、Task のメソッドとコンストラクタの呼び出し、コンストラクタの失敗、`run()` の例外による `tick()` の失敗とその後の `tick()`、自分の削除と `finally`、削除済みの Task の操作、`task#番号` の出力で、VMと直接WASMの出力が同じになること。Task を使わないモジュールの出力が変わらないこと。既存の試験がすべて通ること。
