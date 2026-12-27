# 0117 単項の - と +

Status: Accepted
Date: 2026-12-27 JST
Adopted: 2026-12-27 JST, ユーザー「着手する」（残りの作業の「単項の `-` と `+` の実装」）。細部の規則は実装者が決めました。
Related: 0077（`map` の式の単項 `-`）、0097（`ifnot`）、0115（`int` リテラルの範囲）、0116（仕様書の訂正）。
Files: `CompilerLib/AloeCompiler.OperatorUnboxing.cs`、`CompilerLib/AloeCompiler.cs`、`CompilerLib/AloeCompiler.InterfaceFlow.cs`、`CompilerLib/AloeCompiler.PipelineStages.cs`、`Test_CompilerLib/UnarySignTests.cs`。

## 問題

言語仕様の15.2は単項の `-x` と `+x` を演算子に挙げていますが、コンパイラが受け付けたのは `-5` のような負のリテラルだけでした。`-x`、`-(5)`、`return -x;`、`ifnot -1` はコンパイルエラーで、`0 - x` と書く必要がありました。

## 決定

1. `-x` は `0 - x`、`+x` は `0 + x` と同じです。対象は `int`、`byte`、`float`、`decimal` です。`byte` の結果は `int` です。
2. `int` の最小値の符号を変えると、`0 - x` と同じく `OverflowException` です。
3. 優先順位は `~` や `not` と同じ単項の段で、乗除と `as` より強く結び付きます。`- -x` のように重ねられます。
4. `Integer` などの名前付きの box は、値を取り出して計算します。`object` は、`let i: int = -o;` のように期待する数値型が決まる所だけで使えます。
5. `-` と整数リテラルの間に空白があっても、1つの負のリテラルとして範囲を調べます。`- 2147483648` は書けます。
6. `map` の式でも `+` を使えます（`-` は決定0077で実装済み）。

## 実装

- 新しい命令は加えず、定数0と `Sub` / `Add` の命令で表します。AloeBC、VM、直接WASMの形式は変わりません。
- 条件式の定数を調べる解析に、`-(5) + 3` を `-(5 + 3)` と読む誤りがありました。これまでは書けない式だったため表に出ませんでした。符号を先に結び付けるように直しました。

## 採用しなかった案

- 専用の命令を加える方式: AloeBCと直接WASMの変更が必要ですが、結果は同じです。
- `-1` を掛ける方式: `float` の0の符号が、`map` の式の `-` と変わります。

## 制限

- 文字列・`bool`・`char`・enum には使えません（コンパイルエラー）。
- `filter` の条件（`|: (条件)`）には算術演算がないため、使えるのはこれまでどおり負のリテラルだけです。
