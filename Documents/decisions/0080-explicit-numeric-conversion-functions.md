# 0080 Explicit numeric conversion functions

Status: Accepted
Date: 2026-12-04 JST
Adopted: 2026-12-04 JST, user responses「A」and「採用して実装」
Implementation status: Implemented 2026-12-04 (syscalls 79-83 NumericToInt/Float/Byte/Char/Decimal, AloeNumericConversion, compiler aloe.system names, direct WASM lowering, NumericConversionTests, EN/JA language spec 3.3/15.1/direct WASM note and stdlib 4.3). Product acceptance: `.local/numeric-conversion-20261204/acceptance.json`.
Rubric: W11 (Numeric conversions beyond identity/promotion subset).

## 問題

言語仕様の3.3と15.1は、`as` が数値変換をしないと定めています。演算での自動の型の昇格（byte/int → int、int/byte → float、int → decimal）を除くと、数値の型を変える方法が言語にありません。VMにも、数値変換の命令・システムコール・標準ライブラリ関数がありません。そのため、W11（直接WASMの数値変換）には変換の元となる動作がありません。

## 決定

1. 標準ライブラリの `aloe.system` 名前空間に、変換関数を5つ追加します（import は不要です）。名前は標準ライブラリの規則（lower_snake_case）に従います。
   - `to_int(x)`、`to_float(x)`、`to_byte(x)`、`to_char(x)`、`to_decimal(x)`
2. `as` の意味は変えません（変換しないままです）。暗黙の変換も追加しません。
3. 受け付ける引数の型と規則は次のとおりです。表にない組み合わせはコンパイルエラーです（bool、string、enum、struct、object など。文字列の解析は別の機能とします）。

   | 関数 | int | byte | char | float | decimal |
   | --- | --- | --- | --- | --- | --- |
   | `to_int` | そのまま | 値 | UTF-16のコード単位の値 | 0方向へ切り捨て | 0方向へ切り捨て |
   | `to_float` | 最も近いbinary32 | 最も近いbinary32 | エラー | そのまま | 最も近いbinary32 |
   | `to_byte` | 範囲検査 | そのまま | 範囲検査 | 切り捨て後に範囲検査 | 切り捨て後に範囲検査 |
   | `to_char` | 範囲検査（0〜65535） | 値 | そのまま | エラー | エラー |
   | `to_decimal` | 正確な値 | 正確な値 | エラー | 最短で元に戻る10進表記の値 | そのまま |

4. 失敗は OverflowException です。
   - 結果が変換先の範囲外のとき（int は int32、byte は 0〜255、char は 0〜65535、decimal は decimal の範囲）。
   - `to_float` で、0でない値が0に丸められるとき（3.5の「アンダーフローは例外」と同じ扱い）。
5. 丸めは、整数への変換が0方向への切り捨て、float への変換が最も近い値（同じ距離なら偶数側）です。
6. 直接WASMは、decimal を使わない組み合わせをすべて同じ結果・同じ失敗（失敗はtrap）で実装します。decimal を含む呼び出しは、これまでどおり直接WASMではコンパイルエラーです。
7. 引数が定数でも、失敗はコンパイル時ではなく実行時に起こします（定数の畳み込みは最適化として任意）。

## 実装上の確定事項

- 変換先ごとにシステムコールを1つ割り当てました（79 NumericToInt、80 NumericToFloat、81 NumericToByte、82 NumericToChar、83 NumericToDecimal）。命令（opcode）とAloeBCの形式は変わりません。直接WASMは引数の型を命令列の型の追跡で知るため、文字列の記述子を積まない形にしました。
- 受け付ける型の判定と変換は `AloeNumericConversion`（CommonLib）にまとめ、コンパイラとVMが同じ表を使います。
- 名前の解決: 同じ名前のユーザー定義関数またはローカル変数があれば、そちらが優先されます。`aloe.system.to_int` の形でも呼べます。結果を捨てる文（`to_int(x);`）はコンパイルエラーです。
- decimal → float は decimal の正確な10進表記を binary32 として解析し、正しく丸めます（decimal の範囲は binary32 の正規化数の範囲に収まるため、失敗しません）。float → decimal は binary32 の最短の往復表記（"R"）を decimal として解析し、28桁を超える小数部は decimal の規則で丸めます。
- 直接WASM: 整数への変換は i64 へ広げてから（float は `i64.trunc_f32_s`。i64 の範囲外はそれ自体がtrap）範囲検査し、byte・char は `i32.wrap_i64` で戻します。`to_float` は `f32.convert_i64_s` / `f32.convert_i32_u`（最も近い値、同じ距離なら偶数側）で、VMの `(float)` 変換と同じ結果です。decimal を引数または結果に持つ呼び出しは、直接WASMではコンパイルエラーです。
- 試験: VMと直接WASM（Node）で同じ結果になる26件、範囲外のOverflowExceptionとtrap 10件、decimal（VMのみ）13件、コンパイルエラー12件ほか。

## 代替案（不採用）

- `as` に数値変換の意味を加える: 15.1の「`as` は変換しない」を変更することになり、成功・失敗だけを返す既存の型変換と意味が混ざるため。
- 値のメソッド（`x.ToInt()`）: 既存のボックス型の取り出しメソッド `ToInt()` と同じ名前で意味が異なり、紛らわしいため。

## 受入（実装時）

- VM: 表のすべての組み合わせの正常系、範囲の境界（ALOE_INT_MIN/MAX、0/255、0/65535、decimal の上限）、切り捨て、丸め、OverflowException、表にない組み合わせのコンパイルエラー。
- 直接WASM: 同じ入力でVMと同じ結果、失敗はtrap。decimal を含む呼び出しはコンパイルエラー。
- 英日の言語仕様（3章・15.1・直接WASMの注記）と標準ライブラリ仕様（4章）。
