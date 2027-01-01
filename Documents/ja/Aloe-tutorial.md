# Aloe チュートリアル

Aloeの基本を短い課で学ぶチュートリアルです。例はすべてAloe REPL（`aloe-repl.exe`、またはブラウザー版）への入力で、例の次のブロックが出力です。

- REPLでは `:tutorial` で課を表示し、`:try` でその課の例を実行し、`:next` で次の課へ進みます。
- REPLには文をそのまま入力できます。ファイルに書くプログラムには `main` 関数が必要です（第13課）。
- 各機能の短い説明は[Aloe ヘルプ](Aloe-help.md)、正確な定義は[言語仕様書](Aloe-lang-spec.md)にあります。

## 1. はじめの一歩

セミコロンを付けない式を入力すると、その値を表示します。

```aloe
1 + 2 * 3
```

```text
7
```

文はセミコロンで終わります。`print` は値を1つ表示して改行します。

```aloe
print("Hello, Aloe!");
```

```text
Hello, Aloe!
```

`//` から行末まではコメントです。

**練習:** 7 * 6 の結果を表示してください。

## 2. 変数と型

`var` で変数を作ります。型は値から決まり、後から変わりません。

```aloe
var count = 10;
count = count + 5;
count
```

```text
15
```

`let` は型を書いて変数を作ります。`let` の変数にも代入できます。`const` は変わらない値です。

```aloe
let price: float = 2.5;
const Limit: int = 100;
price * 2
count < Limit
```

```text
5
true
```

基本の型は `int`、`float`、`decimal`、`bool`、`byte`、`char`、`string` です。

**練習:** `count` に文字列を代入して、エラーを読んでください。

## 3. 条件分岐と繰り返し

条件には `and`、`or`、`not` を使えます。REPLは、波括弧がすべて閉じるまで次の行を待ちます。

```aloe
var score = 72;
if (score >= 80) {
    print("great");
} else if (score >= 60 and score < 80) {
    print("good");
} else {
    print("try again");
}
```

```text
good
```

`while` は条件が真の間、繰り返します。`break` は繰り返しを終え、`continue` は次の回へ進みます。

```aloe
var i = 0;
while (true) {
    i = i + 1;
    if (i == 2) { continue; }
    if (i > 4) { break; }
    print(i);
}
```

```text
1
3
4
```

**練習:** 1から10までのうち、3で割り切れる数を表示してください。余りは `i % 3` です。

## 4. 関数

関数には、引数と結果の型を書きます。`void` は結果がないことを表します。

```aloe
function add(a: int, b: int): int {
    return a + b;
}
function greet(name: string): void {
    print("Hello, " + name);
}
add(20, 22)
greet("Aloe");
```

```text
42
Hello, Aloe
```

関数は自分自身を呼べます。関数は値としても扱え、`=>` でその場に小さな関数を書けます。

```aloe
function factorial(n: int): int {
    if (n <= 1) { return 1; }
    return n * factorial(n - 1);
}
factorial(5)
let square: (int) -> int = (x: int) => x * x;
square(9)
```

```text
120
81
```

**練習:** 大きい方の値を返す `max(a: int, b: int): int` を書いてください。

## 5. 文字列と数値

`+` は2つの文字列をつなぎます。数値は自動では文字列にならないので、`"n = " + 3` はエラーです。

```aloe
var name = "Al" + "oe";
name == "Aloe"
```

```text
true
```

`Integer.Parse` は文字列から整数を読み取ります。`to_int` と `to_float` は数値の型を変換します。`int` どうしの割り算は小数部分を切り捨てます。

```aloe
Integer.Parse("41") + 1
7 / 2
to_float(7) / 2
to_int(3.9)
```

```text
42
3
3.5
3
```

`decimal` は10進の小数を正確に扱います。リテラルの末尾に `:d` を付けます。

```aloe
0.1:d + 0.2:d
```

```text
0.3
```

**練習:** `Float.Parse` で `"2.5"` を読み取り、2倍してください。

## 6. 配列とList

配列 `T[]` は長さが固定です。添字は0から始まり、`foreach` ですべての要素を順に取り出します。

```aloe
var numbers = [10, 20, 30];
numbers[1] = 25;
var total = 0;
foreach (n in numbers) {
    total = total + n;
}
total
numbers.Length
```

```text
65
3
```

List `T()` は長さを変えられます。

```aloe
let tasks: string() = ("write", "test");
tasks.Add("release");
tasks.RemoveAt(0);
foreach (name in tasks) { print(name); }
```

```text
test
release
```

**練習:** `foreach` を使って、`numbers` の最大値を求めてください。

## 7. MapとSet

Mapはキーから値を探します。`map<int>` のキーは `string` です。`map<K/V>` と書くと、両方の型を指定できます。

```aloe
let ages: map<int> = ["Ann": 31, "Bob": 25];
ages.Set("Cid", 40);
ages["Ann"]
ages.ContainsKey("Dan")
foreach (key in ages) { print(key); }
```

```text
31
false
Ann
Bob
Cid
```

Set `T{}` は同じ値を1つだけ持ちます。

```aloe
let seen: int{} = {1, 2};
seen.Add(2);
seen.Add(3);
seen.Count
seen.Contains(3)
```

```text
3
true
```

**練習:** `Remove` で `"Bob"` を取り除き、`ages.Count` を表示してください。

## 8. 構造体と列挙型

構造体（struct）は値をまとめます。代入するとコピーされます。

```aloe
struct Point { field x: int; field y: int; }
var a = Point { x: 1, y: 2 };
var b = a;
b.x = 10;
a.x
b.x
```

```text
1
10
```

列挙型（enum）は、決まった名前だけを値に持つ型です。

```aloe
enum Light { Red, Yellow, Green }
function next(light: Light): Light {
    if (light == Light.Red) { return Light.Green; }
    if (light == Light.Green) { return Light.Yellow; }
    return Light.Red;
}
next(Light.Green) == Light.Yellow
```

```text
true
```

**練習:** 2つの `Point` を足す関数を書いてください。

## 9. クラス

クラスのフィールドは、そのクラスのコードだけが使えます。ほかのコードは `property` で値を読み、`method` を呼びます。`construct` は `new` の時に動きます。

```aloe
class Account {
    field balance: int;
    construct(balance: int) { this.balance = balance; }
    public property Balance: int { get { return this.balance; } }
    public method deposit(amount: int): void { this.balance = this.balance + amount; }
}
var account = new Account(100);
account.deposit(50);
account.Balance
```

```text
150
```

オブジェクトを代入してもコピーされません。2つの変数は同じオブジェクトを指します。

```aloe
var same = account;
same.deposit(1);
account.Balance
```

```text
151
```

`interface` は、クラスが持つべきメソッドを決めます。その型の変数には、`interface` を実装したどのクラスも入ります。

```aloe
interface Shape { method area(): int; }
class Square implements Shape {
    field side: int;
    construct(side: int) { this.side = side; }
    public method area(): int { return this.side * this.side; }
}
let shape: Shape = new Square(6);
shape.area()
```

```text
36
```

**練習:** `Account` にメソッド `withdraw` を追加してください。クラスは一度しか宣言できないので、先に `:reset` を入力します。

## 10. エラー処理

失敗した操作は例外を投げます。`catch` で受け取り、`finally` は必ず動きます。

```aloe
try {
    print(10 / 0);
} catch (e: ZeroDivisionException) {
    print("cannot divide by zero");
} finally {
    print("done");
}
```

```text
cannot divide by zero
done
```

`exception` で自分の例外を宣言できます。

```aloe
exception NotEnough { field missing: int; }
function pay(money: int, price: int): int {
    if (money < price) { throw NotEnough { Message: "not enough money", missing: price - money }; }
    return money - price;
}
try {
    print(pay(3, 10));
} catch (e: NotEnough) {
    print(e.Message);
    print(e.missing);
}
```

```text
not enough money
7
```

REPLでは、受け取られない例外が起きるとセッションが止まります。`:reset` で新しく始められます。

**練習:** `Integer.Parse("abc")` の `FormatException` を受け取ってください。

## 11. パイプとフィルター

パイプは、値を次の処理へ順に渡します。`|:` で処理を加えます。丸括弧の条件は合う値だけを通し、`map` は値を変えます。`.` は今の値です。REPLでは、パイプを作ってから結果を読むまでを1つの入力にする必要があるので、例は波括弧で囲んでいます。

```aloe
{
    let source: pipe<int> = pipe<int>.create();
    let result: pipe<int> = pipe<int>.create();
    source |: (. % 2 == 0) |: map (. * 10) | result;
    source.write(1);
    source.write(2);
    source.write(4);
    source.close();
    foreach (value in result) { print(value); }
}
```

```text
20
40
```

`filter` で自分の処理を書けます。

```aloe
filter twice {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) { output.write(value * 2); }
        output.close();
    }
}
{
    let from: pipe<int> = pipe<int>.create();
    let to: pipe<int> = pipe<int>.create();
    from |: twice | to;
    from.write(21);
    from.close();
    foreach (value in to) { print(value); }
}
```

```text
42
```

**練習:** `pipe<string>` を使い、単語を `|: trim |: toupper` に通してください。

## 12. Taskとtick

`task` は少しずつ仕事を進めます。`start()` で動き始め、`tick()` のたびに、動いているすべてのTaskの `run()` が1回ずつ呼ばれます。ゲームやシミュレーションでは `tick()` を繰り返し呼びます。

```aloe
task Countdown {
    field left: int;
    construct() { this.left = 3; }
    method run(): void {
        print(this.left);
        this.left = this.left - 1;
    }
}
let countdown: Countdown = new Countdown();
countdown.start();
tick();
tick();
```

```text
3
2
```

**練習:** もう一度 `tick();` を呼び、数の変化を見てください。

## 13. ファイルに書くプログラム

プログラムは `main` 関数を持つファイルです。`main` は終了コードを返し、0は成功を表します。プログラム全体をREPLで実行することもできます。

```aloe
function main(args: string[]): int {
    var i = 1;
    while (i <= 5) {
        if (i % 5 == 0) {
            print("Buzz");
        } else if (i % 3 == 0) {
            print("Fizz");
        } else {
            print(i);
        }
        i = i + 1;
    }
    return 0;
}
```

```text
1
2
Fizz
4
Buzz
```

`fizz.aloe` という名前で保存し、コンパイラー `aloec` で実行します。`build` は `aloevm` 用のバイトコードを作り、`format` はソースを整えます。

```powershell
aloec run fizz.aloe
aloec build fizz.aloe -o fizz.aloebc
aloec format fizz.aloe
```

インストーラーは `PATH` を変えません。`C:\Program Files\Aloe\bin\AloeCli\aloec.exe` のように、フルパスで指定してください。

**練習:** 100まで数え、15で割り切れる数では `FizzBuzz` と表示するように変えてください。
