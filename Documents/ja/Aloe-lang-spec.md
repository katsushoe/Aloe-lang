# Aloe 言語仕様書（ドラフト、日本語版）

Draft - Japanese translation (edit-version 257)

## Chapters

- [0. 概要 (Overview)](#ch0)
- [1. 基本文法 (Basic Syntax)](#ch1)
- [2. 型システム (Type System)](#ch2)
- [3. 数値と変換 (Numbers & Conversions)](#ch3)
- [4. ブロックとスコープ (Blocks & Scope)](#ch4)
- [5. 変数と定数 (Variables & Constants)](#ch5)
- [6. フィールド (Fields)](#ch6)
- [7. Class / Struct / Interface / Trait](#ch7)
- [8. delete & invalid](#ch8)
- [9. is 演算子 (is Operator)](#ch9)
- [10. コレクション (Collections)](#ch10)
- [11. enum / bitfield enum](#ch11)
- [12. main ブロック (main Block)](#ch12)
- [13. 単独 `_` は使用不可](#ch13)
- [14. swap キーワード](#ch14)
- [15. 演算子 (Operators)](#ch15)
- [16. 例外 (Exceptions)](#ch16)
- [17. Modules / namespace / import](#ch17)
- [18. Pipes & Filters](#ch18)
- [19. Object / lock / Tick Runtime Model](#ch19)

## Key Section

- [4.2 with ブロック](#with-blocks)
- [4.2.1 with 対象と評価](#with-targets)
- [4.2.2 型名対象 with 拡張](#with-type)
- [4.3 名前解決の正式ルール](#name-resolution)
- [8.1 参照の有効性](#validity-model)
- [15.5 unbox 演算子](#unbox-operator)
- [2.4 boxing / unboxing](#boxing-unboxing)
- [2.5 関数型とラムダ](#function-types)
- [2.3.1 string 値型の観測可能な意味](#string-value-semantics)
- [5.2.2 暗黙 unbox キャスト](#implicit-unbox-cast)
- [18.2.1 Result\<T> と Error](#result-error-model)
- [18.2.2 filter の on error](#filter-on-error)
- [18.2.3 失敗値の素通し](#result-pass-through)

> edit-version: 257\
> edit-date: 2026-12-30T05:00:36+09:00

> この文書は、英語版仕様をベースにした日本語ドラフトです。\
> **null / capture** は仕様から排除します。参照には「有効」と「無効」の状態があり、`delete` と `invalid` で扱います（8章、決定0116）。\
> オブジェクトのメモリの解放は GC に任せます。\
> **with ブロックは target を 1 回だけ評価して保持し、`.Member` を `target.Member` に展開する省略記法**として定義します（ロック/timeout/特別な例外扱いはありません）。\
> さらに、任意値の受け皿として **`object`** を導入し、プリミティブ値は **box object** に boxing して保持し、unboxing は **`as` / 暗黙 unbox キャスト** により行います。\
> 文字列型 **`string`** は **値型** として扱います（2.3.1）。\
> それ以外の仕様は原文にできるだけ忠実に訳しています。

---

<a id="ch0"></a>

## 0. Overview（概要）

Aloe は静的型付けのスクリプト言語であり、シンプルで直感的な構文を目指している。\
スタックベースの仮想マシン（AloeVM）上で動作し、主に次のような目標を持つ。

- 教育用途や小規模アプリケーションで読み書きしやすいこと
- C# ランタイムおよび WebAssembly (WASM) 環境で動作すること
- `pipe` と `filter` によって、I/O と並行処理を静的型付けのまま制御できること

特徴：

- 静的型付け
  - `var` による型推論（初期化必須）
  - `let` による明示的な型指定（初期化必須）
- 値型 / 参照型
  - `struct` ... 値型
  - `class` / `object` ... 参照型
  - `string` ... 値型（2.3.1）
- GC ベースのメモリ管理（具体的なアルゴリズムは VM 実装依存）
- 参照の無効状態（`invalid`）を言語のモデルとして持つ
  - `delete` は参照変数を無効にする。その後のメンバーアクセスは例外になる（8章参照）。
  - `invalid` は代入できない（有効性の検査専用）。
- `object` と box object による boxing / unboxing
  - プリミティブ値（string を含む）を `object` に保持する場合、対応する box object に boxing される。
  - `object` からプリミティブを取り出す場合、`as` / 暗黙 unbox キャストを用いる。
  - 数値型同士の変換や文字列パースは `as` / 暗黙 unbox キャストでは行わない（2.4.2・15.1参照）。
- `pipe` / `filter` によるデータフロースタイルの設計

---

<a id="ch1"></a>

## 1. Basic Syntax（基本文法）

### 1.1 Comments（コメント）

```
// single-line comment




/* multi-line
   comment */
```

```
struct Point { field x: int; field y: int; method sum(offset: int): int { return this.x + this.y + offset; } }
function measure(point: Point): int { return point.sum(1); }
```

- `//` から行末までが行コメント。
- `/*` ～ `*/` が複数行コメント。
- 複数行コメントは、開始 `/*` から最初に現れる `*/` までをまるごとコメントとして扱う。コメントの内部に追加の `/*` や `*/` が現れても、それらはすべてコメントの一部として無視される（ネストしたコメントの構文解析は行わない）。\
  したがって、コメント内の「コメント構文」が破綻していても、いったん `/*` が始まってから最初の `*/` が来るまでは常にコメント扱いとなる。

### 1.2 Identifiers（識別子）

- 使用可能文字：英字 (A-Z, a-z)、数字 (0-9)、アンダースコア `_`
- 先頭文字は英字または `_` でなければならない。
- 大文字小文字は区別される。
- 予約語（1.3）と同じ綴りは使用できない。
- `_` 単独は識別子として使用できない。`_name` や `foo_bar` のように他の文字と組み合わせた識別子内のアンダースコアは使用できる。
- ASCII 以外の文字（日本語、アクセント付きの英字、全角の英数字、絵文字など）は識別子に使用できない。ASCII 以外の文字を書けるのは、コメント、文字列リテラル、文字リテラルの中だけで、それ以外の場所はコンパイルエラーである（決定0098）。

### 1.3 Keywords（キーワード）

予約語。名前に使えない。

```
and  as  bitfield  break  catch  class  const  construct  continue
delete  else  enum  extends  extern  false  field  finally  function
guarded  if  implements  import  in  interface  is  let  lock  main
method  namespace  new  not  or  own  owners  private  protected
public  readonly  return  sealed  static  struct  super  switch  swap  task
this  throw  trait  true  try  var  void  while  with
```

構文はないが、予約している語。名前に使えない。

```
abstract  async  case  do  for  null  throws  using
yield
```

決まった場所だけで意味を持つ語。それ以外の場所では名前に使える。`unbox` と `invalid` は、名前にすると値として読めないので、使わないこと。

```
default  drop  elseif  error  exception  filter  foreach  get  ifnot
internal  invalid  map  object  on  override  pipe  property  require
Result  set  unbox  virtual
```

- `package` は使わず、`namespace` を使用する。
- `final` は廃止され、拡張禁止には `sealed` を用いる。
- `instanceof` は廃止され、型チェックには `is` を用いる。
- `null` は仕様書から排除する。
- 短絡安全アクセス構文（例：`a?.b`）は持たない。

### 1.4 Literals（リテラル）

- 整数リテラル：`10`, `0`, `-5`, `0x1A`, `0b1010` など
- 浮動小数点リテラル：`10.5`, `0.0`, `-3.14`
- 10進リテラル：`10.12345678901234567890:d` など
- 真偽値：`true`, `false`
- 文字列：`"Hello, World!"`
- 文字：`'A'`, `'z'` など
- エスケープ：文字列では `\\`、`\"`、`\n`、`\r`、`\t`、文字では `\\`、`\'`、`\n`、`\r`、`\t`、`\0` を使える。ほかのエスケープと、文字列リテラルの途中の改行はコンパイルエラーとする（決定0124）。同じ行で閉じていない文字列リテラルと文字リテラルは、リテラルの開始位置を示すエラーにする（[決定0132](../decisions/0132-trait-property-assignment-and-unclosed-literals.md)）。
- 配列リテラル：`[1, 2, 3]`
- リストリテラル：`(1, 2, 3)`
- セットリテラル：`{1, 2, 3}`
- マップリテラル：`["key1": 10, "key2": 20]`
- enum リテラル：`EnumType.Value1`
- struct リテラル：`Point { x: 0, y: 1 }`
- オブジェクト生成：`new ClassName()`

### 1.5 Statement terminator（文の終端）

```
var x = 10;
x = x + 1;
print(x);
```

- すべての文はセミコロン `;` で終わる。
- 改行による自動セミコロン挿入は行わない。

### 1.5.1 Function completion（関数の終了条件）

- void 以外の関数では、通常終了できるすべての経路で値を返す必要がある。
- リテラル条件が `true` の `while` ループに到達可能な `break` がない場合、そのループから通常終了できない。到達可能な `break` がある場合はループを抜けられるため、その後に続く経路では関数が値を返す必要がある。
- ループ出口の解析では、到達不能な分岐にある `break` は考慮しない。たとえば `if (false)` 内の `break` は `while (true)` の通常終了経路にならない。

### 1.6 Whitespace（空白）

> <a id="subtraction-tokenization"></a>減算の字句解析（2026-11-05）：被演算子を終えるトークンの後の`-`は、隣接する空白やコメントにかかわらず減算として扱います。`n-1`、`n -1`、`n- 1`、`n - 1`は同等です。左辺がリテラル・呼び出し/getter・括弧付き式・添字式の場合も対象です。前置位置では連続する負数リテラルを1トークンとして維持し、符号付き最小値とfloatの負のゼロを保持します。`n--1`は負の1の減算であり、decrement演算子は追加しません。既存のリテラル範囲、検査付き演算、優先順位、runtime・bytecode契約は変更しません。大きな正の整数リテラルも既存の読み取りと実行時の被演算子範囲検査を維持します。

- スペース、タブ、改行はトークン区切りとして扱われる。
- 連続する空白は 1 つの区切りとみなされる。
- インデントに意味はない（Python とは異なる）。

### 1.7 Case sensitivity（大文字小文字）

- 識別子とキーワードは大文字小文字を区別する。
- キーワードはすべて小文字（`Result` を除く）。

---

<a id="ch2"></a>

## 2. Type System（型システム）

### 2.1 Primitive types（プリミティブ型）

Aloe における「プリミティブ型」は、次の 8 種類とする。

- `bool` / `boolean` - 真偽値。
- `int` - 符号付き整数。範囲は int32（-2147483648 ～ 2147483647）で、範囲外の整数リテラルはコンパイルエラー。
- `float` - 浮動小数点数。
- `decimal` - 高精度 10 進数。
- `string` - 文字列（値型。2.3.1 参照）。
- `byte` - 0-255 の符号なし整数。
- `char` - 1 文字。
- `void` - 戻り値なし（戻り値専用）。

仕様書から `null` は排除する。

### 2.2 Composite / user-defined types（合成型 / ユーザー定義型）

- 配列：`T[]`
- リスト：`T()`
- セット：`T{}`
- マップ：`map<T>` または `map<K/V>`
- `struct`
- `class`
- `enum`, `bitfield enum`
- タスク：`task`
- 万能参照型：`object`
- パイプ：`pipe<T>`（18章参照）
- 結果型：`Result<T>`（18章参照）

### 2.3 Value types / reference types（値型 / 参照型）

- 値型：
  - `int`, `float`, `decimal`, `bool`, `byte`, `char`, `string`
  - `struct`
  - `enum`, `bitfield enum`（内部表現は int32）
  - `Result<T>`（18.2.1参照）
- 参照型：
  - `class`
  - `object`
  - `task`, `pipe<T>` など

<a id="string-value-semantics"></a>

#### 2.3.1 string 値型の観測可能な意味（固定）

- **代入は値コピーとして観測される。** 実装は内部共有などの最適化を行ってよいが、その有無は仕様上観測できない。
- <strong>string は不変（immutable）</strong>であり、既存の string の内容を書き換える操作は存在しない。連結や置換は新しい string を返す。
- **比較演算子 `==` は内容比較**である（参照比較ではない）。
- **連結演算子 `+`**（決定0077）：両辺が string の場合だけ連結し、新しい string を返す。片方だけが string の式（`"n=" + 3` など）はコンパイルエラーで、暗黙の文字列変換はしない。直接WASMでも使えます（決定0081）。
- **値型に対する破棄は言語仕様として持たない。**
- `object` へ代入する場合、string は常に `String` box object に boxing される（2.4参照）。

#### object 型（万能参照型）

- `object` は、クラス・interface・trait・配列・コレクション・関数型の値と、box object に入れたプリミティブ値を保持できる特別な参照型である。struct・例外の値・enum・`Result<T>`・Task は代入できず、コンパイルエラーになる（決定0118）。
- 参照型の値は `object` へ暗黙に代入できる（参照コピー）。
- プリミティブ値（string を含む）を `object` に代入する場合、対応する box object に boxing される（2.4参照）。
- `object` から具体型 T への暗黙変換はない。
- 現行コンパイラーはifの分岐やwhile本文内で、ローカル参照の型情報を扱います。正の`x is T`検査には括弧と`and`を使え、`or`では全経路が保証する型情報だけを残します。or対象は最も具体的な共通の祖先interfaceを一意に選べる場合にまとめ、兄弟型やdiamond継承も扱います。本文直下の代入は元の宣言型で検査し、その後に一時的な絞り込みを解除します。直下のdelete・消費unboxも解除します。変更前の読み出しは絞り込みを使え、変更後は宣言型のメンバー以外に再検査かcastが必要です。入れ子のif／else-ifでは変更前と別分岐の読み出しを維持します。合流後は、その先へ進む全経路で維持された既存の型情報だけを残し、returnする経路の変更は除外します。一度だけ実行するwith本文は変更まで型情報を維持し、保持したclass／名前付きbox対象は元ローカルの変更後も使えます。同期try/catchはコンパイラーが到達可能と判定するtry経路の代入・delete・消費unboxを追跡し、catch入口ではその経路で変更される可能性があるslotの絞り込みを解除します。コンパイル時に選択されないif／else-if分岐と終端文以降は変更候補に含めません。try/catchの片方だけが後続へ進む場合は、その経路の型情報を引き継ぎ、両方が進む場合は両経路で共通する型情報だけを残します。while／foreach入口ではヘッダー・本文で変更される可能性があるローカルの既存情報を解除します。ループより前の読み出しは維持し、while条件で各反復の型情報を再確立して、入れ子の条件分岐・with・try内の変更を扱えます。本体から次の条件評価へ戻る到達可能経路がないと解析できる場合（現在は直線列、withブロック、および対応する終端if／try-catchで、外側ループへ戻る到達可能なcontinueを含まないもの。入れ子のwhile／foreachは文全体を解析上読み飛ばし、その終了後に外側の終端へ到達するかを確認します）は、初回の条件情報を本体で維持します。入れ子のwhileは条件が定数trueで、自身を抜ける到達可能なbreakがなければ後続へ進みません。さらに内側のloopのbreakや、終端経路後の到達不能なbreakはその出口に数えません。0回実行のfalse-condition出口は到達可能なbreak出口と合流し、共通の型情報だけを維持します。到達可能なcontinueまたは本体から次の条件評価へfall-throughする経路がある場合は、反復間の状態を保守的に扱います。return／再throw経路の書き込みも、外側catchがfall-throughまたはbreak／continueでloopへ合流できる場合は入口走査から除外しません。局所的な終端だけでは例外経路の書き込みを落としません。一方、例外でもloopへ再合流しないreturn／再throw／証明済みの非継続分岐は、継続する経路の型情報を破棄しません。whileの入口では、必ず終端してcontinueを持たない条件枝の書き込みが、そのwhileのbreak出口だけへ到達する場合も反復入口から除外できます。変更済みbreak状態はパーサーが後続の出口合流に保持します。入れ子loopへ向かうbreakやforeachの出口復元には適用しません。orの真分岐／andの偽分岐の合流では、選択中の真偽値にならない定数項を除外します（orのfalse項、偽条件を解析するandのtrue項）。未知の選択肢は保守的に扱います。定数の短絡評価で到達しない右辺も型検査・コード生成は行いますが、そのlocal消費はinterface型情報を破棄せず、外側catchの変更候補にも含めません。条件の証明から除外するのは、到達可能な式の経路で消費するslotだけです。loop入口の走査も、外側や入れ子のif／while条件、および代入・初期化の右辺（入れ子の呼び出し引数・配列要素を含む）から識別した短絡到達不能項を除外します。コンマで区切る引数・要素は個別に解析し、ある項の短絡を次の引数・要素へ適用しません。その他の式形状は保守的に扱います。条件結果が定数falseでも、実行される条件の副作用は維持します。0回実行の出口にはその副作用を反映し、入れ子の本体を読み飛ばす場合も、評価される条件の消費は外側loop入口の変更候補へ含めます。否定は選択する真偽を反転し、明示else本文には条件が偽のとき保証される情報を使います。外側の偽条件情報はelse-ifの条件式と各分岐にも適用し、分岐別の型情報を合流時に統合します。if/elseで両分岐が継続する場合は一意な最も具体的な共通interfaceへ合流し、片方だけが継続する場合はその終了時点のinterface型情報を、elseのない終了ガードでは偽条件が保証する正の型情報を後続処理へ引き継ぎます。共通の祖先がない場合や一意に決まらない合流とinterface交差型は未対応です。

#### Struct restrictions and copying（struct の制約とコピー）

- struct のフィールドにはプリミティブ型と他の struct のみを持てる。
- class などの参照型フィールドは持てない。
- struct の代入は常に値コピー。
- 最大サイズなどは仕様で制限しない。

#### Class vs struct（class と struct）

- class は struct をフィールドとして持てる。
- class インスタンスを別変数に代入すると参照がコピーされる（オブジェクト本体は共有）。

<a id="boxing-unboxing"></a>

### 2.4 boxing / unboxing（box object と ToXxx の正準名）

> <a id="boxing-subset"></a>boxing／非消費unboxingプロトタイプ（2026-10-13）：int、byte、char、float、decimal、string、bool／booleanは、型を限定しないobjectへの代入・引数・返却値、型付きobject[]の要素／書き込み、明示的なas objectでboxingします。毎回新しいヒープ同一性を割り当て、既存参照の代入はハンドルを共有します。推論されたprimitive配列は元の要素型を維持します。型が一致する有効なboxはas P、またはprimitive型が期待される代入・引数・返却値・配列要素・添字の文脈（primitive castの代替式を含む）で取り出せます。値を保持し、box参照を消費・変更しません。異なる型、無効参照、box構成／値不正、数値変換はInvalidCastExceptionで、ifnotは失敗時だけ評価します。box値を変更するAPIはありません。配列／class／待機引数の既存rootがGC中もboxを保持します。String値は変更不能な管理文字列で、ヒープObject辺を追加しません。runtime型名box:int、box:string等は正規primitive名を使用する1フィールドの予約記述子です。生の呼び出し元は構成・値種別・範囲を満たす必要があり、記述子は真正性を保証しません。enum／struct／pipeはboxingしません。名前付きbox型・constructor・ToXxxは以下に記載します。演算・条件式のunboxingは5.2.2に記載します。直接WASMは[決定0091](#wasm-values)で対応しました。[boxingの設計判断（英語）](../decisions/0005-primitive-boxing.md)を参照してください。以下の例はAloeBC往復後に実行します。

> <a id="named-box-subset"></a>名前付きboxプロトタイプ（2026-10-13）：組み込み参照型Integer、Byte、Char、Float、Decimal、String、Booleanは、対応するprimitive値1個のconstructorと、引数なしのToInt／ToByte／ToChar／ToFloat／ToDecimal／ToString／ToBool取り出しに対応します。constructorは既存表現の新しいboxを割り当てます。対応primitiveの代入・引数・返却値は自動boxingし、参照の別名は同一性を保持します。型を限定しないobjectから名前付き型を復元するにはas Integer等を使います。primitiveから名前付きboxへのcastは元の値種別をboxingして検査し、型不一致はInvalidCastExceptionまたは失敗時だけのifnot評価となり、数値変換しません。取り出しは有効な1フィールド・型一致boxを検査して値を保持し、参照を消費しません。7型名はclass／enum／struct宣言で予約されるため、同名のユーザー定義型は別名へ変更してください。boxの継承、非公開値のproperty／setter、異なるToXxxは未対応です。名前付きbox配列はリテラル、文脈付き空配列、添字読み書き／Length／foreach、入れ子配列に既存GC／Tick規則で対応します。型は不変で、runtime記述子box:int[]、box:string[]等に階層ごとに[]を追加し、完全一致を要求します。名前付きByte参照の文脈はbyte値を要求し、既存byteリテラル文脈を使う場合はnew Byte(255)を使用します。新しいsyscall／opcode／codec形式は追加しません。演算・条件式のunboxingは5.2.2に記載します。直接WASMは[決定0091](#wasm-values)で対応しました。[名前付きboxの設計判断（英語）](../decisions/0006-named-box-types.md)を参照してください。以下の例はAloeBC往復後に実行します。

```
function identity(value: Integer): Integer { return value; }
function main(args: string[]): int {
    let number: Integer = 42;
    let opaque: object = identity(number);
    var recovered = opaque as Integer;
    var explicitBox = new Integer(42);
    if (recovered == number and explicitBox != number and recovered.ToInt() == 42) { return 42; }
    return 0;
}
```

> <a id="box-with-subset"></a>名前付きboxのwithプロトタイプ（2026-10-13）：Integer、Byte、Char、Float、Decimal、String、Booleanと静的に型付けされた式をwith対象にできます。constructor、関数／propertyの返却値、添字要素、明示的な名前付きcastも対象です。各対象を左から右へ一度だけ評価し、root付き一時ローカルで保持します。対応する引数なしの.ToXxx()を値式で使用でき、取り出しは参照を消費せず、primitive値種別と既存の参照有効性／box構成／値検査を維持します。元の変数を再代入・deleteしても保持対象は変わりません。複数対象は既存class／enum／structと混在でき、同一ブロックの同名候補は曖昧として拒否し、入れ子では内側を優先して終了後に外側へ戻ります。ドットなしのToXxx短縮表記は追加しません。非公開値、setter、取り出し結果の破棄、box型名だけの対象、静的に型を限定しないobject対象は拒否します。objectは先に名前付きbox型へcastしてください。無効な保持参照のメンバーを読むとInvalidReferenceExceptionです。未使用の無効な対象だけでは参照先を読みません。Tick／getterでの取り出しとGCは既存規則を使用し、syscall／opcode／codec形式は追加しません。演算・条件式のunboxingは5.2.2に記載します。直接WASMは[決定0106](../decisions/0106-wasm-object-with-and-unimplemented-calls.md)から対応しています。[boxのwith設計判断（英語）](../decisions/0009-named-box-with.md)を参照してください。以下の例はAloeBC往復後に42を返します。

```
function main(args: string[]): int {
    var number = new Integer(42);
    with (number) {
        number = new Integer(7);
        return .ToInt();
    }
}
```

```
function identity(value: object): object { return value; }
function main(args: string[]): int {
    let boxed: object = 42;
    var alias = identity(boxed);
    let values: object[] = [boxed, "Aloe", true];
    let first: int = values[0];
    var second = alias as int;
    if (boxed == alias and first == 42 and second == 42 and (values[1] as string) == "Aloe" and (values[2] as bool)) { return 42; }
    return 0;
}
```

Aloe は、プリミティブ値を `object` に格納するために、各プリミティブ型に対応する **box object** を定義する。\
box object は `object` から派生し、名前は大文字で始まる英単語とする。

- `bool` / `boolean` - `Boolean`
- `int` - `Integer`
- `float` - `Float`
- `decimal` - `Decimal`
- `string` - `String`
- `byte` - `Byte`
- `char` - `Char`

#### 2.4.0 boxing の正準規則（固定）

- **プリミティブ値（string を含む）を `object` に代入する場合、必ず対応する box object に boxing する。**
- box object を `object` に代入する場合は、その参照を保持する（再 boxing はしない）。

<!-- -->

- box object は対応する値を内部に保持するが、**value プロパティは公開しない**（value は非公開）。
- unboxing は対応する **`ToXxx()`** メソッドで行う。
- ToXxx の正準名は次の通り：
  - `ToBool()`, `ToInt()`, `ToFloat()`, `ToDecimal()`, `ToString()`, `ToByte()`, `ToChar()`
- unboxing：`object` からプリミティブ値を得るには `as`（15.1）/ 暗黙 unbox キャスト（5.2.2）を用いる。

#### 2.4.1 角（変換の禁止）

- **型変換は行わない。** 例えば数値型同士の変換や文字列のパースなどは、`as` / 暗黙 unbox キャストの範囲では行わない（失敗として扱う）。

#### 2.4.2 Parse（文字列から数値への変換）

数値型同士の変換や文字列パースは `as` では行わない。\
文字列から数値への変換は、対応する box object が提供する **`Parse`** を用いる（[決定0120](../decisions/0120-standard-exceptions-and-parse.md)）。

- `Integer.Parse`（int）
- `Byte.Parse`（byte）
- `Float.Parse`（float）
- `Decimal.Parse`（decimal）

##### 2.4.2.1 共通ルール（受け付ける文字列）

- 入力は `string` とする。
- 先頭と末尾の ASCII 空白（U+0020）およびタブ（U+0009）は無視する。改行などほかの空白は無視しない。
- 文字列内部の空白は許可しない。
- 桁区切り（カンマ等）は許可しない。
- **`NaN` / `Infinity` は概念として存在しないため、これらの表記は受け付けない。**
- 解析不能な場合は `FormatException` を投げる。
- 書式は正しいが、表現可能範囲外の場合は `OverflowException` を投げる。書式の検査が先なので、書式に合わない文字列は、桁数にかかわらず `FormatException` になる。
- 戻り値を使わない `Integer.Parse(s);` だけの文はコンパイルエラーになる。

##### 2.4.2.2 Integer / Byte の書式

- 10進：`[+|-]?[0-9]+`
- 16進：`[+|-]?0x[0-9a-fA-F]+`
- 2進：`[+|-]?0b[0-1]+`
- 接頭辞は小文字の `0x` と `0b` だけとする。
- Byte は符号を許可しない（`+` と `-` は `FormatException`）。
- int は -2147483648..2147483647、Byte は 0..255 の範囲外で `OverflowException` を投げる。

##### 2.4.2.3 Float の書式

- 十進小数：`[+|-]?([0-9]+(\.[0-9]*)?|\.[0-9]+)`
- 指数部（任意）：上記に続けて `[e|E][+|-]?[0-9]+` を許可する。
- 最も近い float に丸める（同じ距離なら偶数側）。
- float の最大値を超える値と、0ではないのに0に丸められる値は `OverflowException` を投げる（3.5参照）。

##### 2.4.2.4 Decimal の書式

- 十進小数：`[+|-]?([0-9]+(\.[0-9]*)?|\.[0-9]+)`
- 指数表記は許可しない。
- 末尾の0は保つ（`"1.50"` は `1.50`）。小数点以下28桁と96ビットの整数に収まらない桁は丸める（同じ距離なら偶数側）。
- 範囲外の値と、0ではないのに0に丸められる値は `OverflowException` を投げる。

##### 2.4.2.5 Parse の戻り

- `Parse` は成功時に値を返し、失敗時に例外を投げる。
- 例外を投げない `TryParse` は設けない（決定0118）。失敗を扱う場合は `try / catch` で受ける。

<a id="function-types"></a>

### 2.5 関数型とラムダ

```
function twice(x: int): int { return x * 2; }
function makeAdder(k: int): (int) -> int { return (x: int) => x + k; }

let f: (int) -> int = twice;               // 関数の名前は値になる
let square: (int) -> int = (x: int) => x * x;
let hello: () -> void = () => print("hello");
let pick: (string, int) -> string = (s: string, n: int): string => { if (n > 1) { return s + "s"; } return s; };
print(f(21));                               // 42
```

- 関数型は `(T1, T2) -> R` と書きます。引数なしは `() -> R`、戻り値なしは `-> void` です。型の一致は構造的で、引数と戻り値の型が完全に同じ時だけ代入できます（変性はありません）。
- トップレベルの関数の名前を呼び出さずに書くと、関数の値になります。ラムダは `(x: T, ...): R => 式` か `=> { 文 }` です。引数の型は必須です。`: R` は、関数型へ代入・引数として渡す・戻り値として返す時だけ省略できます。戻り値が void で本体が式のラムダは、本体が呼び出しでなければなりません。
- ラムダは、本体が使う外側の局所変数・引数を、ラムダを作った時点の**値で**取り込みます。あとで外側の変数を変えても見えません。ラムダの中で、取り込んだ変数や、取り込んだstructのフィールド・プロパティへ代入するとコンパイルエラーです。取り込んだ変数の `delete` と `unbox` もコンパイルエラーです（変えるときは、新しい変数へ写してから変えます）。ラムダの中では `this` を使えないので、先に名前を付けます（`let self = this;`）。ラムダの本体は外側の lock を引き継ぎません（19.18）。ラムダを作る時点ですでに無効な参照を取り込んだ場合、その参照は無効なままで、ラムダの中で使うと、直接読んだ場合と同じ `InvalidReferenceException` になります（決定0099）。
- 関数の値は `f(a)`（局所変数・引数）か `x.f(a)`・`this.f(a)`（クラスのフィールド。ほかのオブジェクトのフィールドの読み取りは19章の lock の規則に従います）で呼びます。無効な関数の値を呼ぶと VmException です。関数の値どうしの `==`・`!=` は、`invalid` との比較を除いてコンパイルエラーです。
- 関数型は局所変数・引数・戻り値・クラスのフィールドに使えます。配列・List・Set・Map の要素、struct のフィールド、pipe の要素、Task のフィールドはコンパイルエラーです。直接WASMも、関数型・関数の値・ラムダ・guarded 関数型に同じ結果で対応します（決定0094の第3段）。決定0097（第4項、2026-12-19）からは、List・Set・Map を取り込むラムダと、それらを引数・戻り値に持つ関数型も使えます。無効な関数の値の呼び出しは trap です。
- VM では、関数の値は型名 `<function>` のヒープの Object です（フィールド0が関数番号、残りが取り込んだ値）。呼び出しは syscall `FunctionValueCall`（88）です。[決定0094](../decisions/0094-function-types-and-lambdas.md) を参照してください。

---

<a id="ch3"></a>

## 3. Numbers & Conversions（数値と暗黙変換）

### 3.1 int and float

- `int` と `float` を混在させた式の結果は `float` になる。
  - `int + float -> float`
  - `int - float -> float`
  - `int * float -> float`
  - `int / float -> float`

### 3.2 decimal

- `decimal` は高精度な 10 進数。
- `int` との混在式は `decimal` に昇格する。暗黙変換の精度規則を定めていないため、`decimal` と `float` の混在はコンパイルエラーとする。
- 現行コンパイラーは decimal の `+`、`-`、`*`、`/`、`%` と数値比較をサポートする。`int` と混在する演算結果も `decimal` となる。
- オーバーフロー / アンダーフロー / 精度問題は `OverflowException` として扱う。

### 3.3 enum and int

- Aloe にはキャスト構文がない。
- enum と int の暗黙 / 明示変換はいずれも禁止。
- 数値の型は `to_int`、`to_float`、`to_byte`、`to_char`、`to_decimal` でだけ変えられる（決定0080、標準ライブラリ仕様4.3）。
- enum と数値型の混在式はコンパイルエラー（bitfield enum のビット演算を除く）。
- 内部表現としては enum / bitfield enum はすべて int32。

### 3.4 byte and char

- `byte`：
  - 範囲は 0-255。
  - byte 同士の演算は許されるが、範囲外はエラーになり得る。
  - byte と int の混在式は int に昇格。
- `char`：
  - char の算術演算は不可。
  - 比較演算（`==`, `<`, `>` 等）は char 同士のみ。
  - 数値型との暗黙変換はない。

### 3.5 NaN / Infinity

- **NaN / Infinity は概念として存在しない。**
- 数値オーバーフロー/アンダーフローは NaN/Infinity ではなく例外で扱う。
- `ZeroDivisionException` は 0 / 0.0 で常に投げる。

---

<a id="ch4"></a>

## 4. Blocks & Scope（ブロックとスコープ）

ブロックは `{` と `}` で区切られ、各ブロックが新しいスコープを導入する。

- `main` ブロック
- クラス定義ブロック
- メソッド定義ブロック
- 文を書ける所に単独で書いた `{ ... }` ブロック（決定0119）

### 4.1 Static (lexical) scope and shadowing（静的スコープとシャドウイング）

```
class Sample {
    field value: int = 1;
    method foo(): void {
        var value = 2;        // フィールドをシャドウ
        print(value);         // 2
        print(this.value);    // 1
    }
}
```

- Aloe は静的（レキシカル）スコープ。
- 内側ブロックで同名変数を宣言すると、外側の変数をシャドウする。
- フィールド名とローカル変数名がぶつかった場合、ローカル変数が優先される。フィールドは `this.` で参照する。

<a id="with-blocks"></a>

### 4.2 with-blocks（メンバー省略記法）

Aloe には、同一オブジェクト（または同一値）のメンバーアクセスを簡潔に書くための `with` ブロックがある。\
本版の `with` は **省略記法のみ**を提供し、ロック、timeout、例外の特別扱い等は行わない。

```
with (user) {
    .name = "Alice";
    .age = .age + 1;
    print(.name);
}
```

- `with (target) { ... }` ブロック内では：
  - `.Member` は `(target).Member` の省略形。
  - `target` はブロックの開始時に 1 度だけ評価され、内部で保持される（再評価しない）。
- **`_` は特別扱いしない。** with 対象を表す暗黙変数は存在しない。
- `with` は短絡安全アクセス（例：`a?.b`）を提供しない。

<a id="with-targets"></a>

#### 4.2.1 with 対象と評価（target を 1 回だけ評価して保持）

`with (target)` の target は式であり、**ブロック開始時に 1 回だけ評価して保持**する。\
ブロック内の `.Member` は、保持した target へのメンバーアクセスに展開する。

##### 4.2.1.1 target の評価回数（固定）

- target 式は 1 回だけ評価される。
- 評価結果は内部的に保持され、ブロック内で繰り返し利用される。
- target 式を再評価する構文は存在しない。

##### 4.2.1.2 target の型制約（プリミティブとコンテナは禁止、構造体と型の決まった参照は許可）

- **プリミティブ型（bool/int/float/decimal/string/byte/char/void）は target にできない。**
- <strong>struct は、ローカル変数か引数であれば target にできる。</strong>フィールド、プロパティ、配列の要素、関数の戻り値の struct は、コンパイルエラーになる。入れ子の struct のフィールドは、外側の変数を対象にして `.a.x` と書く（決定0127）。
- **配列/リスト/セット/マップは target にできない（決定0118）。**
- **class・interface・trait 型の値と、`Integer` などの box object は target にできる。**`object` 型の値は、メンバーが決まらないので target にできない。

> プリミティブはプロパティ・メソッドを持たない前提であるため、`with` の対象から除外する。 struct はメンバーを持つため対象とする。

> <a id="with-properties-and-interfaces"></a>withブロックの中のプロパティとinterface（[決定0108](../decisions/0108-with-properties-and-interfaces.md)、2026-12-23）：対象がオブジェクトのとき、`.Name = 値;` は `対象.Name = 値;` と同じくプロパティ `Name` のsetterを呼びます。先に参照が有効かを確かめ、その後で値を1回だけ評価します。getterだけのプロパティへの代入はコンパイルエラーです。同じ名前のフィールドとプロパティがあるときは、そのフィールドを宣言したクラスのコードと、フィールドに代入できる `own` ブロックの中ではフィールドに代入します。interface型とtrait型の値も対象にできます。ブロックの中ではその型のメソッドとプロパティを使え、実際のオブジェクトのクラスの実装が動きます。無効な参照は、メンバーを使ったときに `InvalidReferenceException` になります。`object` 型の値にはこれまでどおりキャストが必要です。配列・List・Set・Mapの対象はまだコンパイルエラーで、オブジェクトの中のstructのフィールドへの代入（`.p.x = 値;`）もコンパイルエラーのままです。VMと直接WASMの結果は同じです。

##### 4.2.1.3 フィールドチェーン target の評価順（左から右）

target がフィールドチェーン（例：`a.b.c`）の場合、`with` は **左から右**に評価する。\
ただし、評価結果は最終的に「保持される target 値」として 1 つに確定する。

- 評価は各段階で 1 度だけ行い、同じ段階を再評価しない。
- チェーンの結果は、参照でなければならない（struct の制限は4.2.1.2参照）。

##### 4.2.1.4 ロック/timeout/特別な例外扱いは行わない（固定）

- `with` はピン止め（ロック）を行わない。
- `timeout(...)` は `with` の構文として存在しない。
- `with` には `catch` を付ける特例はない（例外処理は通常の `try/catch` を用いる）。

<a id="with-type"></a>

#### 4.2.2 Type-based with（class の static / enum の列挙子ショートカット）

通常の `with (target)` に加えて、**型名** を対象にした `with` を利用できる。

```
with (TypeName) {
    .SomeStaticMethod();
    .SomeStaticProperty = 1;
}
```

ここで `TypeName` は次のいずれか：

- `class` 型
- `enum` / `bitfield enum`

struct に static メンバーはない（決定0118）。使えるのは static プロパティ（決定0119）、static メソッド、列挙子である。static フィールドはクラスの外から使えない（7.1.2参照）ため、`.名前` でも使えない。setter のない static プロパティへの代入はコンパイルエラー。

この場合、`with` は「型コンテキスト with」として解釈される：

- `()` 内の式は実行時に値として評価されない。
  - コンパイラは `TypeName` を型として解決し、インスタンス生成などは行わない。
- ブロック内では：
  - `.Member` は `TypeName.Member` の省略形。
  - 型ベース with 内でインスタンスメンバーにアクセスすることはコンパイルエラー。

<a id="name-resolution"></a>

### 4.3 名前解決の正式ルール（曖昧ならコンパイルエラー）

Aloe は「曖昧ならコンパイルエラー」を原則とし、名前解決の探索順を次のように固定する。本節は、識別子（非修飾名）および型名の解決に適用される。

#### 4.3.1 非修飾識別子（x）の探索順

1. 現在のブロックのローカル変数 / 引数（最内側スコープから外側へ）
2. （class / struct / trait / Task の中の場合）同じ型の static フィールドとメソッド。インスタンスメソッドは、継承したものも含む
3. 同一 namespace 内のトップレベル宣言（関数 / 型など）
4. `import` により導入された名前（順序は17.2参照）

<!-- -->

- インスタンスフィールドは探索しない。`this.名前` と書く。
- メソッドを探すのは、`名前(...)` と `値 |> 名前` の呼び出しだけである。関数の値（2.5参照）として書いた名前は、メソッドを指さない。
- class のインスタンスメソッドに決まった `h()` は、`this.h()` と同じ動作をする。`virtual` メソッドは、実体のクラスの `override` が動く（[決定0128](../decisions/0128-bare-calls-act-like-this-calls.md)）。
- static なコード、フィールドの初期化子、ラムダの中で、名前がインスタンスメソッドに決まると **コンパイルエラー**（`this` がないため）。同じ名前の関数があっても、そちらは呼ばない。
- 基底クラスの static メソッドは探索しない。
- trait のメソッドの中では、その trait が宣言・取り込み・`require` するメソッドを先に探し、次に関数を探す。適用先のクラスだけにあるメソッドは、その後になる。
- `to_int` などの数値変換、`exit`、`set_error_handler`、`clear_error_handler` は、同じ名前のメソッドや関数を宣言していれば、そちらを呼ぶ（[決定0127](../decisions/0127-bare-call-lookup-and-with-targets.md)）。
- 親の namespace は探索しない。
- 同一段階で複数候補が存在する場合は **コンパイルエラー**。
- 型名と値名（変数名など）が同名で衝突し、構文から区別できない場合は **コンパイルエラー**。

#### 4.3.2 メンバー名（obj.Member）の探索

- `obj.Member` は、`obj` の静的型に基づき、該当するメンバーを解決する。
- 継承がある場合、派生型から基底型方向へ探索する。
- 同じ型の中で、同じ名前のメソッドを2つ以上宣言すると **コンパイルエラー**（多重定義はない。関数、コンストラクタ、static メソッドとインスタンスメソッドの間も同じ。7.3参照）。
- フィールド、プロパティ、呼び出し、要素のどの値の後にも、メンバーを続けて書ける。文の最後のメンバーは、`this.list.Add(x);`、`this.items[0].Name = v;`、`make().run();` のように、呼び出しか代入にできる。最後のメンバーより前は、左から順に1回だけ評価する（[決定0130](../decisions/0130-member-chains.md)）。
- `p` がstructのフィールドのとき、`this.p.x = v;` はそのフィールドの `x` だけを変える。先に値を評価し、その後で `p` を読み、変更して書き戻す。フィールド `p` への書き込みの規則（`readonly`、`guarded`、`own`）に従う。
- プロパティ、メソッド、関数が返したstructのメンバーへの代入は、コピーへの代入になるので **コンパイルエラー** とする。

#### 4.3.3 with ブロック内の .Member

- `.Member` は、最内側の `with` から外側へ探索し、最初に見つかったメンバーを使う（4.2参照）。
- 対象は、1組の括弧の中にコンマで区切って複数書ける：`with (a, b) { ... }`。2つ以上の対象が同じ名前のメンバーを持つとき、`.Member` は **コンパイルエラー** になるので、`a.Member` と書く。`with (a), (b)` という形はない（[決定0127](../decisions/0127-bare-call-lookup-and-with-targets.md)）。

---

<a id="ch5"></a>

## 5. Variables & Constants（変数と定数）

### 5.1 var（型推論。初期化必須）

```
var i = 10;
var f = 10.5;
var s = "Hello";
var c = 'A';
var arr = [1, 2, 3];
var lst = (1, 2, 3);
var st  = {1, 2, 3};
var mp  = ["key": 10];
var fb  = new FizzBuzz();
```

- **`var` は型推論に使い、初期化が必須**である。例外は、参照型の `var x: T;` だけである（5.2.1）。
- `var x;` はコンパイルエラー。
- `var x: T = ...;` のような型注釈付き var 宣言は行わない（明示型は let を用いる）。
- `object` 型の式を右辺に置いた場合、推論結果の型も `object` になる。

```
function SomeFunc(): object {
    return 123;      // boxing: Integer
}




function main(args: string[]): int {
    var x = 1;            // int
    var a = 123;          // int
    var v = SomeFunc();   // object
    return 0;
}
```

### 5.2 let（明示的な型。初期化必須）

```
let i: int = 10;
let f: float = 10.5;
let d: decimal = 10.12345678901234567890:d;
let s: string = "Hello, Aloe!";
let c: char = 'A';
let b: byte = 255;




let arr: int[] = [1, 2, 3];
let lst: int() = (1, 2, 3);
let st : int{} = {1, 2, 3};
let mp : map<string/int> = ["key": 10];
```

- `let` には型注釈が必須。
- **`let` も初期化が必須**である。
- `let x: T;` はコンパイルエラー。
- `var`・`let` の変数、引数、`foreach` の変数は、再代入できる。`foreach` の変数に代入しても、元のコレクションと次の反復は変わらない。再代入させない名前には `const` を使う（決定0124）。

### 5.2.1 初期化しない参照

参照型の変数は、`var x: T;` の形で初期化を省略できる。その参照は **invalid** になる（初期化していない参照と `invalid` は区別しない）。

```
var obj: Foo;        // OK（初期化していない参照）
obj.Value;           // 実行時の例外（InvalidReferenceException）
```

- 値型の変数の初期化は省略できない（`var x: int;` はコンパイルエラー）。
- 無効な参照のメンバーを使うと **InvalidReferenceException** を投げる。

<a id="implicit-unbox-cast"></a>

### 5.2.2 暗黙 unbox キャスト（非消費）

> <a id="operator-unboxing-subset"></a>演算・条件式の暗黙unboxingプロトタイプ（2026-10-14）：算術、大小比較、primitive／参照の比較は型が一致するboxを非消費で取り出し、別名を変更しません。名前付きboxは自身のprimitive種別を使用し、型を限定しない参照は相手のprimitive／名前付きbox型、または固定された数値の期待結果型を使用します。型文脈のないopaque参照同士の数値演算は拒否します。明示asで型を指定してください。int専用のbit演算・shift・補数はopaque参照へint文脈を与えますが、名前付きByte等の非intは拒否します。取り出した後のbyte／int／float／decimal演算は既存の昇格規則を使います。取り出し自体は変換や文字列解析をせず、decimal／float混在も拒否します。if／while、not、and／orはbool文脈です。式を左から右へ一度ずつ評価し、左の取り出し失敗時は右の副作用を実行しません。短絡評価では選ばれない右式とcastを実行しません。名前付きboxを含む参照同士の==／!=はObjectId同一性比較を維持し、primitiveと参照の組み合わせでは値を取り出して比較します。invalidとの比較は有効性検査を維持します。無効・不一致boxは既存の暗黙asと同じInvalidCastExceptionで、元参照を保持します。配列／class／関数／GC root、Tick／getterの読み取り規則を維持します。String／Char／Booleanは対応済みのprimitive比較・論理演算だけに対応し、文字列連結や数値解析は追加しません。syscall／opcode／codec形式は変更せず、実行時種別からの動的推論は未対応です。直接WASMのboxは[決定0091](#wasm-values)で対応しました。[演算unboxingの設計判断（英語）](../decisions/0010-operator-condition-unboxing.md)を参照してください。以下の例はAloeBC往復後に42を返します。

```
function main(args: string[]): int {
    var number = new Integer(40);
    let increment: object = 2;
    var enabled = new Boolean(true);
    var alias = number;
    if (enabled and number == alias and number != invalid) {
        var total = number + increment;
        if (total == 42 and number == 40) { return total; }
    }
    return 0;
}
```

期待される型がプリミティブ型 `P` に固定できるコンテキストでは、式 `E` に対して **暗黙 unbox キャスト** を許可する。\
暗黙 unbox キャストは **参照を消費しない**。

暗黙 unbox キャストが許可される代表的なコンテキスト：

- `let x:P = E;`（初期化）
- `x = E;`（代入。`x` の型が `P`）
- `return E;`（関数の戻り値型が `P`）
- `f(E)`（引数型が `P`）

<!-- -->

- 算術・比較・条件式でも、型が一致する box を取り出す（例：`E + 1`、`if (E)`）。型が一致しなければ `InvalidCastException` を投げる。

暗黙 unbox キャストは意味的には `E as P` と等価であり、失敗時は `InvalidCastException` を投げる。 `ifnot` による代替値指定は、明示 `as`（15.1）でのみ行える。

```
let o: object = 123;   // boxing: Integer
let i: int = o;        // OK（暗黙 unbox キャスト） == (o as int)
```

- 成功条件：
  - `E` がプリミティブ `P` の値である。
  - または `E` が対応する box object（例：`Integer`）であり、`ToXxx()` で取り出せる。
- **型変換は行わない。** 数値型同士の変換や文字列パース等は行わず、該当しなければ失敗とする。

### 5.2.3 推奨（as / 暗黙 unbox）

- 失敗を分岐で扱いたい場合は `as P ifnot ...` を推奨する。
- 短く書きたい場合は暗黙 unbox キャストを許可するが、失敗時は例外となる。

### 5.3 Constants（const）

```
const MaxCount: int = 100;
const Pi: float = 3.14159;
const AppName: string = "Aloe VM";
```

- `const` 変数は再代入不可。
- const には型注釈が必須。
- トップレベルの `const`（決定0121）：型は `int`・`bool`・`byte`・`char`・`float`・`decimal`・`string`。初期値は、コンパイル時に決まる式（リテラル、ほかのトップレベルの `const`、コンパイル時に決まる標準の定数、それらの演算）に限る。計算の規則は実行時と同じで、桁あふれや0での除算はコンパイルエラーとする。
- トップレベルの `const` どうしは、宣言の順序やファイルに関係なく参照できる。循環はコンパイルエラーとする。
- トップレベルの `const` の公開範囲と名前解決は、関数と同じ（`import`、完全修飾名、`internal`。17章）。同じ名前空間の関数や型と同じ名前は使えない。ローカル変数と引数は、同じ名前の `const` を隠す。
- トップレベルの `const` は、使う場所に値のリテラルを書いた場合と同じに扱う。`int` の `const` は、0～255なら `byte` の変数に代入できる。パイプラインの条件と `map` の式でも使える。

> <a id="local-scalar-const-subset"></a>ローカルscalar constの実装範囲（2026-11-04）: `const name: T = expression;` は型注釈と初期化式を必須とし、int・bool/boolean・byte・char・float・decimal・stringに対応する。宣言へ実行が到達するたびに初期化式を1回評価し、通常の型指定letと同じ変換・値域検査・例外規則を使う。コンパイル時評価は要求しない。値の読み取り・コピーは通常どおり行えるが、再代入と`swap`のどちらかの対象にすることは、`swap(name,name)`も含めて拒否する。内側の同名宣言は別の束縛で、初期化式では外側の値を参照する。名目型・参照型・コレクション・pipeの定数は対象外。直接WASMは既存のint/bool/byte/char/floatのみで、stringは決定0081、decimalは[決定0091](#wasm-decimal)で対応した。深い不変性の保証やopcode・syscallの追加は行わない。[決定0041](../decisions/0041-local-scalar-const.md)を参照。

---

<a id="ch6"></a>

## 6. Fields（フィールド宣言）

class / struct のフィールドは `field` キーワードで宣言する。

```
class Sample {
    private field count: int = 0;
    readonly field id: int;




    construct(id: int) {
        this.id = id;
    }
}
```

- `field` ... 通常のフィールド。
- `readonly field` ... コンストラクタ内のみ代入可、それ以降は読み取り専用。
- **class の変数 member は public にできない。** `public field` はコンパイルエラーとする。
- class の member variable は Object 自身が所有する非公開状態であり、外部 Object から直接 Read / Write できない。
- class の状態を外部へ公開する場合は `public property` を使用する。
- struct は値型であり、本章の Object ownership の規則は class instance に適用する。
- フィールド初期化を省略した場合は、コンストラクタで必ず初期化されなければならない（未初期化は許可しない）。
- class では、値型・pipe・関数型のフィールドが、コンストラクタが正常に終わるすべての経路で代入されていなければコンパイルエラーとする（決定0115）。ループの本体の中だけの代入は数えない。コンストラクタが同じ class のメソッドか setter を使う場合は、それらが代入するフィールドを代入済みとみなす。代入していない参照のフィールドは無効な参照になる。

> <a id="readonly-scalar-class-field-subset"></a>classのscalar readonly field（2026-11-04）: `readonly field name: T;` はint・bool/boolean・byte・char・float・decimal・stringのインスタンスfieldに対応する。宣言元classのconstructor内の`this.name = expression;`だけ代入でき、constructor内の複数回代入は許可する。method・constructorの補助method・getter・継承元fieldに対する派生constructor・`with`経由の書き込みは拒否する。読み取りには既存の可視性・getter規則を適用する。参照型・コレクション・pipe・enum・struct・staticのreadonly fieldと、method・property・constructorへのreadonly指定は未対応。field初期化式はこの時点では未対応で（決定0075で追加。下記参照）、classの確実な初期化の検査・深い不変性・runtimeによる書き込み禁止は追加しない。従来はreadonlyを受け付けても保持していなかったが、今回から代入を検査する。[決定0042](../decisions/0042-readonly-scalar-class-fields.md)を参照。

> <a id="readonly-class-field-types"></a>採用0048のclass readonly field（2026-11-10）：既存のenum・struct・pipe以外のheap参照型を、先行する7種類のscalar型へ追加します。readonlyのfield自体の代入・delete・消費unboxは、宣言元constructorのthis.fieldだけに許可し、constructor内の複数回代入を維持します。method・getter・setter・派生constructor・withからの置換や無効化は拒否します。コピーした参照は通常の別名で、そのローカル変数のdelete/unboxはfieldを消しません。参照先のobjectやcollectionの内容は変更でき、structのコピーの変更は保存値へ反映しません。class内structの入れ子代入構文・field初期値・初期化や非nullの保証・structのreadonly field・static状態・pipe・直接WASMは追加しません。既存runtime・GC・opcodeの動作は維持します。決定0048を参照してください。

> <a id="field-initializers"></a>フィールド初期化子とstructのreadonlyフィールド（決定0075、2026-12-01）:

```
class Settings {
    field retries: int = 3;
    readonly field name: string = "default";
    construct(name: string) { this.name = name; }   // 初期化子が先に実行される
}
struct Point {
    readonly field x: int = 0;
    field y: int = 0;
}
var p = Point { y: 2 };   // xは初期化子の値
```

- classとstructのインスタンスフィールド（readonlyのフィールドを含む）に `field 名前: 型 = 式;` を書ける。
- class: 初期化子は各コンストラクタの本体より前に宣言順に評価する。継承では、基底の型から順に、その型の初期化子とコンストラクタを実行する（`super` は7.3）。コンストラクタのないclassは `new` のときに評価する。この場合の `new C()` は、そのclassと、コンストラクタのない基底のclassのフィールドがすべて初期化子を持つ必要がある。
- struct: 初期化子はコンストラクタの本体より前に宣言順に評価し、そのフィールドは初期化済みとして扱う。struct literalでは初期化子を持つフィールドを省略できる。省略したフィールドの初期化子はliteralに書いた値のあとに宣言順に評価し、書いたフィールドの初期化子は評価しない。コンストラクタのないstructの `new S()` は、すべてのフィールドが初期化子を持つ必要がある。
- 初期化子からは `this`、インスタンスのメンバー、コンストラクタの引数を参照できない。classの初期化子はその型のstaticのコードとして扱い、その型のstaticフィールドを直接参照できる。
- 初期化子を持つreadonlyのフィールドにも、そのコンストラクタで `this.x` により代入し直せる。
- pipeのフィールド、Taskのフィールド、例外型のフィールドは初期化子を持てない。
- structの `readonly field`: 代入できるのは、そのstructのコンストラクタ内の `this.x` だけとする。それ以外の代入はコンパイルエラーとする（ローカル変数、`with` ブロック、配列の要素、途中または末尾にreadonlyのフィールドを含む入れ子のパス。コピーした値に書き込むコンストラクタ内の `this.a.b` も含む）。初期化子とstruct literalでの指定は初期化として許可する。
- pipeのreadonlyフィールドは拒否のままとする（決定0048）。pipeは消費されると状態が変わるため、readonlyの束縛にできない。

---

<a id="ch7"></a>

## 7. Class / Struct / Interface / Trait

### 7.1 class

```
class Player {
    private field hp: int;




    construct(hp: int) {
        this.hp = hp;
    }




    public property HP: int {
        get {
            return this.hp;
        }
    }
    public method damage(amount: int): void {
        this.hp = this.hp - amount;
    }




    private method calculateDamage(value: int): int {
        return value * 2;
    }
}
```

- class は参照型。
- `sealed class` は `extends` による継承不可。
- 単一継承のみサポート。
- Mutable State は Object が所有し、その Object 自身だけが member variable を変更できる。
- 外部 Object は状態取得に `public property`、状態変更要求に `public method` を使用する。public method は呼んだ場所ですぐ実行する（決定0088）。

> <a id="async-removed-status"></a>決定0088の段階5b（2026-12-08）で、`async`、CallBuffer、Tick Quiescence と、3種類の `on error`（クラスの `on error`・`static on error`・Task の `on error`）および `CallBuffer.onError` を削除しました。メソッドに `async` を書くか、`on error` のいずれかを書くと、外すよう案内するコンパイルエラーになります。`async` は予約語として残します。メソッドはすべてC#と同じく呼んだ場所で実行し、例外は呼び出し元へ伝わります。この仕様書の日付付きの実装の注記で、async 呼び出し・積まれた引数・async の境界に触れているものは、この段階より前のモデルの記録です。通常の同期の呼び出しとして読んでください。

#### 7.1.1 public property（instance）

- `public property` は Object instance の状態を外部 Object から同期的に取得するための Query とする。
- classのinstance public propertyは、getterの後に決定0047の同期scalar setterを宣言できる。`player.HP = 100;` のような外部代入にはsetterが必要で、getterのみのpropertyへの代入はコンパイルエラーとする。
- getter は今の状態を読む。書き込みはすぐに見える（決定0088）。
- クラスの中のコードは、自分のクラスと基底クラスのプロパティを `this.Name` で読める。フィールドとプロパティが同じ名前のとき、`this.Name` はフィールドを指す（[決定0131](../decisions/0131-read-own-properties-through-this.md)）。
- getter の規則はメソッドと同じである。フィールド、配列の要素、List、Set、Map に書き込め、`delete` と `unbox` で参照を消費でき、それらをする関数も呼べる（決定0124）。外から見える状態を変えないように書くことを勧める。

#### 7.1.2 public static property

- `public static property` は型の static context に属し、特定の Object instance には属さない。
- `TypeName.Property` の `TypeName` は型 / static 名前空間として解決し、Object Reference として評価しない。
- public static property は getter に加えて setter を定義できる。代入 `TypeName.Property = value;` は setter を同期的に実行する。
- static property setter は、public static method と同じく呼んだ場所ですぐ実行する。
- setter accessor 内では代入値を暗黙の `value` として参照できる。

<strong>static状態（決定0069）。</strong>型のstatic状態は「その型という1つのObjectの状態」として扱い、Objectのフィールドと同じ規則に従う。

- 宣言: `static field 名前: 型 = 初期値;` と `static readonly field 名前: 型 = 初期値;`。初期値は必須である。staticフィールドは `public` にできず、Taskは宣言できない。現在保持できる型は `int`・`bool`・`byte`・`char`・`float`・`decimal`・`string`・enum である。
- 初期化: `main` の最初の文の前に、各型のstaticフィールドを宣言順に1回だけ初期化する。`static readonly field` は初期化後に代入できない。
- 所有者: staticフィールドを直接使えるのは、その型のstaticメソッドとstatic propertyのアクセサだけである。その型のインスタンスメソッドを含む他のコードは、public static propertyとpublic staticメソッドを使う。`TypeName.field` はコンパイルエラーである。
- 見え方（決定0088の段階5c）: static field への書き込みは、他のコードから呼んだ static property の getter を含め、すぐにすべての読み手から見える。Tick が失敗しても、書いた内容は元に戻さない。
- 同時実行: Tick中、static状態を持つ1つの型のstaticメソッドとstatic propertyのアクセサは1つずつ順に実行する。異なる型どうしは並列に実行され得る。
- トップレベルのグローバル変数は設けない。トップレベルには `const` だけを許す。

```
class Display {
    static field windowMode: bool = false;
    public static property WindowMode: bool { get { return windowMode; } set { windowMode = value; } }
    public static method toggle(): void { windowMode = not windowMode; }
}

Display.WindowMode = true;     // main内: 直ちに確定
Display.toggle();              // 呼んだ場所ですぐ実行（決定0088）
```

#### 7.1.3 public / private / protected instance method

- public・private・protected のインスタンスメソッドは、どれもC#と同じく呼んだ場所ですぐ実行し、戻り値を持てる（決定0088）。public のメソッドはほかの Object から呼べる。
- 引数と戻り値の型の規則は、公開範囲によらず同じである（オブジェクト・配列・enum・struct も使える）。
- 再帰は、public メソッドどうしの相互再帰も含め、C#と同じく許す。
- メソッドが投げた例外は呼び出し元へ伝わり、`try` / `catch` で受けられる。
- `async` は決定0088で削除した。書くとコンパイルエラーで、将来別の意味で使う可能性があるため予約語として残す。

#### 7.1.4 static method

- static method は呼んだ場所ですぐ実行し、戻り値を持てる（決定0088）。引数と戻り値の型はインスタンスメソッドと同じ規則に従う。

**extern static method（決定0085）。**`extern static method 名前(引数): 型;` は、本体を組み込み側が .NET で実装する static メソッドを宣言する。`extern` は予約語である。

- extern static method は public の同期メソッドであり、呼び出す側からは普通の static メソッドと同じに使う（`Input.isDown(Key.F11)`）。本体を持たず `;` で終わる。1つのクラスに普通の static メソッドと extern メソッドを混ぜて書ける。
- インスタンスメソッド・property・field への `extern`、および private・protected・virtual・override・guarded との組み合わせはコンパイルエラーである。Task は extern メソッドを宣言できない。
- 引数と戻り値に使える型は `int`・`float`・`bool`・`string`・enum で、戻り値は `void` でもよい。enum は .NET 側へ整数または .NET の enum として渡す。
- 実装は、クラスの名前空間付きの名前とメソッド名で結び付ける（`neon.Input.isDown`。名前空間がなければ `Clock.now`）。組み込み側は VM を作るときに実装を登録する。VM はモジュールを読み込むとき、プログラムが呼ぶ extern メソッドがすべて型の合う実装で登録済みかを確かめ、そうでなければ VM を作らず、足りない名前・合わない名前をすべて並べたエラーにする。どこからも呼ばれない extern メソッドには実装は要らない。
- 呼び出しは呼んだ場所で同期に実行する（決定0067）。実装が投げた例外は `HostException`（Message は「.NETの例外の型: 内容」）となり、`try` / `catch` で捕まえられる。同時に呼ばれても安全かどうかは実装側の性質である。
- 直接WASMでは、extern メソッドはホストの import になる（決定0086、[ホストの import の注記](#wasm-host-imports)）。

```
namespace neon;
enum Key { Left, Right, F11 }
class Input {
    extern static method isDown(key: Key): bool;
    extern static method mouseX(): float;
}
```

#### 7.1.5 constructor

- `new` に伴う constructor は同期実行し、Object を完全初期化した後に Object Reference を caller へ返す案を推奨する。
- constructor はほかの Object のメソッドを呼べる。その呼び出しは呼んだ場所ですぐ実行する（決定0088）。
- constructor の中で、`this` を関数やメソッドへ渡せる。constructor から `virtual` メソッドを呼ぶと、作成中のクラスの実装が動く（決定0124）。
- 代入する前の参照型のフィールドは、無効な参照である。値の型のフィールドを代入する前に読むのはプログラムの誤りで、実行時エラーになる。そのエラーを `catch` で捕捉できるかは規定しない（決定0124）。

### 7.2 struct

> <a id="struct-catch-initialization"></a>コンストラクターの例外経路（2026-10-20）：到達可能な各catchは、tryの直前に確実に初期化されたフィールドから開始します。tryの正常経路だけで代入したフィールドは、catch内で初期化済みとして読めません。try/catchの後では、継続するすべての到達可能経路で初期化されたフィールドだけを初期化済みとします。到達不能と証明されたcatchは初期化を成立させず、継続しない経路は継続経路の合流を弱めません。

> <a id="struct-subset"></a>現行struct基礎実装（2026-10-12）：`struct`／`sealed struct` とfield宣言、`Point { x: 1, y: 2 }` 形式のリテラル、ローカル経由のフィールド読み書き（入れ子を含む）、代入・関数引数／戻り値・classフィールド・メソッド引数の値コピーに対応します。フィールド型はint、byte、char、float、decimal、bool、通常／bitfield enum、他のstructです。リテラル、フィールド代入、constructor、メソッド引数／戻り値、getterではコンパイラーがenum型の同一性を検査し、整数や別のenum型への置き換えを拒否します。実行時のenumフィールドは既存の符号付きint32整数表現を使用するため、VM命令やAloeBC形式の変更は不要です。全フィールドを一度ずつ初期化し、初期化式は記述順に一度ずつ評価します。空structとstruct型の前方参照は許可し、参照型フィールドと再帰的レイアウトは拒否します。intフィールドはint32範囲を検査します。内部表現は参照フィールドを持たない不変スナップショットとし、フィールド更新時に新しい値を作って入れ子の経路を再構成します。境界ごとに可変領域を複製する方式よりコピー漏れを防ぎやすく、仕様の値コピーを保てるためこの方式を採用します。同期construct(...)とnew Type(...)に対応します。constructorは順次実行するthis.field代入で全フィールドを初期化し、ローカル変数宣言と関数呼び出し、初期化済みフィールド（入れ子を含む）の読み取り・再代入が可能です。引数型はフィールドと同じprimitive／struct型に限定し、呼び出し引数は左から右へ一度ずつ評価して値コピーを保ちます。初期化漏れ、未初期化読み取り、constructor／引数名の重複、引数の型・個数不一致は拒否します。constructor内のif/else、while、foreachに対応し、初期化済みフィールドを全経路で照合します。分岐合流後はすべての継続経路で初期化されたフィールドだけを既知とします。while／foreachは0回実行の可能性があるため、ループ本体内だけの代入はループ後の初期化として数えません。未初期化フィールドの読取は拒否します。constructor内では`return;`による早期returnを許可し、その地点までに全fieldが初期化済みであることを検査します。`this.field.path = expression`形式の入れ子代入は、親fieldへ完全なstruct値を代入した後に許可し、不変値を再構成します。未初期化の親fieldへの入れ子代入と、値を返すreturnは拒否します。constructorがない空structはnew Empty()を許可し、フィールドがある場合はconstructorまたは全フィールドリテラルを使用します。constructorを完成した不変値を返す通常の同期関数へ変換するため、既存VM・AloeBC形式を変更せず値コピーを保ちます。structローカルを対象にしたwithブロックでは、単一または複数のローカルからフィールドを読み書きでき、入れ子の読み書きにも対応します。同期`.method(...)`呼び出しとgetter-onlyの`.Property`参照にも対応します。voidメソッドは文として呼び出し、void以外の結果は値として使用します。値の式では、struct型の結果や入れ子フィールドから、さらにフィールド・プロパティ・void以外を返すメソッドを参照できます。呼び出しとgetterは先行するフィールド更新を含む対象ローカルの現在値を読み取り、引数は左から右へ一度ずつ評価します。名前解決は内側のブロックを優先し、同じブロック内で名前が重複した場合はメンバー種別が異なってもエラーにします。プロパティへの代入は、setterのあるプロパティに限ります（決定0107）。代入時は不変スナップショットを再構成して対象ローカルへ書き戻すため、別の値コピーには影響しません。structローカル以外の式や一時値をターゲットにするwithと、constructor内のwithは拒否します。同期structメソッドは`method name(parameters): Type`で宣言し、structローカルの`value.method(...)`またはメソッド内の`this.method(...)`／`method(...)`で呼び出せます。引数とvoid以外の戻り値はint、byte、char、float、decimal、bool、通常／bitfield enum、structに対応し、メソッドのvoid戻り値も許可します。`this.field`と入れ子フィールドの読み取りに対応します。struct値は値渡しのためメソッドは読み取り専用で、`this`やそのフィールドへの代入は拒否します。`public property Name: Type { get { ... } }`形式のpublic getter-only structプロパティに対応します。structローカル、`this`、struct型を返すプロパティの結果からプロパティを読み取ると同期getterを呼び出します。getterはprimitive、enum、structを返せ、返却structは値コピーを保ちます。継承、レイアウト注釈は未対応です。setterと比較は、後の注記（決定0107）で説明します。直接WASMは決定0091から対応しています。以下のconstructor例、with例、メソッド例、プロパティ例は現行コンパイラーで対応します。

```
struct Point {
    field x: int;
    field y: int;




    construct(x: int, y: int) {
        this.x = x;
        this.y = y;
    }
}
```

```
struct Point { field x: int; field y: int; }
function move(point: Point): Point {
    with (point) {
        .x = .x + 1;
    }
    return point;
}
```

```
struct Point {
    field x: int; field y: int;
    public property Sum: int { get { return this.x + this.y; } }
    public property Shifted: Point { get { return Point { x: this.x + 1, y: this.y + 1 }; } }
}
function main(args: string[]): int {
    var point = Point { x: 10, y: 20 };
    var shifted = point.Shifted;
    return point.Sum + shifted.x;
}
```

> <a id="struct-setters-and-equality"></a>structのプロパティのsetterと比較（[決定0107](../decisions/0107-struct-setters-and-equality.md)、2026-12-22）：structのプロパティには、`get { ... }` の後に `set { ... }` を書けます。setterは新しい値を `value` で受け取り、`this.field`、入れ子のフィールド、setterのあるほかのプロパティへ代入できます。`return;` で途中で終えることもできます。`p.X = 値;`、`p.inner.X = 値;`、`with` ブロックの `.X = 値;` は、その変数だけを変え、コピーした値は変わりません。setterが例外を投げたときは、変数は元の値のままです。setterの中でもreadonlyのフィールドには代入できません。structのconstructorの中では、そのstruct自身のプロパティに代入できません。`p.Property.field = 値;` は、プロパティがコピーを返すため拒否します。`==` と `!=` は、同じstruct型の2つの値を、入れ子のstructも含めて、フィールドごとの `==` で比べます。両辺は左から右へ一度ずつ評価します。ほかの比較演算子、異なるstruct型、例外、`Error`、`Result` の比較は拒否します。直接WASMも同じ結果になります。

```
struct Point {
    field x: int; field y: int;
    public property X: int { get { return this.x; } set { if (value >= 0) { this.x = value; } } }
}
function main(args: string[]): int {
    var first = Point { x: 1, y: 2 };
    var second = first;
    second.X = 5;
    if (first == second) { return 0; }
    return second.X;
}
```

```
struct Point {
    field x: int; field y: int;
    public property Sum: int { get { return this.x + this.y; } }
    method shifted(delta: int): Point {
        return Point { x: this.x + delta, y: this.y + delta };
    }
    method report(value: int): void { print(value); }
}
function main(args: string[]): int {
    var point = Point { x: 10, y: 20 };
    with (point) {
        .x = .x + 1;
        .report(.Sum);
        return .shifted(1).Sum;
    }
}
```

```
enum Color { Red, Blue }
bitfield enum Feature { Read, Write }
struct Options {
    field color: Color; field features: Feature;
    construct(color: Color, features: Feature) { this.color = color; this.features = features; }
    public property Color: Color { get { return this.color; } }
    public property Features: Feature { get { return this.features; } }
    method add(value: Feature): Feature { return this.features | value; }
    method choose(value: Color): Color { return value; }
}
function main(args: string[]): int {
    var original = new Options(Color.Red, Feature.Read);
    var copy = original;
    with (copy) {
        .color = Color.Blue;
        .features = .add(Feature.Write);
        if (.Color != Color.Blue or .Features != (Feature.Read | Feature.Write) or .choose(Color.Red) != Color.Red) { return 0; }
    }
    if (original.Color == Color.Red and original.Features == Feature.Read) { return 42; }
    return 0;
}
```

- struct は値型。
- フィールドはプリミティブ型か他の struct に限定（参照型フィールドは禁止）。
- struct のコピーは常に値コピー。
- struct の継承はサポートしない（`sealed struct` は「拡張禁止」マーカー）。

### 7.3 Inheritance and sealed

```
class Base {
    method foo(): void { }
}




class Derived extends Base {
    method bar(): void { }
}




sealed class FinalDerived extends Base {
}
```

基底クラスのコンストラクタは `super(引数);` で呼び出す（決定0122）。

```
class Shape {
    field name: string;
    construct(name: string) { this.name = name; }
}
class Circle extends Shape {
    field radius: int;
    construct(radius: int) {
        super("circle");
        this.radius = radius;
    }
}
```

- `super(引数);` は、派生クラスのコンストラクタの最初の文にだけ書ける。基底のコンストラクタに引数がある場合は必須で、ない場合は省略できる。省略すると、引数なしで呼び出す。
- 基底のコンストラクタに引数があるのに、派生クラスにコンストラクタがない場合や `super(引数);` がない場合は、コンパイルエラーとする。
- 引数では `this` とインスタンスのメンバーを使えない。コンストラクタの引数、関数、staticのメンバーは使える。
- 実行の順序: `super` の引数、基底の初期化子とコンストラクタ、このクラスのフィールドの初期化子、コンストラクタの残りの文。
- `super` で基底のメソッドやプロパティを呼び出すことはできない。

型の宣言の順序（[決定0129](../decisions/0129-types-in-any-declaration-order.md)）：

- class・interface・trait・例外は、使う場所より後で宣言してよい。`extends`・`implements`・`with`・例外の基底、フィールド、引数、戻り値の型のどれでも同じである。2つのクラスが互いをフィールドの型に使える。
- `extends`・`implements`・`with`・例外の基底が循環すると、コンパイルエラーとする。
- static フィールドの初期化は、基底の型が後で宣言されていても、宣言順のままである（7.1参照）。

同じ名前のメンバー（決定0124）：

- 多重定義はない。同じスコープに同じ名前の関数を2つ宣言できず、クラスのコンストラクタは1つまでで、同じ名前の static メソッドとインスタンスメソッドも宣言できない。
- 基底クラスのメソッドと同じ名前のインスタンスメソッドは、`virtual` メソッドを `override` する時だけ宣言できる。基底クラスの `private` メソッドと同じ名前も使えない。
- static メソッドは、基底クラスの static メソッドと同じ名前で宣言できる。フィールドとプロパティは、基底クラスのものと同じ名前では宣言できない。
- `virtual` と `override` は、`public` のインスタンスメソッドにだけ付けられる。`override` したメソッドは、さらに派生したクラスで `override` できる。`override` の中から基底クラスの実装は呼べない。

### 7.4 interface

> <a id="interface-catch-shadowing"></a>順序付き型catchの経路（2026-10-20）：後続catchの型が先行catchの型に包含される場合、その後続catchは到達不能です。同じ型の繰り返しやcatch(Exception)後のcatch-allも含みます。後続catchも構文解析・型検査を行いますが、その書き込み・消費・return/break/continue経路・コンストラクター初期化は継続経路の合流から除外します。ネストしたhandlerの書き込み走査とループ制御移動の分類にも同じ規則を適用します。後続型のほうが広い場合や兄弟型の場合は、保守的に到達可能として扱います。一般のtry本体が送出する例外型そのものを推論する規則ではありません。実行時のcatch順序と出力するhandler表は変更しません。

> <a id="interface-decimal-initializer-flow"></a>decimal定数初期化の解析（2026-11-03）: decimal型を明示したlet宣言と型推論するvar宣言では、decimalリテラルと括弧に対する +, -, \*, / の非例外経路、または評価順で最初のゼロ除算・overflowを区別する。乗除算のunderflowもVMと同じoverflowとして扱う。符号付きリテラルの通常の構文規則は変えない。完全に解析できる非例外の定数式は、字句スコープの影隠し解析にdecimal型を供給できる。変数演算、混合型、代入は保守的に扱い、decimal値の伝播は追加しない。

> <a id="interface-decimal-assignment-flow"></a>既存decimal変数への代入（2026-11-03）: decimalリテラル、括弧、+, -, \*, / から成る完全な式について、VMの値演算を共有する評価器が正常終了を示す場合だけ、独立した非例外の代入と判定する。代入先の型は分岐・ループ内の影隠しを含む字句スコープから解決する。未知またはobject型の代入先、変数演算、混合型、メンバー・添字への書き込み、例外が起こり得る式は保守的に扱う。decimal代入の例外型解析や入れ子の例外処理済み判定までは拡張せず、実行時・バイトコード・値伝播は変更しない。

> <a id="interface-decimal-constant-comparison-flow"></a>decimal定数式を含む比較（2026-11-03）: 既存の非例外比較の解析は、左右の各項について、decimalリテラルの +, -, \*, / から成る完全な式をVMの値演算で評価し、正常終了を証明できる場合も受け付ける。既存のint/byteからの昇格規則を維持し、floatとdecimal、charと数値の組み合わせは対象外とする。条件式、bool型を明示・推論する初期化、bool変数への代入で同じ判定を使う。比較結果の真偽は定数化せず、分岐内の書き込みを除外しない。ゼロ除算、overflow・underflow、未知の式、呼び出し、unboxing、変数演算は保守的に扱い、実行時・バイトコード・値伝播は変更しない。

> <a id="interface-decimal-handled-assignment-flow"></a>decimal代入の処理済み例外（2026-11-03）: 入れ子のtry内が既存のdecimalローカル変数または引数への代入1文だけの場合、decimalリテラルから成る完全な式が格納前に失敗し、最初に一致する型付きまたは既定のcatchが独立して非例外だと証明できれば、外側へ例外を伝えないと判定する。ゼロ除算とoverflow・underflow、および評価順で最初の失敗を区別し、代入先には元の値が残る。一致しない例外、再throw、例外や参照書き込みを含むcatch、未知・object型の代入先、変数演算、複数文は保守的に扱う。単一文の処理済み例外の証明だけを拡張し、一般のdecimal代入の例外型解析、実行時、バイトコードは変更しない。

> <a id="interface-nonthrowing-float-literal-expression-flow"></a>非例外のfloatリテラル式（2026-11-03）: floatリテラル、括弧、符号付きリテラル、+, -, \*, / から成る完全な式について、共有するAloeValue演算が正常終了を示す場合だけfloat型を供給する。VMのfloat32丸め、overflow・underflow、ゼロ除算の動作を維持する。型を明示・推論する初期化、既存floatローカル変数・引数への代入、比較の項、先読みの字句型解析に同じ証明を使う。初期化の型を判定してから名前を束縛し、object・未知・foreachによる影隠しとスコープ復元を維持する。比較の真偽は定数化しない。例外が起こる式、変数演算、異なる数値型を混ぜた演算、呼び出し、unboxing、未対応構文は保守的に扱う。floatの型付き例外経路や入れ子の処理済み失敗の証明は拡張せず、実行時・バイトコード・値伝播は変更しない。

> <a id="interface-literal-float-first-failure-flow"></a>floatリテラル式の最初の失敗（2026-11-03）: float型を明示する初期化とvarによる初期化について、完全に認識したfloatリテラル演算の正常終了、または評価順で最初のZeroDivisionException・OverflowExceptionを区別する。float32のunderflowと符号付きゼロも含め、既存の型付きcatch順序・再throwの結合規則を適用する。入れ子のtryがint/decimal/float型の宣言1文、または同じ対象型の既存ローカル変数・引数への代入1文だけで、格納前の既知失敗を最初に一致する非例外のcatchが処理する場合は、外側へ例外を伝えないと判定する。前の注記のfloat除外だけを拡張し、未知・変数・混合型の式、object型の代入先、一致しない例外・再throw、例外や参照書き込みを含むcatch、複数文は保守的に扱う。一般のfloat代入・returnの例外型解析、比較結果の定数化、実行時・バイトコードは変更しない。

> <a id="interface-exact-typed-numeric-return-flow"></a>数値return式の解析（2026-11-03）: float/decimalを返す関数では、返却型と一致する数値リテラルだけから成る完全な式について、正常終了、または評価順で最初のゼロ除算・overflow（underflowを含む）を区別する。新しい数値判定は返却型で制限し、既存のint/bool式解析は維持する。独立して正常終了を証明できるint/bool/float/decimalのreturnでは、到達しないcatchの書き込みを除外する。単一のprimitive returnが格納・返却前に必ず失敗し、最初に一致するcatchが独立して非例外の場合も、処理済みの失敗と判定する。一致しない例外、再throw、例外を発生させるcatchは保守的に扱う。try/catchから継続する経路がない場合は、未到達文の型検査のために入場時の型情報を復元し、生存する継続経路は作らない。実際に継続する状態の合流規則は変更しない。未知の読み取り・変数演算・呼び出し、unboxing、object返却時のboxingは保守的に扱い、byteリテラルと型不一致は通常の検証を維持する。空の算術例外集合だけでは一般の非例外の証明としない。数値変換、値伝播、実行時・バイトコードの契約は変更しない。

> <a id="interface-arithmetic-catch-flow"></a>定数算術のcatch経路（2026-10-22）：定数int式のローカル代入では、確実なゼロ除算と検査付きint32オーバーフローを区別し、適合しない型付きcatchをinterface継続経路の合流から除外できます。定数条件で選ばれる`if`/`else if`/`else`の対応済み本体が正常終了すれば後続文の解析へ進み、常に偽のループは読み飛ばします。常に真のループから後続文へ到達するとは推論しません。条件比較でも左からの評価順と短絡評価から確定できる例外型だけを保持し、先行する未知の式があれば後続式の例外型を断定しません。例外を投げないboolローカル・引数、その論理式とbool同士の`==`／`!=`比較では、両分岐の対応済み算術結果が同じ場合に合流でき、正常終了の合流後は後続の確実な失敗も解析します。同じ非例外bool解析でwhile条件が常に偽または真になる組み合わせも認識します。対応済み分岐と正常に継続する経路では、発生し得るゼロ除算とオーバーフローを集合で保持し、例外を出さないbool条件の0回反復も含めます。先行handlerを考慮してどの候補例外も到達しない型付きcatchだけを除外します。未知の呼び出し・未対応条件・制御移動は保守的に扱い、handlerの型検査は継続します。解析範囲は決定0017を参照してください。

> <a id="interface-arithmetic-return-flow"></a>算術return経路（2026-10-22）：対応範囲の有限例外解析では、裸のreturnと正常終了する定数int算術のreturn式は、その関数経路を終了します。返却式が確実に失敗する場合は、ゼロ除算またはcheckedオーバーフローの正確な例外を保持します。それ以前に発生し得る算術例外も集合に残します。演算項の評価順は左から右で、未知の呼び出しや未対応のreturn式のcatch到達性は保守的に扱います。関数が例外を出さないという推論や、実行時のreturn・例外動作の変更は行いません。

> <a id="interface-arithmetic-loop-transfer-flow"></a>算術ループ制御経路（2026-10-22）：対応範囲の有限例外解析ではbreakとcontinueを区別し、最も内側のwhileが自身の制御経路を処理します。内側のbreakは外側ループを終了しません。breakはそのループ後の文へ進み、continueは条件の再評価へ戻ります。例外を出さずfalseになり得る条件では、0回反復または後続の条件による出口も保持します。条件が常にtrueでbreakがなければ、後続文を到達可能としません。それ以前や別経路の正確な算術例外も集合に残し、未知の操作や未対応構文のcatch到達性は保守的に扱います。

> <a id="interface-speculative-shadow-types"></a>ループ・入れ子handlerの先行走査では、未解析のローカル・foreach変数が隠す外側の同名変数の型を使用しません。不明なshadow型ではunboxingや比較の非送出を証明せず、通常の字句スコープ解析では実際のローカル型を使用します。

> <a id="interface-scalar-literal-read-flow"></a>char・float・decimalの単独リテラルも、通常のコンパイル時検証後に定数を直接読み込むため、非送出と判定します。括弧で囲んだ場合も含み、同じ型の明示・推論付き初期化、代入、対応するプリミティブ比較に適用します。不正・範囲外のリテラルは引き続きコンパイル時に拒否し、floatとdecimalの混在も禁止します。算術、cast、unboxing、単項演算の非送出を保証するものではありません。

> <a id="interface-inferred-primitive-initializer-flow"></a>var初期化は、プリミティブのローカル・引数の直接読み取り、文字列リテラル、安全と証明されたint32定数算術、または独立に非送出と証明されたbool式に限り、例外を起こさないと判定します。推論した型は初期化式の後で登録し、分岐・ループのスコープ内に保持します。shadowする初期化式は外側の変数を読みます。参照型、呼び出し、cast、メンバー・添字の読み取り、未確定の算術は保守的に扱い、通常の型推論と実行時動作は変更しません。

> <a id="interface-handled-constant-nested-flow"></a>入れ子tryが、定数算術によって確実にZeroDivisionExceptionまたはOverflowExceptionとなる明示的なintローカル宣言1文、型推論されたintのvar宣言1文、または既存intローカル・引数への代入1文だけを含む場合、最初に一致するcatch本文が独立に例外を起こさないと証明できれば、外側へ例外が出ないと判定します。例外になる式は代入先を書き換えません。一致しない例外、再throw、例外を起こすhandler、変数を含む算術、メンバー・添字への代入、他の代入先型や追加の文は保守的に扱います。通常の型検査と実行時動作は維持します。

> <a id="interface-arithmetic-rethrow-flow"></a>算術例外の再送出経路（2026-10-23）：裸のthrowは、現在捕捉しているゼロ除算・overflowの種類を保持します。正確な算術例外型を指定したcatchは元の呼び出しが未知でも種類を限定できます。基底型・型なしcatchでは有限の候補を証明できる場合だけ、先行句で処理済みの種類を除いて追跡します。入れ子catchは未知の場合も現在の文脈を置き換え、終了時に外側の文脈へ戻します。対応する分岐・ループ・入れ子try本文でも保持します。再送出前に到達し得る未知の操作があれば有限の証明を解除します。限定的なinterface解析の変更であり、一般の非throw推論は変更しません。VMは例外の移動先が決まるまで捕捉例外を保持し、選択したtryの入口catch深度へ戻すため、内側tryで再送出を捕捉して同じ外側catchを継続できます。 break／continueは対象ループへ移る際に退出するcatchだけを終了し、そのループを囲むcatchは保持します。

> <a id="interface-optional-boolean-flow"></a>bool式の任意の例外経路（2026-10-24）：限定的な解析では、通常のfalse／true結果と有限のゼロ除算／checked overflow候補を分けて保持します。短絡and／or・単項not・boolの等値／非等値は評価順を守り、左辺が正常終了して右辺へ進む経路だけで右辺を評価します。左辺の失敗で評価されない未知の呼び出しは除外できます。対応する宣言・ローカル代入・return・if／while条件へ結果を合成し、それ以前の例外候補も残します。到達し得る未知の呼び出しや未対応操作があれば有限の証明を解除します。ローカル値の相関・関数間推論・実行時動作は変更せず、候補なしだけで一般の非例外を証明しません。

> <a id="interface-int-comparison-flow"></a>int比較の非例外証明（2026-10-24）：型付きintローカル・引数の読み取りと、安全な完了を独立に証明済みのint定数算術を、<・<=・>・>=・==・!=で比較する場合、言語の例外経路は生じません。括弧付きオペランドにも対応します。ローカル値の相関は推論せず、false/trueの両方を保持し、対応する宣言・代入・分岐・ループの既存bool／有限例外解析と合成します。可変算術・呼び出し・添字・メンバー参照・他の型は今回の追加証明の対象外です。実行され得る未知の操作や到達可能な代入は引き続きinterfaceの事実を無効にします。実行時動作とバイトコードは変更しません。

> <a id="interface-scalar-comparison-flow"></a>同型スカラー比較の例外経路（2026-10-25）：byte・char・floatのローカル／引数を直接読み取り、同じ型の別の読み取りと<・<=・>・>=・==・!=で比較する場合、言語の例外経路は生じません。オペランドの括弧にも対応します。既存の限定的なint比較証明を拡張しますが、結果の確定や同じ値の相関は推論しません。呼び出し・可変算術・メンバー／添字読み取り・異なる型の比較は追加証明の対象外で、到達可能な書き込みは引き続きinterfaceの事実を無効にします。VM比較の既存動作は変更しません。

> <a id="interface-decimal-comparison-flow"></a>decimal比較の例外経路（2026-10-26）：decimalのローカル／引数を直接読み取り、同じ型の読み取りと6種類の比較演算子で比較する場合にも、既存の非例外証明を適用します。decimalの最小値・最大値の比較自体はchecked算術のoverflow経路を生じません。decimal算術・呼び出し・メンバー／添字読み取り・異なる型の比較は対象外で、実行時動作や値の相関の推論は変更しません。

> <a id="interface-mixed-numeric-comparison-flow"></a>互換な混合数値比較の例外経路（2026-10-26）：型が確定した直接読み取り、および既に安全性を証明したint定数式では、int／byteとint／byte／float／decimalを左右どちらの順序でも比較できる場合に非例外経路として扱います。上記の同型限定を拡張し、6種類の比較演算子を対象としますが、値の相関は推論しません。floatとdecimalの混在、charと数値の順序比較は追加しません。変数算術・呼び出し・メンバー／添字読み取りは保守的に扱い、実行時の変換や比較結果は変更しません。

> <a id="interface-string-equality-flow"></a>文字列等値比較の例外経路（2026-10-26）：string型のローカル／引数の直接読み取りを==または!=で比較する場合にも、非例外経路として扱います。既存の序数による等値比較に従い、比較結果は変更しません。文字列の順序比較は追加しません。呼び出し・メンバー／添字読み取り・値の相関は新たに推論しません。raw VMでは空文字・Unicode／サロゲート・nullとの等値比較も検証しますが、ソースのnull構文は追加しません。

> <a id="interface-string-literal-equality-flow"></a>文字列リテラルの等値比較経路（2026-10-26）：直接の文字列リテラルを括弧や左右の配置にかかわらず、string型の読み取りと同じ==／!=の非例外証明に加えます。既存の定数読み取りと序数による等値比較を使い、実行時の割り当てやcastは行いません。bool演算に含まれる算術例外の候補は引き続き合成します。呼び出し・checked cast・参照の書き込み・文字列の順序比較は新たに証明しません。通常のリテラル解析・型検査、比較結果、bytecode、実行時動作は変更しません。

> <a id="interface-nonthrowing-while-flow"></a>whileの独立した非例外証明（2026-10-26）：条件の非例外性を独立に証明でき、到達する本体の操作も同じ限定的な安全範囲に属する場合に、whileからcatchへの経路を除外します。常にfalseとなる条件では本体を実行対象から外します。入れ子のwhileは自身のbare break／continueを消費し、ループ後の文の例外確認は続けます。呼び出し・変数算術・値付きreturnは保守的に扱い、到達不能なhandlerも型検査します。終了性の証明や実行時／bytecodeの変更は行いません。

> <a id="interface-reference-alias-flow"></a>参照aliasの解析（2026-11-04）: 確認済みのpipe以外の参照型と、未解析の同名変数などの不明な型情報を区別する。参照の直接読み取りによるvar aliasと、object・class・interface・named boxの単一token型注釈を使うlet aliasでは、aliasの連鎖とハンドルのreturnに確保やunboxの例外経路を追加しない。新しい同名変数の初期化式は外側の値を読み、通常の名目型の代入可能性は引き続き検査する。先行するbox確保の後の参照コピーでは再確保しないが、先行する確保が非例外という保証は追加しない。primitiveのbox、呼び出し・constructor・cast・field・添字、pipe alias、複数tokenの参照型注釈、不明な束縛は保守的に扱う。先行する参照直接returnの解析を拡張するもので、一般的な制御フロー解析の完了やruntime・バイトコードの変更を意味しない。

> <a id="interface-reference-copy-flow"></a>参照コピー解析の拡張（2026-11-05）：型注釈付きletの別名定義で、既存の型構文全体（配列・set・listの接尾辞、map注釈）を使用して解析します。pipe以外の参照を直接読み取る初期化・代入は、既存ハンドルを割当・unbox・逆参照なしでコピーするため、無効ハンドルもコピーできます。括弧や別名の連鎖も対象です。初期化式は新しい字句束縛より先に解決し、不明なshadowは不明のまま扱います。通常の名目的・collection型の代入検査は維持します。scalarのbox化、呼び出し、生成、cast、field・添字、pipe読み取りは対象外です。interface受信変数への到達可能な書き込みは引き続き絞り込みを無効にします。一般制御フロー解析の一部の拡張であり、例外・runtime・bytecodeの契約は変更しません。

> <a id="interface-struct-scalar-field-flow"></a>structのscalarフィールド解析（2026-11-05）：解析済みでソース上の型が確定したstructローカル変数・引数からの直接読み取りを、既存の非例外scalar読み取りの解析へ接続します。structフィールドの連鎖と式全体の括弧も対象で、末尾の型はint/bool/byte/char/float/decimal/stringに限定します。割当やheapの逆参照を行わず、scalar初期化・return・既存の比較へ適用します。宣言済みstructのフィールド形状を検査し、property/method、呼び出し、生成、添字、enum/structの結果、不明なshadowは保守的に扱います。class getterをfieldとは見なしません。通常のfield・型・初期化検査と実行時の保護は維持し、一般的な参照・field・添字のCFG解析全体の完了とは数えません。

> <a id="interface-reference-equality-flow"></a>参照の等値比較解析（2026-11-05）：pipe以外のheap参照を持つローカル変数・引数の直接読み取り同士の == と != を、例外を発生させないハンドル比較として解析します。各オペランド全体の括弧と、非例外の参照別名も対象とし、既存のbool初期化・return・短絡評価・分岐の解析で利用します。参照同士が同一であるとは推論せず、参照先の調査や通常の型検査の省略も行いません。呼び出し・割当・添字・キャスト・unbox・pipe・不明なshadowの例外経路は維持します。一般的な参照・field・添字のCFG解析全体は未完了です。

> <a id="interface-reference-validity-flow"></a>参照のinvalid比較解析（2026-11-05）：既存の単独invalidを、pipe以外のheap参照ローカル変数・引数との ==/!= の左右いずれかに置く式を、非例外のハンドル比較として解析します。参照先を読み取らず、存続中とdelete済みの引数値の両方に対応します。参照の生存性や比較結果の定数値は推論しません。実行を伴うオペランド・キャスト・添字・不明なshadow・到達可能な例外は保守的に扱い、scalar/pipeとの比較や未対応位置のinvalidは通常の構文・型検査で拒否します。

> <a id="interface-enum-return-flow"></a>enumのreturn解析（2026-11-05）：enumローカル変数・引数の直接読み取りと、解析済みで型が確定したstructのenumフィールド（structフィールドの連鎖を含む）を、同種の値を例外なく返す解析へ接続します。これらの直接読み取りで初期化した推論別名も、字句スコープ内でenumの種類を保持します。正確なenum名の一致は通常の構文・型解析で検査し、enum/int変換・例外解析内でのenum比較・呼び出し・property・添字・割当・不明なshadowは対象外です。先行するscalarフィールドの範囲をenumの読み取りとreturnへ拡張するもので、bytecode・runtimeや一般CFGの未完了状態は変えません。

> <a id="scalar-class-property-setters"></a>採用0047のclass property setter（2026-11-05）：public instance propertyのget { ... }の後に、int/bool/byte/char/float/decimal/string用のset { ... }を宣言できます。setterは型付きの暗黙引数valueを受け取り、voidを返します。local.Property = expression;とthis.Property = expression;は、receiverの有効性を確認し、値を1回評価して通常の代入型規則で同期呼び出しします。継承したsetterは宣言元の実装を使い、overrideは追加しません。fieldとpropertyが同名なら既存のthis.Fieldの優先順を保ちます。readonly fieldへの直接書き込みは引き続き宣言元constructor内に限り、constructorから呼んだsetterにも許可しません。既存のtry/catch/finallyと例外伝播を使い、完了済みの書き込みは巻き戻しません。interface解析ではsetter呼び出しに例外経路を残します。getterのみのpropertyへの代入、setterのみ・順序違い・重複accessor、async/static/virtual/override property、非scalar setter、複合代入は未対応です（structのsetterは決定0107で対応しました）。直接WASMでもsetterはVMと同じ結果で動きます（決定0097）。決定0047を参照してください。

> <a id="interface-enum-binding-flow"></a>enumの束縛解析（2026-11-05）：enumローカル変数・引数・宣言済みstructのenumフィールドからの型付きlet初期化と、ローカル変数への直接代入を、非例外のenum読み取り・return解析へ接続します。字句スコープ内の別名とshadowのenum種別を保持し、正確なenum名の一致は通常の型検査で確認します。呼び出し・添字・変換・不明なshadow・到達可能な例外は引き続き例外経路を持ちます。enum const宣言やenum比較の解析は追加せず、runtime・bytecodeは変更しません。

> <a id="interface-direct-reference-return-flow"></a>参照の直接return解析（2026-11-04）: pipe以外の参照を返す関数では、解析済みの参照ローカル・引数を単一識別子で返す式（全体を包む対応した括弧も可）を非例外と判定できる。参照のハンドルを返すだけで、確保・unbox・参照先へのアクセス・実行時castを行わず、通常の名目型の代入可能性検査は残す。invalidなハンドルも参照先へアクセスせず返せる。未解析の宣言や同名の隠蔽、primitiveのbox/unbox、constructor・関数呼び出し・field・添字・cast・pipeのreturnは保守的に扱う。runtime・syscall・バイトコードの動作は変えず、一般的な参照・field・添字の制御フロー解析は引き続き未完了とする。

> <a id="interface-nonthrowing-branch-flow"></a>if分岐の独立した非例外証明（2026-10-26）：if／else／else-ifの到達する条件と選択され得る本体を、それぞれ限定した範囲で非例外と証明できる場合にcatchへの経路を除外します。定数・短絡評価によって本体や後続のelse-if条件を実行対象から外せます。入れ子の分岐と証明済みwhile本体も組み合わせます。分岐後の文は引き続き保守的に確認し、共通の制御移動・終了性・値の相関・関数間契約は推論しません。到達する呼び出し・変数算術・参照の書き込み・値付きreturnは保守的に扱います。非選択の枝とhandlerも型検査し、実行時／bytecodeは変更しません。

> <a id="interface-scoped-primitive-proof"></a>スコープ別primitive非例外証明（2026-10-26）：独立した証明では、対応するint／bool／stringのlet宣言を字句スコープごとに追跡し、初期化式を確認した後で名前を束縛します。各分岐・while本体・入れ子ブロックに個別の型情報を渡し、内側の同名宣言で外側の束縛を置き換えません。stringの初期化は、括弧を含む直接のstring読み取りかリテラル定数だけを証明します。呼び出し・cast・暗黙unbox・連結・書き込みは新たに証明しません。定数伝播や、別の有限算術例外分類を拡張する変更ではありません。通常の型検査、実行時／bytecodeは変更しません。

> <a id="interface-nested-try-proof"></a>入れ子のtry（2026-10-28）: 内側のtry本体が独立に非例外と証明できる場合、そのcatchは到達不能として外側の非例外証明を続けます。未知または例外を起こし得る内側のtryは保守的に扱います。通常の型検査と実行時・bytecodeの動作は変わりません。

> <a id="interface-primitive-assignment-proof"></a>同じ型のプリミティブ変数への代入（2026-10-27）: 独立した非例外証明は、右辺が同じ型の直接読み出しであるint、bool、string、byte、char、float、decimalのローカル変数・引数への代入と、string変数への文字列リテラルおよびbool変数への非例外と証明できる真偽式、およびint変数への非例外と証明できる定数整数式の代入を受け付けます。括弧と字句スコープを扱います。例外を起こし得る呼び出し、キャスト、暗黙unbox、型変換、演算、メンバー・インデックスへの書き込みは保守的に扱い、通常の型検査と実行時・bytecodeの動作は変わりません。

> <a id="interface-scalar-read-initializer-proof"></a>型付きスカラー読み出しの初期化（2026-10-27）: 独立した非例外証明は、let初期化子での同じ型のbyte、char、float、decimalローカル変数または引数の直接読み出しを受け付けます。括弧とスコープ内の束縛も対象です。呼び出し、演算、キャスト、型変換、objectのunboxは新たな証明対象に含めません。通常の型検査と実行時・bytecodeの動作は変わりません。

> <a id="interface-int-read-initializer-proof"></a>int読み取りによる初期化（2026-10-27）：独立した非例外証明では、括弧や対応する字句束縛を含むintローカル／引数の直接読み取りをintのlet初期化式として認めます。上記の定数限定規則を拡張しますが、型変換・算術値の伝播・一般的な例外契約は追加しません。変数算術・呼び出し・cast・暗黙unboxは保守的に扱います。別の有限算術例外分類、実行時／bytecodeは変更しません。

> <a id="interface-boolean-expression-flow"></a>bool式の例外経路（2026-10-24）：対応するbool初期化・ローカル代入・return式でも有限の算術例外候補を保持します。リテラル・primitive boolの読み取り・対応する定数比較・短絡演算には既存の非例外証明を使います。比較式の確実なエラーは代入・returnより先に発生し、ゼロ除算とchecked overflowを区別します。型付きboolローカルlet宣言は初期化の非例外を独立に証明できる場合、到達不能なhandlerを除外できます。評価されない呼び出しは例外経路を加えません。後続項が結果を一定にしても、実行され得る未知の呼び出しは保守的に扱います。ローカル定数伝播・関数間の証明・実行時動作は変更しません。

> <a id="interface-arithmetic-nested-handler-flow"></a>入れ子の算術例外handler経路（2026-10-23）：有限の対応範囲では、入れ子try/catchをソース順に合成し、例外型と基底型の一致、先行句による遮蔽、不適合な句を反映します。処理済みの元の例外は外へ伝わる候補から除きます。catch内で新たに発生した例外は外側へ伝わり、同じtryの後続catchには渡しません。対応する通常終了・return・最も内側のループへのbreak/continue経路を保持します。到達し得る未知の操作・呼び出しは保守的に扱います。別の限定的な証明として、型付きintローカルlet宣言は定数算術の初期化が正常終了すると証明できる場合だけ非例外とし、未知の初期化式や算術エラーは認めません。算術例外候補がないことだけでは一般の非throw契約を証明しません。すべてのhandlerは引き続き構文・型検査を受けます。

> <a id="interface-primitive-shadow-proof"></a>ループの先行解析におけるprimitive隠蔽の証明（2026-11-01）：直接のprimitive読み出しから、入れ子のtryより前にある未解析のローカル宣言の型を確定します。初期化式は新しい名前を束縛する前の変数を参照し、ブロック終了時には外側の型情報へ戻ります。foreachの変数とobjectまたは型不明の宣言は隠蔽したまま扱います。対応するchar／float／decimalのコピー・比較本体では到達不能なcatchを除外できますが、objectの暗黙unboxは引き続き保守的に扱います。任意の算術、cast、呼び出し、例外経路の安全性は証明せず、通常の型検査も省略しません。

> <a id="interface-unreachable-catch"></a>到達不能catch経路の証明（2026-10-20）：空のtry本体、または実行操作より前の式を伴わないreturn・break・continueだけの本体には、言語例外への経路がありません。catchは引き続き構文解析と型検査を行いますが、その書き込みや制御移動はinterfaceの合流と外側tryの書き込み走査に含めません。呼び出し・式・宣言などは保守的に扱い、一般の関数が例外を送出しないとは推論しません。

> <a id="interface-catch-loop-join"></a>ループ内catch入口の合流（2026-10-20）：実際のtry前の名目的な型と、到達可能な追跡対象への各代入型を合流します。異なる適合クラスでも、一意な最も具体的な共通interfaceがあれば利用できます。未知または非適合の候補から型情報は作りません。初期化式は代入前に例外を投げる可能性があるため、tryの通常経路の解析で保存済みのtry前状態を書き換えません。ブロック内宣言とforeach bindingは外側ローカルと別のスコープで扱い、同名の参照fieldも別の格納先として扱います。handlerごとの例外発生時点は引き続き保守的に解析します。

> <a id="interface-status"></a>実装済みサブセット：interfaceにはセミコロンで終わる`void`メソッド契約を宣言できます。クラスはinterfaceを`implements`に列挙でき、各契約は一致するpublicインスタンスメソッドで実装します（決定0088でasyncを削除し、実装は呼んだ場所で実行します）。代入可能なクラス参照をinterface型で保持・引数渡しでき、呼出しはvirtual dispatchで選び、呼んだ場所で実行します。interfaceを対象とするchecked `as` castとboolを返す`is`検査も使えます。検査対象はコンパイラーが把握する実装クラス名です。`while ((value is I) and ready) { ... }`など、if／while条件内のローカル参照interface検査により、本文内のローカルを直下の変更まで絞り込みます。括弧と複数の正の`and`検査に対応し、andで継承関係のあるinterfaceを検査すると最も具体的な型を選びます。元の静的class／interface型が適合済みならそのメンバーを維持します。各ローカルの元の宣言型は一時的な型情報と別に保持します。本文直下の代入は宣言型で検査し、自己代入や適合する値への代入でも、その後は一時的な絞り込みを解除します。直下のdelete・消費unboxも解除します。新しいis検査や明示castで再び絞り込め、宣言型のメンバーは引き続き使えます。入れ子のif／else-ifは入口の型情報を分岐別に保存し、ある分岐の変更を別分岐の読み出しへ波及させません。合流では、その先へ進む全分岐で維持された入口の型情報だけを残し、returnする分岐は除外します。同名の別スコープのローカルは別slotとして扱います。明示if/elseの両分岐が継続する場合は、各ローカルの最終状態から一意な最も具体的な共通の名目的interfaceへ合流します。同じinterface、子と親、共通祖先が一意な兄弟interfaceに対応し、入れ子やelse-ifの合流にも適用します。片側の保証不足、情報の解除、無関係な型、共通祖先の曖昧さがある場合は新しい型情報を追加せず、交差型も推論しません。明示if/elseで片方だけが継続する場合は、一時的な条件の型情報を復元する前に取得した継続分岐の最終状態を後続へ引き継ぎます。else-ifの終了ガード連鎖も対象です。代入や消費操作で解除された情報は復活させず、新たなガードによる再検査は反映します。加えて、if (not (value is I)) { return; }のようにelseがなく真側が継続しないガードでは、偽条件が保証する正の型情報で後続処理を絞り込みます。return／break／continue／bare rethrowの非継続経路はパーサーが保守的に判定し、除外型は推論しません。代入・delete・消費unboxによる解除と元の宣言型による代入検査は維持します。elseのない暗黙経路では新しい共通interface型情報を推論しません。tryとcatchの両方が継続する場合は、各経路の最終状態を一意な最も具体的な共通の名目的interfaceへ合流します。while／foreachは反復によって変更される可能性がある入口情報を保守的に無効化します。while条件の証明は各本文入口と偽条件の出口に適用し、到達可能な偽条件・break・foreach枯渇経路を出口で合流します。本文内だけの型情報は、到達可能な出口経路すべてで保証されない限り後続へ引き継ぎません。既存の親interface情報は、到達する分岐の型が同じ型か代入可能な子型なら維持します。より広いelseなし・ループの合流後推論と、変更可能性を例外経路ごとに追跡する解析と、曖昧な祖先候補集合を入れ子の合流越しに伝える処理は未対応です。条件内の消費unboxは実際に消費するローカル変数の型証明を無効にし、ヒープ上のfield・要素を消費しても受け手の変数の型証明は維持します。アクセス権・propertyの読み取り専用・対応する対象形式の検査は変更しません。一度だけ実行するwith本文は周囲の型情報を引き継ぎ、代入・delete・消費unboxで元slotの型情報を解除します。条件分岐の合流と同名別slotも同じ規則に従います。対象式は引き続き左から右へ一度だけ評価し、保持したclass／名前付きbox対象は元ローカルの変更後も使えます。対象式内の消費処理は本文より前に型情報を解除します。interface型とtrait型の値は、[決定0108](../decisions/0108-with-properties-and-interfaces.md)から `with` の対象にできます（[注記](#with-properties-and-interfaces)）。同期try/catchは入口の型情報を保存し、try内で代入・delete・消費unboxするslotをreturnや入れ子の例外経路も含めて追跡します。catchは入口の情報から変更される可能性があるslotの絞り込みを除き、try内の新しい型証明は引き継ぎません。try直下のlet／var宣言の初期化式、または既存ローカルへのtry直下の代入文で、式全体を括弧で囲んだ場合を含め、括弧で囲んでもよい符号付き整数リテラルを、同様に括弧を許す整数リテラル0で除算・剰余する式は必ず例外経路へ進むものとして扱い、その後の文は到達不能としてcatch入口の型情報に影響させません。正常経路とcatch経路は条件分岐と同様に、その先へ進む経路だけで合流し、return／再送出する経路は除外します。未変更のslotや別slotの同名ローカルは情報を維持します。取り出し失敗時の参照は実行時には保持しますが、静的な型情報の回復には新しい検査かcastが必要です。while／foreachヘッダーの解析前に、ヘッダー・本文全体の字句走査で代入・delete・消費unboxする可能性があるローカルの既存情報を解除します。入れ子のループ・例外処理の変更は保守的に含めますが、到達不能と証明できる変更は除外します。定数falseの分岐とネストしたwhile(false)本体に加え、コンパイル時定数if／else-if連鎖の未選択枝（定数true後のelseを含む）も走査しません。制御フロー解析がループ出口へ到達しないと判定できるreturn／throw／rethrow経路と、break／continueを含まず終端すると判定できるcatch経路の変更は含めません。到達可能なbreak／continue経路の変更は保持し、終端文の後は走査しません。ブロック内のlet／var宣言とforeachのitem／key／valueは別変数として扱います。宣言は初期化式とセミコロンの後から、foreachの反復変数は本文内だけで外側を隠します。初期化式・対象式では外側の変数を参照し、その消費は外側の型情報を解除します。検査ではローカル変数とヒープ上の格納先を区別し、ドット付きfieldへの代入を同名ローカルの変更とはみなしません。field・添字要素のdelete／消費unboxも、受け手の変数そのものは消費しません。括弧やcast・添字付きの受け手と、括弧で囲んだだけのローカルを区別し、添字や関数引数の内側でのローカル消費は引き続き検出します。内側のブロック終了後の外側への変更も正しく検出します。ループより前の外側の読み出しは型情報を維持します。while条件は各反復の本文で保証される型情報を再確立し、その後の変更・分岐・例外合流には通常の解除規則を適用します。foreachで変更するopaqueローカルには本文内の新しい検査かcastが必要です。配列・List・Mapのkey／pair・pipeのforeachで同じ入口解除を使います。while条件が偽になる出口では、continue後を含む各条件再評価で偽条件が保証する正のinterface型情報だけを適用します。 ネストしたwhile本文には既存の正の真条件証明を適用し、偽出口には再評価ごとに保証される正の偽条件証明を適用します。代入や消費操作では引き続き情報を無効化します。ループ入口では変更候補の型情報を解除します。到達可能なbreak地点の状態も偽条件の出口状態と合流し、すべてに共通する情報だけを残します。リテラルtrueのループは到達可能なbreakからのみ退出します。一般的な固定点推論と古い型情報の復活は抑制します。`or`では全経路が同じローカルのinterface型を保証し、宣言された祖先interfaceの共通部分から最も具体的な型を一意に選べる場合に情報を残します。同型・直接の継承関係に加え、共通の親を持つ兄弟型やdiamond継承も扱います。平坦な式と入れ子のOR／偽ANDの選択経路で祖先集合を共通化し、外側で型を選びます。括弧と否定でも候補集合を維持するため、内側の2経路で曖昧でも外側の選択肢で一意に決まる場合があります。本文へ公開する型は最終的に一意なものだけで、交差型は作りません。共通の祖先がない場合や最も具体的な候補が複数ある場合は情報を残しません。同時に保証される真AND／偽ORの根拠は、各変数について各項が保証する祖先集合の和として保持します。外側の選択経路でその共通部分を取るため、AND／OR／否定が混在しても曖昧な共通祖先を一意に決められる場合があります。直接のAND絞り込みが曖昧でも個々の型検査の保証は保持します。直接のAND絞り込みは従来の継承関係に基づく選択規則を保ち、匿名の交差型や比較できない型からの恣意的な選択は追加しません。選択経路に根拠の欠落や別の変数の検査があれば候補を除きます。同じメソッド署名だけでは共通の祖先とみなしません。保証しない経路があれば情報を除きます。orの真分岐／andの偽分岐の合流では、選択中の真偽値にならない定数項を除外します（orのfalse項、偽条件を解析するandのtrue項）。未知の選択肢は保守的に扱います。定数の短絡評価で到達しない右辺も型検査・コード生成は行いますが、そのlocal消費はinterface型情報を破棄せず、外側catchの変更候補にも含めません。条件の証明から除外するのは、到達可能な式の経路で消費するslotだけです。loop入口の走査も、外側や入れ子のif／while条件、および代入・初期化の右辺（入れ子の呼び出し引数・配列要素を含む）から識別した短絡到達不能項を除外します。コンマで区切る引数・要素は個別に解析し、ある項の短絡を次の引数・要素へ適用しません。その他の式形状は保守的に扱います。条件結果が定数falseでも、実行される条件の副作用は維持します。0回実行の出口にはその副作用を反映し、入れ子の本体を読み飛ばす場合も、評価される条件の消費は外側loop入口の変更候補へ含めます。否定は選択する真偽を反転し、明示else本文には条件が偽のとき保証される情報を使います。外側の偽条件情報はelse-ifの条件式と各分岐にも適用し、分岐別の型情報を合流時に統合します。if/elseで片方の分岐だけが継続する場合はその終了時点のinterface型情報を、elseのない終了ガードでは偽条件が保証する正の型情報を後続処理へ引き継ぎます。共通の祖先がない場合や一意に決まらない合流とinterface交差型は未対応です。二重否定やDe Morgan形も同じ真偽解析を使います。明示else本文とelse-if連鎖にも同じ分岐別の型情報統合を適用します。while／foreach入口では反復中に変更される可能性がある型情報を保守的に解除します。while条件の型証明は各本文入口と偽条件出口に適用し、到達可能な偽条件・break・foreach枯渇経路を出口で合流します。本文内だけの型情報は、すべての到達可能な出口経路で保証されない限り後続へ引き継ぎません。型証明を解除した箇所では明示castを使えます。interface参照は不変型の配列・List・Set要素とMapのkey／valueにも使えます。要素読み出しとforeachローカルはinterface型を保持し、呼び出しには既存のローカル参照経由のasync dispatchを使います。実行時コレクション記述子は宣言interface名とコンパイラーが把握する実装クラス名を保持するため、実装クラスが同じでも異なるinterface型のコレクションを区別します。`interface Child extends ParentA, ParentB`で複数のinterfaceを継承できます。親の契約をすべて引き継ぎ、同名・同じ型署名の契約はまとめます。署名の競合、親の重複、継承の循環、継承メソッド名の再宣言は拒否します。引数名の一致は不要です。実装クラスには継承した全契約への適合を要求し、子interface参照を親interface型へ代入できます。cast・型検査・dispatchも推移的な適合を扱います。コレクション型は引き続き不変です。default methodとfieldは未対応です。getterだけのpropertyの契約と直接WASMは、後から対応しました（[決定0089](#wasm-class-objects)）。

```
interface ILogger {
    method log(msg: string): void;
}




class ConsoleLogger implements ILogger {
    public method log(msg: string): void {
        print(msg);
    }
}
```

> <a id="interface-property-contracts"></a>interfaceのプロパティの取り決め（決定0063、2026-11-24）: interfaceはメソッドの取り決めに加えて、`property 名前: 型 { get; }` または `property 名前: 型 { get; set; }` を宣言できます。`get;` だけの取り決めは、型が完全に一致する公開インスタンスプロパティで満たされます。継承したプロパティや、setterも持つプロパティでもかまいません。`get; set;` の取り決めには決定0047のsetterが必要なため、型は int/bool/byte/char/float/decimal/string に限られます。interfaceの継承では、プロパティの取り決めもメソッドと同じく平坦化します。同一の取り決めは1つにまとめ、型や読み書きが異なる場合と、同じ名前のメソッドとプロパティがある場合はコンパイルエラーです。interface型のローカル変数・引数・配列やリストの要素・関数の戻り値から取り決めを読むと、実体のクラスのgetterを同期実行し、他のプロパティの読み取りと同じく今の状態を読みます。`get; set;` の取り決めへ代入すると、実体のクラスのsetterを通常のsetterと同じ規則で同期実行します。どちらもTickには積みません。getterやsetterで発生した例外は、クラスのプロパティを直接使う場合と同じく、呼び出し元の対応するcatchへ伝わります。コンパイラはinterfaceへ代入可能な既知のクラスの対応表を作り、末尾に追加したsyscall 64（InterfacePropertyDispatch）が受け取ったオブジェクトの実体のクラスから呼び先を選びます。opcode、既存のsyscall番号、AloeBCコンテナ形式は変更しません。interfaceには同期メソッドも、アクセサやメソッドの本体も書けません。traitのメソッドでメソッドの取り決めを満たせます（7.5参照）。値を返すasyncメソッド（L40、決定0064）、クラスのプロパティのoverride、interfaceのstaticメンバーはこの範囲に含みません。直接WASMでも、interfaceのプロパティの取り決め（getとset）はVMと同じ結果で動きます（決定0089・0097）。

```
interface Scored {
    property Score: int { get; }
    property Name: string { get; set; }
    method reset(): void;
}

class Player implements Scored {
    field name: string;
    construct() { this.name = "p1"; }
    public property Score: int { get { return 10; } }
    public property Name: string { get { return this.name; } set { this.name = value; } }
    public method reset(): void { }
}

function main(args: string[]): int {
    let target: Scored = new Player();
    target.Name = "renamed";
    print(target.Name);
    return target.Score;
}
```

### 7.5 trait

> <a id="trait-status"></a>trait（決定0062、2026-11-24）: traitは、状態を持たないメソッドの集まりで、コンパイラが適用先のクラスへ複製します。`trait 名前 [with A, B] { ... }` には、クラスのメソッドと同じ規則に従う本体付きのメソッド（public・private/protected、または修飾子なし）、および `require method 名前(引数): 型;` の取り決めを書けます。フィールド、コンストラクター、プロパティ、static・virtual・overrideのメンバーはコンパイルエラーです。クラスは、省略可能な `extends` と `implements` の後にtraitを適用します: `class 名前 [extends 基底] [implements I] with T1, T2 { ... }`。traitを適用できるのはクラスだけで、structやenumには適用できません。traitは、ほかのtraitを `with` で含められます。含める関係が循環すると、コンパイルエラーです。コンパイル時に、クラスが適用したtraitと、それらが含むtraitのメソッドが、すべてクラスのメソッドになります。VM・AloeBC・syscallは変わりません。クラス自身が定義したメソッドが優先されます。異なるtraitの同名メソッド同士、およびtraitのメソッドと継承したメソッドが同名の場合は、クラスがそのメソッドを定義しない限りコンパイルエラーです。複数の経路で含まれた同じtraitのメソッドは1回だけ取り込みます。各 `require` は、クラス・基底クラス・適用した別のtraitにある、名前・引数の型・戻り値の型が一致するstaticでないメソッドで満たす必要があります。traitのメソッド本体から `this.` や `with (this)` の中で呼べるのは、そのtraitと含むtraitのメソッド、および `require` したメソッドだけです。クラスのフィールドとプロパティには、`this.名前` でも `with (this)` の中でもアクセスできません（[決定0132](../decisions/0132-trait-property-assignment-and-unclosed-literals.md)）。本体は適用先のクラスごとにコンパイルされるため、どのクラスにも適用されないtraitはコンパイルされません。trait名はinterfaceと同じく型として使えます。traitを適用したクラスとその派生クラスの値はtrait型へ代入でき、ローカル変数・引数・戻り値・配列の要素・`is`・`as` に使えます。trait型の値から呼べるのはtraitのpublicメソッドだけで、実体のクラスによって呼び先が決まり、呼んだ場所ですぐ実行します。traitのメソッドで、クラスが実装するinterfaceの取り決めを満たせます（決定0063）。traitのメソッド内の `__TRAIT__` は本体を宣言したtraitの名前、`__CLASS__` は適用先のクラスの名前です。interfaceは実装を持たない取り決め、traitは実装を持ち込める部品で型としても使える、という役割分担です。traitの状態、structへの適用、別名・除外による衝突の解決、traitのstaticメンバーはこの範囲に含みません。直接WASMはクラスのtraitに対応しています（決定0089）。

```
trait Named {
    require method name(): string;
    method label(): string { return this.name(); }
}

trait Greeter with Named {
    public method greet(): void { print(this.label()); }
}

class Player with Greeter {
    private method name(): string { return "player"; }
}

function hello(value: Greeter): void { value.greet(); }

function main(args: string[]): int {
    hello(new Player());
    tick();
    return 0;
}
```

> <a id="trait-at-creation"></a>生成時のtraitの適用（決定0105、2026-12-22）: `new C(引数) with T` または `new C(引数) with (T1, T2)` は、コンパイラが作るクラスのオブジェクトを生成します。そのクラスは `C` を継承してtraitを適用したもので、衝突と `require` の規則は `class D extends C with T1, T2 { }` と同じです。引数は `C` のコンストラクターへ渡します。traitが複数の時はかっこが必要です。1つのtraitの後のコンマは、外側の並びの区切りになるためです。値は `C` と各traitの型へ代入でき、`is` と `as` はそのすべてで成り立ちます。`var` で受けると、両方の公開メンバーを使えます。同じクラスと同じ並びのtraitの組み合わせは、1つの型です。`print` は `User_with_Loud` のような作られた名前を表示します。同じ名前の型が宣言されている時は番号を付けるため、プログラムはこの名前に依存できません。struct、例外、Task、sealedのクラス、作成済みのオブジェクトへの適用はコンパイルエラーです。VM・AloeBC・syscallは変わらず、直接WASMも同じ結果になります。

```
trait Loud {
    require method label(): string;
    public method shout(): string { return this.label() + "!"; }
}

class User {
    private field name: string;
    construct(name: string) { this.name = name; }
    private method label(): string { return this.name; }
}

function main(args: string[]): int {
    var user = new User("alice") with Loud;
    print(user.shout());
    return 0;
}
```

trait は、クラスに「振る舞い（メソッド実装）」を合成するための仕組みである。\
interface と異なり、trait はメソッド本体（デフォルト実装）を持てる。 while／foreachの入口解析では、例外から反復へ再合流しない場合、現在のループからbreakするだけの分岐の書き込みを除外します。内側ループを抜けるbreakは除外対象になりません。各foreach実装は自身の到達可能break時の型状態と、反復完了・0回反復を含む保守的な状態を合流させます。このため、break時だけの変更は反復入口の読み取りを妨げず、出口の型情報は無効化します。共通interfaceへの合流前に、いずれかの出口で成立しない既存の型情報を破棄します。 終端分岐の本文を除外する場合も、評価される条件の消費を記録し、定数短絡で到達しない項だけを除きます。反復へ戻る経路がないと証明できるforeach本文では、初回反復の型情報を保持します。その場合、反復完了側の出口には反復元評価後の状態を使い、0回反復の経路を表します。本文に入った後のbreak出口は別途合流し、反復元の評価で実行された消費も維持します。 限定的なループ不変条件として、自己代入・括弧付き式・クラス生成式全体、または宣言された名目的な結果型がそのinterfaceに適合する外側ローカル・グローバル関数からの代入、および適合するクラス／interfaceへの最終checked castでは、入口のinterface型情報を維持します。後続反復の入口読み取りと通常の反復完了時にこの情報を使いますが、通常の文解析では直接代入直後の絞り込み解除を維持します。不適合・結果不明の代入や到達可能な消費があれば不変条件を破棄します。任意の代入式や一般的な固定点解析は引き続き保守的です。 逐次文とif／else-if／else分岐を含み、入れ子ループ・handlerを含まない本文では、到達可能な末尾・continueの全反復経路の名目的な型状態を検査します。return・throw・break経路は反復へ戻らず、分岐の合流では継続経路に共通する情報だけを保持します。途中に不適合・結果不明の代入があっても、反復へ戻る前の適合値への再代入で入口の不変条件を再確立できます。書き込み後の直接読み取りには引き続き新しいguardが必要です。到達可能な消費は現在の経路の型情報を解除しますが、反復へ戻る前の名目的な再代入で再確立できます。同じ条件式内で消費されたslotは、その条件式のproofでは再確立しません。再確立前のcontinueは型情報を無効化します。 interface検査guardも真側・偽側の状態ごとに候補を再確立できます。ただし、保証されるinterfaceが入口の候補型に適合する必要があります。shadowされた同名変数、証明のない代替経路、子interfaceに対する親だけの検査、到達可能な条件消費からは不変条件を成立させません。 限定的なループ経路解析は、入れ子のwithを含むwithブロックにも対応します。対象式は本文の前に左から右へ一度ずつ評価し、到達可能な消費は経路の型情報を解除します。短絡解析は各対象式で独立させます。本文の宣言はスコープ内に留まり、break・continue・returnは元のループ・関数を対象にします。消費・上書きされた候補は反復前の本文で再確立でき、捕捉済みreceiverは元の対象を保持します。途中の直接読み取りと不適合なbreak出口は通常の解析・出口合流で検査します。入れ子のwhile／foreachは、break／continueを各内側ループの経路として分離し、0回反復または対象消費による出口、内側の反復経路、到達可能なbreak出口を合流します。関係するすべての経路で候補型が保たれる場合だけ候補を残し、名目的に適合する再代入も反映します。自身の出口へ到達しないと証明された入れ子whileは、外側の反復経路にも数えません。同期try／catch解析はcatch-all句と型名だけのcatch句に対応します。通常経路は入力状態から、catch経路は候補消去状態から解析し、到達可能な継続経路のすべてで候補を再確立する必要があります。ループ頭部の転送解析は、既知のクラス／interface候補と不明状態からなる有限集合を固定点まで反復します。初回本文入口と到達可能なfallthrough／continueバックエッジを、一意な最も具体的な共通interfaceだけで合流します。入れ子whileでは再評価ごとに条件証明を適用し、break状態はループ出口として扱います。この有限固定点解析は一般制御フローグラフや交差型を実装するものではありません。

> <a id="flow-precision-boundary"></a>フロー解析の完了範囲（決定0079）：一般的な制御フローグラフ・データフロー解析・交差型は追加せず、上記の有限の解析を確定規則とします。try本文が次の分類だけからなる場合に限り、catch節を到達不能としてinterfaceの絞り込みを保ちます：scalarのリテラル、失敗しないint・float・decimalの定数演算（`+ - * /` と括弧）、ローカル変数・引数の直接の読み取り、既存のstruct値・参照のコピー、参照の等価比較と有効性の検査（前述の各注記）、型が確定したstructのフィールドの読み取り（入れ子の連鎖を含む）、証明済みの値の比較と論理条件、証明済みの文字列どうしの連結（決定0077）、全フィールドを証明済みの値で指定したstructリテラル（例外・Error・Resultのリテラルを除く）、同名のローカル変数で隠されていないenumの要素、証明済みの値の代入。関数・メソッドの呼び出し、`new`、propertyのgetter、添字の読み取り・書き込み、メンバーへの書き込み、変数を含む算術、失敗する定数演算、キャスト、パイプの操作、呼び出しを含む文字列連結、フィールドを省略したstructリテラル（初期化処理が実行されるため）は保守的に扱い、catch節を到達可能とみなして絞り込みを外します。これは安全側の扱いで、`is` 検査やキャストで絞り込みを取り直せます。証明の範囲を広げる場合は新しい決定が必要です。

- class は `with` によって 0 個以上の trait を適用できる。
- trait は、本体付きのメソッドと、`require method` の取り決めの両方を持てる。
- trait 自身は状態（フィールド）を持たない（フィールド宣言は許可しない）。
- 同名メソッドが複数の trait から導入され、解決が曖昧になる場合はコンパイルエラーとする。

---

<a id="ch8"></a>

## 8. delete & invalid

<a id="validity-model"></a>

### 8.1 参照の有効性（valid / invalid）

> <a id="local-reference-validity"></a>ローカル参照の有効性／消費unboxプロトタイプ（2026-10-13）：delete x;とunbox xは、ヒープ参照の単純なローカル／引数（object、名前付きbox、class、配列）に対応します。deleteはその変数だけを無効化し、繰り返しても例外を出さず、ヒープobjectの解放や別名・呼び出し元の引数コピー・保持済み対象の変更は行いません。var x:参照型;は無効状態で開始します。未初期化primitive／pipe宣言、型付きvarの初期値付き構文は未対応です。再代入で有効な参照へ戻せます。ref == invalid、ref != invalidと逆順の等価比較に対応し、invalidの代入や通常値としての使用は拒否します。unboxは型付き宣言・代入・return、関数／constructor／method／host引数、型付き配列要素／書き込み／添字、primitive castの代替式、明示的Bool条件で期待primitive型が決まる必要があります。推論var n = unbox xは拒否します。型付き引数／返却値の期待配列型もリテラルへ伝わり、その文脈で空[]を使用できます。xを一度評価し、値種別・int32／有限float範囲を保って成功時だけxを無効化します。無効なxはInvalidReferenceException、型不一致／不正boxはInvalidCastExceptionで、失敗時はxを保持します。参照できる参照型field／要素の消費は以下に記載します。this／一時参照／pipeは消費対象にできません。無効なローカルをclass／box getter、メソッドのreceiver、配列読み書き／Length／foreach、withメンバー経由で参照するとInvalidReferenceExceptionです。getter内でも同じ規則で消費できます（決定0124）。明示asは既存の失敗契約に従います。GCはすべてのroot／強参照がなくなった場合だけ回収します。演算・条件式のunboxingは5.2.2に記載します。直接WASMは[決定0091](#wasm-values)で対応しました。[ローカル参照有効性の設計判断（英語）](../decisions/0007-local-reference-validity.md)を参照してください。以下の例はAloeBC往復後に実行します。

> <a id="reference-slot-subset"></a>参照slot消費プロトタイプ（2026-10-13）：deleteと期待型付きunboxは、参照できる参照型field（宣言class内のthis／private with field）と参照配列の添字要素にも対応します。入れ子配列参照、配列を返す関数／property／リテラルの対象も使用できます。対象と添字は一度だけ評価し、rootを持つ一時ローカルに保持します。unboxは保持したslotから型・範囲が正しいboxを取り出し、成功時だけ同じslotを無効化します。失敗時は保持します。deleteは格納要素自体を参照せず、有効なowner／添字に対する無効slotの繰り返し削除は例外を出しません。無効ownerや範囲外添字は失敗します。元のobjectへの独立した別名は有効なままです。参照配列の読み取りは消費済みslotのinvalidを返し、==／!= invalidで検査できます。その参照先の操作や消費取り出しはInvalidReferenceExceptionです。通常の配列生成／代入は有効で型一致するハンドルを要求し、生のNull／scalarは拒否します。private参照fieldは無効マーカーを読める経路を使用し、primitive／pipe fieldは既存読み取りを維持します。無効化はすぐにすべての読み手から見えます（決定0088）。getter内でも消費できます（決定0124）。他の書き込みと並行したslot読み取り／取り出し／無効化の原子性は保証しません。括弧付きローカル／要素もlvalueとして扱い、property値、primitive／struct slot、this／pipe、一時参照結果は消費対象にできません。演算・条件式のunboxingは5.2.2に記載します。直接WASMは[決定0091](#wasm-values)で対応しました。[参照slot消費の設計判断（英語）](../decisions/0008-reference-slot-consumption.md)を参照してください。以下の例はAloeBC往復後に実行します。

```
function main(args: string[]): int {
    let values: Integer[] = [42];
    var alias = values[0];
    let value: int = unbox values[0];
    delete values[0];
    if (values[0] == invalid and alias.ToInt() == value) { return value; }
    return 0;
}
```

```
function main(args: string[]): int {
    let source: object = 42;
    var alias = source;
    let value: int = unbox source;
    delete source;
    if (source == invalid and invalid != alias and value == 42 and (alias as int) == 42) { return 42; }
    return 0;
}
```

Aloe は、参照が「有効」か「無効」かを状態として持つ。\
`invalid` は**代入できず**、有効性の検査に使う。

```
var obj = new FizzBuzz();
delete obj;           // obj は無効になる
if (obj == invalid) {
    print("invalid");
}
```

- `delete x;` は、参照変数 `x` を無効にする。
- **`delete` は例外を投げない。** すでに無効な変数には何もしない。
- 無効にした後に `x` のメンバーを使うと、**InvalidReferenceException** を投げる。
- 同じオブジェクトを参照するほかの変数には影響しない（無効化は変数ごと）。
- メモリをいつ解放するかは、ランタイム（GC）が決める。
- **初期化していない参照と `invalid` は区別しない。**
- `invalid` は `==` と `!=` の検査だけに使う。`x = invalid` と `let x: Foo = invalid` はコンパイルエラー。

### 8.2 無効な参照へのアクセス

```
var obj: Foo;     // 無効
obj.Value;        // InvalidReferenceException を投げる
```

- 無効な参照のメンバーを使うと、必ず `InvalidReferenceException` を投げる。
- 無効だと静的に分かる場合も、動作は同じである（最適化は実装が決める）。

---

<a id="ch9"></a>

## 9. is Operator（is 演算子）

```
if (obj is FizzBuzz) {
}


if (obj is ILogger) {
}




if (obj is Trait_A) {
}
```

- `is` は実行時の型チェックを行う（型名が右辺の場合）。
- 継承関係（Derived は Base としても扱う）を考慮する。
- インタフェースや trait に対しても使用できる。
- **曖昧な名前解決は必ずコンパイルエラー。**
- 左辺は、クラス・interface・trait・`object`・配列・コレクションなどの参照型の式でなければならない。`int` や struct などの値型の式はコンパイルエラー（型がコンパイル時に決まっている）。
- 右辺は参照型の名前でなければならない。`object` の中のプリミティブ値を調べるときは、box object の名前を書く（`o is Integer`）。`o is int` はコンパイルエラー（決定0118）。

---

<a id="ch10"></a>

## 10. Collections（配列 / リスト / セット / マップ）

### 10.1 Arrays (T[])

<a id="new-array"></a>

### 長さを指定する配列と Array.fill

`new T[n]` は長さ `n` の配列を作り、すべての要素を既定値にする。`Array.fill(配列, 値);` はすべての要素を同じ値にする（決定0123）。

```
var counts = new int[10];        // すべて 0
var names = new string[3];       // すべて ""
Array.fill(names, "none");

var grid = new int[2][];         // 要素は無効な参照
grid[0] = new int[4];
grid[1] = new int[4];
```

- 既定値は、数値が `0`、`bool` が `false`、`char` が `'\0'`、`string` が空文字列、`enum` が値 `0` のメンバーである。
- `struct` は、初期化子のあるフィールドにはその値、ないフィールドには型の既定値を入れる。コンストラクタは呼ばない。初期化子は `n` の後に1回だけ実行する。
- クラス・インターフェース・`object`・箱・配列の要素は、無効な参照になる。`a[i] == invalid` で調べられ、使うと `InvalidReferenceException` を投げる。
- 値 `0` のメンバーがない `enum`、例外、そのような値をフィールドに持つ `struct` は、既定値がないのでコンパイルエラーとする。
- `n` は `int` の式で、範囲は0〜16,777,216である。範囲外では `ArgumentException` を投げる。
- 配列の配列は `new T[n][]` と書き、長さを指定できるのは最初の `[ ]` だけである。内側の配列は別に作る。
- `Array.fill` は値を返さない文で、対象は配列だけである。List と Set には使えない。値は1回だけ評価し、参照型ではすべての要素が同じオブジェクトを指す。
- `Array` は予約語ではない。同じ名前の型や変数を宣言すると、そちらを優先する。

> <a id="array-subset"></a>現行配列プロトタイプ（2026-10-13）：固定長int[]／bool[]／byte[]／char[]／float[]／decimal[]／string[]および通常／bitfield enum・struct配列のリテラル、型付き宣言、配列型を返す関数／プロパティの結果、リテラル、ローカル変数、括弧付きの式から添字と読み取り専用Lengthを参照できます。foreachの対象にもこれらの対応配列式を使用でき、開始時に一度だけ評価したハンドルをGC中も含めて反復終了まで保持します。入れ子ループ、break、continue、空配列に対応します。要素はその反復の開始時に読み取るため、別名を通した後続要素の変更を反映します。別名変数の再代入は保持済みの対象へ影響しません。要素の書き込みも、ローカル配列、配列型を返す関数／プロパティ、リテラル、括弧付き式の添字を対象にでき、thisフィールドやwithプロパティの配列参照にも対応します。対象・添字・代入値を左から右へ一度ずつ評価し、範囲・値種別の検査は代入値の評価後の書き込み時に行います。getterから返った参照への書き込みは呼び出し元で実行され、共有する別名にも影響します。getterの中でも、メソッドと同じく要素へ書き込めます（決定0124）。Lengthは読み取り専用で、一般のスカラー式は代入対象にできません。既存pipeのforeachは引き続きpipeローカルを対象とします。constructorの初期化検査は、空でない配列リテラルでも保守的に0回反復の可能性を扱います。空の[]リテラルは型付き宣言・代入・引数・返却値・cast代替式で期待配列型が決まる文脈が必要です。要素・添字・代入値はソース順に一度ずつ評価します。配列はヒープ参照で、代入・関数引数／戻り値・classフィールド・メソッド引数では同じハンドルを共有します。foreachは対象を開始時に保持し、各要素をその反復の開始時に読みます。対象ローカルの再代入は進行中の反復へ影響しません。配列への書き込みはすぐにすべての読み手から見えます（決定0088）。getterから返った配列参照への添字読み取りは呼び出し元で実行され、現在の要素を読みます。getterは返却配列を複製・固定しません。添字は0..Length-1のintで、範囲外の添字はIndexOutOfRangeException、不正な要素値はVmExceptionです。int要素は符号付きint32範囲、byteは0..255、charはUTF-16コード単位、floatは有限のbinary32値に限定し、decimalは既存のdecimal表現を維持します。要素の値種別は一致が必要です。byte[]の宣言・代入文脈では0..255の整数リテラルをbyteへ変換し、要素書き込みにも適用します。計算済みint値は暗黙変換しません。他の数値型同士も暗黙変換・混在を許可しません。混合要素型、異なる配列型、Lengthへの代入は拒否します。長さ変更と他の要素型は未対応です。直接WASMは決定0081の配列に対応します。Set／基本Mapの対応範囲は10.3節と10.4節に記載します。基本Listの対応範囲は10.2節に記載します。mainのargs: string[]は引き続き構文上だけの対応です。ヒープ／格納方式は[配列プロトタイプの設計判断（英語）](../decisions/0001-basic-array-subset.md)を参照してください。以下の例は現行コンパイラーテストで実行します。 enum配列は最初の要素または型付き宣言／代入の文脈からenum型を決定し、文脈付きの空配列にも対応します。添字読み取りとforeach要素でもenum型を保持し、要素書き込み・リテラル・関数／class境界では異なるenumやint値を拒否します。bitfield要素には既存のマスク／シフト規則を適用します。VMはenum要素を符号付きint32、予約ヒープ型名enum:\<Name>[]で保持します。他のenum値と同様にenum型の区別はコンパイラーで検査し、任意のバイトコードの個々の値にenumタグはありません。 struct配列は、入れ子structやenumフィールドを含む既存の参照フィールドを持たないstruct値に対応します。推論／型付きリテラル、文脈付き空配列、添字、foreach、関数／class境界でstruct型を保持します。配列の別名はハンドルを共有し、要素は変更不能な値スナップショットです。読み出したローカルやforeachのコピーを変更しても格納済み要素は変わりません。要素全体を代入すると別名にも反映され、以前読み出したコピーは維持されます。添字で得たstructからフィールド・読み取り専用メソッド／getter・入れ子の値メンバー列を参照できます。values[i].fieldや入れ子フィールドへの直接代入に対応します。配列参照・int添字を一度だけ評価して元のstructスナップショットを読み、右辺を評価し、変更不能な値のフィールド列を再構築して要素全体を置き換えます。要素全体への代入とは異なり、ArrayGetが右辺評価前に添字範囲を検査します。右辺が同じ要素を変更した場合は、読み取り済みスナップショットの再構築値で上書きします。別名は置き換えを観測し、以前のコピーは維持されます。byteリテラル変換やstruct／enum型の検査はローカルstructフィールド代入と同じです。propertyやメソッド結果のメンバー列は代入対象にできません。getterの中でも代入できます（決定0124）。読み取り・変更・書き込みの一体的な原子性は保証しません。VMは予約記述子struct:\<Name>[]を使用し、値種別Structとスナップショット型名の一致を検査します。フィールド構成の検査は既存のstruct生成／ソース型検査に従い、新しいopcodeやバイトコード格納形式は追加しません。 int[\][]やPoint[\][]のような入れ子配列に対応します。既存のprimitive／string／enum／structを末端の要素型とし、内側の配列はnullでない共有参照です。各階層は固定長で、行ごとに長さが異なる配列に対応します。連続添字、内側のLength、内側配列の置き換え、対象を保持するforeachでも残りの配列型を保持し、末端型や階層数の混在は拒否します。型付き宣言／代入は空配列やbyteリテラルへ内側の型文脈を伝えます。推論では空でない最初の行が後続の空行の型文脈になりますが、文脈のない最初の空行は拒否します。外側・内側の代入は行をコピーせずハンドルを共有し、末端struct値のスナップショットとフィールド書き戻し規則は維持します。VM型名は階層ごとに[]を追加し、int[\][]、enum:Color[\][]、struct:Point[\][]などになります。入れ子要素は有効な配列ハンドルで、その型名は親の型名から最後の[]を除いた型名と完全一致する必要があります。null、classの参照、文字列そのもの、異なる階層数／型を拒否します。各入れ子要素は参照数を持つ強いヒープフィールド参照です。GCは外側からだけ到達可能な内側配列も保持し、同じハンドルの重複を数え、置き換え時に参照を外します。既存のヒープ／参照グラフ規則を使用し、class／object配列の対応範囲は以下に記載します。 string配列は型付き／推論リテラル、文脈付き空配列、配列式の添字読み書き、Length、foreach、入れ子配列と既存の関数／class／getter境界に対応します。要素はString値である必要があり、int／char／nullや暗黙変換は拒否します。配列の別名は更新を共有し、以前読み出した文字列の内容は維持されます。既存のAloeValue.Stringは変更不能な管理された文字列を保持し、AloeヒープのObjectIdを持たないため、末端の文字列要素は参照グラフのObject辺を追加しません。入れ子のstring配列ハンドルには通常の強参照を使用します。空文字・Unicode文字列・既存のリテラルエスケープはAloeBCを経由して内容を保持します。mainのargs: string[]はコマンドライン引数を注入しない構文上だけの対応のままです。一般のstring配列を追加する変更であり、引数配送や他の文字列APIは追加しません。 class配列とobject[]はリテラル、文脈付き空配列、添字読み書き、Length、対象を保持するforeach、入れ子配列、既存の関数／class境界に対応します。class配列は宣言されたclassと派生classのインスタンスを許可し、推論リテラルでは最初の要素の静的class型を使用します。配列型は不変で、Derived[]をBase[]やobject[]へ代入できません。派生インスタンスを格納する場合はBase[]のリテラル型文脈を明示します。添字で得たclassからpublic getterを参照でき、getterが返すstruct／配列のメンバー列にも対応します。要素のメソッドとpropertyは、そのまま使えます（4.3.2参照）。添字class要素を経由して、setterのあるpropertyに代入できます。privateフィールドには代入できません。object[]はclassインスタンスや配列を含む有効なAloeヒープObjectハンドルを格納し、コンパイラーは型付きobject文脈でprimitiveをboxingします。struct／pipe値は未対応で、VMは生のscalar値、Nullや無効なハンドルを拒否します。object[]からの読み出しは静的に型を限定しないobjectで、暗黙のdowncastやメンバー参照は行えません。Objectの等価比較は以下の参照同一性プロトタイプに従います。class記述子はコンパイル時の許可runtime型名をclass:Base|Derived[]のように格納し、先頭を宣言class、残りを代入可能なclass名のordinal順とします。VMは識別子形式・重複禁止・型名の完全一致を検査し、バイトコードから継承関係を独立に再構築しません。入れ子記述子は直下の配列記述子との完全一致を要求します。共有ハンドルには既存の参照数付き強参照を使用し、待機中の対象／引数を保持します。重複参照やobject配列の循環は既存の参照グループで扱い、rootを失った親・子グループの回収には複数の既存GCパスが必要な場合があります。配列の長さは変更できません。参照castは15.1節に記載します。 interface参照要素にも対応し、不変なコレクション型と[7.4節](#interface-status)の適合検査に従います。

> <a id="object-equality-subset"></a>Object同一性比較プロトタイプ（2026-10-13）：==と!=はclassインスタンスとヒープ上の配列の安定したAloe ObjectIdを比較します。base／derivedや型を限定しないobject参照を含む別名はIDが一致すれば等しく、フィールドや要素の内容が同じでも別インスタンスなら等しくありません。GCで格納Bankが移動しても同一性は維持されます。オペランドの左から右への評価と論理演算の短絡規則は既存どおりです。どこで比較しても、今の参照を比較します。既存CmpEq／CmpNe命令とAloeBC形式を再利用します。生のVM呼び出し元はヒープ参照や有効性の検査をせずObject ID値を比較し、異なる値種別やNullの既存動作は維持します。参照同士の等価比較は同一性比較です。Object／scalarの取り出しと対応する順序比較は5.2.2に記載します。structの値は、[決定0107](../decisions/0107-struct-setters-and-equality.md)からフィールドごとに比べます。ユーザー定義／構造的な等価比較は未対応です。直接WASMのObjectは[決定0089](#wasm-class-objects)で対応しました。参照castは15.1節に記載します。[同一性の設計判断（英語）](../decisions/0002-object-identity-equality.md)を参照してください。以下の例はコンパイラーテストで実行します。

```
class Box {
    field value: int;
    construct(value: int) { this.value = value; }
}
function main(args: string[]): int {
    var box = new Box(42); var alias = box; var other = new Box(42);
    var values = [1, 2]; var shared = values; var sameContents = [1, 2];
    GC.require(); GC.finish();
    if (box == alias and box != other and values == shared and values != sameContents) { return 42; }
    return 0;
}
```

```
class Box {
    field value: int;
    construct(value: int) { this.value = value; }
    public property Value: int { get { return this.value; } }
    public method update(value: int): void { this.value = value; }
}
function identity(values: Box[]): Box[] { return values; }
function main(args: string[]): int {
    var boxes = [new Box(1), new Box(22)]; var alias = boxes;
    with (identity(boxes)[0]) { .update(20); }
    GC.require(); GC.finish(); tick();
    var total = 0; foreach (box in alias) { total = total + box.Value; }
    if (boxes[0].Value == 20) { return total; }
    return 0;
}
```

```
function identity(values: string[]): string[] { return values; }
function main(args: string[]): int {
    let words: string[] = ["hello", "world"];
    var alias = words; identity(words)[0] = "Aloe";
    var count = 0;
    foreach (word in alias) { print(word); count = count + 1; }
    if (words[0] == "Aloe" and count == 2) { return 42; }
    return 0;
}
```

```
function identity(values: int[][]): int[][] { return values; }
function main(args: string[]): int {
    let matrix: int[][] = [[1, 2], [3]];
    var row = matrix[0]; row[0] = 20;
    identity(matrix)[1] = [22];
    var total = 0;
    foreach (values in matrix) { foreach (value in values) { total = total + value; } }
    GC.require(); GC.finish();
    if (matrix[0][0] == 20 and matrix[0].Length == 2 and total == 44) { return matrix[0][0] + matrix[1][0]; }
    return 0;
}
```

```
struct Point { field x: int; field y: int; }
struct Item { field point: Point; }
function identity(values: Item[]): Item[] { return values; }
function main(args: string[]): int {
    var values = [Item { point: Point { x: 1, y: 22 } }];
    var alias = values; var before = values[0];
    identity(values)[0].point.x = 20;
    if (before.point.x == 1 and alias[0].point.y == 22) { return values[0].point.x + values[0].point.y; }
    return 0;
}
```

```
struct Point {
    field x: int; field y: int;
    method sum(): int { return this.x + this.y; }
    public property Sum: int { get { return this.x + this.y; } }
}
function identity(values: Point[]): Point[] { return values; }
function main(args: string[]): int {
    var original = Point { x: 1, y: 2 };
    let points: Point[] = [original];
    var copy = points[0]; copy.x = 20;
    identity(points)[0] = Point { x: 20, y: 22 };
    var total = 0;
    foreach (point in points) { total = total + point.Sum; point.x = 0; }
    if (original.x == 1 and copy.x == 20 and points[0].sum() == 42) { return total; }
    return 0;
}
```

```
enum Color { Red, Blue }
bitfield enum Feature { Read, Write }
function identity(values: Color[]): Color[] { return values; }
function main(args: string[]): int {
    let colors: Color[] = [Color.Red, Color.Blue];
    identity(colors)[0] = Color.Blue;
    var features = [Feature.Read, Feature.Read | Feature.Write];
    features[0] = features[0] | Feature.Write;
    var count = 0;
    foreach (color in colors) { if (color == Color.Blue) { count = count + 1; } }
    if (count == 2 and features[0] == features[1]) { return 42; }
    return 0;
}
```

```
function identity(values: int[]): int[] { return values; }
class Box {
    field values: int[];
    construct(values: int[]) { this.values = values; }
    public property Values: int[] { get { return this.values; } }
}
function main(args: string[]): int {
    var values = [1, 2]; var box = new Box(values);
    identity(values)[0] = 20;
    (box.Values)[1] = 22;
    return values[0] + values[1];
}
```

```
function main(args: string[]): int {
    let bytes: byte[] = [0, 255];
    var chars = ['a', 'z'];
    var floats = [1.5, 2.5];
    var decimals = [0.1:d, 0.2:d];
    bytes[0] = 42;
    chars[0] = 'b';
    var total = 0;
    foreach (value in bytes) { if (value == 42) { total = total + value; } }
    if (chars[0] == 'b' and floats[1] == 2.5 and decimals[0] + decimals[1] == 0.3:d) { return total; }
    return 0;
}
```

```
function values(): int[] { return [10, 20, 12]; }
function main(args: string[]): int {
    var total = 0;
    foreach (value in values()) { total = total + value; }
    foreach (flag in [true, false]) { if (flag) { return total; } }
    return 0;
}
```

```
function values(): int[] { return [40, 2]; }
function main(args: string[]): int {
    if ([true, false][0] and values().Length == 2) {
        return values()[0] + ([1, 2]).Length;
    }
    return 0;
}
```

```
function main(args: string[]): int {
    let values: int[] = [10, 20, 30];
    var alias = values;
    alias[1] = 2;
    var total = 0;
    foreach (value in values) { total = total + value; }
    if (values.Length == 3 and values[1] == 2) { return total; }
    return 0;
}
```

```
let arr: int[] = [1, 2, 3];
let matrix: float[][] = [[1.0, 2.0], [3.0, 4.0]];
```

### 10.2 Lists (T())

> <a id="list-subset"></a>変更可能なListサブセット（2026-10-14）：T()型と括弧内のカンマ区切りリテラルは、int／bool／byte／char／float／decimal／string、通常・bitfield enum／struct／class／object／名前付きboxに対応します。入れ子およびList／配列混在suffixは各階層の種類を保持します。int()()はListのList、int[\]()は配列のList、int()[]はListの配列です。型文脈から空の子リテラル型を与えます。List.Add(value)／List.RemoveAt(index)で同じ共有handleの長さと要素を変更します。Addは要素型の完全一致、RemoveAtは範囲内int添字を要求します。変更した長さと要素は、すぐにすべての読み手から見えます（決定0088）。両操作はgetterの中でも使えます（決定0124）。Syscall36 ListAddと37 ListRemoveAtを追加しますがopcode／AloeBC形式は変えないため、新操作を含むmoduleは旧runtimeで実行できません。添字、Length、foreach、別名、struct snapshot書き戻し、参照消費、class fieldは既存規則を再利用します。Listと配列は別型で、明示参照castもコレクション形状の完全一致を要求します。入れ子runtime記述子はnested:list:\<child>またはnested:array:\<child>を使います。opcode／codec形式は追加せず、旧runtimeはこの記述子を拒否します。任意のLength代入／Resizeは未対応です。直接WASMは[決定0091](#wasm-collections)で対応しました。Set／Mapは10.3／10.4節に記載します。[基本Listの設計判断（英語）](../decisions/0011-basic-list-subset.md)と[入れ子コレクションの設計判断（英語）](../decisions/0012-nested-list-collections.md)と[変更可能なListの設計判断（英語）](../decisions/0014-resizable-list-operations.md)を参照してください。以下の例はAloeBC往復後に42を返します。 interface参照要素にも対応し、不変なコレクション型と[7.4節](#interface-status)の適合検査に従います。

```
function main(args: string[]): int {
    let values: int() = (20, 21);
    var alias = values;
    alias[1] = 22;
    var total = 0;
    foreach (value in values) { total = total + value; }
    if (values.Length == 2 and alias == values) { return total; }
    return 0;
}
```

```
let lst: int() = (1, 2, 3);
let objLst: FizzBuzz() = (new FizzBuzz(), new FizzBuzz());
```

### 10.3 Sets (T{})

> <a id="set-subset"></a>基本Setサブセット（2026-10-14）：T{}でSet型を宣言し、{value, ...}で生成します。空リテラルには期待Set型が必要です。primitive scalar・string・通常／bitfield enum・静的に名前を指定したclass／interface referenceに対応します。class／interface referenceはObjectId identityで比較し、struct・generic object reference・その他の参照は拒否します。重複値は最初の挿入位置を保って除去し、foreachは挿入順で反復します。Countは読み取り専用です。Add(value)、Remove(value)、Contains(value)は要素型の完全一致を要求し、存在しない値のRemoveは何もしません。Clear()は全要素を削除し、共有Set handleと別名を維持します。UnionWith(other)、IntersectWith(other)、ExceptWith(other)は要素型が完全一致するSetを受け取り、receiverを変更します。和集合は相手側の新規要素を相手側の順で追加し、積集合・差集合はreceiverの挿入順を維持します。添字アクセスとLength変更には対応しません。共有heap handleが別名とclass／interface参照辺を保ちます。変更はすぐにすべての読み手から見え（決定0088）、getterの中でも変更できます（決定0124）。Syscall38～40と48～51はopcode／AloeBC形式を変更せず、旧runtimeはSet操作を含むmoduleを実行できません。[基本Setの設計判断（英語）](../decisions/0015-basic-set-subset.md)を参照してください。

```
let st: int{} = {1, 2, 3};
let words: string{} = {"Aloe", "VM"};
```

### 10.4 Maps (map\<K/V>)

> <a id="map-subset"></a>基本Mapサブセット（2026-10-14）：map\<T>はmap\<string/T>の省略形で、両形式は不変型です。明示的なK/V形式ではkeyにprimitive scalar、通常／bitfield enum、静的に名前を指定したclass／interface referenceを指定できます。valueはそれらに加えてgeneric object referenceと名前付きbox referenceに対応します。generic object key、struct key/value、入れ子コレクション型は未対応です。class／interface reference keyはObjectId identityで比較し、強参照heap edgeを保ちます。class／interface値は参照identityと強参照heap edgeを保ち、派生型値は既存のclass／interface代入規則に従います。generic object値は既存object cast／boxing規則を使います。角括弧key:valueリテラルは型を推論し、空の[]には期待Map型が必要です。keyとvalueはソース順に一度ずつ評価し、重複キーは最初の位置と最後の値を保ちます。Countは読み取り専用で、添字読み取りは存在しないkeyではKeyNotFoundExceptionを投げます。ContainsKey(key)、Set(key,value)、Remove(key)に対応します。SetとRemoveは文として書き、添字による要素の代入はありません。foreach(key in map)はkeyを挿入順で反復します。foreach(key, value in map)では各反復の開始時にkeyとvalueのローカル変数へ対応する値を設定します。ループ本文のMap変更は次の反復から反映されます。別名と関数／class境界で同じheap identityを保ちます。変更はすぐにすべての読み手から見え（決定0088）、getterの中でも変更できます（決定0124）。Syscall41～47はopcode／AloeBC形式を変えず、旧runtimeは新操作を実行できません。直接WASMは[決定0091](#wasm-collections)で対応しました。[基本Mapの設計判断（英語）](../decisions/0016-basic-map-subset.md)を参照してください。以下の例はAloeBC往復後に42を返します。

```
function main(args: string[]): int {
    let values: map<int> = ["first": 10, "answer": 20, "answer": 21];
    var alias = values;
    alias.Set("answer", 42);
    alias.Set("temporary", 9);
    values.Remove("temporary");
    values.Remove("missing");
    if (values.Count == 2 and values.ContainsKey("answer") and not values.ContainsKey("Answer") and alias == values) {
        return values["answer"];
    }
    return 0;
}
```

---

<a id="ch11"></a>

## 11. enum and bitfield enum

### 11.1 Normal enum

```
enum Color {
    Red,
    Green,
    Blue
}
enum Code {
    Zero,          // 0
    First = 10,
    Next,          // 11
    Alias = 10,
    Negative = -2
}
```

- 内部表現は常に int32。
- 明示値は符号付き int32 範囲の整数リテラル（10進、16進、2進、符号は1つまで）を指定できる。定数式や別メンバーの参照は現在のコンパイラでは未対応。
- 最初の省略値は 0。以後の省略値は直前の値 + 1 とし、int32 範囲を超える場合はコンパイルエラー。明示値で自動採番を再設定できる。
- 異なるメンバー名に同じ値を指定でき、同じ enum 型内では等しい値として比較される。値が同じでも別の enum 型や整数との暗黙の混用は認めない。
- enum 型も型ベース with の対象となり、`with (Color) { Red; }` などで列挙子に短縮アクセスできる。

### 11.2 bitfield enum

```
bitfield enum LogFlags {
    None = 1 << 0,
    Info = 1 << 3,
    Warn,
}
```

---

<a id="ch12"></a>

## 12. main Block（エントリポイント）

```
function main(args: string[]): int {
    var input = new Input();
    var game = new Game();




    while (true) {
        input.update();
        game.update(input);




        tick();




        if (input.EscapePressed) {
            break;
        }
    }




    return 0;
}
```

- `main()` は通常 method とは異なる特殊な実行コンテキストで、プログラム開始時に 1 回だけ実行される。
- main の生存中に main scope から直接または間接的に参照可能な Object Reference 集合を、言語意味論上の Root とする。
- main 自身は Tick 処理の対象外であり、Tick を駆動する。
- `tick()` は main からのみ呼び出せる Runtime intrinsic または専用 statement とし、同期 Barrier として動作する。
- `tick()` が return した時点で、現在 Tick で動いている Task の run()、Reference Graph / Reference Group / Reference Count 更新、Destruction Candidate 判定は完了している。物理 GC 処理は `tick()` の責務に含めない。
- `GC.debug` は main から読み書きできる Runtime 組み込みの `public static property<bool>` とし、GC の Reference Graph / Plan / Sweep / Move / FreeBlock ログを有効または無効にする。VM 命令トレースの有効状態や GC の生存判定には影響しない。
- `GC.debug = true` の診断中は、各 GC work の実行時間と Aloe Heap 使用量をログへ出力してよい。少なくとも GC 終了ログには `elapsedMs`、live Object slot の `heapUsedBytes`、確保済み Bank 全体の `heapReservedBytes` を含める。診断時は `ReferenceGraph` / `Plan` / `Sweep` / `Move` / `FreeBlock` の各 phase 時間と total を個別に出力してよい。Host managed memory を取得可能な実装では参考値 `managedBytes` を併記してよい。
- 1 回の program 実行中に GC debug が一度でも有効化された場合、program 終了時に `[PERF]` summary を出力してよい。summary は program 実行時間 `elapsedMs`、その実行中の累積 GC 時間 `gcElapsedMs`、終了時の memory metrics を含む。compile 時間は program 実行時間に含めない。
- `GC.require()` は main からのみ呼び出せる Runtime intrinsic とし、通常の GC budget を守って 1 回の GC work を明示的に要求する。Plan が未完了の場合は後続の GC work へ持ち越してよい。
- `GC.finish()` は main からのみ呼び出せる Runtime intrinsic とし、現在要求されている未完了 GC cycle を同期的に完了させる。active GC Plan が存在しない場合は no-op とし、新しい GC cycle を開始してはならない。生存判定は変更せず、明示的な blocking operation として通常の移動 budget を一時的に超えて処理してよい。
- main が return するとプログラムを終了し、残存 Object Graph / Reference Group は破棄可能とする。
- main の引数・戻り値形式は既存エントリポイント規則に従う。本節は実行コンテキストと Tick 駆動の意味論を追加する。

---

<a id="ch13"></a>

## 13. Standalone `_`（廃止）

`_` 単独を識別子として使う構文は廃止され、使用不可とする。\
終了コードや値の破棄を表す特別な意味も持たない。特に `_ = 0;` のような書き方はコンパイルエラーとする。\
`main` は `int` を返し、終了コードは `return` で返す。

---

<a id="ch14"></a>

## 14. swap Keyword（swap キーワード）

> <a id="local-scalar-swap-subset"></a>採用済みローカルscalar swap（決定0040、2026-11-04）: swap(a,b); は同じ宣言型のローカル変数または引数の識別子2つを受け付けます。対象型はint・bool・byte・char・float・decimal・stringです。両方を読み取ってから書き込み、正確な値を保持します。同じslot同士は何もしません。同名変数は通常の字句スコープで解決します。暗黙変換・boxing・名目型の消去は行いません。field・property・添字・関数呼び出し・複合式と、参照型・enum・structは対象外です。直接WASMは既存のint・bool・byte・char・floatに対応し、stringは決定0081、decimalは[決定0091](#wasm-decimal)で対応しました。将来の変更不可bindingはswapによる書き込みも拒否する必要があります。既存のstack転送で実現し、runtime・bytecodeは変更しません。

```
var a = 10;
var b = 20;
swap (a, b);
print(a);
print(b);
```

---

<a id="ch15"></a>

## 15. Operators（演算子）

### 15.1 as 演算子と ifnot（キャストと代替）

> <a id="reference-cast-subset"></a>参照castプロトタイプ（2026-10-13）：E as Tはclass、object、対応済み配列の参照オペランドと対象型に対応します。class対象は宣言classと既知の派生classを許可し、配列対象は正規runtime記述子の完全一致を要求して型の不変性と階層数を維持します。オペランドは一度だけ評価し、成功時はコピーや割り当てをせず元の有効なObjectIdを返します。型不一致、Null、無効な参照はInvalidCastExceptionとなり、ifnot省略はifnot throwと同じです。E as T ifnot Fは失敗時だけFを評価し、代替参照の有効性と対象型を再検査します。Fは型文脈付き空配列や入れ子castに対応します。Fは式全体を消費するため、その結果を比較・算術式で使う場合は代替付きcastを括弧で囲みます。優先順位は単項演算より低く乗算より高く、連続cast、括弧付きclass結果のgetter読み取り、配列添字に対応します。メソッド呼び出しは既存のローカル／with対象を使用します。cast検査は対象を変更しません。primitive同型castは以下に記載します。struct／enumへのcast、数値変換、nullable castは未対応です。直接WASMは[決定0089](#wasm-class-objects)で対応しました。boxing／非消費取り出しは2.4節に記載します。class記述子は既存のコンパイラー生成の型名許可リストを使用し、VMは継承関係や任意のバイトコード記述子の真正性を独立に検証しません。[参照castの設計判断（英語）](../decisions/0003-checked-reference-casts.md)を参照してください。以下の例はコンパイラーテストで実行します。

> <a id="primitive-cast-subset"></a>primitive同型castプロトタイプ（2026-10-13）：asの対象int、byte、char、float、decimal、string、bool／booleanに対応します。同じruntime値種別だけが成功し元の値を返します。intは符号付きint32、floatは有限値である必要があります。異なる値種別、Null、不適合なヒープ参照はInvalidCastExceptionです。asは数値変換や解析を行いません。型が一致するboxの取り出しは2.4節に記載します。例えば1 as floatや1 as byteは変換せず失敗します。同型castはfloatの負のゼロ、decimalの精度、String内容を保持します。ifnotは失敗時だけ評価し、代替式は対象型と完全一致、または期待型の文脈で暗黙に取り出せる型一致boxである必要があります。代替式に限り既存の範囲内byteリテラル文脈を許可します。オペランドは一度だけ評価し、ifnot省略はifnot throwと同じです。既存castの優先順位・連続cast・式全体を消費する代替式規則に従います。enum／struct／pipeオペランドとenum／struct対象は未対応で、ソース検査でenum型の消失を防ぎます。型一致boxからprimitiveへ取り出せるようになり、primitiveはas objectでboxingできます。名前付きbox APIは2.4節に記載します。直接WASMは[決定0091](#wasm-values)で対応しました。[primitive castの設計判断（英語）](../decisions/0004-primitive-identity-casts.md)を参照してください。以下の例はコンパイラーテストで実行します。

```
function fallback(): int { print(99); return 42; }
function main(args: string[]): int {
    let original: int = 42;
    var same = original as int ifnot fallback();
    var replacement = 1.5 as int ifnot fallback();
    if (same == 42 and replacement == 42) { return 42; }
    return 0;
}
```

```
class Box {
    field value: int;
    construct(value: int) { this.value = value; }
    public property Value: int { get { return this.value; } }
}
class Other { }
function main(args: string[]): int {
    var box = new Box(42); let values: object[] = [box, [1, 2], new Other()];
    var typed = values[0] as Box;
    var row = values[1] as int[]; row[0] = 42;
    var fallback = values[2] as Box ifnot box;
    if (typed == box and fallback == box and typed.Value == 42 and (values[1] as int[])[0] == 42) { return 42; }
    return 0;
}
```

Aloe には括弧キャスト構文がなく、型変換は `as` 演算子で行う。\
`as` は失敗時に `InvalidCastException` を投げる。`ifnot` により代替値、または `throw` を指定できる。

```
let o: object = 123;                   // boxing: Integer




let i1: int = o as int;                // OK（unboxing）。失敗時は InvalidCastException
let i2: int = o as int ifnot -1;       // 失敗時は -1 を使う
let i3: int = o as int ifnot throw;    // 失敗時は InvalidCastException（省略時と同じ）
```

- `E as T` の右辺 `T` が参照型の場合、実行時の型チェックを行う。
- `E as P` の右辺 `P` がプリミティブ型の場合：
  - `E` がプリミティブ `P` なら成功。
  - `E` が対応する box object（例：`Integer`）なら `ToXxx()` により成功。
  - それ以外は失敗（`InvalidCastException`）。
- `ifnot` を省略した場合は `ifnot throw` と同義とする。
- **型変換は行わない。** 数値型同士の変換、文字列パース等は行わない（パースは `Parse` を用いる。2.4.2参照）。数値の変換は決定0080の `aloe.system` の関数で行う。
- `ifnot` 節は、キャストが失敗した場合にのみ評価する。

### 15.2 演算子一覧（算術 / 比較 / 論理 / ビット）

Aloe の主要な演算子は次の通りである。型付けにより不正な組み合わせはコンパイルエラーとなる。

- 算術：`+`, `-`, `*`, `/`, `%`。`%` は `int`、`float`、`decimal` に対応する。`int`/`float` 混在は `float` に、`decimal`/`int` 混在は `decimal` に昇格する。
- 単項：`-x`, `+x`, `~x`（int）, `not x`。`-x` は `0 - x`、`+x` は `0 + x` と同じで、`byte` の結果は `int` になる。`-2147483648` の符号を変えると `OverflowException`（決定0117）。
- 整数の割り算は0の方向へ切り捨て（`-7 / 2` は `-3`）、余りの符号は左の値に合わせる（`-7 % 2` は `-1`）。`-2147483648 / -1` は `OverflowException`、`-2147483648 % -1` は `0` とする。`byte` どうしの算術の結果は `int` になる（決定0124）。
- 比較：`==`, `!=`, `<`, `<=`, `>`, `>=`
- 論理：`and`, `or`（短絡評価）
- 文字列に使える比較は `==` と `!=` だけで、UTF-16のコード単位の並びが同じかを比べる。`char` の大小は、UTF-16のコード単位の値で決まる。文字列、`bool`、`enum` の大小比較はコンパイルエラーとする（決定0124）。
- ビット（int / bitfield enum）：`&`, `|`, `^`, `<<`, `>>`
- 代入：`=`

### 15.3 演算子優先順位（概要）

優先順位は一般的な言語と同様に「単項 > 乗除 > 加減 > シフト > 比較・等価・`is` > `&` > `^` > `|` > `and` > `or` > `|>` > 代入」の順とする。比較・等価・`is` は同じ段で、続けて書けない（`a < b == c` は `(a < b) == c` と書く）。\
厳密な規則は実装が定義してよいが、曖昧さが生じる場合は括弧により明示すること。

<a id="pipe-forward-operator"></a>

### 15.4 |> 演算子（値を最初の引数として渡す）

`x |> f(a, b)` は `f(x, a, b)` と、`x |> f` は `f(x)` と同じ意味である（決定0095）。

- 二項演算子の中で最も優先順位が低く、左結合である。`a + b |> f` は `f(a + b)`、`x |> f |> g(1)` は `g(f(x), 1)` である。
- 左の式を先に1回だけ評価し、その後に右の引数を左から順に評価する（`f(x, a)` と同じ順序）。
- 右に書けるのは、関数名（トップレベルの関数、同じクラス・構造体のメソッドの省略形）と関数型のローカル変数である。かっこを省くと左の値だけを渡す。`obj.m`、`Class.m`、ラムダ、組み込み（`print` など）はコンパイルエラーである。
- 左の値は最初の引数の型に代入できなければならない。引数のない関数、void の左、void を返す関数を値として使う場合はコンパイルエラーである。
- `|>` は pipe の接続には使わない（pipe は 18章の `|` と `|:`）。直接WASMでも同じ結果になる。

```
function twice(x: int): int { return x * 2; }
function sub(a: int, b: int): int { return a - b; }
print(10 |> sub(3));               // sub(10, 3) = 7
print(3 |> twice |> sub(1));      // sub(twice(3), 1) = 5
```

<a id="unbox-operator"></a>

### 15.5 unbox 演算子（消費する取り出し）

`unbox` は、参照変数からプリミティブ値を取り出し、成功すると変数を無効にする。

```
let o: object = 123;         // boxing: Integer
let i: int = unbox o;        // i = 123、o は無効になる
```

- 対象は、代入できる参照（変数、フィールド、配列の要素）でなければならない。
- 期待する型がプリミティブ `P` に決まる所（型付きの代入、引数、return）だけで使える。
- 評価の規則（`x` は1回だけ評価する）：
  - `x` が無効なら `InvalidReferenceException` を投げる（`x` は変わらない）。
  - 型が一致しなければ `InvalidCastException` を投げる（`x` は変わらない）。
  - 成功すれば値を返し、`delete x;` と同じように `x` を無効にする。
- 暗黙 unbox キャスト（5.2.2）は参照を消費しない。

---

> <a id="wasm-scalar-subset"></a>現行の直接WASMスカラープロトタイプ（2026-10-19）：同期free functionは、型付きInt／Float／Bool／Byte／Char／enumの引数、local、戻り値に対応します。Intはi64、FloatはIEEE 754 binary32（f32）、Bool／Byte／Charはi32へ対応付け、CharはUTF-16コード単位1個をゼロ拡張します。Floatを1つ以上含む数値演算はFloat／Int／Byteオペランドに対応します。算術演算はVMと同じbinary32へ昇格し、混在比較はf64へ拡張してint32対FloatのVM順序を保ちます。Float剰余はbinary32の精度を保つ段階的な2倍化と減算で実行し、被除数の符号を維持します。非有限被除数、NaNの除数、ゼロ除数はtrapになります。無限大の除数ではVMと同様に有限な被除数を返します。その他、非有限結果、非ゼロオペランドによる乗除算結果のゼロへのunderflow、ゼロ除算、範囲外数値オペランド、非有限Float引数も実行時guardでtrapになります。決定0080の数値変換のうち decimal を使わないもの（to_int、to_float、to_byte、to_char）は、切り捨て・最も近いbinary32への丸め・範囲検査に変換され、VMと同じ結果になります。失敗はtrapです。文字列と配列は決定0081（次の注記）に従います。decimal演算、その他のSyscall、object操作はこの試作の範囲外でした。現在の直接WASMの対応範囲は、以下の注記のとおりです。ソースとAloeBCの型検査は、物理WASM型が同じscalar種別も区別します。

> <a id="wasm-string-array-values"></a>直接WASMの文字列・配列（決定0081）：string と、固定長の int[]・float[]・bool[]・byte[]・char[]・string[]・enum の配列を、ローカル変数と、モジュール内部の関数どうしの引数・戻り値で使えます。対応する操作は、文字列リテラル、`+`、`==`／`!=`、`print` と、配列リテラル、添字の読み書き、`Length`、`foreach`、同一性の比較で、結果はVMと同じです。範囲外の添字は `IndexOutOfRangeException`（決定0120）、`delete` した配列の使用は `InvalidReferenceException`（[決定0125](../decisions/0125-wasm-and-repl-parity-fixes.md)）で、捕まえなければtrapします。値は WebAssembly GC の参照で、回収は実行環境が行います。そのため、このモジュールには WasmGC に対応した実行環境（Node.js 22、Chrome 119 以降）が必要です。スカラーだけのモジュールには不要です。`print(string)` はホスト関数 `aloe.print_string(externref)` を呼び、ホストはエクスポートされた `aloe_string_length(ref): i32` と `aloe_string_char(ref, i32): i32`（UTF-16コード単位）で中身を読みます。文字列・配列を引数か戻り値に持つ関数はエクスポートしません。[決定0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md)（2026-12-22）からはエクスポートします（[境界の注記](#wasm-boundary)）。配列リテラルは10000要素までです。通常のコンパイルで作った .aloebc には文字列・配列の型情報がないため、aloe2wasm にはソースを渡してください。List・Set・Map、入れ子・decimal・struct・object の配列はこの決定の範囲外でした。決定0091と決定0097（項目5）から使えます。

> <a id="print-type-names"></a>参照とstructの `print`（決定0097、2026-12-18、ユーザー決定）：VMと直接WASMは型名を表示します。配列・List・Set・Map・pipe・関数の値・structは、ソースに書く形の静的な型名を表示します（`int[]`、`int()`、`string{}`、`map<string/int>`、`(int) -> int`、`Pair`）。class・interface・`object` の参照はオブジェクト自身のクラス名、箱は中の値の型名（`int`）、例外は `TypeName` を表示します。無効な参照は `null` です。この決定より前のVMは、`object#` とヒープの番号、および `<Struct>` を表示していました。Taskは従来どおり `task#` と番号を表示します。

> <a id="wasm-class-objects"></a>直接WASMのclassオブジェクト（決定0089、13a、2026-12-09）：class（`extends`、virtualとoverrideのメソッド、trait を含む）、メソッドとgetだけのプロパティを契約に持つinterface、コンストラクタ、インスタンスのフィールド、publicプロパティのget、静的フィールド、静的プロパティ、静的メソッド、classとinterfaceの間の `is` と `as`、`lock` は、直接WASMでもVMと同じ結果になります。オブジェクトは WasmGC のレコードで、例外の値（決定0082）と同じ `(array (mut anyref))` です。要素0にclass名を持ち、その後にフィールドが続きます。int と float のフィールドは箱に入れ、bool、byte、char のフィールドは i31 にします。virtual、interface、traitビューの呼び出しは、呼び出し箇所の記述子ごとに生成する関数を通り、class名を比べて実装を選びます。静的フィールドは書き換え可能な anyref のグローバルです。`as` の失敗は InvalidCastException、無効な参照（一度も代入していない参照フィールドなど）の使用は InvalidReferenceException になり、メッセージはVMと同じです。捕まえなければトラップします。一度も代入していないスカラーや文字列のフィールドの読み取りは、VMでエラーになるのと同様にトラップします。直接WASMは1つのスレッドで動くため、`lock` は対象が有効かだけを検査し（InvalidReferenceException「lock target is null or invalid.」）、所有者や再入の回数を持ちません。`guarded`・`own`・`owners` のコンパイル時の検査はVMと同じです。オブジェクトを引数や戻り値に持つ関数はエクスポートしません。プロパティのset（interfaceのものを含む）は決定0097で対応しました。オブジェクトのprintは決定0097から使えます（[参照のprint](#print-type-names)）。`object` から配列・Mapへのキャストは決定0097の第5項、List、Set、Mapは13c-2で対応しました。Taskは[Taskの注記](#wasm-tasks)、struct・箱・オブジェクトの配列は[値の注記](#wasm-values)を参照してください。[決定0106](../decisions/0106-wasm-object-with-and-unimplemented-calls.md)（2026-12-22）から、オブジェクトと名前付きの箱を対象にした `with` ブロックを使えます。実装したクラスのないinterfaceやtraitのメソッドとプロパティの呼び出しを含むソースもコンパイルできます。その型の参照は必ず無効なので、VMと同じく、引数を評価する前に `InvalidReferenceException` になります。

> <a id="wasm-tasks"></a>直接WASMのTask（決定0090、13b、2026-12-11）：Taskの生成、フィールド、`start()`、`stop()`、`delete`、メソッドの呼び出し（呼び出した場所で実行します）、`tick()`、Taskが自分を削除する場合は、直接WASMでもVMと同じ結果になります。Taskはオブジェクトと同じレコードで、要素0に型名、続いて番号、状態、実行中の入口の数、スロット、型の番号を持ち、その後にフィールドが続きます。Taskの型ごとに、スロットの表と空きスロットのスタックをグローバルに持ちます。VMのTaskプールと同じく、新しいTaskはその型で最後に空いたスロットを再利用し、番号は1から増えるだけで、Taskの `print` は `task#` と番号を表示します。`tick()` は、実行中のTaskを型の宣言順、次にスロット順で控え、その間に削除されていないものの `run()` を呼びます。`run()` から出た例外は `tick()` から出て、後の `tick()` は続けて動きます。失敗したコンストラクタはそのTaskを削除します。削除したTaskを使うと、VMと同じメッセージの InvalidReferenceException になります。Taskが自分を削除すると、`finally` だけが受け取る内部専用の例外を投げます。型のない catch を含め、catch はこれを捕まえません。その `finally` の中の catch は新しいエラーを処理でき、`finally` から出たエラーはTaskの入口の呼び出し元へ届き、それ以外ではその呼び出しは普通に戻ります。例外で動いている `finally` の中で自分を削除した時は、VMと同じく、その例外が呼び出し元へ届きます（決定0125）。Taskを引数に持つ関数はエクスポートしません。決定0101（2026-12-20）から、Taskを使うモジュールの2つのエクスポートで、ホストはVMのLastTaskFailureと同じ内容を読めます。`aloe_task_failure_id()` は、`tick()` で最後に `run()` が失敗したTaskの番号（i64）を返し、失敗がなければ0です。`aloe_task_failure_text(part)` は、Taskの型名（0）、メソッド名（1）、例外の型名（2）、メッセージ（3）の文字列の参照を返し、なければ null です。ホストは `aloe_string_length` と `aloe_string_char` で読みます。次の失敗で上書きし、後の `tick()` が成功しても残り、トラップの後も読めます。VMと同じく、Taskは1つずつ順に実行します。decimalのTaskフィールドは決定0091（13c-3）から使え、VMと同じ結果になります。

> <a id="wasm-values"></a>直接WASMのstruct・箱・オブジェクトの配列（決定0091、13c-1、2026-12-11）：structの値（リテラル、コンストラクタ、フィールド、入れ子のstruct、プロパティ、メソッド、`with`）、`object` と名前付きの箱（Integer、Byte、Char、Float、String、Boolean）への出し入れ、`ifnot` の有無を問わないプリミティブや箱への `as`、演算での暗黙の取り出し、`unbox`、`invalid`、ローカル・参照のフィールド・配列の要素の `delete`、class・interface・`object`・名前付きの箱の参照の配列は、直接WASMでもVMと同じ結果になります。structの値は例外の値と同じ記録で、フィールドへの書き込みはVMと同じく、変更したコピーを作ります。箱は、要素0にVMの箱の型名（`box:int` など）、要素1に値を持つ記録です。箱に入れるたびに新しい箱ができ、参照どうしの `==` は同じ実体かを比べます。キャストの失敗は InvalidCastException、無効な参照の `unbox` は InvalidReferenceException で、メッセージはVMと同じです。無効な参照は null 参照で表します。参照の配列は WasmGC の `(array (mut anyref))` で、添字の検査は他の配列と同じです。直接WASMの `object` にはclassのオブジェクトと箱を入れられ、decimal は決定0097（項目5）から、List・Set・Map は[決定0100](../decisions/0100-wasm-collection-fields.md)から、配列は[決定0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md)（2026-12-22）から入れられます。`object` に入れた配列は、要素0が `array:` と実行時の型名のレコードで包むので、`print`・`is`・`as`・`ifnot` は正確な型を見て、`==` は配列そのものを比べます。結果はVMと同じです。`Result<T>` はpipe（W16）、decimalの値と箱は13c-3（[decimalの注記](#wasm-decimal)）、List・Set・Mapは13c-2（[コレクションの注記](#wasm-collections)）で対応しました。決定0097の第5項（2026-12-19）から、`object` に decimal も入れられ、配列・List・Set・Map の要素に decimal・struct・例外・配列・List を使えます（`decimal[]`、`Pair[]`、`int[][]`、`int()[]`、`int[]()`、`decimal{}`、`map<decimal/int>` など）。結果はVMと同じです。struct を `object` に入れることは、VM でもできません。[決定0126](../decisions/0126-repl-constants-and-object-storage.md)（2026-12-29）から、関数の値とpipeも `object` に入れられます。配列・List・Set・Mapを、一致することのない型へ `as`・`is` で調べることもでき、VMと同じく実行時に InvalidCastException か `false` になります。

> <a id="wasm-collections"></a>直接WASMのList・Set・Map（決定0091、13c-2、2026-12-14）：int、float、bool、byte、char、enum、string と、class・interface・object・名前付きの箱の参照を要素（Mapではキーと値）とするList・Set・Mapのローカル変数、引数、戻り値を、VMと同じ結果で直接WASMへ変換します。対象は、リテラル（Setは重複を最初の位置で1つにし、Mapの重複キーは最初の位置と最後の値を残す）、添字、`Length`・`Count`、`List.Add`・`List.RemoveAt`、Setの `Add`・`Remove`・`Contains`・`Clear`・`UnionWith`・`IntersectWith`・`ExceptWith`、Mapの添字・`Set`・`Remove`・`ContainsKey`、別名、挿入順の `foreach` です。コレクションは共有される1つの記録（実行時の型名、予備の容量を持つ中身の記録、個数）で、SetとMapは線形探索なので、順序は常にVMと同じです。範囲外の添字（IndexOutOfRangeException）、存在しないMapのキー（KeyNotFoundException）、32ビットを超えるint（VmException）は、VMと同じ例外とメッセージになります。コンパイラは各コレクションの完全な型名を、AloeBCの任意の型名セクション（0x06）に記録します。このセクションはコレクションを使う直接WASM用のモジュールにだけ書くため、ほかのモジュールは変わりません。[決定0100](../decisions/0100-wasm-collection-fields.md)（2026-12-20）から、List・Set・Map はクラスのインスタンスのフィールドと `object` にも入れられ、VMと同じ結果になります。フィールドの読み出しはコレクションの型を名前で示し、レコードは箱に入れずにそのまま格納します。print・is・as（ifnot を含む）・== はVMと同じように扱い、print はソースの型（int() など）を表示します。structのフィールドには、言語の規則で参照を入れられません。int()() や int()[] などの入れ子のコレクションは、決定0097（項目5）から使えます。

> <a id="wasm-decimal"></a>直接WASMのdecimal（決定0091、13c-3、2026-12-14）：decimalのリテラル、ローカル変数、引数、戻り値、classのフィールド、`+ - * / %`、比較、int・byteとの混在、`print`、`to_int`・`to_byte`・`to_float`・`to_decimal`、`object` と `Decimal` への箱詰め（`as`・`ifnot`・`unbox` を含む）は、VMと同じく .NET の System.Decimal と同じ結果になります。decimalは `decimal.GetBits` と同じ並び（96ビットの仮数、小数点の位置、符号）の不変なWasmGCのstructです。生成するヘルパーが32ビット単位の多倍長で正確な結果を求め、.NETと同じ丸め（偶数への丸め、除算は同じ手順）で表現に収め、printはインバリアントの文字列を出します（負のゼロは符号なし）。あふれ、乗算・除算のアンダーフロー検査、0による除算・剰余、変換の範囲エラーは、VMと同じ例外とメッセージになります。decimalの型とヘルパーはdecimalを使うモジュールにだけ入れるため、ほかのモジュールは変わりません。公開する関数の境界のdecimalは、[決定0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md)から使えます（[境界の注記](#wasm-boundary)）。decimalの配列とList・Set・Mapのdecimalの要素は決定0097（項目5）から使え、例外のdecimalのフィールドもVMと同じ結果になります。+ は言語の規則で2つの文字列だけを連結します。

> <a id="wasm-boundary"></a>直接WASMの公開する関数の境界（[決定0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md)、2026-12-22）：引数と戻り値が、スカラー・文字列・decimal・int・列挙型・float・bool・byte・char・文字列の配列だけの関数をエクスポートします。他の参照（classのオブジェクト、`object`、struct、Task、List・Set・Map、decimal・struct・オブジェクト・配列の配列）を持つ関数はエクスポートしません。ホストは文字列・配列・decimalを中身の見えない値として持ち、次のエクスポートで作って読みます。モジュールは、関数の型が使う種類のものだけを持ちます。文字列は `aloe_string_new`・`aloe_string_set_char`・`aloe_string_length`・`aloe_string_char`（決定0086）、配列は `aloe_array_length(array)` と、K = `int`（列挙型も、i64）・`float`（f32）・`bool`・`byte`・`char`（i32）・`string` ごとの `aloe_K_array_new(length)`・`aloe_K_array_get(array, index)`・`aloe_K_array_set(array, index, value)`、decimalは `decimal.GetBits` の4つの部分を使う `aloe_decimal_new(lo, mid, hi, flags)` と `aloe_decimal_bits(decimal, part)` です。新しい配列の要素は0（文字列の配列は空の文字列）で、setは要素を範囲に収めます（boolは0以外を1に、byteは下位8ビット、charは下位16ビット）。nullの引数、範囲外の添字、0〜3以外の部分、スケールが28を超えるか他のビットが立ったdecimalのflagsはtrapします。`_start` はスカラーだけのままです。

> <a id="wasm-pipes"></a>直接WASMの pipe と filter（決定0093、W16 第1段、2026-12-14）：`pipe<T>.create()`・`create(n)`、`write`、`close`、pipe の `foreach`、利用者の `filter` の結合と連結（`|:`、`| filter(f) |`）は、VMと同じ出力・同じ順序になります。main と各 filter は実行文脈で、VMと同じ FIFO の実行待ち行列、待ち行列、1024命令の quantum を持ちます（実行した AloeBC 命令を1つずつ数え、待ちのあと再実行した命令はもう一度数えます。同期呼び出しのプロパティgetterとstaticメンバーは数えず、待つこともできません）。pipe の誤りはVMと同じメッセージの VmException で、catch できます。deadlock はVMと同じメッセージで実行を失敗させ、filter の中で捕まらなかった例外は trap します。pipe を使うモジュールは JSPI のあるホスト（Node 24以降、Chrome 137以降）が必要です。モジュールは `aloe.pipe_switch`（`WebAssembly.Suspending` の関数）と `aloe.pipe_deadlock` を import し、`aloe_pipe_context` を export します。`_start` は `WebAssembly.promising` を通して呼びます。glue は `AloeWasmCompiler.PipeSchedulerScript` です。標準 filter（第2段）：`tolower`、`toupper`、`ltrim`、`rtrim`、`trim`、`lineSplit`、`startswith`、`contains`、`strstr`、`join`、`camelcase`、`pascalcase`、`snakecase`、`quote_meta`、`urlencode`、`urldecode`、`htmlspecialchars`、`htmlspecialchars_decode`、`strip_tags`、`bin2hex`、`base64encode`、`base64decode`、`utf8` は、VMと同じく実行の順番ごとに1歩ずつ動き、VMと同じ結果になります。大文字・小文字の変換、空白、`Regex.Escape` はコンパイルした .NET の表を使うので、別の版の .NET で動く VM とは、新しく追加された Unicode の文字で結果が違うことがあります。第3段（2026-12-15）：条件・switch・while・map の段（決定0055・0056・0077）は、結合した段ごとに型付きのコードへ1回だけ変換します。`pipe<Result<T>>`、`Result.Ok`・`Result.Err`、失敗の素通しと失敗した filter・段の記録を含む Result filter、Err の `Value` と Ok の `Error` の InvalidOperationException は、VMと同じです。コレクション・struct などの値の pipe は参照を渡します。Task と pipe は併用でき、Task のコード（`tick()` の `run()`、Task のメソッド・コンストラクタ）の中で待ちになる pipe の読み書きは、VMと同じ「would block」の VmException で失敗します。第4段（2026-12-16）：`html_entity_decode`（WebUtility.HtmlDecode。名前付き文字参照の表はコンパイラの .NET のもの）、`number_format`（不変カルチャの decimal.ToString。標準書式 C・E・F・G・N・P・R とカスタム書式。.NET が受け付けない書式は値ごとに失敗）、`csvenode`、`csvdecode`、`parse_str`、`json`、すべての `sort`（int・string・byte・bool・char・float・decimal の要素、`desc`、struct のキー指定。VMと同じく安定な並べ替え）は、VMと同じ結果になります。VMが受け付けない入力は、VMでは実行の失敗、直接WASMでは trap になります。第5段（2026-12-16）：ハッシュ `sha256`・`sha1`・`md4`・`crc32` は、VMと同じダイジェストのバイト列を出します。入力の読み方もVMと同じ（sha1・sha256 は1回に最大4096バイト、crc32 はたまっている全バイト、md4 は1回に1バイト）なので、文脈をまたぐ出力の順序も一致します。`shuffle`、AES、zip・tar は直接WASMではコンパイルエラーのままです（決定0093の3）。pipe を使わないモジュールは変わりません。

> <a id="wasm-host-imports"></a>直接WASMのホストの import（決定0086）：モジュールは使うホストの関数だけを import します。`extern static method` は、モジュール `aloe_extern` から結び付け名（例 `"neon.Input.isDown"`）で import します。どこからも呼ばない extern メソッドは import しません。int と enum は i64（JavaScript の BigInt）、float は f32、bool は i32、string は中身の見えない参照です。ホストは `aloe_string_length`・`aloe_string_char` で文字列を読み、返す文字列はエクスポートの `aloe_string_new(length)` と `aloe_string_set_char(text, index, codeUnit)` で作ります。例外を扱うモジュールでは、実装が投げた JavaScript の例外を import のタグ `aloe.js_tag`（`WebAssembly.JSTag` を渡す）で捕まえ、`HostException` にします。その Message は import `aloe.error_message(error)` が返す文字列です（推奨：VMの `"<.NETの型>: <内容>"` に合わせて `"<エラー名>: <内容>"`）。それ以外のモジュールでは、JavaScript の例外はそのまま呼び出し元へ出ます。`log`・`log_ex` は、VMと同じ文面で `aloe.log(level: i32, text)` を呼びます（log_ex は `" (TypeName: Message)"` を付けます）。LogLevel がちょうど1つでない場合は、呼び出す前に VmException で失敗します。どのレベルを書き出すかはホストが決めます。`exit(code)` は `aloe.exit(code: i32)` を呼びます。ホストは例外を投げて実行を終わらせます。Aloe の catch と finally はそれを見ません。aloe.exit が戻った場合、モジュールは trap します。Task・filter・エラーハンドラーのコードから呼んだ `exit` は、VMと同じ文の VmException になり、`aloe.exit` を呼びません（決定0125）。`readLine()` と `sleep(ms)` には専用の import があります（次の注記）。それ以外の入力や時刻の関数は、ホストが extern static method として用意します。

> <a id="wasm-runtime-features"></a>直接WASMの実行時の機能（決定0097 項目6、2026-12-19）：`readLine()` は `aloe.read_line()` を呼びます。ホストはエクスポートの `aloe_string_new`・`aloe_string_set_char` で作った文字列を返します。null を返した場合は、VM の入力の終わりと同じく空の文字列です。`sleep(ms)` は、負の値なら呼び出す前に VM と同じ VmException で失敗し、それ以外は `aloe.sleep(ms: i32)` を呼びます。どちらも同期の import です。ブラウザで待ちたいホストは、関数を `WebAssembly.Suspending` で包み、エクスポートを `WebAssembly.promising` で呼べます（必須ではありません）。実行環境の定数は、VM がブラウザで返す値と同じです：`ALOE_OS` は `"Unknown"`、`ALOE_TARGET` は `"wasm"`、`ALOE_BINDIR`・`ALOE_PLUGINDIR`・`ALOE_DIR_SEPARATOR` は空の文字列、`ALOE_MAX_PATHLEN` は 0。モジュールの中の定数なので import はありません。`set_error_handler`・`clear_error_handler` は VM と同じです。ホストが呼んだ関数から例外が出て、登録したレベルに Fatal が含まれていれば、ハンドラを `LogLevel.Fatal`、VM と同じ文字（Aloe のコードが投げた例外は `TypeName: Message`、実行時の失敗は Message）、ExceptionInfo で呼びます。ハンドラの中の例外は無視し、そのあとモジュールは今までどおり trap します。import はありません。

> <a id="int-bitwise-subset"></a>現行コンパイラのintビット演算（2026-10-11）：int同士の &、|、^、intの単項 \~、intとintシフト数による <<、>> に対応し、結果はintです。オペランドは実行時に符号付きint32範囲を検査し、シフト数は0..31に限定します。左シフトは上位ビットを捨て、右シフトは符号を拡張します。シフト数が0..31の範囲外の時は、VMでも直接WASMでも `ArgumentException` を投げます（決定0124）。byte・bool・char・float・decimal・通常enumやint/bitfield enumの混在はコンパイルエラーです。bitfield enum同士の既存演算は型を保持します。比較はビット演算より優先されるため、ビット判定は `(value & mask) == mask` と書きます。

<a id="ch16"></a>

## 16. Exceptions（例外）

> <a id="exception-status"></a>実装済みの同期例外サブセット：`try { ... } catch { ... }` は、同期的なAloeバイトコード呼び出し中に発生した.NET例外を捕捉します。同期呼び出し先から発生した例外も対象です。`catch (ZeroDivisionException)` のような型だけを指定する句は、既存の対応例外型またはその派生型を捕捉します。同じtryに複数の句がある場合はソース順に照合し、最初に型が一致した句を使います。型なしcatchは最後にだけ記述できます。一致する句がなければ外側のハンドラーを探索し、見つからなければVMの外へ伝播します。指定できる型名は `Exception`、`SystemException`、`ZeroDivisionException`、`InvalidReferenceException`、`InvalidCastException`、`OverflowException`、`ArgumentException`、`IndexOutOfRangeException`、`KeyNotFoundException`、`FormatException`、`InvalidOperationException`、`VmException`、`HostException` です。catch句は例外を変数に束縛できます（[決定0049](#catch-exception-info-bindings)）。裸の `throw;` は現在の例外を再送出し、catchブロック内でのみ使用できます。独自の例外型と、例外の値を指定する `throw` は、[例外の値の注記](#exception-values-contract)を見てください。別構文の `as T ifnot throw` は引き続き使用できます。メソッドとTaskの例外は呼び出し元へ伝わり、失敗したTickは元に戻しません（[決定0088](#async-errors-contract)）。 決定0082（W15、2026-12-05）で、直接WASMでも同期のtry/catch/finally、throw、再throw、独自例外型、ExceptionInfo、catch束縛に対応しました。型名とメッセージはVMと同じで、捕捉されない例外はtrapになります。

> <a id="synchronous-finally-subset"></a>同期finallyの実装範囲：自由関数、classインスタンスmethod、class constructorで、`try { ... } finally { ... }`と既存catch句に続くfinallyを使用できます。正常終了・return・break・continue・例外で1回実行します。return値は先に確保し、finallyの例外は保留中の移動や例外に優先します。finallyから外へ出るreturn・break・continueは禁止し、本体内のループへのbreak・continueは許可します。裸のthrowにはfinally内にネストしたcatchが必要です。外側の字句束縛を参照し、interface解析は保守的に扱います。asyncとstructは未対応です。決定0045で同期static scalar methodを追加しました。決定0044を参照してください。 決定0082（W15、2026-12-05）で、直接WASMでも同期のtry/catch/finally、throw、再throw、独自例外型、ExceptionInfo、catch束縛に対応しました。型名とメッセージはVMと同じで、捕捉されない例外はtrapになります。

> <a id="synchronous-static-scalar-subset"></a>同期static scalar method（2026-11-05）：`public static method name(...): T`で、int/bool/byte/char/float/decimal/stringの引数・戻り値とvoid戻り値に対応します。明示的な`ClassName.name(...)`は現在の同期呼び出しスタックで即時実行し、scalar戻り値は式、void呼び出しは文として使用します。通常の型・引数数検査、左から右の引数評価、再帰、同期try/catch/finallyを適用します。Tickへのキュー投入やthis・暗黙のinstanceアクセスは行いません。private/protected、virtual/override、継承検索、overload、static状態、型withの省略形、参照型・enum・structのsignature、直接WASMは対象外です。static async commandは決定0088で削除しました。決定0045を参照してください。

```
try {
}
catch (e) {
}
finally {
}
```

### 16.1 標準例外の概要

```
Exception
+- SystemException
|  +- InvalidReferenceException
|  +- InvalidCastException
|  +- IndexOutOfRangeException
|  +- OverflowException
|  +- ZeroDivisionException
|  +- InvalidOperationException
|  +- ArgumentException
|  +- KeyNotFoundException
|  +- FormatException
```

- `InvalidReferenceException` は無効な参照のメンバーを使った時に投げる（8章参照）。
- `InvalidCastException` は `as` / 暗黙 unbox キャスト / `unbox` の「型不一致」による失敗で投げる。
- `OverflowException` はオーバーフロー / アンダーフロー両方に用いる。
- `ZeroDivisionException` は 0 / 0.0 による除算で投げる。
- `IndexOutOfRangeException` は配列とリストの範囲外の添字で、`KeyNotFoundException` はマップにないキーの読み取りで投げる（決定0120）。リストの `RemoveAt` も範囲外なら `IndexOutOfRangeException` になる。
- 文字列を数値に変換できないときは `FormatException`（2.4.2参照、決定0120）。
- `InvalidOperationException` は不正な状態での操作に用いる（例：Result から不正な取り出し）。
- `ArgumentException` は、0〜31の範囲外のシフト数（決定0124）と、`new T[n]` の不正な長さ（決定0123）で投げる。
- 期限切れや入出力の失敗など、ここにない例外は `exception` で宣言する（決定0059・0118）。

### 16.2 catch の型注釈（一般機構）

`catch` は例外変数に型注釈を付けられる。型は例外型でなければならない。例外を絞らない `catch { ... }` は、最後の `catch` として1つだけ書ける。\
型注釈の無い `catch (e)` は `catch (e: Exception)` と同義である（決定0119）。 `catch (名前)` の名前が大文字で始まるか、宣言した型の名前であるときは、型だけの `catch` として読む。型名の書き間違い（`catch (Eception)`）が全例外を捕捉することはなく、コンパイルエラーになる。

```
try {
}
catch (e: InvalidReferenceException) {
}
catch {
    // 残りの全例外を捕捉（例外変数を束縛しない）
}
finally {
}
```

<a id="exception-values"></a>

### 例外の宣言と throw（決定0059）

> <a id="exception-values-contract"></a>2026-11-25に実装しました。`exception 名前 [: 基底] { field 名前: 型; ... }` で例外の値の型を宣言します。例外の値は構造体と同じ値型です。すべての例外型は先頭に `Message: string` と `TypeName: string` を持ち、その後に基底型のフィールド、続いて自身のフィールドが並びます。フィールドは構造体と同じ規則に従い（プリミティブ・enum・構造体の値。参照型と再帰的な配置は拒否）、例外型そのものはフィールドの型にできません。例外の宣言にはメソッド・プロパティ・コンストラクターを書けません。基底を省略すると組み込みの `Exception` になります。基底には組み込みの例外（Exception、SystemException、ZeroDivisionException、InvalidReferenceException、InvalidCastException、OverflowException、ArgumentException、IndexOutOfRangeException、KeyNotFoundException、FormatException、InvalidOperationException、VmException、HostException）か、宣言した例外を指定できます。継承が循環すると、コンパイルエラーです。値は `NotFound { Message: "...", code: 1, key: "k" }` のようなリテラルで作ります。リテラルではMessageと宣言したすべてのフィールドを1回ずつ指定し、TypeNameは型名が自動で入るため指定できません。`new` は使えません。`throw 値;` は例外型の値（リテラル・ローカル変数・引数・関数の戻り値）を投げます。それ以外の値はコンパイルエラーです。組み込みの型も `throw ArgumentException { Message: "bad" };` のように同じく投げられます。`throw;` と `as T ifnot throw` は変わりません。宣言した型Tの `catch (e: T)` は、投げられた型がTかその派生型のときに一致し、`e` はT型としてのコピーを受け取ります（派生型の値を基底型で受けると基底型のフィールドだけが見え、TypeNameには投げた型の名前が残ります）。`catch (e: Exception)` を含む組み込みの型のcatchも、その型から派生した宣言済みの例外に一致し、投げた値のMessageとTypeNameを持つ `ExceptionInfo` を受け取ります。宣言した型のcatchは、0除算などのVMやホストの例外には一致しません。照合はソースの順です。finallyと例外の置き換えは決定0044に従います。捕捉されなかった例外の値は、メッセージが `型名: Message` のエラーとしてホストへ伝わります。VMにはsyscall 65（ExceptionThrow）と66（CaughtExceptionValue）を追加し、`exception:名前` の形のcatch記述を受け付けます。opcode、既存のsyscall番号、AloeBCコンテナ形式は変わりませんが、これらの機能を使うプログラムには更新後のVMが必要です。戻り値がvoidでない呼び出しの結果を使わない書き方は従来どおり受け付けないため、例では `find` の結果を表示しています。原因の連結（inner exception）、スタックトレース、例外型のメソッド、非同期処理・Tickへの伝播（L32）、直接WASM（W15）、クラスのオブジェクトを投げることはこの範囲に含みません。 決定0082（W15、2026-12-05）で、直接WASMでも同期のtry/catch/finally、throw、再throw、独自例外型、ExceptionInfo、catch束縛に対応しました。型名とメッセージはVMと同じで、捕捉されない例外はtrapになります。

```
exception AppError { field code: int; }
exception NotFound : AppError { field key: string; }

function find(key: string): int {
    throw NotFound { Message: "not found", code: 404, key: key };
}

function main(args: string[]): int {
    try { print(find("a")); }
    catch (e: NotFound) { print(e.key); print(e.code); print(e.Message); }
    catch (e: Exception) { print(e.TypeName); }
    return 0;
}
```

<a id="async-errors"></a>

### メソッドの例外とTickの失敗（決定0065・0088）

> <a id="async-errors-contract"></a>決定0088の段階5b（2026-12-08）で、クラスの `on error`、`static on error`、Task の `on error`、`CallBuffer.onError` と `CallInfo` 構造体を削除しました。書くとコンパイルエラーです。メソッド・static メソッド・constructor・Task のメソッドが投げた例外は、C#と同じく呼び出し元へ伝わり、`try` / `catch` で受けます。Task の `run()` から出た例外は `tick()` の失敗になり、`tick()` が呼び出し元へ投げます。VMは失敗を記録し（組み込み側は `LastTaskFailure` で見られます）、次の `tick()` を受け付けます。段階5cから、失敗した Tick でも例外の前に書き込んだ内容は残ります。組み込み側の副作用は元に戻しません。filter の `on error`（18.2.2、決定0068）は変わりません。Syscall 67（CallBufferSetErrorHandler）は削除し、番号は欠番として残します。68〜70 は残します。

```
exception OutOfStock { field itemId: int; }

class Shop {
    field misses: int;
    construct() { this.misses = 0; }
    public method buy(itemId: int): void { throw OutOfStock { Message: "none", itemId: itemId }; }
}

function main(args: string[]): int {
    var shop = new Shop();
    try { shop.buy(1); } catch (e: OutOfStock) { print(e.itemId); }
    return 0;
}
```

---

<a id="ch17"></a>

## 17. Modules / namespace / import

決定0058。第1段階（1ファイル、標準ライブラリのimport）は2026-11-30に、第2段階（複数ファイル、利用者の名前空間のimport、`internal`、循環import、パッケージのソース、CLIのソースのルート指定）は2026-12-01に実装しました。

### 17.1 namespace（名前空間）

```
namespace app.util;

function helper(): int { return 7; }

function main(args: string[]): int {
    print(helper());            // 現在の名前空間
    print(app.util.helper());   // 完全修飾名
    return 0;
}
```

- ファイルは `namespace` 宣言を最大1つ、ファイルの最初の宣言として持てる。省略したファイルは無名の既定名前空間に属する。
- 名前空間名は、小文字のASCII英数字と `_` からなる区切りを `.` でつないだ形とする。`aloe` とその下位の名前空間は標準ライブラリ用に予約する。
- `namespace`・`import` を持たない既存の単一ファイルのプログラムは、従来どおりコンパイルできる。

### 17.2 import（導入）

```
import aloe.log.LogLevel;             // 1記号
import aloe.log.*;                    // aloe.log直下の公開記号すべて（下位の名前空間は含まない）
import aloe.log.LogLevel as Level;    // 別名
```

- importは `namespace` 宣言の後、他のすべての宣言の前に置く。それ以外の位置のimport、存在しない名前空間・記号、別名付きの一括importはコンパイルエラーとする。
- 名前解決の順序: ローカル（引数・変数）→ 同じ型のメンバー（4.3.1参照）→ 現在の名前空間 → 1記号・別名のimport → 一括import → 暗黙の `aloe` / `aloe.system`。同じ段階で同名に別々の対象が見つかった場合はコンパイルエラーとする。
- 完全修飾名 `a.b.Name` はimportなしで常に使える。ファイル内の同名の宣言に隠される `aloe` / `aloe.system` の完全修飾名はコンパイルエラーとする。
- 標準ライブラリはコンパイラーに組み込んだ記号表で提供する: `aloe`（ALOE\_\* 定数）、`aloe.system`（`print`、`tick`、`set_error_handler`、`clear_error_handler`）、`aloe.log`（`LogLevel`、`log`、`log_ex`）。`aloe.log` の名前はimportか完全修飾名が必要で、どちらもなしに使うと、必要なimportを示すコンパイルエラーになる。
- 単一のソース（`AloeCompiler.Compile` とREPL）からimportできるのは、標準ライブラリと自身の名前空間だけとする。別のファイルの名前空間には17.2.1の複数ファイルのコンパイルが必要。REPLは各入力を既定名前空間として扱い、`import` の入力はセッション中保持して他の宣言より前に置き、`namespace` の入力は拒否する。トップレベルの宣言は1つの入力として書ける。`else`・`catch`・`finally` で始まる入力は、前の入力の文を続けられないので拒否する。`if` や `try` の文は1つの入力に書く（決定0125）。`const` の入力は、トップレベルの `const` にできればそう宣言するので、関数・class・段の式から使える。値が実行時に決まる `const` はローカルのまま。`;` で終わらず、宣言や文でもない入力は式として扱い、値を表示する。入力は1つずつコンパイルするので、互いを呼ぶ関数など、後で宣言する名前を使う宣言は1つの入力にまとめる。filterをつないだpipeの `write`・`close`・読み取りも1つの入力にまとめる。待っているfilterは次の入力へ残せず、deadlockとして失敗し、`:reset` が必要になる（[決定0126](../decisions/0126-repl-constants-and-object-storage.md)）。

<a id="module-files"></a>

### 17.2.1 ファイル、ソースのルート、パッケージ

```
// <ソースのルート>/main.aloe
import app.util.seven;

function main(args: string[]): int {
    print(seven());
    return 0;
}

// <ソースのルート>/app/util/numbers.aloe
namespace app.util;

function seven(): int { return 7; }
```

```
aloec run main.aloe [--source-root dir] [--package-root dir]...
```

- 名前空間はフォルダーに対応する: `app.util` → `<ルート>/app/util/*.aloe`（そのフォルダー直下のファイル）。そこにあるファイルはすべて、その名前空間を宣言しなければならない。
- コンパイルは入口のファイルから始め、到達した名前空間をすべて読み込む: import、完全修飾名、および入口が名前空間を宣言している場合はその名前空間のフォルダーにある他のファイル。読み込んだファイルはすべて1つのAloeBCモジュールにまとめてコンパイルする。AloeBC形式とローダーは変更しない。
- ルート: ソースのルート（既定は入口のファイルのフォルダー。`--source-root`）と、各パッケージのルート（`--package-root`、複数指定可）。パッケージのルートにはローカル依存パッケージのソースを置く。複数のルートで見つかった名前空間、ファイルのないimport先の名前空間、存在しないルート、同じルートの重複指定はコンパイルエラーとする。
- 型は、宣言の順序とファイルに関係なく使える（7.3参照）。importした型も、基底、フィールド、引数、戻り値の型に使える（[決定0129](../decisions/0129-types-in-any-declaration-order.md)）。
- 同じ名前空間のファイルどうしは、importなしで互いの宣言を参照できる。名前空間間のimportは循環してよい。
- `main` を宣言できるのは入口のファイルだけとする。各ファイルの中括弧はそのファイル内で閉じなければならない。
- 入口の名前空間の宣言は名前を変えない。それ以外の名前空間の宣言は内部名 `<名前空間の.を_にした形>_<名前>`（例: `app_errors_SaveFailed`）を持ち、実行時に表示される名前（`TypeName`、`__CLASS__`、`__FUNCTION__`）もこの内部名になる。内部名を直接書くとコンパイルエラーとする。
- エラーの位置と `__FILE__` は各ファイルの論理パス（ルートからの相対パス、区切りは `/`。ルートの外にあるファイルはファイル名）を使う。
- API: `AloeCompiler.CompileFiles(entryPath, AloeSourceOptions)`、`CompileFilesForWasm`、`CompileFilesToAloeBc`。`aloec build` と `aloec run` は常にこの方法でコンパイルするため、`namespace`・`import` のないプログラムは従来どおりコンパイルできる。

<a id="internal"></a>

### 17.2.2 internal

```
namespace lib.text;

internal function secret(): int { return 1; }
function shown(): int { return secret() + 1; }
```

- トップレベル宣言の前（他の修飾子より前）に書いた `internal` は、その宣言を同じパッケージ（ソースのルート、または1つのパッケージのルート）に限定する。
- 別のパッケージから1記号のimport、別名、完全修飾名で `internal` の宣言を使うとコンパイルエラーとする。一括importでは導入されない。
- 単一のソースでは `internal` を受け付け、効果はない。

> <a id="explicit-this-instance-calls"></a>thisを明示するmethod呼び出し（2026-11-04）: classのインスタンスコードで`this.method(arguments)`を使える。現在のclassと既存の継承規則でインスタンスmethodを解決し、同名のグローバル関数には代替しない。同期private/protected methodは既存の型付き引数・戻り値の規則を使い、voidは文、非voidは値として利用する。publicメソッドの呼び出しは呼んだ場所でvirtual dispatchを使って実行し、値にもできる（決定0088）。グローバル/staticのコード、staticの呼び出し先、存在しないmethodは拒否する。`this.` を省いた呼び出しも同じ動作をする（決定0127・0128、4.3.1参照）。structのthis構文、field・readonly・getter/Tickの制限は維持する。thisを一般の参照値として使う機能やruntime・バイトコードの変更は追加しない。[実装判断](../decisions/0043-explicit-this-instance-calls.md)を参照。

### 17.3 アクセス修飾と公開範囲

- トップレベル宣言は既定で公開とする。`internal` を付けた宣言はそのパッケージに限定する（17.2.2）。
- class の変数 member は public にできない。外部公開には public property を使用する。
- instance の public property は getter による同期 Query を提供する。classのscalar propertyは決定0047の同期setterも宣言できる。
- public static property は static context に属し、getter と setter を定義できる。setter は同期実行する。
- `TypeName.StaticProperty` の TypeName は Object ではなく型 / static 名前空間として解決する。
- 外部から呼び出せる public instance method は `public method ... : T` と書き、呼んだ場所ですぐ実行する（決定0088）。
- private / protected instance method と static method も呼んだ場所ですぐ実行し、戻り値を持てる。
- 名前解決は 4.3 に従い、曖昧な場合はコンパイルエラーとする。

---

<a id="ch18"></a>

## 18. Pipes & Filters（パイプとフィルタ）

Aloe は `pipe<T>` と `filter(...)` を用いて、サーバ / CLI / Web アプリなどのストリーミング処理を構成する。

### 18.1 pipe\<T> の基本

`pipe<T>` は、型 `T` の要素列を運ぶストリーム（参照型）である。\
生成、接続、実行モデルの詳細は実装依存だが、観測可能な意味として「順序付きの要素列」であることを保証する。

- pipe は要素を 0 個以上運ぶ。
- 要素の順序は保存される（投入順に観測される）。
- pipe は完了（終了）を持ち得る。完了後は追加の要素は到達しない。
- エラーは Result により表現する（18.2参照）。

### 18.1.1 filter の概要

`filter` は pipe を入力として受け取り、処理結果の pipe を返す処理単位である。\
filter はパイプラインとして連結され、データフローを形成する。

```
filter Upper {
    in: pipe<string>;
    out: pipe<Result<string>>;
    bound(input, output) {
        // input の各要素を処理して output へ書く（18.2参照）
    }
}
```

### 18.2 Result\<T> と ROP の原則

- <strong>filter の出力は Result の pipe（`out: pipe<Result<T>>`）とする。</strong>bound の形は従来どおり `bound(input, output)` で、戻り値はない。
- `output.write(値)` は `T` の値を `Ok(値)` として書き、`output.write(Result.Err(error))` は失敗値を書く。`Result<T>` の値はそのまま書かれる。
- bound の中には暗黙の動作を入れない。例外は通常の規則どおり伝わり、自動の捕捉・継続はしない。要素ごとに失敗値にして処理を続ける場合は、bound の中で try/catch を書く。
- 通常の関数・メソッドは戻り値自由（Result 強制なし）。失敗時は例外を投げてよい（その関数仕様による）。
- 既存の標準フィルターと、`pipe<T>`（Resultでない）を出力するユーザー定義 filter は引き続き使える。標準フィルターは `pipe<Result<T>>` を受け取らない（型の不一致としてコンパイルエラー）。
- producer / consumer は現行の言語にまだ存在しない。導入する場合は filter と同じ規則に従う。

<a id="result-error-model"></a>

#### 18.2.1 Result\<T> と Error（失敗情報の規格）

`Result<T>` は、成功（Ok）または失敗（Err）のいずれかを表す組み込みの値型である。\
失敗（Err）の内容は組み込みの値型 `Error` によって表現される。

##### 18.2.1.1 Result\<T> の意味（直和型）

- `Result<T>` は **Ok(value: T)** または **Err(error: Error)** のどちらか一方の状態のみを取る。
- `IsOk: bool` で判定し、`Value: T` と `Error: Error` で取り出す。誤った状態での取り出し（例：Ok から Error を取り出す）は `InvalidOperationException` とする。
- 作り方は `Result.Ok(値)` と `Result.Err(error)` である。`Result.Ok` は型が分かる場所（宣言した変数、引数、戻り値、pipe への書き込み）ではその型を使い、それ以外では値から `T` を推論する。`Result.Err` は型が分かる場所でだけ書ける（それ以外はコンパイルエラー）。
- `T` は int、byte、char、float、decimal、bool、string、enum、struct のいずれかで、Result を入れ子にできない。`Result<T>` は `pipe<Result<T>>` の要素にできる。
- フィールドは読み取り専用で、代入はコンパイルエラーである。新しい値は `Result.Ok` / `Result.Err` で作る。
- ソースに `Result` という名前の型がある場合はその型が優先される（従来のソースとの互換）。
- `Result<T>` の内部表現は実装依存とする。ただし上記の意味は観測可能な仕様として固定する。

##### 18.2.1.2 Error（失敗の内容）

`Error` は失敗の内容を表す組み込みの値型（構造体）であり、次のフィールドを持つ。

- `code: string` ... エラーコード。**コード体系はドメインごとに定義される**（統一 enum は作らない）。
- `message: string` ... エラーメッセージ。**必須**（リテラルで省略するとコンパイルエラー。`code` も必須）。
- `cause: ExceptionInfo` ... 原因例外の `Message` と `TypeName`。例外を伴わない場合は省略でき、各項目が空文字列になる。リテラルでは例外値をそのまま指定できる（`cause: e`）。
- `filter: string` ... 失敗した filter の完全修飾名（決定0058。既定の名前空間では filter 名だけ）。
- `stage: int` ... パイプライン文の中でのその filter の位置（先頭の段が1）。

<!-- -->

- `filter` と `stage` はプログラマが設定できない（リテラルでの指定と代入はコンパイルエラー）。失敗値が Result の pipe に最初に書かれた時点で VM が設定する。filter が自身の出力に書いた場合はその filter と段、filter の外（main など）で書いた場合は空文字列と0になる。
- 素通しされる失敗値と、`in: pipe<Result<T>>` の filter が書き直した失敗値の `filter` / `stage` は変更しない（同じ filter を2段で使う場合も、失敗した段が残る）。

```
filter Invert {
    in: pipe<int>;
    out: pipe<Result<int>>;
    bound(input, output) {
        foreach (value in input) {
            try { output.write(100 / value); }
            catch (e: ZeroDivisionException) {
                output.write(Result.Err(Error { code: "invert.zero", message: "zero", cause: e }));
            }
        }
        output.close();
    }
    on error (e: Exception): Error {
        return Error { code: "invert.unexpected", message: e.Message, cause: e };
    }
}
```

##### 18.2.1.3 cause 必須規則（例外を捕捉して Err を返す場合）

- **例外を catch して Result の Err に変換する場合、`cause` を必ず設定しなければならない。**
- この規則により、例外由来の失敗が原因情報を失わないことを保証する。境界での自動変換（18.2.2）は常に `cause` を設定する。

##### 18.2.1.4 エラーコードのドメイン定義

- エラーコードは `string` とし、ドメイン（namespace / module / library）ごとに定数として定義してよい。
- 例：`"std.parse.format"`, `"net.http.timeout"` など。
- Result はエラーコードの統一体系を持たず、コードの意味は定義元ドメインの仕様に従う。
- `aloe.filter.exception` は境界での自動変換（18.2.2）が使う。

<a id="filter-on-error"></a>

#### 18.2.2 filter の on error（境界での変換）

- out が `pipe<Result<T>>` の filter は、bound の後に `on error (e: 例外型): Error { ... }` を複数書ける（それ以外の filter ではコンパイルエラー）。
- bound の外へ例外が抜けた場合、`on error` を catch と同じくソース順に照合し、最初に一致したものが返す `Error` を使う。
- 一致しない、または未定義の場合は `Error { code: "aloe.filter.exception", message: e.Message, cause: e }` に自動変換する。`on error` の中で例外が起きた場合も、その例外を自動変換する。
- その Err を1件 output に書き（出力が満杯なら空きを待つ）、出力を閉じて filter を終了する。その後の入力は処理しない。

<a id="result-pass-through"></a>

#### 18.2.3 失敗値の素通し（ROP のレール）

- `in: pipe<T>` と宣言した filter を `pipe<Result<T>>` の後につなぐと、失敗値（Err）はその filter の bound に入らない。VM が filter の入口で受け取り、そのまま filter の出力へ流す。bound には Ok の中身 `T` だけが届く。この filter の out は `pipe<Result<U>>` でなければならない（コンパイルエラー）。
- 素通しは bound が次の値を読む時点で行う。1件ずつ処理する filter では入力の順序が保たれ、溜めてから出す filter では失敗値が先に出力されることがある。
- 失敗値も受け取りたい filter は、入力を `in: pipe<Result<T>>` と宣言する。この場合だけ Ok と Err の両方が入る。
- パイプラインの最終の出力先は最後の filter の out と同じ型でなければならず、`pipe<Result<T>>` を `pipe<T>` へつなぐとコンパイルエラーである（失敗値が黙って消えることを防ぐ）。
- bound の中で foreach などが Err を暗黙に読み飛ばす動作はない（`in` の型どおりの値だけが届く）。
- 直接WASMでも Result / Error はVMと同じ結果になる（決定0093）。

```
// Validate: in pipe<int>, out pipe<Result<int>>
// Double:   in pipe<int>, out pipe<Result<int>>
source | filter(Validate) |: Double | results;   // results: pipe<Result<int>>
foreach (r in results) {
    if (r.IsOk) { print(r.Value); }
    else { print(r.Error.code); print(r.Error.filter); print(r.Error.stage); }
}
```

### 18.7 コレクションに対するテンプレート map

テンプレ map の禁止事項は基本コンパイルエラーとする（静的に検出できる限り）。

---

<a id="ch19"></a>

## 19. Object / lock / Tick Runtime Model

Aloe の class Object は自身の Mutable State を所有し、外部 Object からの状態変更要求は **public method** を通して受け取る。public method は呼んだ場所ですぐ実行する（決定0088）。変更はすぐにほかの場所から見える。Volatile State はない（段階5c）。

> <a id="lock-model-status"></a>決定0083（2026-12-05採用）により、この章の以前のモデル（Volatile State / CallBuffer / Tick Commit）を、lockによる同期に置き換えました。移行は終わっています。19.14〜19.25 が今の仕様です。19.1〜19.13 のうち、見出しに「決定0088で削除」とある節は、削除したモデルの記録です。移行は、lock・guarded・own・owners の追加（段階3）、参照カウントと安全点（段階4）、以前のモデルの削除（段階5）、直接WASM（段階6）の順に行い、段階ごとに判断記録を分けました。

> <a id="lock-step5b-status"></a>実装状況（決定0088、段階5b、2026-12-08）：`async`、CallBuffer、Tick Quiescence、async の呼び出しの循環の検査（19.5）、Task の通知の待ち行列と、3種類の `on error` を削除しました。19.3・19.5・19.6・19.11 は、削除したモデルの記録としてだけ残します。`tick()` は Running の Task の `run()` をソースの順（Task の型、次にスロット）に1回ずつ呼びます。`run()` から出た例外は `tick()` の失敗になります。Task の外からその Task のメソッドを呼ぶこと（通知）は、Task が止まっていても、呼んだ場所ですぐ実行します。Volatile / Committed State と Tick Commit（19.2）は段階5cで削除しました。

> <a id="lock-step5c-status"></a>実装状況（決定0088、段階5c、2026-12-08）：Volatile State、Committed State と Tick Commit を削除しました。インスタンスの field、static field、配列・List・Set・Map の要素、参照slotへの書き込みは、すぐにすべての読み手から見えます。プロパティの問い合わせ（他のコードから呼んだ getter）は現在の状態を読みます。getter の中では、メソッドと同じ規則で書き込めます（決定0124）。`tick()` は Running の Task の `run()` を呼んだあと、到達できないオブジェクトを解放します（決定0087）。確定の処理はありません。`tick()` が失敗しても、例外の前に書いた内容は元に戻しません。

> <a id="lock-step3a-status"></a>実装状況（決定0084、段階3a、2026-12-06）：参照VMとAloeBCのコンパイラは、`lock` 文、`guarded field`、`guarded method`、`own` ブロックと `.名前` の省略形、`owners`、19.20の公開範囲、19.24のエラーを実装しています。`lock`・`own`・`owners`・`guarded` は予約語です。`own`・`lock` の中での他のオブジェクトのフィールドの読み書きは、今の値を直接読み書きします（段階5c）。guarded メソッドは同期の private / protected のインスタンスメソッドだけなので、`lock(this)` の中か別の guarded メソッドの中で `this.m()` として呼びます。lock・own の対象の変数は、そのブロックの中で代入し直せません。lock の対象はクラスのインスタンス・配列・List・Set・Map・Task です。削除済みや無効な参照は InvalidReferenceException です。直接WASMは段階6で対応しました（[決定0089](#wasm-class-objects)）。段階3b（2026-12-07）で19.24の警告を追加しました（[段階3bの注記](#lock-step3b-status)）。guarded 関数型（19.18）は決定0094で追加しました（[注記](#guarded-function-types-status)）。

### 19.1 Object ownership と状態可視性

- Object 自身だけが自身の member variable を変更できる。
- 外部 Object は public property で状態を取得し、public method で変更を要求する。
- 外部 Object から class member variable を直接 Read / Write できない。
- どこから読んでも今の状態が見える。書き込みはすぐに見える（決定0088）。

### 19.2 Volatile State と Tick Commit（決定0088で削除）

<strong>段階5cで削除しました。</strong>書き込みはすぐに見え、`tick()` は確定の処理をしません。以下は削除したモデルの記録です。

- Object の member variable 変更は Tick 中に Committed State へ直接反映せず、Volatile State を更新する。
- 意味論上は Object 全体に Volatile State が存在するが、実装は Dirty Member + Volatile Value のみを保持する Lazy Copy 方式でよい。
- Tick 終了時に Volatile → Committed として確定し、Commit 後に Volatile State を破棄または reset する。
- 従来の Field 変更用 TaskChangeBuffer / Change Record（SET / ADD / SUB 等）方式は廃止する。

### 19.3 Instance / Static CallBuffer（決定0088で削除）

<strong>段階5bで削除しました。</strong>CallBuffer はなく、public method の呼び出しは呼んだ場所ですぐ実行します。以下は削除したモデルの記録です。

> <a id="single-callbuffer"></a>決定0065: VMのCallBufferは1つです。同じObjectへのpublic async呼び出しは積まれた順に1つずつ、同じ型へのpublic static async呼び出しは積まれた順に1つずつ実行されます。異なるObject・型への呼び出しは並列に実行され得て、その間の順序は決まりません。Tickは、処理中に積まれた呼び出しを含め、CallBufferが空になるまで続きます。以下の「Instance CallBuffer」「Static CallBuffer」は、この2つの順序の保証を指す呼び方で、別々の待ち行列ではありません。

- 各 Object は Instance CallBuffer を持ち、外部 Object からの public async method call は即時実行せず enqueue する。
- CallBuffer への追加は排他制御し、記録順に実行する。
- C# reference VM は同じ target Object 宛ての call を逐次実行し、Heap 操作を同期する。異なる Object は並列実行でき、順序は決定的でない。共有 Object 参照を介したアクセスには prototype が強制しない所有権規約が必要である。
- public static async method は class / type ごとの Static CallBuffer を使用し、drain 中に追加された call を含め同一 Tick 終了までに実行する。

### 19.4 self call / 同期呼び出し

- ほかの Object への呼び出しを含め、すべての呼び出しは呼んだ場所で同期に実行する（決定0088）。
- どの公開範囲のインスタンスメソッドも、通常の function も、static method も戻り値を持てる。
- Host 状態を同期的に問い合わせる static Query（例: Keyboard.isDown）を提供できる。Host API は呼んだ場所で実行し、同時に呼ばれた時の安全性は API ごとに説明する（決定0067）。

> <a id="lock-step5a-status"></a>実装状況（決定0088、段階5a・5b、2026-12-08）：public のインスタンスメソッド・static メソッド・interface と trait のメソッド・`virtual` / `override` のメソッドは、private のメソッドと同じく呼んだ場所ですぐ実行し、戻り値を持てます。引数と戻り値の型は private のメソッドと同じ規則です（オブジェクト・配列・enum・struct も使えます）。クラス・interface・trait の型の変数を通した呼び出しは、実行時のクラスの実装を選びます。段階5bで `async` を削除したため、メソッドの呼び出しはすべて同期です。

### 19.5 async CallGraph（決定0088で削除）

<strong>段階5bで削除しました。</strong>再帰はC#と同じく許します。以下は削除した検査の記録です。

- public async instance method と public static async method を CallGraph 解析対象とする。
- async method から別 async method を呼ぶ場合は edge を追加する。
- 自己循環、2要素循環、3要素以上の循環をすべてコンパイルエラーとする。
- interface / virtual / override 等の動的 dispatch では、静的に到達可能なすべての call 先候補を含める。
- 循環検出には SCC 等を使用でき、必要に応じて最終 link 時にも検証する。

### 19.6 Tick Quiescence（決定0088で削除）

<strong>段階5bで削除しました。</strong>CallBuffer がないため、Tick の中で処理し尽くすものはありません。以下は削除したモデルの記録です。

Tick 開始時に存在した Call だけでなく、Tick 中に新たに enqueue された async Call も同一 Tick 内で処理する。

```
Running async method count == 0
AND
全 Instance CallBuffer == empty
AND
全 Static CallBuffer == empty
AND
Scheduler pending work == 0
```

- 上記をすべて満たした状態を Tick Quiescence とする。
- 通常の CallBuffer entry は次 Tick へ持ち越さない。
- Tick 中に新規 Call が追加された場合、Quiescence には到達していない。

### 19.7 tick() 処理順

```
tick()
  ↓
Running の Task の run() をソースの順に1回ずつ（決定0088）
  ↓
Reference Graph update
  ↓
Reference Group update
  ↓
Reference Count update
  ↓
Destruction Candidate processing
  ↓
tick() return
```

### 19.7.1 明示 GC 制御

- `GC.debug` は Runtime が提供する読み書き可能な `public static property<bool>` とする。`GC.debug = true;` で GC 診断ログを有効化し、`false` で無効化する。`var enabled = GC.debug;` のように現在値も取得でき、VM 命令トレースとは独立する。
- GC 診断ログは phase 情報に加えて、GC work ごとの `elapsedMs` と memory metrics（`heapUsedBytes` / `heapReservedBytes`、実装可能なら `managedBytes`）を含めてよい。GC debug が program 中に一度でも有効化された実行では、program 終了時に `[PERF] Program end` summary として program 実行時間と累積 GC 時間を出力してよい。
- REPL は GC 診断出力を現在のセッション出力へ接続してよく、`GC.debug = true;` の後に `GC.require()` / `GC.finish()` を実行すると GC phase ログを対話的に確認できる。
- `GC.require()` は Runtime Temporary Reference を更新した安全な状態で、通常 budget 内の GC Plan / Sweep / Move / FreeBlock を 1 回進める。
- `GC.finish()` は現在要求された未完了 GC cycle が完了するまで同期的に GC を進める。active GC Plan が無い場合は何もせず return し、新規 Plan を作成しない。回収可能性そのものは `GC.require()` と同じ規則で判定する。
- VM は安全な実行点で自動 GC を要求してよく、通常プログラムが明示 API を呼ぶことをメモリ回収の必須条件とはしない。
- `tick()` は参照状態の確定までを担当し、GC の Plan / Sweep / Move / FreeBlock は担当しない。

VM Tick と Game Render Frame / VSYNC / Renderer / GPU は別概念とする。

### 19.8 Object Reference member

- class member に Object Reference を保持できる。
- 参照の書き換えもすぐに見える（決定0088）。前の参照先の寿命は 19.9 と 19.10 の規則で決まる。

### 19.9 Reference Counting と Reference Group

- Object Reference の基本寿命管理には Reference Counting を使用する。
- Object Reference Graph 上の SCC を Reference Group とし、一意の Group Handle を付与する。
- 同一 Group 内の参照は Group を生存させる External Reference に数えない。
- Group 外から Group member へ入る Reference を Group External Reference として数え、Count 0 の Group を破棄候補とする。
- edge 追加による Group merge、edge 削除による Group split を扱い、基本的な再解析は Tick 境界に集約する。
- Reference 型 member が変更された Object / Group を Reference Dirty として記録し、Dirty 領域を優先して再解析してよい。

### 19.10 Destruction Candidate と Runtime Temporary Reference

- Reference Count 0 の Object / Reference Group は即 free せず Destruction Candidate として mark し、Tick 終了処理で安全確認後に destroy する。
- VM Stack 上の Object Reference、実行中 method argument は Runtime Temporary Reference として寿命計算に含める。
- Weak Reference は初期仕様では導入しない。

### 19.11 async 戻り値モデル（決定0088で削除）

<strong>段階5bで削除しました。</strong>メソッドはC#と同じく値を返します。以下は削除したモデルの記録です。

async call は完全な fire-and-forget Command とし、Future / Promise / Task\<T> / await / async return value は導入しない。 Object から値を得る場合は public property 等の同期 Query を使用する。

### 19.12 未決だった事項

この一覧に、未決の事項は残っていない。

- プロパティの getter：規則はメソッドと同じである（決定0124、7.1.1参照）。
- Host API：呼んだ場所で実行する。副作用は遅らせず、`tick()` が失敗しても戻さない。同時に呼ばれた時の安全性は API ごとに説明する（決定0067）。
- constructor：終わる前に `this` をほかへ渡せる（決定0124、7.1.5参照）。
- 例外：呼び出し元へ伝わり、Task の `run()` から出た例外は `tick()` の失敗になる。CallBuffer はない（決定0088）。
- 同じ実行の再現：`tick()` は、Task を型の宣言順、次にスロットの順に1つずつ動かす。同じ入力なら同じ順序になる（決定0088・0090）。Host API の結果、時刻、`shuffle` は実行ごとに変わり得る。入力を記録して再生する機能は、1.0の範囲に含めない（決定0124）。
- Tick 中の可視性：書き込みはすぐに見えるので、1 Tick の遅れも Phase もない（決定0088）。
- Tick 中に作った Task：`tick()` は開始した時の一覧を使うので、次の `tick()` から動く（決定0090）。
- Reference Graph のたどり方とグループの計算方法は実装の事柄で、言語の規則ではない。

### 19.13 コアモデル

```
main()
  │ Root / Tick Driver
  ├─ Object Graph
  ├─ method calls (run at the call site)
  ▼
tick()
  ├─ run() of each running Task
  ▼
Reference Graph / SCC / Reference Group
  ▼
Reference Count / GC
  ▼
main() へ return
```

<a id="lock-model"></a>

### 19.14 lockモデル：原則（決定0083）

- 同期は `lock` だけで行います。Volatile State / Committed State、CallBuffer、Tick Commit、強制Commitは廃止しました（決定0088）。
- `lock` の意味はC#と同じで、対象ごとの排他制御だけを行います。書き込みの許可や変更の印は持ちません。C#でも起きる問題（デッドロック、lockを取らないコードとの競合）は言語として許容します。
- VMの管理情報はできるだけ小さくします。コンパイラが静的に検出できるものはコンパイルエラーまたは警告とし、これらの規則を実行時には検査しません。
- メソッド呼び出しはC#と同じく呼び出した場所ですぐ実行します。積み込んで後で実行する（async）呼び出しはありません。

<a id="lock-statement"></a>

### 19.15 lock文

```
lock (account) {
    account.balance = account.balance - amount;
}
```

- `lock(x) { ... }` は `x` が指すインスタンスを排他的にlockします。値型（struct、`T[N]`）を対象にしたlockはコンパイルエラーです。
- 同じコンテキストからの再入は待ちません。
- 例外でブロックを抜けてもlockは解除します。ブロック内で書いた内容は元に戻しません。
- lockの管理情報は、そのオブジェクトを初めてlockしたときにVMが作ります。
- 複数の対象を一度に取る `lock(a, b)` は設けません。C#と同じく入れ子で書きます。
- `lock(a) { ... }` の中では、`a` を own しているものとみなします（19.19）。
- lockを持ったままの `tick()` はコンパイルエラーです。
- 入れ子のlockの順序が別の箇所と逆の場合は警告です。

<a id="lock-reads-writes"></a>

### 19.16 lockなしの読み書き

- lockなしの読み取りは、その時点の値を読みます。複数フィールドの値がそろって見えることは、lockを取らない限り保証しません。
- 64ビット以下の値と参照は、書きかけの値が見えることはありません。`decimal` と struct は書きかけの値が見えることがあります（C#と同じ）。
- `guarded` の `decimal` または struct のフィールドをlockの外で読むと警告です。

<a id="guarded"></a>

### 19.17 guarded フィールドと guarded メソッド

```
class Account {
    guarded field balance: int;

    guarded method withdraw(amount: int): void {
        this.balance = this.balance - amount;   // 可：呼び出し側が lock(this) を持つ
    }
}

lock (account) {
    account.withdraw(10);             // 可：lock(account) の中
}
account.withdraw(10);                 // コンパイルエラー：lock(account) がない
```

- `guarded` を付けたフィールドは、lockを持っている場所でしか書けません。書ける場所は、同じ変数を対象にした `lock(x) { }` の中と、`guarded method` の中（`this` のフィールド）です。それ以外での書き込みはコンパイルエラーです。`guarded` を付けないフィールドは、C#と同じくlockなしで書けます。
- コンパイラがlockした変数と同じ対象だと確かめられない書き込み（`lock(a) { b.f = 1; }` のような別名経由など）はコンパイルエラーです。
- コンストラクタ内の `this` への書き込みは、まだ他から見えないのでlockなしで書けます。
- `guarded` は配列フィールドの要素への書き込み（`this.items[0] = 1`）を対象にしません。
- `guarded readonly field` はコンパイルエラーです。readonly はコンストラクタ以外で書けず、guarded が意味を持たないためです。
- `guarded method` は、呼び出し側が `lock(this)` を持つことを表します。中では `this` の guarded フィールドをlock文なしで書けます。
- guarded メソッド `x.m()` は、`lock(x)` の中か、別の guarded メソッドの中の `this.m()` だけで呼べます。それ以外はコンパイルエラーです。`this.` を省いた `m()` も同じです（決定0128）。
- guarded メソッドの中で `lock(this)` を取り直すのは再入で、警告です。
- override と interface の実装では、guarded の有無を元のメンバーと一致させます。

<a id="guarded-function-types"></a>

### 19.18 guarded 関数型

```
class Player {
    guarded field hp: int;
    guarded field onTick: () -> guarded void;
}

lock (player) {
    player.onTick();   // 関数の中の this は player
}
```

- 関数型にも `guarded` を付けられます。この型の値は `x.f()` の形で、`lock(x)` の中か guarded メソッドの中（`this`）だけで呼べます。
- guarded な関数の中の `this` は、作った場所ではなく呼び出したときの持ち主 `x` を指します（JavaScript の `function` と同じ）。このためlockの対象と `this` は必ず一致します。
- 作った場所の `this` は中で使えません。使う場合は `let self = this;` のように名前を付けます。
- 持ち主なしの呼び出し（`let f = a.onTick; f();`）はコンパイルエラーです。guarded な関数の中で `this` 以外の guarded フィールドに書くのも、中で `lock(b)` を取る場合を除きコンパイルエラーです。
- guarded でない関数は guarded な関数型へ代入できます。逆はコンパイルエラーです。
- guarded でないラムダの本体は、外側のlockを引き継ぎません。

> <a id="guarded-function-types-status"></a>実装状況（決定0094 第2段、2026-12-16）：参照VMとAloeBCのコンパイラは guarded 関数型を実装しています。guarded ラムダは `guarded (x: T) => ...` と書き、guarded 関数型のフィールドへの代入とフィールドの初期化の中だけで書けます。その中の `this` の型は、そのフィールドを宣言したクラスです（ユーザー決定 2026-12-16）。値は呼び出し時の持ち主です。guarded 関数の値は、`lock (x)` の中の `x.f(...)` か、guarded メソッド・guarded ラムダ・`lock (this)` の中の `this.f(...)` で呼びます。`own (x)` では呼べません。局所変数に読み出すことはできますが、持ち主なしで呼ぶとコンパイルエラーです。同じ型の guarded でない関数の値は、guarded 関数型に入れられます。VM は syscall `FunctionValueCallWithOwner`（89）で持ち主を渡します。直接WASMも guarded 関数型に対応します（決定0094の第3段）。

<a id="own-owners"></a>

### 19.19 own ブロックと owners

```
class Player owners Enemy, GameManager {
    field hp: int;
}

class Enemy {
    method attack(target: Player): void {
        own (target) {
            .hp = .hp - 10;   // 省略形。target.hp と同じ
        }
    }
}
```

- `own(x) { ... }` は、使う側が「今からこのオブジェクトを触る」と宣言するものです。コンパイル時だけの意味を持ち、VMは何もしません。
- 他のオブジェクトのフィールドの読み書きは own ブロックの中だけで許可し、外ではコンパイルエラーです。`this` には own は不要です。`lock(a) { ... }` の中は `a` を own しているものとみなします。
- own ブロックの中では、`with` と同じく `.hp` の形でメンバー名を省略できます。対象を複数並べて省略形があいまいになる場合はコンパイルエラーです。
- own してよいクラスは、対象クラスの宣言の `owners` に列挙し、コンパイラが確認します。`owners` は own の許可だけを表し、オブジェクトの寿命とは関係しません。
- 同じパッケージ内のクラスは、`owners` に列挙しなくても own できます。
- パッケージ外のクラスは、`owners` に名前空間付きのクラス名で書きます。interface も書け、その場合は実装したクラスがすべて own できます。パッケージ外の interface を `owners` に書くと警告です。

<a id="lock-visibility"></a>

### 19.20 公開範囲

- `public field` は今と同じくコンパイルエラーです。
- `private field` は `this` からだけ使えます。own しても触れません。
- 公開範囲の指定がないフィールドは、own できるクラス（`owners` に列挙したクラスと同じパッケージのクラス）が own ブロックの中で読み書きできます。
- メソッドの公開範囲は今の public / protected / private / internal のままで、呼び出しに own は不要です。CallBuffer をなくしたため、C#と同じくその場で実行されます。
- `main` は書かれたパッケージに属するものとして扱います。同じパッケージのクラスは own でき、別のパッケージのクラスは own できません。

<a id="lock-tasks-tick"></a>

### 19.21 タスク、tick()、安全点

- タスクはTickをまたいで動けます（C#のスレッドや Task と同じ）。
- `tick()` は安全点です。不要になったオブジェクトの解放など（19.22）だけを行います。
- 安全点の確認位置（ループの先頭と関数呼び出し）はコンパイラが入れます。
- 並列 `map` は要素のlockを自動では取りません（C#の `Parallel.ForEach` と同じ）。
- Host の同期問い合わせ（VM仕様8.15）は残します。同じTickの中で問い合わせるたびに値が変わり得るか（フレーム開始時点の値に固定するかなど）はVMでは保証せず、そのメソッドを提供するライブラリの仕様として定めます。

<a id="lock-memory-safety"></a>

### 19.22 メモリの安全性と寿命

- メモリの安全性は厳格にします。不要になったオブジェクトにはVMが印を付け、印の付いたオブジェクトや解放済みの領域へのアクセスは必ず `InvalidReferenceException` にします。
- 参照カウントを増減するのは、フィールド・配列要素・グローバルからの参照だけです。ローカル変数・引数・一時値への代入や関数呼び出しでは増減しません（遅延参照カウント）。
- カウントが0になったオブジェクトは候補の表に入れます。安全点で全タスクのスタックの参照型スロットを調べ（位置の表はコンパイラが出力）、どこからも参照されていない候補だけを不要として解放します。候補の表が空なら調査を省きます。
- lockなしの競合で、ローカルに読み込んだ直後に元のフィールドが書き換えられても、スタックの調査で見つかるためオブジェクトは残ります。
- 参照は表の番号と世代番号の組で表します。解放のたびに世代番号を進め、アクセス時に照合します。解放した枠の再利用は安全点の後にします。同じ参照が直前に検査済みだとコンパイラが証明できる箇所では、照合を省いてよいです。
- 言語には生のポインタ、弱参照、明示的な解放を設けません。
- 直接WASMは WasmGC の参照がダングリングにならないため、世代番号の照合は不要です。

<a id="lock-arrays"></a>

### 19.23 配列

- 長さを指定する `new T[n]` と `Array.fill` は[10章](#new-array)のとおりです（決定0123）。
- 作業用コピーは使わず、要素は連続配置のままです（VM仕様2.4）。

次の項目は1.0の後に加えます（決定0083で採用、決定0118で時期を変更）。

- 要素まで書き換えられない配列型 `immutable T[]` を設けます。`arr.freeze()` でそのコピーを作り、lockなしで複数タスクから共有できます。`readonly field` と混同しないよう別の単語にします。
- 矩形配列 `T[,]` を設け、要素は連続配置です。
- `T[N]` の大きさに上限は設けません。1つの値が64KiBを超えたら警告です。
- `default` はC#と同じく `default(T)` の意味です。

<a id="lock-diagnostics"></a>

### 19.24 lockモデルのコンパイラ検出

| 種類 | 対象 |
| --- | --- |
| エラー | 値型（struct、`T[N]`）を対象にしたlock |
| エラー | lockを持ったままの `tick()` |
| エラー | コンストラクタ以外での readonly への書き込み、`guarded readonly field` |
| エラー | 同じ変数を対象にしたlockの外、または guarded メソッドの外での guarded フィールドへの書き込み（別名経由を含む） |
| エラー | lockなしでの guarded メソッド・guarded 関数値の呼び出し、持ち主なしの guarded 関数値の呼び出し |
| エラー | own ブロックの外での他のオブジェクトのフィールドへのアクセス、own を許可されていないクラスからの own、あいまいな省略形 |
| エラー | guarded の有無が元と異なる override・interface の実装、guarded な関数の guarded でない関数型への代入 |
| 警告 | 別の箇所と逆順の入れ子のlock、guarded メソッドの中の `lock(this)` |
| 警告 | lockの外での guarded の `decimal`・struct フィールドの読み取り |
| 警告 | `owners` に書いたパッケージ外の interface、64KiBを超える1つの値 |

> <a id="lock-step3b-status"></a>実装状況（決定0084、段階3b、2026-12-07）：コンパイラは警告の行のうち4つを出します。警告ではコンパイルは止まりません。`AloeCompiler.Warnings` がコンパイルごとに警告（コード・内容・場所）を返し、`aloec build` / `aloec run` は標準エラーに表示します。`lock-order`：lock の対象は静的な型（クラス名・配列型など）で比べます（2026-12-07 ユーザー決定）。プログラムのどこかで A の中に B を、別の箇所で B の中に A を入れ子にすると、後の箇所で警告します。同じ型どうしの入れ子は比べません。`lock-this-in-guarded`：guarded メソッドの中の `lock (this)`。`guarded-torn-read`：同じ変数の `lock` の外での guarded の `decimal`・struct フィールドの読み取り（guarded メソッドとコンストラクタでの `this` の読み取りを除く）。`owners-foreign-interface`：`owners` に書いたパッケージ外の interface。未実装：64KiBを超える1つの値の警告と、guarded 関数型の検査（言語にまだ関数型とラムダがないため）。

<a id="lock-open-issues"></a>

### 19.25 lockモデルの未決事項

1. `|>` 演算子：決定0095で決めました（15.4）。
2. CallBuffer をなくした後の Task の通知と `on error` の扱い：決定0088で決めました（通知は呼んだ場所ですぐ実行し、filter 以外の `on error` はすべて削除）。
3. `GC.require()` / `GC.finish()` と安全点の関係：移行の段階4で決めます。

---

<a id="editor-notes"></a>

## Appendix: 生成AI 向け編集ポリシー（仕様書本文ではない）

> **生成AI向け共通編集ポリシー（Aloe 言語仕様書 / AloeVM 仕様書）：**\
> ・この文書と AloeVM 仕様書は、常に同じ編集ポリシーで運用する。\
> ・日本語版・英語版の内容（章構成・見出し・本文の意味）は常に一致させる（片方だけを勝手に簡略化 / 拡張しない）。\
> ・`edit-version` は日本語版・英語版で共通とし、仕様本文（サンプルを含む）を変更したときだけ +1 する。減らしたり巻き戻したりしない。\
> ・`edit-date` には、編集を反映した「その瞬間の Asia/Tokyo の現在時刻」を ISO 8601 形式（YYYY-MM-DDThh:mm:ss+09:00）で必ず書く。推測や他タイムゾーンの時刻を書いてはいけない。\
> ・関係ない箇所については原則変更禁止。意味が同じでも、変数名やメソッド名、文言を「良かれと思って」書き換えない。\
> ・新しい仕様追加や既存仕様の意味が変わる修正をしたくなった場合は、必ず一度ユーザーに相談し、合意を取ってから反映する。\
> ・直前にユーザーが「正」として提示した全文を常に正本とみなし、その版に対する最小限の差分だけを適用する。\
> ・もし直前の文書が手元で再現できなくなった場合や、どこまでが最新かわからなくなった場合は、編集を続けず、必ずユーザーに確認する。\
> ・文書内に絵文字や外字を使用しない。日本語文字は第一水準・第二水準までとする。

> <a id="direct-return-flow"></a>同型プリミティブの直接return（2026-11-03）：独立した非例外性の証明は、関数の戻り型と字句上の型が完全一致するローカル・引数の直接読出し（括弧を含む）を扱います。対象はint、bool、byte、char、float、decimal、string、および同型のchar/stringリテラルです。安全な別名とシャドーイングは推測型マップで扱い、スコープ外へ束縛を持ち出しません。値の伝播を追加せず、到達不能なcatchの書込みを除外します。boxing、unboxing、添字、メンバー、未知の呼出し、暗黙変換、変数算術は保守的に扱います。既存の定数算術return解析と通常のbyte・リテラル・型検証は維持し、算術例外集合が空という理由だけで一般の非例外性を推論しません。

> <a id="foreach-binding-return-flow"></a>プリミティブforeach束縛のreturn解析（2026-11-03）：ヘッダーがforeach(name in arrayLocal)そのものである場合、ループ不変条件の証明は宣言済みローカル配列・引数配列の要素型を使用できます。対象はint、bool、byte、char、float、decimal、stringです。ヘッダーの配列名は、要素束縛が名前を隠す前の解析済み外側スコープで解決し、推測的な非例外性の証明にはその要素束縛だけの型を渡します。字句スコープのコピー、別名、終了した内側シャドーの既存規則は維持します。同型の直接returnを囲む到達不能catchを除外でき、0回反復の終了と実際のbreak/continue出口を維持します。呼出し・メンバー・添字など他のヘッダー式、map・set・tuple、入れ子・公称型・不明の要素型は配列の証明で保守的に扱い、プリミティブpipeの束縛は後述の範囲で扱います。値の伝播、配列境界の証明、boxing/unboxingの保証、runtimeやbytecodeの変更は追加しません。

> <a id="pipe-foreach-return-flow"></a>プリミティブpipeのforeach束縛return解析（2026-11-03）：既存の要素型がint、bool、byte、decimal、stringであるローカル・引数pipeの直接指定に、同じ字句スコープの証明を適用します。独立した非例外性の証明には要素束縛の型だけを渡し、同型の直接読出しと証明済みの別名により到達不能な本体catchを除外できます。空入力による終了、実際のbreak・continue出口、配列名と要素名の字句的シャドーイングは区別します。pipeの読出し・待機・ヘッダー式・先行処理まで非例外・非ブロックと証明するわけではなく、外側catchは保守的に扱います。struct、string[]、map要素はプリミティブの証明の対象外です。新しいpipe型、変換、定数値伝播、runtimeのスケジューリング変更、bytecode変更は追加しません。

> <a id="collection-foreach-return-flow"></a>コレクションforeach束縛のreturn解析拡張（2026-11-04）: 宣言済みの直接参照元に対する証明を、同種要素のset・tupleと、Mapの単一key束縛／key・valueの二重束縛にも適用します。keyとvalueを別々に分類し、int・bool・byte・char・float・decimal・stringだけを既存の独立した非例外証明へ渡します。本文の束縛が同名変数を隠す前に参照元を解決します。同じ型の直接returnやaliasでは到達不能な本文catchの書き込みを除外できますが、空入力の終了、実際のbreak・continueに至る書き込みは従来どおり合流します。enum・class／interface・object・入れ子・不明な束縛、および関数呼び出し・括弧付き・member・indexの参照元式は保守的なままです。本文returnの証明によってforeachヘッダーやコレクションへのアクセス、外側のcatchまで非例外と判断しません。コレクション型、値の伝播、runtime、syscall、bytecodeの契約は変更しません。先行する配列／pipeの注記を、この宣言済みコレクション束縛の範囲だけ拡張します。

> <a id="parenthesized-foreach-return-flow"></a>括弧付きコレクション参照元の解析拡張（2026-11-04）: 宣言済みの配列・set・同種tuple・Mapのローカル変数／引数1つを囲む対応した括弧は、既存のプリミティブforeach束縛returnの契約を保持します。参照元式全体を囲む括弧だけを外し、最後に識別子1つであることを確認します。多重括弧、空入力、引数、参照元と同名のmap value束縛でも通常の字句スコープ規則を維持します。関数呼び出し・member・添字などの複合参照元式は括弧内でも保守的に扱います。ヘッダーや外側のcatchを非例外とは判断しません。pipe foreachの直接参照元だけを受け付ける既存構文は変更しません。runtime、値の伝播、syscall、bytecodeの契約は変更しません。

> <a id="catch-exception-info-bindings"></a>決定0049：catch (error: Exception)は、既存の対応済み例外型名を指定し、handler内だけで使えるExceptionInfoのstructコピーを束縛します。fieldはMessage: stringとTypeName: string（元のCLR例外型の単純名）の順です。従来の引数なし・型のみのcatchは維持します。通常の構築・コピー・引数・戻り値・再代入・field編集はstructの値規則に従い、throw;が再送出する元の例外は変更しません。外側の同名変数を隠す範囲はhandler内だけです。既存の同期自由関数・class constructor・同期method/getter/setterに対応し、throw式・独自例外型・直接WASMは対象外です。ExceptionInfoは組み込み型名として予約します。先読みの例外経路解析では変数付きhandlerを保守的に未知とします。追加する組み込みsyscall52には更新版VMが必要で、既存syscall番号とバイトコード形式は維持します。決定0049を参照してください。 決定0082（W15、2026-12-05）で、直接WASMでも同期のtry/catch/finally、throw、再throw、独自例外型、ExceptionInfo、catch束縛に対応しました。型名とメッセージはVMと同じで、捕捉されない例外はtrapになります。

> <a id="task-declaration-front-end"></a>先行する構文解析段階の記録（Taskのソースからのコード生成と直接WASMのTaskは後の注記と決定0090で対応）：Task宣言の初期パーサー（2026-11-13、決定0050/0051）：taskを予約語とし、トップレベル宣言、scalar/宣言済みclass/objectのfield・引数型、constructorとvoidメソッドの見出し、波括弧で区切る本体範囲を読み取ります。名前の重複・予約名、Task値のシグネチャ、collection、非対応メンバー/修飾子、不正なrunを拒否し、引数なしvoidのrunを1つ必須とします。この段階では本体の意味解析・Task呼出先解決・実行バイトコード生成は行いません。CompileとCompileForWasmは、認識したTaskプログラムに実行コード生成が未実装である旨を明示して拒否し、Taskはまだ動作しません。既存Object実行・VM/syscall・バイトコード形式は維持します。参照受け渡し/effect検査、ライフサイクル、Pool、Scheduler、例外統合は後続です。taskという識別子は改名が必要になり、文字列・コメント中のtaskには影響しません。

> <a id="task-pool-foundation"></a>Pool基盤時点の記録（Schedulerの現状は次の注記を参照）：Task Pool基盤（2026-11-13、決定0051）：参照VMに型別チャンク（既定128slot、型別容量設定）、平坦なfield格納、再利用しないpositive int64識別子、非実行slotのLIFO再利用と削除検査を内部実装しました。削除済みでも実行entryが残る間は格納領域と通常Objectの参照を保持し、最後のentry終了後に解放します。実行対象snapshotは型登録順/slot順の識別子であり、それ自体はrunを実行しません。Taskが保持するObjectをVMの一時rootへ反映し、共有Objectと参照グループの規則を維持します。通常の実行リセットは識別子を再利用せずTask instanceを消し、状態維持モードでは保持します。これは内部基盤で、ソースの実行コード生成・constructor実行・class fieldの名目的な型結合・通知キュー・Scheduler・自己削除時のfinally/unwindは未実装です。Taskソースの明示的な実行未対応エラーは維持します。この段階ではTask用VM値種別・syscall/opcode番号・AloeBC形式を追加しません。既存scalar/stringの管理payloadやboxingは変えず、割付ゼロや高速化は主張しません。

> <a id="task-scheduler-foundation"></a>先行するScheduler段階の記録（現在のTaskの仕組みは決定0088の段階5bと19章）：内部Task SchedulerはTick開始時の全生存Task識別子、Running対象、通知キューを確定します。型・slot順に、Stoppedを含め通知をFIFO実行し、その後に対象runを最大1回実行します。途中の新規Task・通知は次Tick、start/stopは現在の対象を変えず、deleteは後続処理を即時除外します。実行中slotはcleanupまで再利用しません。この段階の実行先は内部C#の結合だけです。Taskソース本体・constructor・自己呼出し判定/effect検査・自己削除のbytecode巻き戻しは未実装で、taskソースの明示的な実行コード生成未対応エラーを維持します。

> <a id="task-value-bridge"></a>先行する値の段階の記録（Taskのソースからのコード生成は後で対応）：Task専用値種別11を追加し、数値や通常Object参照と区別します。低水準bytecode操作53〜59で、内部登録済み型の未構築Stopped slot確保、field読み書き、start/stop、delete、生存検査を実行できます。localに識別子を保持・コピーでき、削除/リセット後は全aliasが無効でLIFO再利用しても復活しません。これはruntimeの部品で、ソースのnew/constructor実行ではありません。ソースの型登録・本体の意味解析/実行コード生成・呼出し/effect検査・自己削除の巻き戻しは未実装です。Taskソースの明示的な実行コード生成未対応エラーを維持し、新構文の実行や直接WASMのTask対応は有効化しません。

> <a id="task-bytecode-entries"></a>先行するbytecode段階の記録：Taskの型順・field配置・constructor/method対応をbytecodeへ保存し、VMへ自動登録できるようになりました。TaskConstruct60は検査済み引数からStopped instanceを生成してconstructorを同期実行し、失敗時はslot/rootを解放します。共有Objectへの作用や登録済みObject呼出しは巻き戻しません。TaskInvoke61は外部呼出しを通知として登録し、local aliasを含む同じ識別子への自己呼出しを同期実行します。entryは既存catch/rethrow/finally bytecodeを実行し、同期例外を戻す前に呼出し元の実行・例外状態を復元し、親frameのObject rootを保持し、ホストの協調的停止要求に従います。ソースTaskの本体結合・コード生成・直接非同期effect検査は未実装で、明示的なコンパイル未対応エラーを維持します。自己削除の巻き戻しは未実装のため無効化前に明示的に拒否します。Task言語機能全体の完了ではありません。

> <a id="task-source-subset"></a>先行する実装段階の記録：初回Taskソースのコード生成を有効化しました。task宣言から型順・配置・constructor/method対応をModuleへ出力し、new、scalar/通常Object field、同期constructor、local参照コピー、start/stop、通知、Scheduler専用runをTask VM操作へ接続します。TaskはObjectと区別し、宣言済み引数/戻り値/field/collectionへの移動やObject boxingを禁止し、異なるTask型同士の代入も拒否します。thisへの自己呼出しと同じ識別子のlocal aliasは同期実行します。Taskのtry/catch/finally内の直接外部Task/Object非同期呼出しは禁止し、自己参照と証明できないaliasの呼出しは保守的に拒否します（thisを使用）。推移的effect検査は行いません。Taskを含むModuleの置換は、Task型の追加だけに後から対応しました（決定0125）。自己削除の制御巻き戻し（[後の注記](#task-self-delete-unwind)）と直接WASM（[決定0090](#wasm-tasks)）は、後から対応しました。delete thisはコンパイルエラー、実行時の自己aliasは無効化前に拒否します。初回のソース部分対応で、Task仕様全体の完了ではありません。

> <a id="task-stable-self-alias"></a>先行する実装段階の記録：Taskのtry/catch/finally内で、自己参照を維持すると証明できるlocal aliasの呼出しを許可しました。初期化式はthisまたは証明済みaliasの読み込みに限り、その変数への関数内の後続代入がないことを確認します。型指定、括弧、alias連鎖に対応します。未証明または再代入される変数は引き続き拒否します。保守的な字句検査のため、後続代入や同名の変数がある安全なコードも拒否する場合があります。実行時の識別子による同期判定と寿命規則は変更せず、推移的effect検査と自己削除unwindは後続です。

> <a id="task-cleanup-descriptor"></a>先行する実装段階の記録：Taskを含むModuleでは、生成したfinallyの後始末を通常のcatchと区別し、単独のTRY_CATCHでOperand1=-1と表します。Task metadataと更新済みの対応VMが必要です。他の負の識別値や、後始末と通常catchの混在表は拒否します。通常catch-allは0、型付きcatchは従来どおり定数index+1です。Taskを含まないModuleのfinally表現は維持します。通常例外の伝播、return、入れ子finallyの動作を維持します。自己削除時の制御巻き戻しの準備であり、自己削除はまだ未対応です。opcodeの番号とsection構造は変更していません。

> <a id="task-self-delete-unwind"></a>TaskのdeleteはTaskDeleteAndUnwind62を出力します。自己削除は直ちに参照を無効化し、通常catchを通さず、同期自己呼出しを含むfinallyを実行してTask本体へ戻りません。finally内部の入れ子のエラー処理は利用でき、外へ出たfinallyの例外は以前の例外より優先され、外側の後始末も実行してからTickを失敗させます。例外伝播中のfinallyで自己削除しても、その未捕捉例外を保持します。捕捉済みcatchの例外を新たな失敗にはしません。事前にコピーしたObject localは利用でき、実行中slotは全entry終了まで再利用しません。constructorでの自己削除は後始末後に削除済みTask参照を返し、finallyの例外はnew自体を失敗させます。旧TaskDelete58は自己削除を無効化前に拒否する動作を維持し、62と後始末識別値の利用には再コンパイルが必要です。Taskを含むModuleの置換は、Task型の追加だけに対応しました（決定0125）。直接WASMは[決定0090](#wasm-tasks)で対応しました。

> <a id="struct-value-return-flow"></a>interfaceの例外経路解析で、解析済みの既存struct値と宣言済みの入れ子struct fieldのreturnを、例外を起こさない読取として認識します。式全体の括弧、既存alias、対応済みの条件分岐/ループ/入れ子tryと組み合わせられます。structの公称型の検査は通常の構文・意味解析で維持します。参照型fieldやstruct→object変換を追加するものではありません。フィールドを省略したstruct literal、呼出し、property、添字、未解析のshadow receiver、一般的な参照/メンバーCFGは引き続き保守的に扱います。全フィールドを指定したstruct literalは決定0079で証明対象です。runtimeとbytecodeの意味は変更しません。

> <a id="task-transitive-notification-effects"></a>決定0052の規則（Taskのtry/catch/finallyから、async呼び出しや外部Taskの通知へ推移的に到達する呼び出しを拒否する）は、決定0088で廃止しました。Taskの外からそのTaskのメソッドを呼ぶと、呼んだ場所ですぐ実行します。Taskのtry/catch/finallyの中からも呼べます。

> <a id="struct-binding-exception-flow"></a>interfaceの例外経路解析で、try内の既存immutable struct値のvarコピー・名前付き型のlet束縛・同型のローカル代入を認識します。宣言済みの入れ子struct値のコピーも対象です。通常の解析による公称型検査、shadowingと字句scopeの境界は維持します。先読みで得たstruct種別にはreceiverの公称型形状を与えないため、未解析alias経由のfield、呼出し、生成、property、添字、member更新は保守的な扱いを維持します。struct constも未対応のままです。L29の限定的な改善であり、runtimeとbytecodeの意味は変更しません。

> <a id="struct-alias-field-flow"></a>tryの例外経路解析は、既存structのコピー元から具体的な型を確定できる場合に、宣言済みフィールドの読み取りまで追跡します。同名の宣言は字句スコープに従って扱い、getter・呼び出し・型を確定できない受け手には例外経路を残します。
