# 0091 直接WASMのコレクションと値の型（W13 の 13c）

Status: Accepted
Date: 2026-12-11 JST
Adopted: 2026-12-11 JST, user answers: 1「3つに分ける」, 2「線形探索から」, 3「同じ結果まで再現」 (all recommended options).
Implementation status: 13c-1 implemented 2026-12-11 (structs, boxes and named boxes, object, primitive casts with ifnot, operator unboxing, unbox, invalid and delete of locals, reference fields and object-array elements, arrays of class / interface / object / named-box references; Aloe2WasmLib/AloeWasmCompiler.Boxes.cs; Test_CompilerLib/WasmStructTests.cs and WasmBoxTests.cs; EN/JA language spec and VM spec note `wasm-values`; evidence `.local/wasm-values-13c1-20261211/acceptance.json`). Implementation notes for 13c-1: (1) a new metadata kind ObjectArray (26) marks arrays of references in direct WASM function metadata, and their GC type is the record type; (2) the invalid reference is `ref.null none` with a Null kind on the type stack that every reference kind accepts; (3) in direct WASM, object holds class objects and boxes only, and storing an array in object is a compile error; (4) Result<T> is left to W16 (it is tied to pipes), decimal boxes to 13c-3, and arrays of structs are not supported yet. 13c-2 implemented 2026-12-14 (List, Set and Map locals, parameters and return values with scalar, enum, string and reference elements: literals, indexing, Length/Count, List Add/RemoveAt, Set Add/Remove/Contains/Clear/UnionWith/IntersectWith/ExceptWith, Map get/Set/Remove/ContainsKey, aliases, foreach in insertion order, VmException messages for bad indexes and missing keys; Aloe2WasmLib/AloeWasmCompiler.Collections.cs; Test_CompilerLib/WasmCollectionTests.cs; EN/JA language spec and VM spec note `wasm-collections`; evidence `.local/wasm-values-13c2-20261214/acceptance.json`). User decision for 13c-2 (2026-12-13): 「型名の表を足す」 (recommended) - function type metadata gains the full type name of each List/Set/Map local and return value (FunctionInfo.LocalTypeNames/ReturnTypeName, metadata kinds List 27, Set 28, Map 29), written as an optional AloeBC section 0x06 only when some function has type names, so modules without collections are byte-identical and the format version is unchanged. Implementation notes for 13c-2: (1) a collection is a record [runtime type name, items record with spare capacity, count as i31]; elements are boxed like object fields and a Map interleaves keys and values; (2) ints stored in collections must fit in 32 bits, as in VM arrays; (3) collections in class fields, structs or object, nested collections and printing a collection are not supported in direct WASM yet (compile-time NotSupportedException). 13c-3 implemented 2026-12-14 (decimal literals, locals, parameters, return values, class fields, arithmetic, comparisons, int/byte mixing, print, to_int/to_byte/to_float/to_decimal, decimal boxes with as/ifnot/unbox; Aloe2WasmLib/AloeWasmCompiler.Decimals.cs; Test_CompilerLib/WasmDecimalTests.cs with fixed cases and 3 seeded random differential runs of 120 operand pairs each; EN/JA language spec and VM spec note `wasm-decimal`; evidence `.local/wasm-values-13c3-20261214/acceptance.json`). User decision for 13c-3: reproduce the .NET results exactly. Implementation notes for 13c-3: (1) a decimal is an immutable struct (lo, mid, hi, flags) laid out like decimal.GetBits, a GC type added after the exception types only in modules that use decimals, and the decimal box kind is likewise added only there, so other modules are byte-identical; (2) helpers compute exact results on 8 x 32-bit limbs held in i64 arrays and reduce them like .NET's DecCalc (ScaleResult rounding half to even with a sticky digit; division follows VarDecDiv with SearchScale and OverflowUnscale), a model that was first checked bit for bit against System.Decimal on 2,000,000 random cases per operation; (3) to_decimal(float) reproduces float.ToString("R") (the shortest round-trip digits) followed by decimal.Parse, and to_float(decimal) rounds the exact value to the nearest float; (4) decimal arrays, decimal collection elements, decimal exception fields, string concatenation with a decimal and decimals at the export boundary are not supported in direct WASM yet (compile-time error).
Parent: 0089（直接WASMの Object・参照・lock）の段階 13c。Related: 0081（直接WASMの文字列と配列）、0082（直接WASMの例外）、0089（13a）、0090（13b）。
Rubric: W13（13c）。

## 問題

決定0089 は 13c として、List・Set・Map、Box（boxing / unboxing）、struct、decimal、クラスのオブジェクトの配列を、VMと同じ結果で直接WASMへ変換すると決めています。今はどれも「unsupported by direct WASM」というコンパイルエラーです（CompilerLib の約20か所）。範囲が広く、性質の違う3つのものが混ざっているため、進め方と2つの方式を決める必要があります。

## 調査結果（2026-12-11、develop 561a6a4）

- **struct（VM）**: struct の値は書き換えのできない値で、フィールドの書き込み（StructSet）は新しい値を作ります（`StructCommand`）。代入・引数・戻り値でのコピーは、この「書き換えない」性質で実現しています。直接WASMには、決定0082の例外の値のために StructCreate / StructGet / StructSet（コピーして1つ置き換える）がすでにあり、同じ記録の形をそのまま使えます。
- **Box（VM）**: int・byte・char・float・decimal・string・bool を `object` や名前付きの箱（Integer など）に入れると、そのたびに新しい箱ができ、別名は同じ箱を指します。取り出し（`as int`、`ToInt()`、演算での暗黙の取り出し、`unbox` での消費）は型が一致しないと InvalidCastException です。直接WASMでは、オブジェクトと同じ記録（要素0に箱の型名、要素1に値）で表せます。
- **クラスのオブジェクトの配列（VM）**: `T[]` の要素がクラスや interface の参照のものです。直接WASMの配列は今、要素がスカラーと文字列の型だけです（決定0081）。
- **List・Set・Map（VM）**: どれも別名で共有される1つの実体です。List は添字・`Length`・`Add`・`RemoveAt`・foreach。Set と Map は**挿入の順序を保ち**（重複は最初の位置を保つ）、foreach もその順です。Set は和・積・差、Map は `Set`・`Remove`・`ContainsKey`・`Count`・挿入順の位置でのキー取り出し（MapKeyAt）。Map の存在しないキーの読み取りは VmException です。クラスの参照のキーは参照の一致で比べます。
- **decimal（VM）**: .NET の `System.Decimal`（96ビットの整数と0〜28の小数点の位置）です。四則・剰余・比較と、int との混合（decimal になる）。あふれは OverflowException です。print は `ToString(CultureInfo.InvariantCulture)` で、末尾の0も位置どおりに出ます（例：`1.50`）。JavaScript と WebAssembly には十進の型がないため、VMと同じ結果にするには .NET の decimal の計算（とくに乗除算の丸め）を生成コードで再現する必要があります。
- **他の作業との関係**: VMの実行速度の改善（CR-2026-12-09）が別の担当で進行中で、RuntimeLib の内部を変えています。13c は Aloe2WasmLib と CompilerLib の直接WASMの部分だけを変え、VMは読むだけにします。

## 提案（推奨案）

1. **13c を3つに分けます。** それぞれ判断の詳細・試験・受入記録・commit をそろえます。
   - **13c-1: struct、Box、`object`、クラスのオブジェクトの配列。** 既存の記録の形を使い回せるもの。struct は例外の値と同じ記録で、書き込みはコピーして置き換えます。箱は要素0に箱の型名、要素1に値の記録です。オブジェクトの配列は参照の配列（WasmGC の配列型を1つ追加）です。
   - **13c-2: List・Set・Map。** 共有される実体の記録（中身の配列と個数）で表し、挿入の順序をVMと同じに保ちます。
   - **13c-3: decimal。** .NET の decimal の表現（96ビットの整数と小数点の位置）と計算を生成コードで再現します。
2. **Set と Map の検索は、まず先頭からの順番の比較（線形探索）にします。** 挿入の順序をそのまま配列に持つので、順序はVMと必ず一致します。要素が多いと遅くなるため、必要になったときに索引（ハッシュ表）を足します。索引を足しても結果は変わりません。
3. **decimal は .NET と同じ結果を再現します。** 加減乗除・剰余・比較・int との混合・`to_decimal`・print の文字列を、.NET の結果と多数の値で突き合わせる試験（差分試験）で確かめます。丸めの規則などの .NET の細部は、実装の前にソースと実測で確認します（未確認の点を推測で決めません）。
4. **範囲外。** 決定0089の8のとおり、エクスポートの境界はスカラーだけのままです。参照の無効化（`invalid`、`unbox` による消費）は、null を使って 13c-1 で扱います。pipe・filter は W16、プロパティの set は別の段階です。これらを使わないモジュールの出力は変えません。

## ユーザーの決定

1. **13c を 13c-1・13c-2・13c-3 の3つに分けます**（ユーザー決定）。
   - 不採用：1回でまとめる。変更が大きくなり、問題の切り分けが難しくなるため。
2. **Set と Map の検索は線形探索から始めます**（ユーザー決定）。
   - 不採用：最初からハッシュ表。速くなりますが、文字列や参照のハッシュ関数などで実装が大きくなるため。結果は同じなので後から足せます。
3. **decimal は .NET と同じ結果まで再現します**（ユーザー決定）。
   - 不採用：decimal を対象外にする。決定0089の 13c の範囲から外れるため。

## 受入（実装時）

- 13c-1: struct の生成・コピー・書き込み・引数と戻り値、箱への出し入れと型の不一致、名前付きの箱、`unbox`、オブジェクトの配列の試験で、VMと直接WASMの出力が同じになること。
- 13c-2: List・Set・Map の生成・変更・別名・foreach の順序・集合演算・存在しないキーの試験で、VMと直接WASMの出力が同じになること。
- 13c-3: decimal の演算・あふれ・print の差分試験で、.NET（VM）と直接WASMの結果が同じになること。
- 各段階で、対象を使わないモジュールの出力が変わらないこと。既存の試験がすべて通ること。
