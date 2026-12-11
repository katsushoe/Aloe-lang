# 0082 Direct WASM exception handling

Status: Accepted
Date: 2026-12-05 JST
Adopted: 2026-12-05 JST, user response「採用して実装」.
Implementation status: Implemented 2026-12-05 (try_table, throw/rethrow, user exception types, ExceptionInfo, finally, VM-identical runtime failure types and messages, uncaught exceptions trap in exported functions). VM/direct WASM parity tests: `WasmExceptionTests.cs` (18 cases).
Rubric: W15 (Exception parity).

## 問題

直接WASMは try / catch / finally / throw を受け付けず、実行時の失敗（0での除算、範囲外の添字など）をすべてtrapにします。WASMの `catch_all` はtrapを捕まえないため、今の失敗の出し方のままでは、VMと同じ例外処理を作れません。

## 提案

1. **命令: 標準の例外処理命令（`try_table` / `throw` / `throw_ref`）を使います。**
   - 必要な環境は Chrome 137 以降、Firefox 131 以降、Safari 18.4 以降です（公開資料による）。Node.js は v26.13.1 で動作を確認しました。Node.js 25 以降で動く見込みですが、25 は未確認です。
   - 例外処理を使わないモジュールは、これまでと同じ出力にし、必要な環境も変えません。
2. **範囲: VMの同期の例外処理すべてを対象にします。**
   - try / catch / finally / rethrow、`throw`、ユーザー定義の例外型、`catch (e: T)` の変数。
   - 例外の値と ExceptionInfo は WasmGC の参照で表します。このために必要な例外型の情報は、直接WASM向けのコンパイルだけでAloeBCに付けます。例外ではない通常の struct は W13 で扱います。
3. **実行時の失敗**: try を含むモジュールでは、trapの代わりに、VMと同じ型名とメッセージを持つ例外を投げます。`to_byte(300)` のように値を埋め込むVMのメッセージは、値を含まない文にそろえます（VM側の変更）。
4. **捕まえられなかった例外**: エクスポートする関数の境界でtrapに戻します。ホストから見た動作は変わりません。
5. **対象外**: async の例外処理（W13）、ホストの関数が投げた例外の捕捉（W14）。

## 代替案

- **命令を旧方式（`try` / `catch`）にする**: 古い環境でも動きますが、標準に入らず非推奨のため（Firefox 140 以降は警告を出すとの報告があります）。
- **最初は try / catch / finally / rethrow と実行時の失敗だけにする**: 作業量は減りますが、throw とユーザー定義の例外が残り、W15 が完了しないため。

## 受入（実装時）

- VMと直接WASM（Node）で、捕まえる catch、型名、メッセージ、finally の実行順、return・break・continue との組み合わせ、入れ子、関数をまたぐ例外が同じ結果になること。
- 捕まえられなかった例外がtrapになること。例外処理を使わないモジュールの出力が変わらないこと。
- 英日の言語仕様・VM仕様の直接WASMの注記。
