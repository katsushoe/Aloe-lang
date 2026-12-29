# 0130 メンバーを続けて書く呼び出しと代入

Status: Accepted
Date: 2026-12-29 JST
Adopted: 2026-12-29 JST, ユーザー「推奨の方法で直し、withの仕様書も訂正する」。
Related: 0001（配列）、0047（setter）、0083・0084（own・guarded）、0107（structのsetter）、0108（with）、0127（withの対象）。
Spec: 言語仕様（英日）の4.2・4.3.2・4.3.3。
Files: `CompilerLib/AloeCompiler.MemberChains.cs`、`AloeCompiler.Structs.cs`、`AloeCompiler.Arrays.cs`、`Test_CompilerLib/WasmMemberChainTests.cs`、`MemberChainErrorTests.cs`。

## 問題

`this.list.Add(x);`、`this.point.x = 1;`、`this.items[0].run();` などがコンパイルエラーでした。文の種類ごとに決まった形だけを読んでいて、ローカル変数にいったん入れる必要がありました。`this.point.x` を値として読むこともできませんでした。

## 決定

1. 最後のメンバーより前を1つの式として1回だけ評価し、その結果に対して最後のメンバーを呼び出すか代入します。List・Set・Map・pipe・class・interface・structのどれでも同じ処理です。
2. 値の後には、メンバー、呼び出し、添字を続けて書けます。
3. `this.p.x = v;`（`p` はstructのフィールド）は、値を先に評価し、その後で `p` を読み、変更して書き戻します。`readonly`・`guarded`・`own` の検査は `p` への代入と同じです。
4. プロパティ、メソッド、関数が返したstructのメンバーへの代入は、コンパイルエラーのままです。
5. Mapの要素への添字の代入（`map[key] = v`）は追加しません。`Set` を使います。

## 理由

- C#と同じ書き方が通るようになります。形を1つずつ足すと、また抜けが出ます。
- 3で値を先に評価するのは、値の計算の中で `p` の別のフィールドが変わったとき、その変更を消さないためです。
- 4は、コピーへの代入になり、元の値が変わらないためです。C#でもエラーです。

## 実装

- 最後のメンバーの手前で式の読み取りを止め、結果をスタックに残したまま、既存の呼び出しと代入の処理に渡します。新しい命令はなく、AloeBCの形も変わりません。
- 直接WASMも同じ命令を使います。

## 影響

- これまで動いていたプログラムの動作は変わりません。
- structの配列の要素（`this.points[0].x = v;`）は、決定0001のとおり、要素を読んだ後で値を評価します。値の計算の中で同じ要素を変えると、その変更は残りません。
