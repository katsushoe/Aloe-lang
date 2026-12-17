# 0096 直接WASMの float の表示を VM と同じ文字にする

Status: Accepted
Date: 2026-12-18 JST
Adopted: 2026-12-18 JST, user answer「はい」（案1: モジュールの中で VM と同じ文字にし、ホストへは文字列で渡す）.
Related: 0029（直接WASMのスカラーの print の取り込み）、0091（直接WASMの decimal）、0081（直接WASMの文字列）
Spec: VM仕様 wasm-scalar-print（英日）。

## 問題

直接WASMは float の print でホストの `aloe.print_float(f32)` を呼び、文字にするのはホストでした（決定0029）。JavaScript のホストは f32 を倍精度の数として受け取るため、`String(value)` では VM（`float.ToString(CultureInfo.InvariantCulture)`）と違う文字になります。

| 値 | VM | JavaScript の String |
|---|---|---|
| -0.0 | `-0` | `0` |
| 0.1 | `0.1` | `0.10000000149011612` |
| 1e20 | `1E+20` | `100000002004087730000` |
| 1e-5 | `1E-05` | `0.000009999999747378752` |

## ユーザーの決定

モジュールの中で VM と同じ文字にし、ホストへは文字列（`aloe.print_string`）で渡します。`print_float` の取り込みは使いません。

## 設計（Claude Code、2026-12-18）

- 新しい補助関数 FloatToString(f32) が .NET の `float.ToString()`（.NET Core 3.0 以降の既定の書式）と同じ文字を作ります。
  - 桁: 元の float に戻る最も短い10進の桁（精度1〜9のうち最小のもの）。decimal への変換（DecFromFloat）と同じ多倍長整数の計算です。
  - 形: 桁数を n、小数点の位置を k（値 = 0.d1d2… × 10^k）とし、k > 9 または k < -3 なら `d.ddddE+XX`（指数は符号付きで2桁以上）、それ以外は通常の小数の形です。
  - 0 は `0`、負の0 は `-0`。NaN と無限大は `NaN`・`Infinity`・`-Infinity`（直接WASMの演算では作られず、extern の戻り値だけで起こります）。
- float を print するモジュールには decimal の補助関数一式（例外の配置を含む）が入ります。
- 決定0029 のうち、float の部分（`print_float(f32)` とホストが文字にすること）はこの決定で置き換えます。int・bool・byte・char の取り込みは変えません。

## 受入（実装時）

- 書式の規則を C# のモデルで .NET の `float.ToString` と照合し、不一致 0 であること。
- 直接WASMの float の print が、境界値と多数の値で VM と同じ出力になること。
- `print_float` を取り込まないこと。既存の全テストが通ること。

## 実装の状況

2026-12-18 実装: Aloe2WasmLib/AloeWasmCompiler.Decimals.cs の FloatToString（BnRatioToFloat は非正規化数も扱う）、AloeWasmCompiler.cs の print（float を print するモジュールは decimal の補助関数を入れて配置し直す）。書式の規則は C# のモデルで .NET と 4,796,103 個照合して不一致0。テスト Test_CompilerLib/WasmFloatPrintTests.cs（固定値7件、不規則な400個、import の確認）、WasmPrintTests の既存2件を print_string に変更。不規則な6000個でも VM と一致（一度だけ実行）。全テスト net10.0・net8.0 とも 5972/5972、Release ビルドのエラー0。float を print しない18本のプログラムは 6dbfa74 と同じ WASM（float を print する2本だけ変わる）。
