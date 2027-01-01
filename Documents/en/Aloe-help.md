# Aloe Help

A short explanation of each feature, with examples for the Aloe REPL. The block after an example is its output.

- In the REPL, `:help` lists the topics and `:help <topic>` shows one. The topic is the word before the colon in each heading.
- New to Aloe? Start with the [tutorial](Aloe-tutorial.md).
- The [language specification](Aloe-lang-spec.md) defines every feature exactly.

## basics: Statements, blocks and comments

A statement ends with `;`. `{ ... }` is a block with its own scope. `//` starts a line comment, and `/* ... */` is a block comment. Names use ASCII letters, digits and `_`, and case matters.

```aloe
{
    var inner = 1; // visible only in this block
    print(inner);
}
```

```text
1
```

## variables: var, let and const

- `var name = value;` takes the type from the value.
- `let name: Type = value;` states the type. Both kinds can be assigned again.
- `const name: Type = value;` never changes. Top-level constants need a value known at compile time.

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

## types: Types

- Value types, which assignment copies: `int`, `float`, `decimal`, `bool`, `byte`, `char`, `string`, `enum`, `struct`.
- Reference types, which assignment shares: `class`, `interface`, `object`, arrays `T[]`, Lists `T()`, Sets `T{}`, Maps `map<K/V>`, `pipe<T>` and function types `(T) -> R`.
- `is` tests a type. `as` casts and throws `InvalidCastException` on failure; `ifnot` gives another value instead. Neither converts numbers.

```aloe
let any: object = 123;
any as int
any as string ifnot "not a string"
```

```text
123
not a string
```

## numbers: Numbers and conversion

- `int` is 32 bits. A result out of range throws `OverflowException`, and division by zero throws `ZeroDivisionException`.
- Literals: `255`, `0xFF`, `0b11`, `1.5` (float), `1.5:d` (decimal).
- Convert with `to_int`, `to_float`, `to_byte`, `to_char` and `to_decimal`. Conversion to `int` drops the fraction.
- Read a string with `Integer.Parse`, `Float.Parse`, `Byte.Parse` or `Decimal.Parse`.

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

## strings: Strings and characters

`"..."` is a string and `'A'` is a character. Strings do not change; `+` makes a new one and needs strings on both sides. `==` and `!=` compare the contents. Escapes are `\\`, `\"`, `\n`, `\r` and `\t`.

```aloe
"a" + "b"
"ab" == "a" + "b"
```

```text
ab
true
```

The string filters, such as `trim` and `toupper`, work on pipes. See `filters`.

## operators: Operators

- Arithmetic: `+ - * / %`
- Comparison: `== != < <= > >=`
- Logic: `and`, `or`, `not`. The right side runs only when it is needed.
- Bits of `int`: `& | ^ ~ << >>`
- `x |> f(a)` means `f(x, a)`.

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

## conditions: if and else

The condition is a `bool` in parentheses, and the braces are needed.

```aloe
var n = 0;
if (n > 0) { print("positive"); } else if (n == 0) { print("zero"); } else { print("negative"); }
```

```text
zero
```

## loops: while and foreach

`while` repeats while its condition is true, and `foreach` visits the elements of an array, List, Set, Map or pipe. `break` leaves the loop and `continue` starts the next turn.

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

## functions: Functions and lambdas

Write the type of each parameter and of the result. `void` means no result. A function is a value of a type such as `(int) -> int`, and a lambda `(x: int) => x + k` copies the outer variables that it uses.

```aloe
function apply(f: (int) -> int, x: int): int { return f(x); }
var k = 5;
apply((x: int) => x + k, 10)
```

```text
15
```

## arrays: Arrays

`T[]` has a fixed length. `new T[n]` makes an array of default values, and `Array.fill` sets every element. An index out of range throws `IndexOutOfRangeException`.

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

## lists: Lists

`T()` can change its length with `Add(value)` and `RemoveAt(index)`. `Length` is the number of elements.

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

## sets: Sets

`T{}` keeps each value once. Use `Add`, `Remove`, `Contains`, `Clear` and `Count`, and `UnionWith`, `IntersectWith` and `ExceptWith` with another Set.

```aloe
let left: int{} = {1, 2, 3};
let right: int{} = {3, 4};
left.UnionWith(right);
left.Count
```

```text
4
```

## maps: Maps

`map<V>` has `string` keys, and `map<K/V>` names both types. Use `Set`, `Remove`, `ContainsKey` and `Count`. Reading a missing key throws `KeyNotFoundException`. `foreach` visits the keys in the order they were added.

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

## structs: Structs

A struct is a value with fields: assignment copies it and `==` compares the fields. It can have a constructor and methods that only read.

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

## enums: Enums

An enum is a fixed set of names. `bitfield enum` values can be combined with `|` and tested with `&`.

```aloe
enum Color { Red, Green }
var color = Color.Green;
color == Color.Green
```

```text
true
```

## classes: Classes

Fields belong to the object, and other code uses `public` methods and properties. `construct` runs at `new`. `static` members belong to the class itself.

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

## inheritance: Inheritance

`extends` names one base class. `virtual` lets a method be replaced with `override`. `super(...)` as the first statement calls the constructor of the base. `sealed class` cannot be extended.

```aloe
class Animal { public virtual method speak(): string { return "..."; } }
class Dog extends Animal { public override method speak(): string { return "wan"; } }
let animal: Animal = new Dog();
animal.speak()
```

```text
wan
```

## interfaces: Interfaces

An interface lists methods and getters, and a class that `implements` it must have them all.

```aloe
interface Named { property Name: string { get; } }
class User implements Named { public property Name: string { get { return "Ann"; } } }
let named: Named = new User();
named.Name
```

```text
Ann
```

## traits: Traits

A trait is a set of methods without state. `with` adds it to a class, or to one object at `new`. `require method` names a method that the class must have.

```aloe
trait Printable { require method text(): string; public method show(): void { print(this.text()); } }
class Note with Printable { private method text(): string { return "note"; } }
var note = new Note();
note.show();
```

```text
note
```

## exceptions: Exceptions

`try` runs code, `catch (e: Type)` handles that exception and those derived from it, `catch (e)` handles all, and `finally` always runs. `throw;` in a `catch` throws the same exception again. `exception` declares a new one.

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

Standard exceptions: `InvalidReferenceException`, `InvalidCastException`, `IndexOutOfRangeException`, `KeyNotFoundException`, `OverflowException`, `ZeroDivisionException`, `FormatException`, `ArgumentException`, `InvalidOperationException`.

## references: delete and invalid

There is no null. `delete x;` makes a reference invalid, and `x == invalid` tests it. Using an invalid reference throws `InvalidReferenceException`. Memory is freed automatically.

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

## pipes: Pipes

`pipe<T>` carries values in order. Connect it with `|`, add steps with `|:`, then `write` and `close` the source. In a step `.` is the value, or `.Field` for a struct. In the REPL, everything from creating a pipe to reading the result must be one input, so the examples stand in braces.

- `|: (condition)` keeps the matching values.
- `|: map (expression)` changes each value.
- `|: while (condition)` stops at the first value that does not match.
- `|: NAME` runs a filter. See `filters`.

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

## filters: Filters

Standard filters, used as `|: NAME`:

- Text: `trim`, `ltrim`, `rtrim`, `tolower`, `toupper`, `lineSplit`, `join`, `contains`, `startswith`, `camelcase`, `pascalcase`, `snakecase`
- Data: `utf8`, `json`, `csvenode`, `csvdecode`, `sort`, `shuffle`
- Encoding: `base64encode`, `base64decode`, `urlencode`, `urldecode`, `bin2hex`, `sha256`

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

`filter NAME { in: pipe<A>; out: pipe<B>; bound(input, output) { ... } }` declares your own. Read `input` with `foreach`, call `output.write(value)`, and end with `output.close();`. All standard filters are in the [filter document](Aloe-standard-filters.md).

## tasks: Tasks and tick

A `task` has a `run` method. `start()` makes it run, and `tick();` calls `run` of every running Task once and frees objects that are no longer used.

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

## lock: lock and guarded

`lock (x) { ... }` lets one caller at a time use an object. A `guarded` field or method can be used only inside the lock, and the compiler checks it.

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

## modules: namespace and import

`namespace app.util;` at the top of a file names its module, and the file goes into the folder `app/util`. `import app.util.seven;` imports one name, and `import app.util.*;` all of them. The REPL can import only the standard library.

```aloe
import aloe.log.*;
```

## tools: Command line tools

- `aloec run file.aloe` runs a program.
- `aloec build file.aloe -o file.aloebc` makes bytecode, and `aloevm file.aloebc` runs it.
- `aloec format file.aloe` tidies the source, and `--check` only reports.
- `aloec lsp` is the language server for editors.
- `aloe2wasm` makes a WebAssembly module.
- `aloec help` shows every command, packages included.

A program needs `function main(args: string[]): int`. The value it returns is the exit code.
