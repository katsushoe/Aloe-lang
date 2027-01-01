# Aloe ヘルプ

各機能の短い説明と、Aloe REPLで動かせる例です。例の次のブロックが出力です。

- REPLでは `:help` で項目の一覧を、`:help <項目>` で1つの項目を表示します。項目の名前は、各見出しのコロンの前の単語です。
- 初めての方は[チュートリアル](Aloe-tutorial.md)から始めてください。
- すべての機能の正確な定義は[言語仕様書](Aloe-lang-spec.md)にあります。

## basics: 文・ブロック・コメント

文は `;` で終わります。`{ ... }` は独自のスコープを持つブロックです。`//` は行末までのコメント、`/* ... */` は範囲のコメントです。名前にはASCIIの英字、数字、`_` を使い、大文字と小文字を区別します。

```aloe
{
    var inner = 1; // visible only in this block
    print(inner);
}
```

```text
1
```

## variables: 変数と定数（var・let・const）

- `var name = value;` は、値から型を決めます。
- `let name: Type = value;` は、型を書きます。どちらの変数にも再び代入できます。
- `const name: Type = value;` は変わりません。トップレベルの定数には、コンパイル時に決まる値が必要です。

```aloe
var count = 1;
let title: string = "Aloe";
const Max: int = 10;
count = Max;
count
```

```text
10
```

## types: 型

- 値型（代入でコピーされる）: `int`、`float`、`decimal`、`bool`、`byte`、`char`、`string`、`enum`、`struct`
- 参照型（代入で共有される）: `class`、`interface`、`object`、配列 `T[]`、List `T()`、Set `T{}`、Map `map<K/V>`、`pipe<T>`、関数型 `(T) -> R`
- `is` は型を調べます。`as` は型を変え、失敗すると `InvalidCastException` を投げます。`ifnot` を付けると、失敗した時に代わりの値を使います。どちらも数値の変換はしません。

```aloe
let any: object = 123;
any as int
any as string ifnot "not a string"
```

```text
123
not a string
```

## numbers: 数値と変換

- `int` は32ビットです。範囲を超えると `OverflowException`、0で割ると `ZeroDivisionException` を投げます。
- リテラル: `255`、`0xFF`、`0b11`、`1.5`（float）、`1.5:d`（decimal）
- 変換には `to_int`、`to_float`、`to_byte`、`to_char`、`to_decimal` を使います。`int` への変換は小数部分を切り捨てます。
- 文字列からは `Integer.Parse`、`Float.Parse`、`Byte.Parse`、`Decimal.Parse` で読み取ります。

```aloe
0xFF
to_int(2.9)
to_int('A')
Float.Parse("1.5") * 2
-7 / 2
```

```text
255
2
65
3
-3
```

## strings: 文字列と文字

`"..."` は文字列、`'A'` は文字です。文字列の内容は変わりません。`+` は両側が文字列の時に使え、新しい文字列を作ります。`==` と `!=` は内容を比べます。エスケープは `\\`、`\"`、`\n`、`\r`、`\t` です。

```aloe
"a" + "b"
"ab" == "a" + "b"
```

```text
ab
true
```

`trim` や `toupper` などの文字列フィルターはパイプで使います。`filters` の項目を参照してください。

## operators: 演算子

- 算術: `+ - * / %`
- 比較: `== != < <= > >=`
- 論理: `and`、`or`、`not`。右側は必要な時だけ評価します。
- `int` のビット演算: `& | ^ ~ << >>`
- `x |> f(a)` は `f(x, a)` と同じ意味です。

```aloe
function sub(a: int, b: int): int { return a - b; }
10 |> sub(3)
not (1 > 2) and 6 % 4 == 2
1 << 4 | 1
```

```text
7
true
17
```

## conditions: 条件分岐（if・else）

条件は丸括弧で囲んだ `bool` の式です。波括弧は省略できません。

```aloe
var n = 0;
if (n > 0) { print("positive"); } else if (n == 0) { print("zero"); } else { print("negative"); }
```

```text
zero
```

## loops: 繰り返し（while・foreach）

`while` は条件が真の間、繰り返します。`foreach` は配列、List、Set、Map、パイプの要素を順に取り出します。`break` は繰り返しを終え、`continue` は次の回へ進みます。

```aloe
var i = 3;
while (i > 0) { print(i); i = i - 1; }
foreach (word in ["a", "b"]) { print(word); }
```

```text
3
2
1
a
b
```

## functions: 関数とラムダ式

引数と結果の型を書きます。`void` は結果がないことを表します。関数は `(int) -> int` のような型の値です。ラムダ式 `(x: int) => x + k` は、使う外側の変数の値をコピーして持ちます。

```aloe
function apply(f: (int) -> int, x: int): int { return f(x); }
var k = 5;
apply((x: int) => x + k, 10)
```

```text
15
```

## arrays: 配列

`T[]` は長さが固定です。`new T[n]` は既定値の配列を作り、`Array.fill` は全要素に値を入れます。範囲外の添字は `IndexOutOfRangeException` を投げます。

```aloe
var values = [1, 2, 3];
values[0] = 10;
values[0] + values.Length
var flags = new bool[2];
Array.fill(flags, true);
flags[1]
```

```text
13
true
```

## lists: List

`T()` は `Add(value)` と `RemoveAt(index)` で長さを変えられます。`Length` は要素の数です。

```aloe
let items: int() = (1, 2);
items.Add(3);
items.RemoveAt(0);
items[0]
items.Length
```

```text
2
2
```

## sets: Set

`T{}` は同じ値を1つだけ持ちます。`Add`、`Remove`、`Contains`、`Clear`、`Count` を使えます。別のSetとは `UnionWith`、`IntersectWith`、`ExceptWith` で計算します。

```aloe
let left: int{} = {1, 2, 3};
let right: int{} = {3, 4};
left.UnionWith(right);
left.Count
```

```text
4
```

## maps: Map

`map<V>` のキーは `string` です。`map<K/V>` は両方の型を指定します。`Set`、`Remove`、`ContainsKey`、`Count` を使えます。ないキーを読むと `KeyNotFoundException` を投げます。`foreach` は追加した順にキーを取り出します。

```aloe
let stock: map<int> = ["pen": 3];
stock.Set("ink", 1);
stock["pen"]
foreach (name in stock) { print(name); }
```

```text
3
pen
ink
```

## structs: 構造体

フィールドを持つ値です。代入でコピーされ、`==` はフィールドを比べます。コンストラクターと、読み取るだけのメソッドを持てます。

```aloe
struct Size { field w: int; field h: int; method area(): int { return this.w * this.h; } }
var size = Size { w: 3, h: 4 };
size.area()
size == Size { w: 3, h: 4 }
```

```text
12
true
```

## enums: 列挙型

決まった名前だけを値に持つ型です。`bitfield enum` の値は `|` で組み合わせ、`&` で調べられます。

```aloe
enum Color { Red, Green }
var color = Color.Green;
color == Color.Green
```

```text
true
```

## classes: クラス

フィールドはオブジェクトのものです。ほかのコードは `public` のメソッドとプロパティを使います。`construct` は `new` の時に動きます。`static` のメンバーはクラス自体に属します。

```aloe
class Counter {
    static field made: int = 0;
    field value: int = 0;
    construct() { Counter.add(); }
    public static method add(): void { made = made + 1; }
    public static property Made: int { get { return made; } }
    public property Value: int { get { return this.value; } }
    public method increment(): void { this.value = this.value + 1; }
}
var counter = new Counter();
counter.increment();
counter.Value
Counter.Made
```

```text
1
1
```

## inheritance: 継承

`extends` で基底クラスを1つ指定します。`virtual` のメソッドは `override` で置き換えられます。コンストラクターの最初の文に書く `super(...)` は、基底クラスのコンストラクターを呼びます。`sealed class` は継承できません。

```aloe
class Animal { public virtual method speak(): string { return "..."; } }
class Dog extends Animal { public override method speak(): string { return "wan"; } }
let animal: Animal = new Dog();
animal.speak()
```

```text
wan
```

## interfaces: インターフェース

メソッドとgetterの一覧です。`implements` を付けたクラスは、そのすべてを持つ必要があります。

```aloe
interface Named { property Name: string { get; } }
class User implements Named { public property Name: string { get { return "Ann"; } } }
let named: Named = new User();
named.Name
```

```text
Ann
```

## traits: トレイト

状態を持たないメソッドの集まりです。`with` でクラスに加えるか、`new` の時に1つのオブジェクトへ加えます。`require method` は、クラスが持つべきメソッドを表します。

```aloe
trait Printable { require method text(): string; public method show(): void { print(this.text()); } }
class Note with Printable { private method text(): string { return "note"; } }
var note = new Note();
note.show();
```

```text
note
```

## exceptions: 例外

`try` のコードで起きた例外を受け取ります。`catch (e: Type)` はその例外と派生した例外を、`catch (e)` はすべての例外を受け取り、`finally` は必ず動きます。`catch` の中の `throw;` は同じ例外を投げ直します。`exception` は新しい例外を宣言します。

```aloe
exception TooBig { field limit: int; }
try {
    throw TooBig { Message: "too big", limit: 5 };
} catch (e: TooBig) {
    print(e.Message);
    print(e.limit);
}
```

```text
too big
5
```

標準の例外: `InvalidReferenceException`、`InvalidCastException`、`IndexOutOfRangeException`、`KeyNotFoundException`、`OverflowException`、`ZeroDivisionException`、`FormatException`、`ArgumentException`、`InvalidOperationException`

## references: 参照の無効化（delete・invalid）

nullはありません。`delete x;` は参照を無効にし、`x == invalid` で調べられます。無効な参照を使うと `InvalidReferenceException` を投げます。メモリは自動で解放されます。

```aloe
class Item { }
var item = new Item();
item == invalid
delete item;
item == invalid
```

```text
false
true
```

## pipes: パイプ

`pipe<T>` は値を順に運びます。`|` でつなぎ、`|:` で処理を加えてから、入口のパイプに `write` し、最後に `close` します。処理の中の `.` は今の値、`.Field` は構造体のフィールドです。REPLでは、パイプを作ってから結果を読むまでを1つの入力にする必要があるので、例は波括弧で囲んでいます。

- `|: (条件)` は、合う値だけを通します。
- `|: map (式)` は、値を変えます。
- `|: while (条件)` は、条件に合わない最初の値で終わります。
- `|: NAME` は、フィルターを使います。`filters` の項目を参照してください。

```aloe
{
    let source: pipe<int> = pipe<int>.create();
    let result: pipe<int> = pipe<int>.create();
    source |: while (. < 10) |: map (. + 1) | result;
    source.write(5);
    source.write(50);
    source.close();
    foreach (value in result) { print(value); }
}
```

```text
6
```

## filters: フィルター

標準フィルターは `|: NAME` の形で使います。

- 文字列: `trim`、`ltrim`、`rtrim`、`tolower`、`toupper`、`lineSplit`、`join`、`contains`、`startswith`、`camelcase`、`pascalcase`、`snakecase`
- データ: `utf8`、`json`、`csvenode`、`csvdecode`、`sort`、`shuffle`
- 符号化: `base64encode`、`base64decode`、`urlencode`、`urldecode`、`bin2hex`、`sha256`

```aloe
{
    let words: pipe<string> = pipe<string>.create();
    let loud: pipe<string> = pipe<string>.create();
    words |: trim |: toupper | loud;
    words.write("  aloe ");
    words.close();
    foreach (word in loud) { print(word); }
}
```

```text
ALOE
```

`filter NAME { in: pipe<A>; out: pipe<B>; bound(input, output) { ... } }` で自分のフィルターを宣言できます。`foreach` で `input` を読み、`output.write(value)` で書き、最後に `output.close();` を呼びます。標準フィルターの一覧は[標準フィルターの文書](Aloe-standard-filters.md)にあります。

## tasks: Taskとtick

`task` は `run` メソッドを持ちます。`start()` で動き始めます。`tick();` は動いているすべてのTaskの `run` を1回ずつ呼び、使われなくなったオブジェクトを解放します。

```aloe
task Blink { field on: bool; construct() { this.on = false; } method run(): void { this.on = not this.on; print(this.on); } }
let blink: Blink = new Blink();
blink.start();
tick();
tick();
```

```text
true
false
```

## lock: 排他制御（lock・guarded）

`lock (x) { ... }` の中では、オブジェクトを使う呼び出し元が一度に1つになります。`guarded` のフィールドとメソッドはlockの中だけで使え、コンパイラーが検査します。

```aloe
class Player {
    guarded field hp: int = 100;
    public property HP: int { get { lock (this) { return this.hp; } } }
    public method damage(amount: int): void { lock (this) { this.hp = this.hp - amount; } }
}
var player = new Player();
player.damage(30);
player.HP
```

```text
70
```

## modules: 名前空間とimport

ファイルの先頭の `namespace app.util;` がモジュールの名前を決め、そのファイルは `app/util` フォルダに置きます。`import app.util.seven;` は1つの名前を、`import app.util.*;` はすべての名前を取り込みます。REPLで取り込めるのは標準ライブラリだけです。

```aloe
import aloe.log.*;
```

## tools: コマンドラインツール

- `aloec run file.aloe` はプログラムを実行します。
- `aloec build file.aloe -o file.aloebc` はバイトコードを作り、`aloevm file.aloebc` で実行します。
- `aloec format file.aloe` はソースを整えます。`--check` を付けると、変更せずに報告だけします。
- `aloec lsp` はエディター用の言語サーバーです。
- `aloe2wasm` はWebAssemblyモジュールを作ります。
- `aloec help` は、パッケージ用も含むすべてのコマンドを表示します。

プログラムには `function main(args: string[]): int` が必要です。返す値が終了コードになります。
