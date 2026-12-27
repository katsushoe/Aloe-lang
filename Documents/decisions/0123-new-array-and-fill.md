# 0123 長さを指定する配列 new T[n] と Array.fill

Status: Accepted
Date: 2026-12-28 JST
Adopted: 2026-12-27 JST, 範囲は決定0118でユーザーが採用。2026-12-28「マージしたらnew T[n]とArray.fillを始める」で着手。細部の規則は実装者が決めました。
Related: 0081・0091・0097（直接WASMの配列）、0083（配列の残り）、0118（1.0に入れる項目）、0120（標準例外）。
Spec: 言語仕様（英日）の10章・19.23、VM仕様（英日）のSyscall 96・97。
Files: `CompilerLib/AloeCompiler.NewArrays.cs`、`RuntimeLib/AloeVm.ArrayFill.cs`、`CommonLib/AloeArrayLimits.cs`、`Aloe2WasmLib/AloeWasmCompiler.ArrayFill.cs`、`Test_CompilerLib/WasmNewArrayTests.cs`。

## 問題

配列はリテラルでしか作れず、実行時に決まる長さの配列は、Listに1つずつ加えて代用するしかありませんでした。参照型の要素の扱いも決まっていませんでした。

## 決定

1. `new T[n]` は全要素を既定値にします。数値は0、`bool` は `false`、`char` は `'\0'`、`string` は空文字列、`enum` は値0のメンバーです。
2. `struct` は、初期化子のあるフィールドにはその値、ないフィールドには型の既定値を入れます。コンストラクタは呼びません。
3. 参照型（クラス、インターフェース、`object`、箱、配列）の要素は、無効な参照です。
4. 値0のメンバーがない `enum` と例外には既定値がないので、コンパイルエラーにします。
5. 長さは0〜16,777,216です。範囲外は `ArgumentException` です。VMと直接WASMで同じ上限を使います。
6. 配列の配列は `new T[n][]` だけです。`new T[a][b]` はコンパイルエラーにします。
7. `Array.fill(配列, 値);` は文です。対象は配列だけで、値は1回だけ評価します。
8. `Array` は予約語にせず、利用者の宣言を優先します。

## 理由

- 1で `string` を空文字列にしたのは、Aloeの `string` に無効な値がないためです。
- 3は、代入していない参照フィールドと同じ扱いです（決定0115）。`== invalid` で調べられ、使えば `InvalidReferenceException` になります。
- 4で0をそのまま入れないのは、宣言にない `enum` の値を作らないためです。
- 5の上限は、直接WASMで長すぎる配列を作ると、捕捉できない停止になるためです。

## 実装

- VMに `ArrayNew`（96）と `ArrayFill`（97）を加えました。どちらも全要素を1回の書き込みとして設定します。
- 直接WASMは `array.new` と `array.fill` を使います。どちらも使わないモジュールの出力は変わりません。

## 影響

- これまでのプログラムの意味は変わりません。`new T[n]` を使うAloeBCは、以前のVMでは動きません。
