# 0081 Direct WASM string and array values

Status: Accepted
Date: 2026-12-04 JST
Adopted: 2026-12-04 JST, user response「採用して実装」
Implementation status: Implemented 2026-12-05 (AloeWasmCompiler.References.cs, compiler type metadata, WasmStringArrayTests, EN/JA language and VM specifications). Product acceptance: `.local/wasm-strings-arrays-20261205/acceptance.json`.
Rubric: W12 (String/buffer/array values and output lowering).

## 問題

直接WASMは、int・float・bool・byte・char・enum のスカラーだけを扱います。決定0029は、文字列と、メモリを誰が管理するかが未定義のため、文字列・配列の出力を先送りしました。VM仕様（4.10、7.5）は、WASMでは「GCをWASMの実行環境に任せ」「ref types（参照型）へ対応付ける」方針ですが、具体的な表現は決まっていません。

## 決定

1. **表現: WebAssembly GC（WasmGC）の参照型を使います。**
   - `string` は変更できない `(array i16)` への参照です（UTF-16のコード単位。VMの string と同じ単位）。
   - 配列 `T[]` は変更できる `(array T')` への参照です（T' は int → i64、float → f32、bool・byte・char・enum → i32、string → string の参照）。要素数は作成時に固定です（VMと同じ）。
   - メモリの確保と回収はWASMの実行環境のGCに任せます。線形メモリ（linear memory）は使いません。
2. **対応する操作**（VMの既存の範囲と同じ結果）:
   - 文字列: リテラル、ローカル変数・引数・戻り値（モジュール内部の関数どうし）、`==` / `!=`（コード単位の比較）、`+` による連結（決定0077）、`print`。
   - 配列: int・float・bool・byte・char・enum・string の配列リテラル、型付き宣言、添字の読み書き、`Length`、`foreach`。範囲外の添字は、VMでは IndexOutOfRangeException、直接WASMではtrapです。空の配列リテラルは、VMと同じく期待する型が必要です。
   - 決定0080の変換関数には影響しません。
3. **出力**: `print(string)` は、ホストの関数 `aloe.print_string(externref)` を呼びます（決定0029の型ごとの出力関数と同じ方式で、使うときだけ取り込みます）。ホストが中身を読めるように、モジュールは補助関数 `aloe_string_length(ref) -> i32` と `aloe_string_char(ref, i32) -> i32` をエクスポートします。
4. **境界**: エクスポートする関数（`main` など、ホストから呼ぶ関数）の引数・戻り値は、これまでどおりスカラーだけです。文字列・配列はモジュールの内部と `print` でだけ使います。
5. **対象外**（W13以降）: decimal・struct・クラスのオブジェクトの配列、List・Set・Map、文字列の書式化や標準入力、ホストとの間での文字列の受け渡し（エクスポート関数の引数）。
6. **動作環境**: WasmGC に対応した実行環境が必要です（Node.js 22 以降、Chrome 119 以降など。試験環境の Node.js v26 で対応を確認済み）。スカラーだけのモジュールは、これまでどおり WasmGC を使わない形で出力し、互換性を保ちます。

## 実装上の確定事項

- 決定1の「変更できない `(array i16)`」は、WASMの型としては変更できる `(array (mut i16))` にしました。連結では新しい配列を作ってから中身を写すため、変更できない型では実現できないためです。生成するコードは、作成後の文字列に書き込みません。言語から見た文字列は、決定どおり変更できません。
- enum は、直接WASMの既存のスカラーと同じく i64 で表すため、enum の配列の要素も i64 です（決定1では i32）。
- 文字列リテラルは、モジュールのデータ領域に置いた UTF-16 から作ります。
- 配列どうしの `==` / `!=` は、VMと同じ同一性の比較です。
- `aloe_string_length` と `aloe_string_char` は、`print(string)` を使うモジュールだけがエクスポートします。文字列・配列を引数か戻り値に持つ関数はエクスポートしません。
- 配列リテラルは10000要素までです（V8の `array.new_fixed` の上限）。超えると aloe2wasm がエラーにします。
- 型情報（AloeBCの関数の型）に配列の種類を6つ追加しました。付けるのは直接WASM向けのコンパイルだけで、通常のコンパイルの出力は変わりません。そのため、通常のコンパイルで作った .aloebc のうち、文字列・配列を使う関数を含むものは、これまでどおり aloe2wasm では変換できません。
- 決定0080の不具合も直しました。`to_float(2) > 1` のように、float の変数・定数がない関数で `to_float` の結果を演算に使うと、読み込めないWASMを出力していました。

## 代替案（不採用）

- **線形メモリに置き、独自に確保する**: どの実行環境でも動きますが、回収のために独自のGCが必要になります。VM仕様の「GCをWASMの実行環境に任せる」方針と合わず、作業量も大きいため。
- **線形メモリに置き、回収しない**: 実装は最も簡単ですが、長く動くプログラムでメモリが増え続けるため。

## 受入（実装時）

- VMと直接WASM（Node）で、文字列・配列の各操作が同じ結果になること（連結、比較、添字の読み書き、Length、foreach、print の出力）。範囲外の添字はtrap。
- スカラーだけのモジュールの出力が変わらないこと。
- 英日のVM仕様・言語仕様の直接WASMの注記。
