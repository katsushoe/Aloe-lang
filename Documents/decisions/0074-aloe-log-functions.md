# 0074 aloe.log logging functions through the VM logger

Status: Accepted (option A)
Date: 2026-12-01 JST
Adopted: 2026-12-01 JST, user response「VMの既存ロガー (推奨)」
Implementation status: Implemented 2026-12-01 (syscall 72 LogWrite; AloeLogger gains Trace = -1 and Fatal = 4 without renumbering existing levels). Product acceptance requires `.local/aloe-log-<date>/acceptance.json`.
Rubric: H10 (Source aloe.log levels and logging functions). Related: 0058 (imports), 0066 (set_error_handler is not called by log functions).

## 問題

標準ライブラリ仕様第5章は `aloe.log` の `log(level, message)` と `log_ex(level, message, ex)` を定義していますが、出力先と形式を「VM/ランタイム実装に依存」としていました。レベルが複数のビットを持つ値や `None` の場合の扱いも未定義でした。

## 決定

1. 出力先: VMの既存のロガー（`aloevm.json` の `logging` 設定）を使います。コンソール・ファイルへの出力、時刻の付加、`minimumLevel` による絞り込みは、その設定に従います。新しい設定項目は追加しません。
2. レベルの対応: `LogLevel.Fatal` → FATAL、`Error` → ERROR、`Warn` → WARNING、`Info` → INFO、`Debug` → DEBUG、`Trace` → TRACE。VMのログレベルに `Trace`（Debugより下）と `Fatal`（Errorより上）を追加します。既定の `minimumLevel` はDebugのままなので、Traceは既定では出力されません。
3. 形式: VMのロガーの既存の形式 `[時刻] [LEVEL] message` です。`log_ex` は末尾に ` (TypeName: Message)` を付けます。
4. `level` は1つのレベルだけを持つ値でなければなりません。複数のビットを持つ値（`All` を含む）と `None` は、実行時のVMエラーです。
5. 型の検査（コンパイル時）: `level` は `aloe.log.LogLevel`、`message` は `string`、`ex` は例外の値（組み込み・宣言された例外型、または `ExceptionInfo`）です。戻り値はなく、文としてだけ使えます。
6. 名前空間: `log` と `log_ex` は `aloe.log` にあり、決定0058の規則でimportするか完全修飾名を使います。利用者が同名の関数を宣言した場合は、利用者の宣言が優先されます（importした場合は内部名で区別します）。
7. 呼べる場所: 制限しません（main、自由関数、Object・Taskのコード、Tick中のいずれも可）。ログの書き込みはロガー内で直列化されます。
8. `set_error_handler`（0066）は `log` / `log_ex` では呼ばれません。
9. 実装: syscallを末尾に1つ追加します。既存のsyscall番号・opcode・AloeBCコンテナ形式は変更しません。

## 受入テスト（実装時）

各レベルの出力と形式、`log_ex` の例外情報、`minimumLevel` による絞り込み（Traceは既定で出力されない）、ロギング無効時に出力しないこと、複数ビット・Noneの拒否、型の誤り・importなしのコンパイルエラー、別名・完全修飾名、同名の利用者関数の優先、Object・Tick中からの呼び出し、`set_error_handler` が呼ばれないこと、AloeBC round-trip。両TFM全テスト、Release、英日の標準ライブラリ仕様第5章の更新。
