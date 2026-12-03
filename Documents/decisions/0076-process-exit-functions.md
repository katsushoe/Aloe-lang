# 0076 aloe.system exit() / exit(code) and process exit codes

Status: Accepted (option A)
Date: 2026-12-03 JST
Adopted: 2026-12-03 JST, user response「案A (推奨)」
Implementation status: Implemented 2026-12-03 (ProcessExit syscall 78; ProcessExitTests; host exit codes for aloec run / aloevm; bilingual stdlib spec 4.2). Product acceptance: `.local/process-exit-20261203/acceptance.json`.
Rubric: H09 (Source aloe.system process-termination functions). Related: 0058 (namespaces), 0065 (Tick failure), 0066 (set_error_handler is not called by exit), 0044 (finally).

## 問題

標準ライブラリ仕様4.2は `exit()`（終了コード0）と `exit(code: int)` を定義していますが、次が未定義です。

- どこから呼べるか（main、関数、Object・Taskのコード、フィルター、Tick中）。
- `finally` / `catch` を実行するか、例外として捕捉できるか。
- 未処理のCallBuffer、実行中のパイプ・フィルターをどう扱うか。
- REPLでの挙動。
- 終了コードがホストのプロセス終了コードになるか。現状 `aloec run` と `aloevm` は main の戻り値を無視して常に0を返しており、言語仕様（「main の戻り値が終了コード」）とも一致していません。

## 案A（推奨）: mainの実行文脈だけで即時終了

1. 呼べる場所: mainと、mainから同期的に呼ばれた関数（Tickの外）だけです。Object・Taskのコード、フィルター、Tick中、エラーハンドラから呼ぶと実行時のVMエラーになります（自由関数はどこからでも呼ばれ得るため、検査は実行時に行います）。
2. 即時終了: `exit` は例外ではなく、`catch` で捕捉できず、`finally` も実行しません。VMはその場で停止します。
3. 後始末: 未処理のCallBuffer、待機中のパイプ・フィルターの実行文脈は破棄し、デッドロックとして扱いません。標準出力・標準エラー出力は終了前にflushします。
4. エラーハンドラ: `set_error_handler`（0066）は呼ばれません（0066の記述どおり）。
5. 終了コード: `exit()` は0、`exit(code)` は `code` をそのまま（int32、範囲検査なし。OSが切り詰める場合はOSに従う）使います。
6. ホスト: `aloec run` と `aloevm` は、`exit` が呼ばれればそのコードを、呼ばれなければ main の戻り値をプロセス終了コードとして返します（現状の「常に0」を言語仕様どおりに修正）。実行時エラーは従来どおり1です。
7. REPL: REPL自体は終了しません。その入力の実行を止めて `exit code N` を表示し、セッションを `:reset` と同じ状態に初期化します。
8. 名前空間: `aloe.system` にあり、`print` と同様にimport不要です。利用者が同名の関数を宣言した場合は利用者の宣言が優先されます（0074と同じ規則）。
9. 型: `code` は `int` だけで、戻り値はなく文としてだけ使えます。
10. 実装: syscallを末尾に1つ追加します（既存のsyscall番号・opcode・AloeBCコンテナ形式は変更しません）。直接WASMではコンパイル時に拒否します（既存のsyscall非対応と同じ）。

## 案B: どこからでも呼べる（不採用案）

Object・TaskのコードやTick中からも呼べるようにし、実行中のTickを中断して Volatile 状態を破棄します。ワーカースレッドからVM全体を止める同期が必要になり、0065のTick失敗処理との関係も複雑になるため、推奨しません。

## 受入テスト（実装時）

`exit()` が0・`exit(code)` が指定値で終了すること（負値・大きな値を含む）、後続の文・`finally`・`catch` が実行されないこと、関数の奥からの終了、未処理のCallBufferと待機中のフィルターがあっても終了しデッドロックにならないこと、Object・Taskのコード・フィルター・Tick中・エラーハンドラからの呼び出しがVMエラーになること、`set_error_handler` が呼ばれないこと、型の誤りのコンパイルエラー、同名の利用者関数の優先、`aloec run` / `aloevm` のプロセス終了コード（exitあり・なし・main戻り値非0・実行時エラー）、REPLでの表示とセッション初期化、AloeBC round-trip、直接WASMでの拒否。両TFM全テスト、Release、英日の標準ライブラリ仕様4.2の更新。
