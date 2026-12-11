# 0075 Field initializers and readonly struct fields

Status: Accepted
Date: 2026-12-01 JST
Adopted: 2026-12-01 JST, user response「その方針で進める」
Implementation status: Implemented 2026-12-01. Product acceptance requires `.local/field-initializers-<date>/acceptance.json`.
Rubric: L39 (Remaining readonly-field, setter and extended static-member contracts) — the remaining readonly kinds. Related: 0042 / 0048 (readonly class fields), 0069 (static state).

## 問題

0048は、pipeのフィールド、structのreadonly宣言、フィールド初期化子をreadonlyの契約の外に置きました。0069でstaticの状態は実装済みです。L39を閉じるには、残りの種類の扱いを決める必要がありました。

## 決定

1. フィールド初期化子: classとstructのインスタンスフィールド（readonlyのフィールドを含む）に `field 名前: 型 = 式;` を書けます。
   - classでは、初期化子は各コンストラクタの本体より前に、宣言順に評価します。継承では基底から順に「その型の初期化子 → その型のコンストラクタ」を実行します。コンストラクタのないclassでも、`new` のときに評価します。
   - structでは、コンストラクタの本体より前に宣言順に評価し、そのフィールドは初期化済みとして扱います。struct literalでは、初期化子を持つフィールドを省略できます。省略したフィールドの初期化子は、literalに書いた値のあとに宣言順に評価します。書いたフィールドの初期化子は評価しません。コンストラクタのないstructの `new S()` は、すべてのフィールドが初期化子を持つ場合に使えます。
   - 初期化子の式からは `this` とインスタンスのメンバーを参照できません。コンストラクタの引数も見えません。classの初期化子はその型のstaticのコードとして扱い、その型のstaticフィールドを直接参照できます。
   - readonlyのフィールドも、初期化子のあとにそのコンストラクタで `this.x` によって代入し直せます。
   - コンストラクタのないclassの `new C()` は、そのclassと基底のフィールドで、コンストラクタを持たない型のフィールドがすべて初期化子を持つ場合に使えます。
   - 次のフィールドは初期化子を持てません: pipeの値のフィールド、Taskのフィールド、例外型のフィールド。
2. structのreadonlyフィールド: `readonly field 名前: 型;` をstructに書けます。代入できるのは、そのstructのコンストラクタ内の `this.x` だけです。それ以外の場所での代入（ローカル変数・with・入れ子のパスの途中または末尾にあるreadonlyのフィールド、コンストラクタ内の `this.a.b` のようにコピーした値を通す代入）はコンパイルエラーです。初期化子とstruct literalでの指定は代入ではなく初期化として許可します。
3. pipeのreadonlyフィールド: 0048のとおり拒否のままとします。pipeの値は消費されると状態が変わるため、readonlyの束縛として扱いません。仕様にこの旨を明記します。
4. 実装: 初期化子ごとに内部の関数を1つ生成し、構築時に呼び出します。syscall・opcode・AloeBCコンテナ形式は変更しません。直接WASMはclass・structを扱わないため対象外です。

## 受入テスト（実装時）

classとstructの初期化子の値と評価順、継承での順序、コンストラクタのないclass・structの `new`、struct literalでの省略と上書き、readonlyのフィールドの初期化子とコンストラクタでの再代入、初期化子からの `this`・インスタンスメソッド・コンストラクタ引数の拒否、staticフィールドの参照、型の誤り、pipe・Taskへの初期化子の拒否、structのreadonlyフィールドへのコンストラクタ外・with・入れ子のパスからの代入の拒否、pipeのreadonlyの拒否、AloeBC round-trip。両TFM全テスト、Release、英日の言語仕様の更新。
