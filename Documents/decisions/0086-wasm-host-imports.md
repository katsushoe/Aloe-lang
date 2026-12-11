# 0086 Direct WASM host imports

Status: Accepted
Date: 2026-12-07 JST
Adopted: 2026-12-07 JST, user answers「既存機能だけ (推奨)」「aloe_extern ＋結び付け名 (推奨)」「HostExceptionで捕まえる (推奨)」.
Implementation status: Implemented 2026-12-07. VM/direct WASM parity tests: `Test_CompilerLib/WasmHostImportTests.cs`.
Rubric: W14（入力・timer・syscall Host importの拡張）.

## 問題

直接WASMは、ホストの関数を使う既存の機能をすべて拒否していました。対象は、extern static method（決定0085）、`log` / `log_ex`（決定0074）、`exit()`（決定0076）です。言語には、入力（read_line）や時刻・タイマーの組み込み関数がありません。syscall の HostReadLine と HostSleep は番号が予約されているだけで、VMでも実装されていません。

## 決定

1. **範囲: 既存の機能だけを対象にします。**
   - 直接WASMで拒否していた extern・log・log_ex・exit() を、ホストの import で動かします。
   - 入力・時刻・タイマーは言語に組み込まず、ホストが extern static method として用意します。W14 の「入力・timer」は、この方針で満たします。
2. **extern の import 名: モジュール名は `aloe_extern`、関数名は結び付け名です。**
   - 例: `namespace neon;` の `class Input { extern static method isDown(key: Key): bool; }` は `aloe_extern` の `"neon.Input.isDown"` になります。VM の `AloeExternRegistry` と同じ名前です。
   - 型: int と enum は i64（JavaScript の BigInt）、float は f32、bool は i32、string は中身の見えない参照です。
   - 文字列の受け渡し: ホストは `aloe_string_length` / `aloe_string_char` で読みます。返す文字列は、エクスポートの `aloe_string_new(length)` と `aloe_string_set_char(text, index, codeUnit)` で作ります。
   - どこからも呼ばない extern は import しません（VM と同じく、実装は不要です）。
   - 直接WASMで書けるクラスは、extern static method だけを宣言するクラスに限ります。
3. **ホストの例外: HostException として Aloe の catch で捕まえられます。**
   - 例外を扱うモジュール（try・throw・例外の値を使うモジュール）では、extern の呼び出しを `WebAssembly.JSTag` の catch で囲みます。
   - JSTag は、import のタグ `aloe.js_tag` としてホストから受け取ります。
   - Message は、import `aloe.error_message(error)` が返す文字列です。推奨形式は `"<エラー名>: <内容>"` で、VM の `"<.NETの型>: <内容>"` に合わせます。
   - 例外を扱わないモジュールでは、JavaScript の例外はそのまま呼び出し元へ出ます。VM で HostException が捕まえられずに外へ出るのと同じ扱いです。
   - 捕まえられなかった HostException は、エクスポート関数の境界で trap になります（決定0082と同じ）。
4. **log / log_ex: `aloe.log(level: i32, text)` を呼びます。**
   - text は VM と同じです。log_ex は `" (TypeName: Message)"` を付けます。
   - LogLevel がちょうど1つでない場合は、VM と同じ VmException で失敗します。
   - VM のメッセージは、値を含まない文 `aloe.log needs exactly one LogLevel (Fatal, Error, Warn, Info, Debug or Trace).` にそろえました（決定0082と同じ方針）。
   - どのレベルを書き出すか（最低レベル・無効化）は、ホストが決めます。
5. **exit(code): `aloe.exit(code: i32)` を呼びます。**
   - ホストは例外を投げて実行を終わらせます。JavaScript の例外は Aloe のタグではないため、catch と finally は動きません（VM と同じ）。
   - aloe.exit が戻った場合、モジュールは trap します。
6. **import は使うものだけです。**
   - スカラーだけを使うモジュールで extern を呼ぶ場合、WasmGC は不要です。
   - JSTag と error_message は、例外を扱うモジュールで extern を使う場合だけ必要です。

## 代替案

- **入力・時刻の関数を言語に追加する**: VM と直接WASMの両方に新しい標準関数が必要になり、仕様が増えます。Neon などのホストは extern で同じことができるため、採りませんでした。
- **名前空間をモジュール名にする**（`neon` の `"Input.isDown"`）: VM の結び付け名と形が変わり、ホストが2種類の名前を扱うことになるため、採りませんでした。
- **ホストの例外を trap にする**: 実装は簡単ですが、VM と動作が変わるため、採りませんでした。

## 受入

- VM と直接WASM（Node.js v26.13.1）で、次の結果が同じになること: extern の int・float・bool・enum・string・void、log・log_ex の文面、LogLevel の失敗、HostException の catch。
- HostException の Message が、各ホストの文面になること。
- 例外を扱わないモジュールで、ホストの例外がそのまま外へ出ること。例外を扱うモジュールで、捕まえられなかった場合に trap になること。
- exit が catch と finally を飛ばし、終了コードがホストに届くこと。
- スカラーのモジュールが、使う extern だけを import すること。
- extern 以外のメンバーを持つクラスは、直接WASMで引き続き拒否されること。
- 英日の言語仕様に、直接WASMの注記（`wasm-host-imports`）があること。
