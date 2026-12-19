# 0099 取り込んだ無効な参照を使うと InvalidReferenceException

Status: Accepted
Date: 2026-12-19 JST
Adopted: 2026-12-19 JST, ユーザーの回答「VMを直す (推奨)」（AskUserQuestion、ユーザー「例外の型を決める」）.
Spec: 言語仕様の関数型・ラムダの注記（英日）。

## 問題

ラムダが無効な参照（delete 済みの class オブジェクトや List など）を取り込み、そのあと使うと、VM は内部のエラー `InvalidOperationException: Field 1 of object 2 is uninitialized.` を出していました（2026-12-19、develop 8fdb797 で確認）。関数の値を呼ぶとき、取り込んだ値のフィールドを読む処理が、null のフィールドを未初期化として拒んでいたためです。直接WASMと、取り込まずに直接読んだ VM は `InvalidReferenceException: Reference variable is invalid or does not identify a live heap object.` です。

取り込んだ後に元の変数を delete した場合は、VM も直接WASMも取り込んだ別名が有効なままで、問題はありません。

## ユーザーの決定

VM を直し、直接WASMと、取り込まずに直接読んだ場合に揃えます。取り込む時点ではエラーにせず、使った時に失敗するのは今までどおりです。

## 設計

- VM の関数の値の呼び出し（RuntimeLib/AloeVM.cs の CallFunctionValue）は、取り込んだ値のフィールドを null のまま引数に渡します（RuntimeLib/AloeHeap.cs の GetField に allowUninitialized を足す）。取り込んだ値のフィールドは関数の値を作るときにすべて書くので、null は無効な参照だけです。
- ラムダの中で使うと、直接読んだ場合と同じ InvalidReferenceException と文字になります。
- 直接WASM、AloeBC、コンパイラの出力は変わりません。

## 検証

Test_CompilerLib/WasmLimitTests.cs の `CapturedInvalidReferenceFailsLikeADirectRead`（class と List、VM と直接WASMの出力の一致）。
