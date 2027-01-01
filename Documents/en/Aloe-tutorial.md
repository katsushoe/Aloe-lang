# Aloe Tutorial

This tutorial teaches the basics of Aloe in short lessons. Every example is an input for the Aloe REPL (`aloe-repl.exe`, or the browser version), and the block after it is the output.

- In the REPL, `:tutorial` shows the lessons, `:try` runs the examples of a lesson, and `:next` goes on.
- The REPL accepts statements directly. A program in a file needs a `main` function; see lesson 13.
- [Aloe Help](Aloe-help.md) explains each feature in short form, and the [language specification](Aloe-lang-spec.md) defines it exactly.

## 1. First steps

An expression without a semicolon shows its value.

```aloe
1 + 2 * 3
```

```text
7
```

A statement ends with a semicolon. `print` writes one value and a line break.

```aloe
print("Hello, Aloe!");
```

```text
Hello, Aloe!
```

Text after `//` is a comment.

**Exercise:** show the result of 7 * 6.

## 2. Variables and types

`var` makes a variable. Aloe takes the type from the value, and the type does not change later.

```aloe
var count = 10;
count = count + 5;
count
```

```text
15
```

`let` makes a variable with a type that you write. It can be assigned too. `const` is a value that never changes.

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

The basic types are `int`, `float`, `decimal`, `bool`, `byte`, `char` and `string`.

**Exercise:** assign a string to `count` and read the error.

## 3. Conditions and loops

Conditions use `and`, `or` and `not`. The REPL waits for more lines until all braces are closed.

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

`while` repeats while the condition is true. `break` leaves the loop and `continue` starts the next turn.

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

**Exercise:** print the numbers from 1 to 10 that `3` divides. `i % 3` is the remainder.

## 4. Functions

A function names the type of each parameter and of its result. `void` means no result.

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

A function can call itself. A function is also a value, and `=>` makes a small function in place.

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

**Exercise:** write `max(a: int, b: int): int`, which returns the larger value.

## 5. Strings and numbers

`+` joins two strings. A number does not become a string by itself, so `"n = " + 3` is an error.

```aloe
var name = "Al" + "oe";
name == "Aloe"
```

```text
true
```

`Integer.Parse` reads a number from a string, and `to_int` and `to_float` convert between number types. Dividing two `int` values drops the fraction.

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

`decimal` is exact for decimal fractions. Its literals end with `:d`.

```aloe
0.1:d + 0.2:d
```

```text
0.3
```

**Exercise:** read `"2.5"` with `Float.Parse` and double it.

## 6. Arrays and Lists

An array `T[]` has a fixed length. Indexes start at 0, and `foreach` visits every element.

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

A List `T()` can grow and shrink.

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

**Exercise:** find the largest value of `numbers` with `foreach`.

## 7. Maps and Sets

A Map finds a value by its key. `map<int>` has `string` keys, and `map<K/V>` names both types.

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

A Set `T{}` keeps each value once.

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

**Exercise:** remove `"Bob"` with `Remove` and show `ages.Count`.

## 8. Structs and enums

A struct groups values. Assigning it copies it.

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

An enum is a type with a fixed set of names.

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

**Exercise:** write a function that adds two `Point` values.

## 9. Classes

A class has fields that only its own code can use. Other code reads a `property` and calls a `method`. `construct` runs at `new`.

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

Assigning an object does not copy it: both variables refer to the same object.

```aloe
var same = account;
same.deposit(1);
account.Balance
```

```text
151
```

An `interface` names methods that a class must have. A variable of the interface type holds any such class.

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

**Exercise:** add a method `withdraw` to `Account`. Type `:reset` first, because a class can be declared only once.

## 10. Errors

An operation that fails throws an exception. `catch` handles it, and `finally` always runs.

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

Declare your own exceptions with `exception`.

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

In the REPL, an exception that nothing catches stops the session. `:reset` starts a new one.

**Exercise:** catch the `FormatException` of `Integer.Parse("abc")`.

## 11. Pipes and filters

A pipe carries values from one step to the next. `|:` adds a step: a condition in parentheses keeps matching values, and `map` changes each one. `.` is the current value. In the REPL, everything from creating a pipe to reading the result must be one input, so the examples stand in braces.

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

Write your own step with `filter`.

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

**Exercise:** send words through `|: trim |: toupper` with `pipe<string>`.

## 12. Tasks and tick

A `task` does a little work at a time. `start()` makes it run, and each `tick()` calls `run()` of every running Task once. Games and simulations call `tick()` in a loop.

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

**Exercise:** call `tick();` again and watch the number.

## 13. A program in a file

A program is a file with a `main` function. `main` returns the exit code, and 0 means success. The REPL runs a whole program too.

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

Save it as `fizz.aloe` and run it with the compiler `aloec`. `build` makes a bytecode file for `aloevm`, and `format` tidies the source.

```powershell
aloec run fizz.aloe
aloec build fizz.aloe -o fizz.aloebc
aloec format fizz.aloe
```

The installer does not change `PATH`. Use the full path, such as `C:\Program Files\Aloe\bin\AloeCli\aloec.exe`.

**Exercise:** change the program to count to 100 and print `FizzBuzz` for the numbers that 15 divides.
