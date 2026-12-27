# 0120 標準例外（添字・キー・書式）と Parse

Status: Accepted
Date: 2026-12-28 JST
Adopted: 2026-12-27 JST, 範囲は決定0118でユーザーが採用。細部の規則は実装者が決めました。
Related: 0059（例外の宣言）、0080（数値型同士の変換）、0082（直接WASMの例外）、0118（1.0に入れる項目）。
Spec: 言語仕様（英日）の2.4.2・16.1、VM仕様（英日）のSyscall 92〜95。
Files: `CommonLib/AloeNumericParse.cs`、`CommonLib/Exceptions/AloeExceptionTypes.cs`、`CompilerLib/AloeCompiler.NumericParse.cs`、`RuntimeLib/AloeVm.Arrays.cs`、`RuntimeLib/AloeVm.Maps.cs`、`Aloe2WasmLib/AloeWasmCompiler.Parse.cs`、`Test_CompilerLib/WasmNumericParseTests.cs`。

## 問題

仕様は、範囲外の添字・マップにないキー・数値にできない文字列に、それぞれ標準例外を定めていました。実装では、前の2つは `VmException` になり、文字列を数値に変える手段はありませんでした。

## 決定

1. 配列とリストの範囲外の添字、範囲外の `RemoveAt` は `IndexOutOfRangeException` を投げます。マップにないキーの読み取りは `KeyNotFoundException` を投げます。メッセージは変えません。
2. `KeyNotFoundException` と `FormatException` を組み込みの例外に加えます。どちらも基底は `SystemException` です。`throw` と、宣言する例外の基底にも使えます。
3. `Integer.Parse`・`Byte.Parse`・`Float.Parse`・`Decimal.Parse` を、Syscall 92〜95として実装します。
4. 書式を先に検査します。書式に合わなければ `FormatException`、書式は正しくても範囲外なら `OverflowException` です。
5. 無視する空白は、両端の空白とタブだけです。`Byte.Parse` は `+` も受け付けません。接頭辞は小文字の `0x` と `0b` だけです。
6. 0ではない値が0に丸められるときは、`Float.Parse` と `Decimal.Parse` のどちらも `OverflowException` です。`to_decimal`（決定0080）と同じ考え方です。
7. `Parse` の結果を使わない文は、ほかの戻り値のある呼び出しと同じくコンパイルエラーです。

## 理由

- 1で例外の型だけを変えたのは、`catch` で原因を区別できるようにするためです。
- 書式の検査は自前で行います。.NETの解析は、受け付ける空白や文字が仕様より広く、極端に長い指数の扱いも.NETの版で変わり得るためです。
- 直接WASMは、桁を大きな整数にして割り算で丸めます。VMと同じ値になることを、乱数で作った文字列と、floatどうしの中間の値で確かめました。

## 影響

- 範囲外の添字やマップにないキーを `catch (VmException)` で受けていたプログラムは、`catch (IndexOutOfRangeException)`・`catch (KeyNotFoundException)` への変更が必要です。`catch (SystemException)` と `catch (Exception)` は、そのまま捕捉します。
- `foreach` の内部で使うマップの順番の検査は、利用者の添字ではないので `VmException` のままです。
