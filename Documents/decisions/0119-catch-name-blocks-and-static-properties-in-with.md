# 0119 catch (e)、単独のブロック、型を対象にした with の静的プロパティ

Status: Accepted
Date: 2026-12-27 JST
Adopted: 2026-12-27 JST, 範囲は決定0118でユーザーが採用。細部の規則は実装者が決めました。
Related: 0059（例外の宣言）、0108（`with` のプロパティ）、0118（1.0に入れる項目）。
Spec: 言語仕様（英日）の4・4.2・16。
Files: `CompilerLib/AloeCompiler.cs`、`CompilerLib/AloeCompiler.CatchBindings.cs`、`CompilerLib/AloeCompiler.StaticState.cs`、`CompilerLib/AloeCompiler.Structs.cs`、`CompilerLib/AloeModuleResolver.cs`、`Test_CompilerLib/WasmSmallItemsTests.cs`。

## 問題

決定0118で1.0に入れると決めた8項目のうち、変更の小さい3項目を実装します。`catch (e)` は、型だけを書く既存の `catch (型名)` と同じ形なので、見分ける規則が必要です。

## 決定

1. `catch (e)` は `catch (e: Exception)` と同じです。
2. `catch (名前)` の名前が、大文字で始まるか、宣言した型（例外・クラス・interface・struct・enum）の名前なら、型として読みます。`import` した型と別名も含みます。それ以外は例外の変数です。
3. `{ ... }` は、文を書ける所に単独で書けます。新しいスコープになり、中で宣言した変数は外から使えません。空のブロックと入れ子も書けます。クラスとstructのコンストラクタでも使えます。
4. `with (クラス名)` の中で、静的プロパティを `.名前` で読み書きできます。評価の順序と検査は `クラス名.名前` と同じです。setterがないプロパティへの代入はコンパイルエラーです。
5. 静的フィールドは、`with` の中でも `.名前` では使えません。クラスの外から使えない規則（言語仕様7.1.2）に合わせます。

## 理由

- 2で名前の先頭の文字を見るのは、`catch (Eception)` のような型名の書き間違いが、全例外の捕捉に変わるのを防ぐためです。
- どれも既存の命令で表します。AloeBC、VM、直接WASMの形式は変わりません。

## 影響

- これまでコンパイルできたプログラムの動作は変わりません。追加した書き方は、すべてコンパイルエラーだったものです。
- 小文字で始まる例外型の名前を書き間違えると、例外の変数として読まれ、全例外を捕捉します。型名は大文字で始めることを勧めます。
